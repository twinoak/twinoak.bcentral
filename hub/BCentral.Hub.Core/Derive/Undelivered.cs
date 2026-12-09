using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Core.Derive;

// A radio message that is not at the recipient's radio yet (journalView.ts undeliveredItems;
// text-protocol.md v2): pending or sent (the receipt still out), or given up, which is flagged
// rather than hidden. Delivered is the end of the chain and takes the message out of the list,
// and so does a handoff (P5-17, the app's rule since P5-03): a given-up message that was then
// sent another way is the copy's business. One fixture, contract/fixtures/undelivered.json, is
// read by this side's test and the app's, and both derive the same list from it.
public sealed record UndeliveredItem(Entry Message, string Text, string Status, bool GivenUp);

// The courier handoff (text-protocol.md, "Sent another way"; the app's store/handoff.ts): the
// operator records a copy of a given-up radio message by courier, phone or verbally, and the hub
// writes a give-up on the original with one of these texts as its reason. The words are fixed
// and Danish, as the staff's journal is; they are read back by the exact text, nothing else.
public static class Handoff
{
    public const string Courier = "sendt via Bud";
    public const string Phone = "sendt via Telefon";
    public const string Verbal = "sendt via Mundtligt";

    public static readonly IReadOnlyList<string> Reasons = [Courier, Phone, Verbal];

    public static bool IsReason(string? text)
    {
        return text is not null && Reasons.Contains(text, StringComparer.Ordinal);
    }

    // Whether the message was handed over: the latest transition of its chain (sent, delivered
    // or given_up; a stored `pending` is no transition) is a give-up with a handoff's reason. A
    // retry afterwards is a later transition, and the message is an ordinary one again.
    public static bool IsHandedOver(IEnumerable<Entry> entries, Entry message)
    {
        Entry? latest = null;
        foreach (var entry in entries)
        {
            if (entry.Type != EntryTypes.StatusChange || entry.RefersTo != message.Id || entry.NewStatus is null || entry.NewStatus == Statuses.Pending)
            {
                continue;
            }
            if (latest is null || StatusChain.IsLater(entry, latest))
            {
                latest = entry;
            }
        }
        return latest is not null && latest.NewStatus == Statuses.GivenUp && IsReason(latest.Text);
    }
}

// One register entry's undelivered messages, oldest first.
public sealed record UndeliveredGroup(string CounterpartyId, IReadOnlyList<UndeliveredItem> Items);

public static class Undelivered
{
    public static readonly IReadOnlyList<string> UndeliveredStatuses = [Statuses.Pending, Statuses.Sent, Statuses.GivenUp];

    // Still waiting on the radio: the handover's undelivered list; given up is a list of its own.
    public static readonly IReadOnlyList<string> WaitingStatuses = [Statuses.Pending, Statuses.Sent];

    // Undelivered messages per register entry (counterpartyId), oldest first within a group, and
    // the groups in the order of their oldest item, oldest first. A message without a status
    // chain (by phone, courier or verbal) is never an item, and neither is a delivered one or
    // one that was handed over (Handoff.IsHandedOver).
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
            if (status == Statuses.GivenUp && Handoff.IsHandedOver(entries, entry))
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
