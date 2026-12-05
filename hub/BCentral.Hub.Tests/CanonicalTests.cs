using System.Text.Json.Nodes;
using BCentral.Hub.Core.Merge;
using Xunit;

namespace BCentral.Hub.Tests;

// RFC 8785 as the hub applies it: sorted members, ES6 escaping and numbers, code point order.
public sealed class CanonicalTests
{
    [Fact]
    public void Members_are_sorted_and_whitespace_dropped()
    {
        var node = JsonNode.Parse("""{ "b": 1, "a": { "d": [1, 2, {"z": null, "y": true}], "c": "x" } }""");
        Assert.Equal("""{"a":{"c":"x","d":[1,2,{"y":true,"z":null}]},"b":1}""", Canonical.Serialize(node));
    }

    [Fact]
    public void Strings_escape_as_es6_json_stringify_does()
    {
        var node = new JsonObject { ["t"] = "Nørregade \u0001 \"q\" \\ \n\t\r\b\f €" };
        Assert.Equal("""{"t":"Nørregade \u0001 \"q\" \\ \n\t\r\b\f €"}""", Canonical.Serialize(node));
    }

    [Fact]
    public void Numbers_follow_es6_number_to_string()
    {
        Assert.Equal("11", Canonical.Serialize(JsonNode.Parse("11")));
        Assert.Equal("-3", Canonical.Serialize(JsonNode.Parse("-3")));
        Assert.Equal("0", Canonical.Serialize(JsonNode.Parse("0")));
        Assert.Equal("1.5", Canonical.Es6Number(1.5));
        Assert.Equal("0.000001", Canonical.Es6Number(0.000001));
        Assert.Equal("1e-7", Canonical.Es6Number(0.0000001));
        Assert.Equal("100000000000000000000", Canonical.Es6Number(1e20));
        Assert.Equal("1e+21", Canonical.Es6Number(1e21));
        Assert.Equal("123456.789", Canonical.Es6Number(123456.789));
        Assert.Equal("-1.5e+22", Canonical.Es6Number(-1.5e22));
        Assert.Equal("0.1", Canonical.Es6Number(0.1));
    }

    [Fact]
    public void RFC_8785_sorting_example_in_code_unit_order()
    {
        // From RFC 8785 §3.2.3: "\r", "1", "10", "2", "A", "a", "€" (U+20AC) — plus a supplementary
        // character, which sorts by its UTF-16 code units in the output.
        var node = JsonNode.Parse("""{"€":"e","a":"a","A":"A","2":"2","10":"10","1":"1","\r":"cr"}""");
        Assert.Equal("""{"\r":"cr","1":"1","10":"10","2":"2","A":"A","a":"a","€":"e"}""", Canonical.Serialize(node));
    }

    [Fact]
    public void Code_point_comparison_puts_a_supplementary_character_above_a_bmp_one()
    {
        // U+FF5E (BMP, high code units) vs U+1F600 (a surrogate pair starting at 0xD83D):
        // ordinal UTF-16 order would put the pair first; code point order does not.
        Assert.True(Canonical.CompareCodePoints("\U0001F600", "～") > 0);
        Assert.True(string.CompareOrdinal("\U0001F600", "～") < 0);
        Assert.Equal(0, Canonical.CompareCodePoints("abc", "abc"));
        Assert.True(Canonical.CompareCodePoints("ab", "abc") < 0);
        Assert.True(Canonical.CompareCodePoints("b", "a") > 0);
    }
}
