using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Core.Derive;

// Derived status of an outgoing message, a port of app/src/store/status.ts: the newStatus of
// the latest status_change that refers to it — latest by timestamp (as instants), then
// deviceSeq, then id — and "pending" when there is none. Only a mesh message_out has a chain
// (text-protocol.md): a message by phone, courier or verbal is a plain record, status null.
// Pure functions over entries; nothing is stored.
public static class StatusChain
{
    public static bool HasStatusChain(Entry entry)
    {
        return entry.Type == EntryTypes.MessageOut && entry.Transport == Transports.Mesh;
    }

    // Whether `candidate` is later than `current`. Timestamps compare as instants, so "…Z" and
    // "…+00:00" of the same moment tie and fall through to deviceSeq; two devices can tie on
    // both, and the id (unique, time-ordered) decides, so the answer does not depend on the
    // order the entries were read in.
    public static bool IsLater(Entry candidate, Entry current)
    {
        var byTime = candidate.Timestamp.CompareTo(current.Timestamp);
        if (byTime != 0)
        {
            return byTime > 0;
        }
        if (candidate.DeviceSeq != current.DeviceSeq)
        {
            return candidate.DeviceSeq > current.DeviceSeq;
        }
        return string.CompareOrdinal(candidate.Id, current.Id) > 0;
    }

    // Oldest first: the one ordering every list reads in (timestamp, deviceSeq, id).
    public static int Compare(Entry a, Entry b)
    {
        if (a.Id == b.Id)
        {
            return 0;
        }
        return IsLater(a, b) ? 1 : -1;
    }

    public static IReadOnlyList<Entry> SortedOldestFirst(IEnumerable<Entry> entries)
    {
        var list = entries.ToList();
        list.Sort(Compare);
        return list;
    }

    public static Entry? LatestStatusChange(IEnumerable<Entry> entries, string refersTo)
    {
        Entry? latest = null;
        foreach (var entry in entries)
        {
            if (entry.Type != EntryTypes.StatusChange || entry.RefersTo != refersTo)
            {
                continue;
            }
            if (latest is null || IsLater(entry, latest))
            {
                latest = entry;
            }
        }
        return latest;
    }

    // The status of a message: the chain's latest status for a mesh message_out (pending when
    // nothing refers to it yet), null for anything without a chain. `entries` are the entries to
    // read the chain from — the incident's, or just those referring to the message.
    public static string? StatusOf(IEnumerable<Entry> entries, Entry message)
    {
        if (!HasStatusChain(message))
        {
            return null;
        }
        var latest = LatestStatusChange(entries, message.Id);
        return latest?.NewStatus ?? Statuses.Pending;
    }

    // An incident is open until its latest status_change says closed (and open again after
    // reopened); one with no status_change yet is open.
    public static bool IsIncidentOpen(IEnumerable<Entry> entries, string incidentId)
    {
        var latest = LatestStatusChange(entries, incidentId);
        return latest is null || latest.NewStatus != Statuses.Closed;
    }
}
