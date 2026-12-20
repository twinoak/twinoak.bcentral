using System.Text;
using BCentral.Hub.Core.Log;
using Xunit;

namespace BCentral.Hub.Tests;

// P5-38: the one function that makes text safe for a log line.
public sealed class LogTextTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("Nr 4 tørt nu — æøå ✓", "Nr 4 tørt nu — æøå ✓")]
    [InlineData("a\nb", "a\\nb")]
    [InlineData("a\rb", "a\\rb")]
    [InlineData("a\r\nb", "a\\r\\nb")]
    [InlineData("a\tb", "a\\tb")]
    [InlineData("a\\b", "a\\\\b")]
    [InlineData("\u0000", "\\u0000")]
    [InlineData("\u001b[31mred\u001b[0m", "\\u001B[31mred\\u001B[0m")]
    [InlineData("\u0007\u0008\u000b\u000c\u001f", "\\u0007\\u0008\\u000B\\u000C\\u001F")]
    [InlineData("\u007f", "\\u007F")]
    [InlineData("a\u0085b", "a\\u0085b")]
    [InlineData("\u0080\u009f", "\\u0080\\u009F")]
    [InlineData("a\u2028b\u2029c", "a\\u2028b\\u2029c")]
    [InlineData("\n", "\\n")]
    [InlineData("slut\n", "slut\\n")]
    public void A_control_character_is_a_visible_escape_and_a_backslash_is_two(string text, string expected)
    {
        Assert.Equal(expected, LogText.Escape(text));
        var builder = new StringBuilder("x");
        LogText.AppendEscaped(builder, text);
        Assert.Equal("x" + expected, builder.ToString());
    }

    // What was escaped can be told from what was typed: a line feed and the two characters
    // backslash-n never give the same log text.
    [Fact]
    public void A_typed_backslash_n_and_a_line_feed_are_told_apart()
    {
        Assert.Equal("a\\nb", LogText.Escape("a\nb"));
        Assert.Equal("a\\\\nb", LogText.Escape("a\\nb"));
        Assert.Equal("\\\\u001B", LogText.Escape("\\u001B"));
        Assert.NotEqual(LogText.Escape("a\nb"), LogText.Escape("a\\nb"));
    }

    [Fact]
    public void Text_with_nothing_to_escape_is_the_same_string_and_null_is_empty()
    {
        const string plain = "GET /sync/summary: 200";
        Assert.Same(plain, LogText.Escape(plain));
        Assert.Equal("", LogText.Escape(null));
        var builder = new StringBuilder("x");
        LogText.AppendEscaped(builder, null);
        Assert.Equal("x", builder.ToString());
    }

    // Every UTF-16 code unit, one by one: what comes out holds no character that ends a line or
    // steers a terminal, and only the listed ones were changed.
    [Fact]
    public void No_code_unit_leaves_a_line_break_or_a_control_character_in_the_text()
    {
        for (var code = 0; code <= 0xFFFF; code++)
        {
            var c = (char)code;
            var escaped = LogText.Escape(c.ToString());
            var listed = code <= 0x1F || (code >= 0x7F && code <= 0x9F) || code == 0x2028 || code == 0x2029 || c == '\\';
            Assert.Equal(listed, LogText.IsEscaped(c));
            if (!listed)
            {
                Assert.Equal(c.ToString(), escaped);
                continue;
            }
            Assert.StartsWith("\\", escaped, StringComparison.Ordinal);
            Assert.DoesNotContain(escaped, ch => ch < ' ' || (ch >= '\u007F' && ch <= '\u009F') || ch == '\u2028' || ch == '\u2029');
        }
    }

    // A surrogate pair is two code units and neither is a control character: an emoji stays.
    [Fact]
    public void Characters_outside_the_basic_plane_are_left_as_they_are()
    {
        Assert.Equal("ok 👍", LogText.Escape("ok 👍"));
    }
}
