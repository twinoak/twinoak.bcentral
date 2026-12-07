using System.Text.Json.Nodes;
using BCentral.Hub.Core.Derive;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio;

// The recipient's key is not in the companion's contact table and could not be put there (the
// table is full): the send fails with a name, never silently (409 contact_not_loadable).
public sealed class ContactNotLoadableException : Exception
{
    public ContactNotLoadableException(string registerEntryId, string label, string publicKey)
        : base($"the companion's contact table is full; \"{label}\" ({publicKey[..12]}…) could not be loaded")
    {
        RegisterEntryId = registerEntryId;
        Label = label;
        PublicKey = publicKey;
    }

    public string RegisterEntryId { get; }
    public string Label { get; }
    public string PublicKey { get; }
}

// The contract's ContactsLoaded: how many of the register's radios the companion holds.
public sealed record ContactsLoaded(int Known, int Registered, int Max);

// The hub, not the radio, decides which contacts the companion knows (docs/architecture-v2.md,
// "The register is master data"): it keeps the companion's table equal to the register's keyed
// entries as far as the table's capacity allows (DeviceInfo.maxContacts), with the register's
// label as the name, and prefers — when it must choose — the entries assigned to open points and
// the recently heard ones (ContactPolicy). What the companion learned by itself (adverts) is read
// and never trusted as the register. It keeps its slot while there is room; when the table is
// full and a register radio needs a slot, one contact the companion learned by itself is removed
// (CMD_REMOVE_CONTACT) — the one whose advert is oldest, then by key, so the choice is the same on
// every run. A contact whose key the register holds is never removed (P5-04).
public sealed class CompanionContacts
{
    private readonly RadioSupervisor supervisor;
    private readonly RadioJournal journal;
    private readonly RadioOptions options;
    private readonly ILogger logger;
    private readonly object gate = new();
    private readonly SemaphoreSlim syncing = new(1, 1);

    // The keys the companion's table holds, as the hub knows it: the list read on connect plus
    // every contact the hub has loaded since, less every one it removed.
    private readonly HashSet<string> table = new(StringComparer.Ordinal);
    // The companion's own list as last read, for the choice of a contact to remove.
    private IReadOnlyList<Contact> listed = [];
    private bool full;
    private int max;
    private int removedCount;
    private ContactsLoaded? published;

    public CompanionContacts(RadioSupervisor supervisor, RadioJournal journal, RadioOptions options, ILogger logger)
    {
        this.supervisor = supervisor;
        this.journal = journal;
        this.options = options;
        this.logger = logger;
    }

    // The counts changed (known, registered or max).
    public event Action? Changed;

    // Known: the register's keyed entries whose key the companion holds; registered: the
    // register's keyed entries; max: the companion's capacity (0 while unknown). Null until a
    // companion has been connected.
    public ContactsLoaded? Loaded
    {
        get
        {
            lock (gate)
            {
                return published;
            }
        }
    }

    // How many contacts the hub has removed from the companion since it started.
    public int Removed
    {
        get
        {
            lock (gate)
            {
                return removedCount;
            }
        }
    }

    // Whether the companion holds this key, as far as the hub knows.
    public bool Holds(string publicKey)
    {
        lock (gate)
        {
            return table.Contains(publicKey);
        }
    }

    // Takes the companion's list as read by the supervisor (on connect, after a sync, on an
    // advert) as the table's content.
    private void ReadTable()
    {
        var state = supervisor.State;
        lock (gate)
        {
            table.Clear();
            foreach (var contact in state.Contacts)
            {
                table.Add(contact.PublicKey);
            }
            listed = state.Contacts;
            full = false;
            max = state.DeviceInfo?.MaxContacts ?? 0;
        }
    }

