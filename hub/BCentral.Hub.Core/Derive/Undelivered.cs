using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Core.Derive;

// A radio message that is not at the recipient's radio yet (journalView.ts undeliveredItems;
// text-protocol.md v2): pending or sent (the receipt still out), or given up, which is flagged
// rather than hidden. Delivered is the end of the chain and takes the message out of the list.
public sealed record UndeliveredItem(Entry Message, string Text, string Status, bool GivenUp);

// One register entry's undelivered messages, oldest first.
public sealed record UndeliveredGroup(string CounterpartyId, IReadOnlyList<UndeliveredItem> Items);

public static class Undelivered
{
    public static readonly IReadOnlyList<string> UndeliveredStatuses = [Statuses.Pending, Statuses.Sent, Statuses.GivenUp];

    // Still waiting on the radio: the handover's undelivered list; given up is a list of its own.
    public static readonly IReadOnlyList<string> WaitingStatuses = [Statuses.Pending, Statuses.Sent];

    // Undelivered messages per register entry (counterpartyId), oldest first within a group, and
    // the groups in the order of their oldest item, oldest first. A message without a status
    // chain (by phone, courier or verbal) is never an item, and neither is a delivered one.
    public static IReadOnlyList<UndeliveredGroup> UndeliveredFor(IEnumerable<Entry> input)
    {
        var entries = input.ToList();
        var corrections = Corrections.ByTarget(entries);
        var groups = new List<(string CounterpartyId, List<UndeliveredItem> Items)>();
        foreach (var entry in StatusChain.SortedOldestFirst(entries))
        {
            if (entry.Type != EntryTypes.MessageOut || entry.CounterpartyId is null)
            {
                continue;
            }
            var status = StatusChain.StatusOf(entries, entry);
            if (status is null || !UndeliveredStatuses.Contains(status))
            {
                continue;
            }
            var index = groups.FindIndex(group => group.CounterpartyId == entry.CounterpartyId);
            if (index < 0)
            {
                groups.Add((entry.CounterpartyId, []));
                index = groups.Count - 1;
            }
            groups[index].Items.Add(new UndeliveredItem(
                entry,
                Corrections.CurrentText(entry, corrections),
                status,
                status == Statuses.GivenUp));
        }
        return groups.Select(group => new UndeliveredGroup(group.CounterpartyId, group.Items)).ToList();
    }

    // When each register entry was last heard from: the timestamp of its latest message_in, by
    // the same ordering as everything else. Entries never heard from are absent.
    public static IReadOnlyDictionary<string, string> LastHeardFrom(IEnumerable<Entry> entries)
    {
        var latest = new Dictionary<string, Entry>();
        foreach (var entry in entries)
        {
            if (entry.Type != EntryTypes.MessageIn || entry.CounterpartyId is null)
            {
                continue;
            }
            if (!latest.TryGetValue(entry.CounterpartyId, out var current) || StatusChain.IsLater(entry, current))
            {
                latest[entry.CounterpartyId] = entry;
            }
        }
        return latest.ToDictionary(pair => pair.Key, pair => pair.Value.TimestampText);
    }
}
