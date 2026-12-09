using System.Text.RegularExpressions;

namespace BCentral.Hub.Core.Journal;

// Ids are ULIDs: 26 Crockford base32 characters (journal.schema.json, $defs/ulid). The hub mints
// its own with the Ulid package and checks every id it is handed against the schema's pattern.
public static partial class Ulids
{
    [GeneratedRegex(@"^[0-9A-HJKMNP-TV-Z]{26}(?![\s\S])")]
    private static partial Regex Pattern();

    public static string New()
    {
        return Ulid.NewUlid().ToString();
    }

    public static bool IsValid(string? value)
    {
        return value is not null && Pattern().IsMatch(value);
    }

    public static string Require(string? value, string what)
    {
        if (!IsValid(value))
        {
            throw new ArgumentException($"{what} must be a ULID (26 Crockford base32 characters), got '{value}'", what);
        }
        return value!;
    }
}