    // Loads the register's radios into the companion by the policy, as far as the capacity
    // allows; updates a name that differs from the register's label. One sync at a time; a call
    // during a sync waits for it and runs again, so a register change is never lost. `reread`
    // reads the companion's list first (PUSH_CODE_NEW_ADVERT: the table changed under the hub).
    public async Task SyncAsync(CancellationToken cancellationToken, bool reread = false)
    {
        await syncing.WaitAsync(cancellationToken);
        try
        {
            var link = supervisor.Link;
            if (link is null)
            {
                return;
            }
            if (reread)
            {
                await supervisor.RefreshContactsAsync(cancellationToken);
            }
            ReadTable();
            var keyed = journal.KeyedRegisterEntries();
            var registerKeys = KeysOf(keyed);
            // The priority is read from the store by what it needs (P5-04): the ids assigned to
            // open points and each id's last-heard time, not the whole journal.
            var ordered = options.ContactPolicy == ContactPolicy.SyncAll
                ? Prioritised(keyed, new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal), ContactPolicy.SyncAll)
                : Prioritised(keyed, journal.AssignedToOpenPoints(), journal.LastHeard(), options.ContactPolicy);
            var byKey = supervisor.State.Contacts.ToDictionary(contact => contact.PublicKey, contact => contact, StringComparer.Ordinal);
            var removedBefore = Removed;
            var loaded = 0;
            var renamed = 0;
            var skipped = 0;
            var changed = false;
            foreach (var entry in ordered)
            {
                var key = Fields.RequireString(entry, "publicKey");
                var label = Fields.RequireString(entry, "label");
                if (Holds(key))
                {
                    if (byKey.TryGetValue(key, out var contact) && contact.Name != NameOnCompanion(label))
                    {
                        await link.AddContactAsync(key, label, AdvType.Chat, null, cancellationToken);
                        renamed++;
                        changed = true;
                    }
                    continue;
                }
                if (!await TryLoadAsync(link, key, label, registerKeys, cancellationToken))
                {
                    skipped++;
                    continue;
                }
                loaded++;
                changed = true;
            }
            var removed = Removed - removedBefore;
            if (changed || removed > 0)
            {
                // The companion's own list, read back once, so /radio/contacts shows what it holds.
                await supervisor.RefreshContactsAsync(cancellationToken);
            }
            var counts = Publish(keyed);
            logger.LogInformation("contacts: {Known} of {Registered} register radios on the companion (max {Max}; loaded {Loaded}, renamed {Renamed}, left out {Skipped}, removed {Removed}; policy {Policy})",
                counts.Known, counts.Registered, counts.Max, loaded, renamed, skipped, removed, RadioOptions.PolicyWord(options.ContactPolicy));
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            logger.LogWarning("contact sync failed: {Error}", error.Message);
        }
        finally
        {
            syncing.Release();
        }
    }

    // Before a send: the recipient's key must be in the companion's table. Loads it when it is
    // not — a contact the companion learned by itself makes way when the table is full; a table
    // full of the register's own radios is the named failure.
    public async Task EnsureLoadedAsync(JsonObject registerEntry, CompanionLink link, CancellationToken cancellationToken)
    {
        var key = Fields.RequireString(registerEntry, "publicKey");
        var label = Fields.RequireString(registerEntry, "label");
        var id = Fields.RequireString(registerEntry, "id");
        if (Holds(key))
        {
            return;
        }
        // One hand on the table at a time: a sync on the register change that caused this send
        // may be loading the same radio right now, and two loads that each make room would leave
        // the second with a full table of the register's own and nothing to remove.
        await syncing.WaitAsync(cancellationToken);
        try
        {
            if (Holds(key))
            {
                return;
            }
            var keyed = journal.KeyedRegisterEntries();
            var removedBefore = Removed;
            if (!await TryLoadAsync(link, key, label, KeysOf(keyed), cancellationToken))
            {
                throw new ContactNotLoadableException(id, label, key);
            }
            logger.LogInformation("contact \"{Label}\" ({Key}…) loaded before the send", label, key[..12]);
            if (Removed > removedBefore)
            {
                // A contact made way: the companion's list is read back, so the next sync and
                // /radio/contacts start from what the companion holds, not from a list that
                // still names the contact removed here.
                try
                {
                    await supervisor.RefreshContactsAsync(cancellationToken);
                    var held = supervisor.State.Contacts;
                    lock (gate)
                    {
                        listed = held;
                    }
                }
                catch (Exception error) when (error is CompanionException or FrameException)
                {
                    logger.LogWarning("contact list not read back after a removal: {Error}", error.Message);
                }
            }
            Publish(keyed);
        }
        finally
        {
            syncing.Release();
        }
    }

    private static HashSet<string> KeysOf(IReadOnlyList<JsonObject> keyed)
    {
        return keyed.Select(entry => Fields.RequireString(entry, "publicKey")).ToHashSet(StringComparer.Ordinal);
    }

    // Puts one register radio into the companion's table. While the table has no room — by the
    // hub's count against the capacity, or by the companion's own word (ERR 3) — a contact the
    // companion learned by itself makes way; false when none is left to remove: every slot is a
    // register radio's, and the register's own are never removed.
    private async Task<bool> TryLoadAsync(CompanionLink link, string key, string label, HashSet<string> registerKeys, CancellationToken cancellationToken)
    {
        for (; ; )
        {
            bool noRoom;
            lock (gate)
            {
                noRoom = full || (max > 0 && table.Count >= max);
            }
            if (noRoom && !await MakeRoomAsync(link, registerKeys, cancellationToken))
            {
                return false;
            }
            try
            {
                await link.AddContactAsync(key, label, AdvType.Chat, null, cancellationToken);
            }
            catch (CompanionErrorException error) when (error.ErrorCode == ErrCode.TableFull)
            {
                // The companion holds more than the hub counted: round again, to make room.
                lock (gate)
                {
                    full = true;
                }
                continue;
            }
            lock (gate)
            {
                table.Add(key);
            }
            return true;
        }
    }

    // Removes the one self-learned contact the rule names: not a register key, the oldest advert
    // first (a contact never heard advertising has 0), then by key. False when there is none.
    private async Task<bool> MakeRoomAsync(CompanionLink link, HashSet<string> registerKeys, CancellationToken cancellationToken)
    {
        Contact? leaving;
        lock (gate)
        {
            leaving = listed
                .Where(contact => table.Contains(contact.PublicKey) && !registerKeys.Contains(contact.PublicKey))
                .OrderBy(contact => contact.LastAdvert)
                .ThenBy(contact => contact.PublicKey, StringComparer.Ordinal)
                .FirstOrDefault();
        }
        if (leaving is null)
        {
            return false;
        }
        try
        {
            await link.RemoveContactAsync(leaving.PublicKey, null, cancellationToken);
        }
        catch (CompanionErrorException error) when (error.ErrorCode == ErrCode.NotFound)
        {
            // The companion dropped it by itself since the list was read: the slot is free.
        }
        lock (gate)
        {
            table.Remove(leaving.PublicKey);
            full = false;
            removedCount++;
        }
        logger.LogInformation("contact \"{Name}\" ({Key}…) removed from the companion: learned by itself, and the register needs the slot", leaving.Name, leaving.PublicKey[..12]);
        return true;
    }

    // Recomputes the counts and announces a change.
    public ContactsLoaded Publish(IReadOnlyList<JsonObject> keyed)
    {
        ContactsLoaded counts;
        bool changed;
        lock (gate)
        {
            var known = keyed.Count(entry => table.Contains(Fields.RequireString(entry, "publicKey")));
            counts = new ContactsLoaded(known, keyed.Count, max);
            changed = counts != published;
            published = counts;
        }
        if (changed)
        {
            Changed?.Invoke();
        }
        return counts;
    }

    // The register entry bound to a companion contact's key, for /radio/contacts.
    public string? RegisterEntryIdFor(string publicKey)
    {
        var entry = journal.RegisterEntryByPublicKey(publicKey);
        return entry is null ? null : Fields.RequireString(entry, "id");
    }

    // The name as the companion stores it: cut to its 32-byte field at a character boundary.
    public static string NameOnCompanion(string label)
    {
        var field = Bytes.Fixed(label, Wire.ContactNameSize);
        return Bytes.CString(field, 0, field.Length);
    }

    // The order the register's radios are loaded in when the table cannot hold them all.
    //   assigned-first: entries assigned to an open point (the latest assignment entry for the
    //                   pair says true, the point is open), then entries heard from most recently
    //                   first, then the rest; ties in register order (by id)
    //   sync-all:       register order
    // Pure over the journal's entries; nothing is guessed.
    public static IReadOnlyList<JsonObject> Prioritised(IReadOnlyList<JsonObject> keyed, IReadOnlyList<Entry> entries, ContactPolicy policy)
    {
        var heard = Undelivered.LastHeardFrom(entries).ToDictionary(pair => pair.Key, pair => Timestamps.Sortable(pair.Value), StringComparer.Ordinal);
        return Prioritised(keyed, AssignedToOpenPoints(entries), heard, policy);
    }

    // The same order from what the store answers directly (P5-04): the ids assigned to open
    // points, and each id's last-heard timestamp in the sortable spelling (string order is
    // instant order).
    public static IReadOnlyList<JsonObject> Prioritised(IReadOnlyList<JsonObject> keyed, IReadOnlySet<string> assigned, IReadOnlyDictionary<string, string> heard, ContactPolicy policy)
    {
        var byId = keyed.OrderBy(entry => Fields.RequireString(entry, "id"), StringComparer.Ordinal).ToList();
        if (policy == ContactPolicy.SyncAll)
        {
            return byId;
        }
        return byId
            .OrderBy(entry => assigned.Contains(Fields.RequireString(entry, "id")) ? 0 : 1)
            .ThenBy(entry => heard.ContainsKey(Fields.RequireString(entry, "id")) ? 0 : 1)
            .ThenByDescending(entry => heard.GetValueOrDefault(Fields.RequireString(entry, "id"), ""), StringComparer.Ordinal)
            .ThenBy(entry => Fields.RequireString(entry, "id"), StringComparer.Ordinal)
            .ToList();
    }

    // The register entries whose latest assignment entry for an open point says assigned
    // (Derive/Assignments.cs holds the rule since P4-14).
    public static IReadOnlySet<string> AssignedToOpenPoints(IReadOnlyList<Entry> entries)
    {
        var openPoints = Points.OpenPoints(Points.PointsFor(entries)).Select(view => view.Point.Id).ToHashSet(StringComparer.Ordinal);
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in Assignments.Latest(entries, null))
        {
            if (openPoints.Contains(pair.Key.PointId) && pair.Value.Assigned == true)
            {
                result.Add(pair.Key.RegisterEntryId);
            }
        }
        return result;
    }
}
