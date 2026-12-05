using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Core.Derive;

// The current text of an entry (a port of journalView.ts, P3-02): the latest correction's text
// when it has corrections, else its own. Corrections are ordered by ULID — minted at creation
// and time-ordered, so the highest is the latest whatever the clock said.
public static class Corrections
{
    // Every correction by the id of the entry it corrects (its refersTo), in the order given.
    public static IReadOnlyDictionary<string, IReadOnlyList<Entry>> ByTarget(IEnumerable<Entry> entries)
    {
        var map = new Dictionary<string, List<Entry>>();
        foreach (var entry in entries)
        {
            if (entry.Type != EntryTypes.Correction || entry.RefersTo is null)
            {
                continue;
            }
            if (!map.TryGetValue(entry.RefersTo, out var list))
            {
                list = [];
                map[entry.RefersTo] = list;
            }
            list.Add(entry);
        }
        return map.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Entry>)pair.Value);
    }

    public static string CurrentText(Entry entry, IReadOnlyList<Entry>? corrections)
    {
        if (corrections is null || corrections.Count == 0)
        {
            return entry.Text ?? "";
        }
        var latest = corrections[0];
        foreach (var correction in corrections)
        {
            if (string.CompareOrdinal(correction.Id, latest.Id) > 0)
            {
                latest = correction;
            }
        }
        return latest.Text ?? "";
    }

    public static string CurrentText(Entry entry, IReadOnlyDictionary<string, IReadOnlyList<Entry>> byTarget)
    {
        return CurrentText(entry, byTarget.TryGetValue(entry.Id, out var list) ? list : null);
    }
}
