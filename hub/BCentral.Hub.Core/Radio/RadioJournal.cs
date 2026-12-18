using System.Text.Json.Nodes;
using BCentral.Hub.Core.Derive;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;

namespace BCentral.Hub.Core.Radio;

// The single writer of radio facts (contract/sync-protocol.md, "The single-writer rule"): every
// mesh message_out, every sent / delivered / given_up on one, every mesh message_in (with its
// pointIds off the sender's assignments, P4-14) and the register entry of an unknown sender go
// through here, into the home association's store under
// the hub's own deviceId and its gap-free deviceSeq. The reads the radio logic needs are here
// too, so the outbox, the inbox and the queue never touch the store directly. Every write is
// announced (EntryWritten, RegisterChanged) for the HTTP layer to fan out on /events.
public sealed class RadioJournal
{
    private readonly SqliteStore store;
    private readonly TimeProvider time;
    private readonly HostClock hostClock;

    private readonly Func<string> association;

    public RadioJournal(SqliteStore store, string associationId, TimeProvider time, HostClock hostClock)
        : this(store, () => associationId, time, hostClock)
    {
    }

    // The association is read at every use (P5-15): a box that takes its internet hub's id at
    // pairing writes its next radio fact under the new one.
    public RadioJournal(SqliteStore store, Func<string> association, TimeProvider time, HostClock hostClock)
    {
        this.store = store;
        this.time = time;
        this.hostClock = hostClock;
        this.association = association;
        Ulids.Require(association(), "associationId");
    }

    public string AssociationId => association();

    public string HubId => store.Identity.DeviceId;

    // The hub's own clock trust (tasks/CONVENTIONS.md: ntp when the host reports sync, else
    // unknown, never manual): what the host's chrony says at the moment of the write, as the box
    // agent reported it (P4-15, HostClock).
    public string ClockTrust => hostClock.ClockTrust;

    public DateTimeOffset Now => time.GetUtcNow();

    // Every entry written here, as stored.
    public event Action<JsonObject>? EntryWritten;

    // Every register entry written here (the unknown sender's), as stored.
    public event Action<JsonObject>? RegisterChanged;

    // --- writes -----------------------------------------------------------------------------

    // Stores a draft (Compose.*) as the hub's next entry and announces it. A mesh message_in
    // whose dedupeKey is held already would come back as the held entry: the inbox checks the
    // key first, so what comes back here is always new.
    public Entry Append(JsonObject draft)
    {
        var stored = Write(draft);
        Announce(stored);
        return Journal.Entry.From(stored);
    }

    // The two halves of Append, for a caller that must know the write from the announcement
    // (P5-30): the inbox counts a message as in the journal once Write returns, whatever a
    // subscriber of EntryWritten throws afterwards, and never writes it a second time.
    public JsonObject Write(JsonObject draft)
    {
        return store.AppendHubEntry(AssociationId, draft);
    }

    public void Announce(JsonObject stored)
    {
        EntryWritten?.Invoke(stored);
    }

    public Entry RecordStatus(Entry message, string newStatus, string operatorName, string? text)
    {
        return Append(Compose.StatusChange(message, Now, ClockTrust, operatorName, newStatus, text));
    }

    // The register entry of a sender nobody registered; validated like every other write.
    public JsonObject CreateRegisterEntry(JsonObject entry)
    {
        store.Transact(writer =>
        {
            var outcome = writer.UpsertRegisterEntry(AssociationId, entry);
            if (outcome != UpsertOutcome.Accepted)
            {
                throw new InvalidOperationException($"the hub's register entry was not stored: {outcome}");
            }
        });
        RegisterChanged?.Invoke(entry);
        return entry;
    }

    // --- reads ------------------------------------------------------------------------------

    public Entry? EntryById(string id)
    {
        var json = store.Entry(AssociationId, id);
        return json is null ? null : Journal.Entry.From(json);
    }

    // The held mesh message_in with this dedupe key, when there is one.
    public JsonObject? EntryByDedupeKey(string dedupeKey)
    {
        return store.EntryByDedupeKey(AssociationId, dedupeKey);
    }

    // The derived status of a message (StatusChain): null for one without a chain.
    public string? StatusOf(Entry message)
    {
        if (!StatusChain.HasStatusChain(message))
        {
            return null;
        }
        return StatusChain.StatusOf(Journal.Entry.From(store.EntriesReferringTo(AssociationId, message.Id)), message);
    }

    public JsonObject? Incident(string id)
    {
        return store.Incident(AssociationId, id);
    }

