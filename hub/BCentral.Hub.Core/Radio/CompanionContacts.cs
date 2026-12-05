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
// and never trusted as the register; it is not removed either (P4-04 built no CMD_REMOVE_CONTACT),
// so it counts against the capacity.
public sealed class CompanionContacts
{
    private readonly RadioSupervisor supervisor;
    private readonly RadioJournal journal;
    private readonly RadioOptions options;
    private readonly ILogger logger;
    private readonly object gate = new();
    private readonly SemaphoreSlim syncing = new(1, 1);

    // The keys the companion's table holds, as the hub knows it: the list read on connect plus
    // every contact the hub has loaded since.
    private readonly HashSet<string> table = new(StringComparer.Ordinal);
    private bool full;
    private int max;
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

    // Whether the companion holds this key, as far as the hub knows.
    public bool Holds(string publicKey)
    {
        lock (gate)
        {
            return table.Contains(publicKey);
        }
    }

    // Takes the companion's list as read by the supervisor (on connect) as the table's content.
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
            full = false;
            max = state.DeviceInfo?.MaxContacts ?? 0;
        }
    }

    // Loads the register's radios into the companion by the policy, as far as the capacity
    // allows; updates a name that differs from the register's label. One sync at a time; a call
    // during a sync waits for it and runs again, so a register change is never lost.
    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        await syncing.WaitAsync(cancellationToken);
        try
        {
            var link = supervisor.Link;
            if (link is null)
            {
                return;
            }
            ReadTable();
            var keyed = journal.KeyedRegisterEntries();
            var ordered = Prioritised(keyed, journal.AllEntries(), options.ContactPolicy);
            var byKey = supervisor.State.Contacts.ToDictionary(contact => contact.PublicKey, contact => contact, StringComparer.Ordinal);
            var loaded = 0;
            var renamed = 0;
            var skipped = 0;
            var changed = false;
            foreach (var entry in ordered)
            {
                var key = Fields.RequireString(entry, "publicKey");
                var label = Fields.RequireString(entry, "label");
                bool holds;
                bool isFull;
                int capacity;
                int count;
                lock (gate)
                {
                    holds = table.Contains(key);
                    isFull = full;
                    capacity = max;
                    count = table.Count;
                }
                if (holds)
                {
                    if (byKey.TryGetValue(key, out var contact) && contact.Name != NameOnCompanion(label))
                    {
                        await link.AddContactAsync(key, label, AdvType.Chat, null, cancellationToken);
                        renamed++;
                        changed = true;
                    }
                    continue;
                }
                if (isFull || (capacity > 0 && count >= capacity))
                {
                    skipped++;
                    continue;
                }
                try
                {
                    await link.AddContactAsync(key, label, AdvType.Chat, null, cancellationToken);
                }
                catch (CompanionErrorException error) when (error.ErrorCode == ErrCode.TableFull)
                {
                    lock (gate)
                    {
                        full = true;
                    }
                    skipped++;
                    continue;
                }
                lock (gate)
                {
                    table.Add(key);
                }
                loaded++;
                changed = true;
            }
            if (changed)
            {
                // The companion's own list, read back once, so /radio/contacts shows what it holds.
                await supervisor.RefreshContactsAsync(cancellationToken);
            }
            var counts = Publish(keyed);
            logger.LogInformation("contacts: {Known} of {Registered} register radios on the companion (max {Max}; loaded {Loaded}, renamed {Renamed}, left out {Skipped}; policy {Policy})",
                counts.Known, counts.Registered, counts.Max, loaded, renamed, skipped, RadioOptions.PolicyWord(options.ContactPolicy));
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
    // not; the table being full is the named failure.
    public async Task EnsureLoadedAsync(JsonObject registerEntry, CompanionLink link, CancellationToken cancellationToken)
    {
        var key = Fields.RequireString(registerEntry, "publicKey");
        var label = Fields.RequireString(registerEntry, "label");
        var id = Fields.RequireString(registerEntry, "id");
        bool holds;
        bool isFull;
        lock (gate)
        {
            holds = table.Contains(key);
            isFull = full;
        }
        if (holds)
        {
            return;
        }
        if (isFull)
        {
            throw new ContactNotLoadableException(id, label, key);
        }
        try
        {
            await link.AddContactAsync(key, label, AdvType.Chat, null, cancellationToken);
        }
        catch (CompanionErrorException error) when (error.ErrorCode == ErrCode.TableFull)
        {
            lock (gate)
            {
                full = true;
            }
            throw new ContactNotLoadableException(id, label, key);
        }
        lock (gate)
        {
            table.Add(key);
        }
        logger.LogInformation("contact \"{Label}\" ({Key}…) loaded before the send", label, key[..12]);
        Publish(journal.KeyedRegisterEntries());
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
        var byId = keyed.OrderBy(entry => Fields.RequireString(entry, "id"), StringComparer.Ordinal).ToList();
        if (policy == ContactPolicy.SyncAll)
        {
            return byId;
        }
        var assigned = AssignedToOpenPoints(entries);
        var heard = Undelivered.LastHeardFrom(entries);
        return byId
            .OrderBy(entry => assigned.Contains(Fields.RequireString(entry, "id")) ? 0 : 1)
            .ThenBy(entry => heard.ContainsKey(Fields.RequireString(entry, "id")) ? 0 : 1)
            .ThenByDescending(entry => heard.TryGetValue(Fields.RequireString(entry, "id"), out var at) ? Timestamps.Parse(at) : DateTimeOffset.MinValue)
            .ThenBy(entry => Fields.RequireString(entry, "id"), StringComparer.Ordinal)
            .ToList();
    }

    // The register entries whose latest assignment entry for an open point says assigned.
    public static IReadOnlySet<string> AssignedToOpenPoints(IReadOnlyList<Entry> entries)
    {
        var openPoints = Points.OpenPoints(Points.PointsFor(entries)).Select(view => view.Point.Id).ToHashSet(StringComparer.Ordinal);
        var latest = new Dictionary<(string Point, string Counterparty), Entry>();
        foreach (var entry in entries)
        {
            if (entry.Type != EntryTypes.Assignment || entry.RefersTo is null || entry.CounterpartyId is null)
            {
                continue;
            }
            var pair = (entry.RefersTo, entry.CounterpartyId);
            if (!latest.TryGetValue(pair, out var current) || StatusChain.IsLater(entry, current))
            {
                latest[pair] = entry;
            }
        }
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in latest)
        {
            if (openPoints.Contains(pair.Key.Point) && (Fields.Boolean(pair.Value.Json, "assigned") ?? false))
            {
                result.Add(pair.Key.Counterparty);
            }
        }
        return result;
    }
}
