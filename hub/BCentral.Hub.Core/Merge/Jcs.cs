using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BCentral.Hub.Core.Merge;

// RFC 8785, the JSON Canonicalization Scheme: members sorted by their UTF-16 code units, no
// whitespace, strings escaped as ES6 JSON.stringify does, numbers as ES6 Number::toString.
// Two uses: the tiebreak between two versions of a mutable object with the same updatedAt
// (sync-protocol.md, "Incidents, the register and the devices") and the bytes a signature
// covers (sync-protocol.md, "Signatures"; P4-16). The app's lib/jcs.ts is the same function;
// contract/examples/jcs/vectors.json holds the RFC's test vectors both sides pass.
public static class Jcs
{
    public static string Serialize(JsonNode? node)
    {
        var builder = new StringBuilder();
        Write(node, builder);
        return builder.ToString();
    }

    // The canonical form as UTF-8: what a signature is made over (Signing.EntryBytes).
    public static byte[] Bytes(JsonNode? node)
    {
        return Encoding.UTF8.GetBytes(Serialize(node));
    }

    // Code point order, as the protocol says ("sorts higher by code point"), which is not the
    // same as UTF-16 code unit order once surrogate pairs are involved.
    public static int CompareCodePoints(string a, string b)
    {
        var ea = a.EnumerateRunes().GetEnumerator();
        var eb = b.EnumerateRunes().GetEnumerator();
        while (true)
        {
            var hasA = ea.MoveNext();
            var hasB = eb.MoveNext();
            if (!hasA && !hasB)
            {
                return 0;
            }
            if (!hasA)
            {
                return -1;
            }
            if (!hasB)
            {
                return 1;
            }
            var byRune = ea.Current.Value.CompareTo(eb.Current.Value);
            if (byRune != 0)
            {
                return byRune;
            }
        }
    }

    private static void Write(JsonNode? node, StringBuilder into)
    {
        switch (node)
        {
            case null:
                into.Append("null");
                break;
            case JsonObject obj:
                into.Append('{');
                var first = true;
                // RFC 8785 §3.2.3: property names sorted by their UTF-16 code units — what
                // StringComparer.Ordinal compares.
                foreach (var pair in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        into.Append(',');
                    }
                    first = false;
                    WriteString(pair.Key, into);
                    into.Append(':');
                    Write(pair.Value, into);
                }
                into.Append('}');
                break;
            case JsonArray array:
                into.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0)
                    {
                        into.Append(',');
                    }
                    Write(array[i], into);
                }
                into.Append(']');
                break;
            case JsonValue value:
                WriteValue(value, into);
                break;
            default:
                throw new ArgumentException($"unexpected node {node.GetType().Name}", nameof(node));
        }
    }

    private static void WriteValue(JsonValue value, StringBuilder into)
    {
        switch (value.GetValueKind())
        {
            case JsonValueKind.String:
                WriteString(value.GetValue<string>(), into);
                break;
            case JsonValueKind.True:
                into.Append("true");
                break;
            case JsonValueKind.False:
                into.Append("false");
                break;
            case JsonValueKind.Null:
                into.Append("null");
                break;
            case JsonValueKind.Number:
                // The node may wrap a parsed element or a CLR number; its JSON text is the one
                // reading that works for all of them. An integer written without a fraction or an
                // exponent is itself (within the 2^53 the RFC allows); everything else goes
                // through the double and ES6's shortest round-trip form.
                var raw = value.ToJsonString();
                if (!raw.Contains('.') && !raw.Contains('e') && !raw.Contains('E') && long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer) && Math.Abs(integer) <= MaxSafeInteger)
                {
                    into.Append(integer == 0 ? "0" : integer.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    into.Append(Es6Number(double.Parse(raw, CultureInfo.InvariantCulture)));
                }
                break;
            default:
                throw new ArgumentException($"unexpected value kind {value.GetValueKind()}", nameof(value));
        }
    }

    // 2^53 - 1: beyond it the RFC's I-JSON numbers lose precision and the double path decides.
    private const long MaxSafeInteger = 9007199254740991;

    // ES6 JSON.stringify: only `"`, `\` and the control characters are escaped; the short forms
    // for \b \t \n \f \r, \u00xx lowercase for the rest; everything else literal.
    private static void WriteString(string text, StringBuilder into)
    {
        into.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"':
                    into.Append("\\\"");
                    break;
                case '\\':
                    into.Append("\\\\");
                    break;
                case '\b':
                    into.Append("\\b");
                    break;
                case '\t':
                    into.Append("\\t");
                    break;
                case '\n':
                    into.Append("\\n");
                    break;
                case '\f':
                    into.Append("\\f");
                    break;
                case '\r':
                    into.Append("\\r");
                    break;
                default:
                    if (c < 0x20)
                    {
                        into.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        into.Append(c);
                    }
                    break;
            }
        }
        into.Append('"');
    }

    // ES6 Number::toString(10) from the shortest round-trip digits: plain notation for exponents
    // from -6 to 20, exponent notation (`1e+21`, `1e-7`) outside.
    public static string Es6Number(double number)
    {
        if (double.IsNaN(number) || double.IsInfinity(number))
        {
            throw new ArgumentException("NaN and infinities are not JSON", nameof(number));
        }
        if (number == 0)
        {
            return "0";
        }
        var sign = number < 0 ? "-" : "";
        // The shortest digits that round-trip: "R" gives them, plain ("0.001") or with an
        // exponent ("1E-07").
        var shortest = Math.Abs(number).ToString("R", CultureInfo.InvariantCulture);
        var (digits, exponent) = Decompose(shortest);
        var k = digits.Length;
        var n = exponent;
        string body;
        if (k <= n && n <= 21)
        {
            body = digits + new string('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            body = digits[..n] + "." + digits[n..];
        }
        else if (-6 < n && n <= 0)
        {
            body = "0." + new string('0', -n) + digits;
        }
        else
        {
            var e = n - 1;
            var mantissa = k == 1 ? digits : digits[..1] + "." + digits[1..];
            body = mantissa + "e" + (e >= 0 ? "+" : "-") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
        }
        return sign + body;
    }

    // The significant digits (no leading or trailing zeros) and n such that the value is
    // 0.digits × 10^n.
    private static (string Digits, int Exponent) Decompose(string shortest)
    {
        var text = shortest;
        var exponent = 0;
        var eIndex = text.IndexOf('E');
        if (eIndex >= 0)
        {
            exponent = int.Parse(text[(eIndex + 1)..], CultureInfo.InvariantCulture);
            text = text[..eIndex];
        }
        var point = text.IndexOf('.');
        var integerPart = point < 0 ? text : text[..point];
        var fractionPart = point < 0 ? "" : text[(point + 1)..];
        var all = integerPart + fractionPart;
        var n = integerPart.Length + exponent;
        var leading = 0;
        while (leading < all.Length - 1 && all[leading] == '0')
        {
            leading++;
            n--;
        }
        var digits = all[leading..].TrimEnd('0');
        if (digits.Length == 0)
        {
            digits = "0";
        }
        return (digits, n);
    }
}
