using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Core.Derive;

// An open operation and the moment it has been open since.
public sealed record OpenOperation(JsonObject Incident, string Id, DateTimeOffset OpenSince);

// Which operation is "the" open one when a journal holds more than one (P5-27;
// contract/sync-protocol.md, "More than one open operation"), the port of the app's
// store/incidents.ts: one is open per hub at a time, but the rule is each device's own, so two
// devices that were apart can each have made one. An open operation has been open since its
// latest `reopened` status change, or since its own createdAt when it was never closed; the open
// operation is the one that has been open the longest, equal times (as instants) decided by the
// lower id. Every other open one is "also open". contract/fixtures/open-operations.json is the
// one list of cases this and the app's derivation are both tested on. Pure functions; nothing is
// stored.
public static class OpenOperations
{
    // Since when the incident has been open, or null when it is closed. `entries` are the
    // entries to read its status changes from — the journal's, or just those referring to it.
    public static DateTimeOffset? OpenSince(JsonObject incident, IEnumerable<Entry> entries)
    {
        var id = Fields.RequireString(incident, "id");
        Entry? latest = null;
        Entry? reopened = null;
        foreach (var entry in entries)
        {
            if (entry.Type != EntryTypes.StatusChange || entry.RefersTo != id)
            {
                continue;
            }
            if (latest is null || StatusChain.IsLater(entry, latest))
            {
                latest = entry;
            }
            if (entry.NewStatus == Statuses.Reopened && (reopened is null || StatusChain.IsLater(entry, reopened)))
            {
                reopened = entry;
            }
        }
        if (latest is not null && latest.NewStatus == Statuses.Closed)
        {
            return null;
        }
        return reopened?.Timestamp ?? Timestamps.Parse(Fields.RequireString(incident, "createdAt"));
    }

    // Open the longest first; equal instants by the lower id.
    public static int Compare(OpenOperation a, OpenOperation b)
    {
        var byTime = a.OpenSince.CompareTo(b.OpenSince);
        return byTime != 0 ? byTime : string.CompareOrdinal(a.Id, b.Id);
    }

    // The open operations of a journal in the rule's order: the first is the open operation,
    // the rest are also open. Empty when none is open.
    public static IReadOnlyList<OpenOperation> Of(IEnumerable<JsonObject> incidents, IReadOnlyCollection<Entry> entries)
    {
        var open = new List<OpenOperation>();
        foreach (var incident in incidents)
        {
            Add(open, incident, entries);
        }
        open.Sort(Compare);
        return open;
    }

    // The same, reading each incident's status changes through `referringTo` (the store's
    // indexed read) instead of from the whole journal.
    public static IReadOnlyList<OpenOperation> Of(IEnumerable<JsonObject> incidents, Func<string, IReadOnlyCollection<Entry>> referringTo)
    {
        var open = new List<OpenOperation>();
        foreach (var incident in incidents)
        {
            Add(open, incident, referringTo(Fields.RequireString(incident, "id")));
        }
        open.Sort(Compare);
        return open;
    }

    private static void Add(List<OpenOperation> open, JsonObject incident, IEnumerable<Entry> entries)
    {
        var since = OpenSince(incident, entries);
        if (since is not null)
        {
            open.Add(new OpenOperation(incident, Fields.RequireString(incident, "id"), since.Value));
        }
    }
}
