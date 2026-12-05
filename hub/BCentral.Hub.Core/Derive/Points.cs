using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Core.Derive;

public static class PointStates
{
    public const string Open = "open";
    public const string Closed = "closed";
}

// A point as the screens show it (journalView.ts pointsFor): the point entry, the entry it was
// opened from, and its state read off the closed / reopened status changes that refer to it.
public sealed record PointView(
    Entry Point,
    // The point's title as it reads now: a correction of the point corrects the title.
    string Title,
    // The entry the point was opened from (its refersTo), when it is in the list.
    Entry? Origin,
    string State,
    // When the point became open: the latest `reopened` when it was reopened and is open now,
    // else the point's own timestamp.
    string OpenedAt,
    // The latest `closed` when the point is closed now; null while open.
    string? ClosedAt,
    string? ClosedBy,
    string? Reason,
    // The newest timestamp among the point and every status change referring to it.
    string ChangedAt);

public static class Points
{
    // Every point of the list, oldest first (the point's own position), each with its origin and
    // its state: the latest status_change referring to the point (StatusChain's ordering); only
    // closed and reopened are read, anything else referring to a point is ignored.
    public static IReadOnlyList<PointView> PointsFor(IEnumerable<Entry> input)
    {
        var entries = input.ToList();
        var byId = entries.ToDictionary(entry => entry.Id);
        var corrections = Corrections.ByTarget(entries);
        var views = new List<PointView>();
        foreach (var point in StatusChain.SortedOldestFirst(entries))
        {
            if (point.Type != EntryTypes.Point || point.RefersTo is null)
            {
                continue;
            }
            var changes = entries
                .Where(entry => entry.Type == EntryTypes.StatusChange
                    && entry.RefersTo == point.Id
                    && (entry.NewStatus == Statuses.Closed || entry.NewStatus == Statuses.Reopened))
                .ToList();
            var latest = StatusChain.LatestStatusChange(changes, point.Id);
            var closed = latest?.NewStatus == Statuses.Closed ? latest : null;
            var changedAt = point;
            foreach (var change in changes)
            {
                if (change.Timestamp > changedAt.Timestamp)
                {
                    changedAt = change;
                }
            }
            views.Add(new PointView(
                point,
                Corrections.CurrentText(point, corrections),
                byId.GetValueOrDefault(point.RefersTo),
                closed is null ? PointStates.Open : PointStates.Closed,
                latest?.NewStatus == Statuses.Reopened ? latest.TimestampText : point.TimestampText,
                closed?.TimestampText,
                closed?.Operator,
                closed?.Text,
                changedAt.TimestampText));
        }
        return views;
    }

    // The point opened from an entry, when there is one (one point per origin entry: the first
    // by the list's order wins should a journal ever carry two).
    public static PointView? PointOf(IEnumerable<PointView> points, string entryId)
    {
        return points.FirstOrDefault(view => view.Point.RefersTo == entryId);
    }

    // The open points, oldest first: the to-do list.
    public static IReadOnlyList<PointView> OpenPoints(IEnumerable<PointView> points)
    {
        return points.Where(view => view.State == PointStates.Open).ToList();
    }
}
