using System.Text;

namespace BCentral.Hub.Core.Journal;

// The journal's rule for text (journal.schema.json, $defs.multiLine, P5-02): no control
// character but tab, line feed and carriage return. The schema judges what clients write; this
// is for the one text the hub stores that nobody typed into a form — an incoming radio message.
public static class Texts
{
    public const char Replacement = '�';

    // Whether the schema's multiLine pattern refuses this character: U+0000–U+0008, U+000B,
    // U+000C, U+000E–U+001F and U+007F.
    public static bool IsForbidden(char c)
    {
        return c == '\u007F' || (c < ' ' && c != '\t' && c != '\n' && c != '\r');
    }

    // The text with every forbidden character replaced by U+FFFD, one for one; the same string
    // when there is none.
    public static string WithoutControlCharacters(string text)
    {
        var first = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (IsForbidden(text[i]))
            {
                first = i;
                break;
            }
        }
        if (first < 0)
        {
            return text;
        }
        var builder = new StringBuilder(text);
        for (var i = first; i < builder.Length; i++)
        {
            if (IsForbidden(builder[i]))
            {
                builder[i] = Replacement;
            }
        }
        return builder.ToString();
    }
}
