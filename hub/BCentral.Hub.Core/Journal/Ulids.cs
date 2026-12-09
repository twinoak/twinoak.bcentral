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

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    // The id one above `id` in the order ids sort by (the string's, which is the number's): for
    // a row that must sort after another written in the same millisecond, where a fresh id's 80
    // random bits fall either side (P5-24).
    public static string After(string id)
    {
        var characters = Require(id, nameof(id)).ToCharArray();
        for (var i = characters.Length - 1; i >= 0; i--)
        {
            var digit = Alphabet.IndexOf(characters[i], StringComparison.Ordinal);
            if (digit < Alphabet.Length - 1)
            {
                characters[i] = Alphabet[digit + 1];
                return new string(characters);
            }
            characters[i] = Alphabet[0];
        }
        throw new ArgumentException("there is no id above the highest one", nameof(id));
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
