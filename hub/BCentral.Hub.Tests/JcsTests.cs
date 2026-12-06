using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using Xunit;

namespace BCentral.Hub.Tests;

// RFC 8785 as the hub applies it: sorted members, ES6 escaping and numbers, code point order, and
// the vectors shared with the app (contract/examples/jcs/vectors.json, P4-16).
public sealed class JcsTests
{
    public static string VectorsPath => Path.Combine(Fixtures.ContractDirectory, "examples", "jcs", "vectors.json");

    [Fact]
    public void Members_are_sorted_and_whitespace_dropped()
    {
        var node = JsonNode.Parse("""{ "b": 1, "a": { "d": [1, 2, {"z": null, "y": true}], "c": "x" } }""");
        Assert.Equal("""{"a":{"c":"x","d":[1,2,{"y":true,"z":null}]},"b":1}""", Jcs.Serialize(node));
    }

    [Fact]
    public void Strings_escape_as_es6_json_stringify_does()
    {
        var node = new JsonObject { ["t"] = "Nørregade \u0001 \"q\" \\ \n\t\r\b\f €" };
        Assert.Equal("""{"t":"Nørregade \u0001 \"q\" \\ \n\t\r\b\f €"}""", Jcs.Serialize(node));
    }

    [Fact]
    public void Numbers_follow_es6_number_to_string()
    {
        Assert.Equal("11", Jcs.Serialize(JsonNode.Parse("11")));
        Assert.Equal("-3", Jcs.Serialize(JsonNode.Parse("-3")));
        Assert.Equal("0", Jcs.Serialize(JsonNode.Parse("0")));
        Assert.Equal("0", Jcs.Serialize(JsonNode.Parse("-0")));
        Assert.Equal("1", Jcs.Serialize(JsonNode.Parse("1.0")));
        Assert.Equal("1e+30", Jcs.Serialize(JsonNode.Parse("1E30")));
        Assert.Equal("1.5", Jcs.Es6Number(1.5));
        Assert.Equal("0.000001", Jcs.Es6Number(0.000001));
        Assert.Equal("1e-7", Jcs.Es6Number(0.0000001));
        Assert.Equal("100000000000000000000", Jcs.Es6Number(1e20));
        Assert.Equal("1e+21", Jcs.Es6Number(1e21));
        Assert.Equal("123456.789", Jcs.Es6Number(123456.789));
        Assert.Equal("-1.5e+22", Jcs.Es6Number(-1.5e22));
        Assert.Equal("0.1", Jcs.Es6Number(0.1));
        Assert.Equal("5e-324", Jcs.Es6Number(5e-324));
        Assert.Equal("1.7976931348623157e+308", Jcs.Es6Number(1.7976931348623157e308));
    }

    [Fact]
    public void RFC_8785_sorting_example_in_code_unit_order()
    {
        // From RFC 8785 §3.2.3: "\r", "1", "10", "2", "A", "a", "€" (U+20AC) — plus a supplementary
        // character, which sorts by its UTF-16 code units in the output.
        var node = JsonNode.Parse("""{"€":"e","a":"a","A":"A","2":"2","10":"10","1":"1","\r":"cr"}""");
        Assert.Equal("""{"\r":"cr","1":"1","10":"10","2":"2","A":"A","a":"a","€":"e"}""", Jcs.Serialize(node));
    }

    private static List<JsonObject> SharedVectors()
    {
        var file = Fields.ParseObject(File.ReadAllText(VectorsPath));
        return file["vectors"]!.AsArray().Select(v => (JsonObject)v!).ToList();
    }

    [Fact]
    public void RFC_8785_sample_input_gives_the_RFC_s_output()
    {
        // §3.2.4 of the RFC: the sample input is the shared vector's input (the numbers 333333333.33333329,
        // 1E30, 4.50, 2e-3, 1e-27 and the string with its escapes); the output is the RFC's text.
        var sample = SharedVectors().Single(v => Fields.String(v, "name") == "rfc8785-3.2.4-sample");
        var input = (JsonObject)sample["input"]!;
        Assert.Equal("€$\u000f\nA'B\"\\\\\"/", Fields.RequireString(input, "string"));
        Assert.Equal("""{"literals":[null,true,false],"numbers":[333333333.3333333,1e+30,4.5,0.002,1e-27],"string":"€$\u000f\nA'B\"\\\\\"/"}""", Jcs.Serialize(input));
        // §3.2.3: the sorting example, with the smiley (a surrogate pair) before U+FB33.
        var sorting = SharedVectors().Single(v => Fields.String(v, "name") == "rfc8785-3.2.3-sorting");
        var expected = "{\"\\n\":\"Newline\",\"\\r\":\"Carriage Return\",\"1\":\"One\",\"</script>\":\"Browser Challenge\",\"\u0080\":\"Control\u007f\",\"\u00f6\":\"Latin Small Letter O With Diaeresis\",\"\u20ac\":\"Euro Sign\",\"\U0001F602\":\"Smiley\",\"\uFB33\":\"Hebrew Letter Dalet With Dagesh\"}";
        Assert.Equal(expected, Jcs.Serialize(sorting["input"]));
    }

    [Fact]
    public void Every_shared_vector_canonicalises_to_the_expected_form()
    {
        var vectors = SharedVectors();
        Assert.True(vectors.Count >= 5);
        foreach (var vector in vectors)
        {
            Assert.Equal(Fields.RequireString(vector, "expected"), Jcs.Serialize(vector["input"]));
        }
        Assert.Contains(vectors, v => Fields.String(v, "name") == "walkthrough-note-entry");
    }

    [Fact]
    public void Code_point_comparison_puts_a_supplementary_character_above_a_bmp_one()
    {
        // U+FF5E (BMP, high code units) vs U+1F600 (a surrogate pair starting at 0xD83D):
        // ordinal UTF-16 order would put the pair first; code point order does not.
        Assert.True(Jcs.CompareCodePoints("\U0001F600", "～") > 0);
        Assert.True(string.CompareOrdinal("\U0001F600", "～") < 0);
        Assert.Equal(0, Jcs.CompareCodePoints("abc", "abc"));
        Assert.True(Jcs.CompareCodePoints("ab", "abc") < 0);
        Assert.True(Jcs.CompareCodePoints("b", "a") > 0);
    }
}