    public bool IsIncidentOpen(string incidentId)
    {
        return StatusChain.IsIncidentOpen(Journal.Entry.From(store.EntriesReferringTo(AssociationId, incidentId)), incidentId);
    }

    // The incident incoming messages are filed under: the open one (journal.schema.json: one
    // incident is open per hub at a time). Should a journal hold several open ones — two devices
    // that were apart each made one — it is the one that has been open the longest, equal times
    // by the lower id (P5-27, Derive/OpenOperations.cs; sync-protocol.md, "More than one open
    // operation"): the operation in use at the table keeps the radio's records when a second one
    // arrives, and the choice is the same on every read and the same as the app's. Null when
    // none is open: the companion keeps its queue until one is (P0-06).
    public JsonObject? OpenIncident()
    {
        return OpenOperations().FirstOrDefault()?.Incident;
    }

    // Every open incident in the rule's order: the first is the open operation.
    public IReadOnlyList<OpenOperation> OpenOperations()
    {
        var association = AssociationId;
        return Derive.OpenOperations.Of(
            store.AllIncidents(association),
            id => Journal.Entry.From(store.EntriesReferringTo(association, id)));
    }

    public JsonObject? RegisterEntry(string id)
    {
        return store.RegisterEntry(AssociationId, id);
    }

    // The points a register entry is assigned to at `at` (P4-14, Derive/Assignments.cs): the
    // latest assignment entry per point for it says true. Every assignment of the entry carries
    // it as counterparty, so the by-counterparty read holds them all. Empty when none.
    public IReadOnlyList<string> AssignmentsOf(string registerEntryId, DateTimeOffset at)
    {
        return Assignments.CurrentAssignments(Journal.Entry.From(store.EntriesForCounterparty(AssociationId, registerEntryId)), registerEntryId, at);
    }

    public JsonObject? RegisterEntryByPublicKey(string publicKey)
    {
        return store.RegisterEntriesByPublicKey(AssociationId, publicKey).FirstOrDefault();
    }

    // The register's radios: every entry with a publicKey, in register order (by id).
    public IReadOnlyList<JsonObject> KeyedRegisterEntries()
    {
        return store.KeyedRegisterEntries(AssociationId);
    }

    // The register entries assigned to an open point, for the contact priority (P5-04): read off
    // the points, the status changes of points and the assignments — three reads by type, not
    // the whole journal.
    public IReadOnlySet<string> AssignedToOpenPoints()
    {
        var entries = new List<JsonObject>();
        entries.AddRange(store.EntriesByType(AssociationId, EntryTypes.Point));
        entries.AddRange(store.EntriesByTypeReferringToType(AssociationId, EntryTypes.StatusChange, EntryTypes.Point));
        entries.AddRange(store.EntriesByType(AssociationId, EntryTypes.Assignment));
        return CompanionContacts.AssignedToOpenPoints(Journal.Entry.From(entries));
    }

    // registerEntryId → the timestamp of its latest message_in, in the sortable spelling (string
    // order is instant order); entries never heard from are absent. One indexed read (P5-04).
    public IReadOnlyDictionary<string, string> LastHeard()
    {
        return store.NewestPerCounterparty(AssociationId, EntryTypes.MessageIn);
    }

    // The hub's own mesh messages whose chain stops at `sent`: a transmission that was under way
    // when the hub went down without a word (power, a kill). Oldest first.
    public IReadOnlyList<Entry> InterruptedMeshMessages()
    {
        var entries = AllEntries();
        return StatusChain.SortedOldestFirst(entries)
            .Where(entry => StatusChain.HasStatusChain(entry)
                && entry.DeviceId == HubId
                && StatusChain.StatusOf(entries, entry) == Statuses.Sent)
            .ToList();
    }

    public IReadOnlyList<Entry> AllEntries()
    {
        return Journal.Entry.From(store.AllEntries(AssociationId));
    }

    // The mesh messages still pending in the open incidents, oldest first: what the queue takes
    // up again on start. A closed incident's pending messages stay as they are.
    public IReadOnlyList<Entry> PendingMeshMessages()
    {
        var entries = AllEntries();
        var openIncidents = store.AllIncidents(AssociationId)
            .Select(incident => Fields.RequireString(incident, "id"))
            .Where(id => StatusChain.IsIncidentOpen(entries, id))
            .ToHashSet(StringComparer.Ordinal);
        return StatusChain.SortedOldestFirst(entries)
            .Where(entry => StatusChain.HasStatusChain(entry)
                && openIncidents.Contains(entry.IncidentId)
                && StatusChain.StatusOf(entries, entry) == Statuses.Pending)
            .ToList();
    }
}
