using System.Globalization;

namespace BCentral.Hub.Core.Journal;

// RFC 3339 timestamps. The contract allows any offset ("…Z" and "…+00:00" are the same moment),
// so comparisons are made on instants, never on strings; the store keeps a normalised UTC spelling
// in its sort columns and the original text inside the JSON.
public static class Timestamps
{
    private const string SortableFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
    private const string WireFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public static DateTimeOffset Parse(string text)
    {
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }

    public static bool TryParse(string text, out DateTimeOffset value)
    {
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value);
    }

    // The sort column's spelling: UTC, seven fractional digits, so that string order is instant
    // order and SQL can page on it.
    public static string Sortable(string text)
    {
        return Sortable(Parse(text));
    }

    public static string Sortable(DateTimeOffset value)
    {
        return value.ToUniversalTime().ToString(SortableFormat, CultureInfo.InvariantCulture);
    }

    // What the hub writes into an object it creates: the same spelling as the app's
    // `toISOString()`, UTC with milliseconds.
    public static string Wire(DateTimeOffset value)
    {
        return value.ToUniversalTime().ToString(WireFormat, CultureInfo.InvariantCulture);
    }
}
