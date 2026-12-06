using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Core.Derive;

// Assignments (P4-14), the port of app/src/store/assignments.ts: a register entry is assigned to
// a point or released from it by an append-only `assignment` entry (refersTo = the point,
// counterpartyId = the register entry, `assigned` true or false). The current assignments of a
// register entry are the points whose latest assignment entry for it says true
// (contract/journal.schema.json). The one rule that follows — an incoming radio message is
// tagged with its sender's current assignments at the moment it arrives, nothing guessed — is
// applied by the inbox (Radio/Inbox.cs) with the hub's clock as `at`; the app applies the same
// rule to a message by phone, courier or verbal it records by hand. Pure over entries.
public static class Assignments
{
    // The latest assignment entry per (point, register entry) pair among the entries stamped at
    // or before `at` (every entry when null), latest by the journal's ordering (StatusChain.IsLater).
    public static IReadOnlyDictionary<(string PointId, string RegisterEntryId), Entry> Latest(IEnumerable<Entry> entries, DateTimeOffset? at)
    {
        var latest = new Dictionary<(string, string), Entry>();
        foreach (var entry in entries)
        {
            if (entry.Type != EntryTypes.Assignment || entry.RefersTo is null || entry.CounterpartyId is null)
            {
                continue;
            }
            if (at is not null && entry.Timestamp > at)
            {
                continue;
            }
            var pair = (entry.RefersTo, entry.CounterpartyId);
            if (!latest.TryGetValue(pair, out var current) || StatusChain.IsLater(entry, current))
            {
                latest[pair] = entry;
            }
        }
        return latest;
    }

    // The points a register entry is assigned to at `at` (now when null): the point ids whose
    // latest assignment entry for it says true, in id order (ULIDs: the order the points were
    // opened). Empty when none — untagged is normal.
    public static IReadOnlyList<string> CurrentAssignments(IEnumerable<Entry> entries, string registerEntryId, DateTimeOffset? at)
    {
        return Latest(entries, at)
            .Where(pair => pair.Key.RegisterEntryId == registerEntryId && pair.Value.Assigned == true)
            .Select(pair => pair.Key.PointId)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
    }

    // The register entries assigned to a point right now, oldest assignment first.
    public static IReadOnlyList<string> AssignedContacts(IEnumerable<Entry> entries, string pointId)
    {
        return Latest(entries, null)
            .Where(pair => pair.Key.PointId == pointId && pair.Value.Assigned == true)
            .Select(pair => pair.Value)
            .OrderBy(entry => entry, Comparer<Entry>.Create(StatusChain.Compare))
            .Select(entry => entry.CounterpartyId!)
            .ToList();
    }

    // The tagging rule for an incoming message: `pointIds` = the sender's current assignments at
    // arrival; null (the field absent) when there are none.
    public static IReadOnlyList<string>? IncomingTags(IEnumerable<Entry> entries, string registerEntryId, DateTimeOffset at)
    {
        var points = CurrentAssignments(entries, registerEntryId, at);
        return points.Count == 0 ? null : points;
    }
}
