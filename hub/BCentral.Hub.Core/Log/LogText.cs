using System.Globalization;
using System.Text;

namespace BCentral.Hub.Core.Log;

// Text on its way into a log line (P5-38, open-questions 4.56). The hub logs text it did not
// write: a request's path, a radio message, a peer's reasons, the agent's reasons, an exception's
// message. A log is read line by line, so a line break in such a text would start a line that
// reads like a record of the hub's own. Here every character that can end a line or move the
// cursor is written as a visible escape, and a backslash as two, so what was escaped can be told
// from what was typed: `a\nb` in the log was a line feed, `a\\nb` was a backslash and an n.
//
// The hub's console formatter is the only caller in the hub (one place, every record); the fake
// companion's console logger is the other.
public static class LogText
{
    // Whether `c` is written as an escape: the C0 controls (U+0000–U+001F), DEL and the C1
    // controls (U+007F–U+009F, NEL U+0085 among them), LINE SEPARATOR and PARAGRAPH SEPARATOR
    // (U+2028, U+2029), and the backslash itself.
    public static bool IsEscaped(char c)
    {
        return c < ' ' || (c >= '\u007F' && c <= '\u009F') || c == '\u2028' || c == '\u2029' || c == '\\';
    }

    // The text with every such character escaped: `\n`, `\r`, `\t`, `\\`, otherwise `\uXXXX`
    // (four upper-case hex digits). The same string when there is nothing to escape; "" for null.
    public static string Escape(string? text)
    {
        if (text is null)
        {
            return "";
        }
        var first = FirstEscaped(text);
        if (first < 0)
        {
            return text;
        }
        var builder = new StringBuilder(text.Length + 8);
        Append(builder, text, first);
        return builder.ToString();
    }

    // The same, appended to a line under construction.
    public static void AppendEscaped(StringBuilder builder, string? text)
    {
        if (text is null)
        {
            return;
        }
        var first = FirstEscaped(text);
        if (first < 0)
        {
            builder.Append(text);
            return;
        }
        Append(builder, text, first);
    }

    private static int FirstEscaped(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (IsEscaped(text[i]))
            {
                return i;
            }
        }
        return -1;
    }

    private static void Append(StringBuilder builder, string text, int first)
    {
        builder.Append(text, 0, first);
        for (var i = first; i < text.Length; i++)
        {
            var c = text[i];
            if (!IsEscaped(c))
            {
                builder.Append(c);
                continue;
            }
            switch (c)
            {
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                default:
                    builder.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    break;
            }
        }
    }
}
