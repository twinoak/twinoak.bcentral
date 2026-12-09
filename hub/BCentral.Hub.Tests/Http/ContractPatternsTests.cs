using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Config;
using BCentral.Hub.Core.Journal;
using Json.Schema;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// The contract's patterns (P5-17). A `$` matches before a final line feed in .NET and in Python
// and only at the very end in JavaScript, so a pattern that ends in one means two things; every
// pattern of the contract that ends at the end of the string ends `(?![\s\S])` instead. The first
// test lists every pattern of both files and fails on a `$`; the second runs
// contract/fixtures/patterns-hostile.json through JsonSchema.Net, the validator the hub judges
// every request with — the app's and the agent's tests run the same file through theirs.
public sealed class ContractPatternsTests
{
    private const string End = @"(?![\s\S])";

    // The two patterns that are a prefix and say so: a URL that begins https://.
    private static readonly string[] OpenEnded = ["^https://"];

    private static JsonObject JournalSchema()
    {
        return Fields.ParseObject(File.ReadAllText(Path.Combine(Fixtures.ContractDirectory, ContractLocator.SchemaFileName)));
    }

    private static void Collect(JsonNode? node, string path, List<(string Path, string Pattern)> found)
    {
        if (node is JsonObject obj)
        {
            foreach (var pair in obj)
            {
                // A property of a schema could itself be called `pattern`; it would be an object.
                if (pair.Key == "pattern" && pair.Value is JsonValue value && value.GetValueKind() == JsonValueKind.String)
                {
                    found.Add((path, value.GetValue<string>()));
                }
                else
                {
                    Collect(pair.Value, path + "/" + pair.Key, found);
                }
            }
        }
        else if (node is JsonArray array)
        {
            for (var i = 0; i < array.Count; i++)
            {
                Collect(array[i], path + "/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), found);
            }
        }
    }

    [Fact]
    public void No_pattern_of_the_contract_ends_in_a_bare_dollar()
    {
        var contract = OpenApiContract.Load(Fixtures.ContractDirectory);
        var found = new List<(string Path, string Pattern)>();
        Collect(contract.Document["components"], "api:components", found);
        Collect(contract.Document["paths"], "api:paths", found);
        var api = found.Count;
        Collect(JournalSchema(), "journal:", found);
        // 32 in the API (P5-19 added Bssid), two of them prefixes; 10 in the journal schema. A pattern added to the
        // contract moves these numbers, and whoever moves them reads the rule above.
        Assert.Equal(32, api);
        Assert.Equal(10, found.Count - api);
        foreach (var (path, pattern) in found)
        {
            Assert.False(pattern.EndsWith('$'), $"{path}: {pattern} ends in $; end it {End}");
            Assert.StartsWith("^", pattern, StringComparison.Ordinal);
            if (!OpenEnded.Contains(pattern))
            {
                Assert.True(pattern.EndsWith(End, StringComparison.Ordinal), $"{path}: {pattern} does not end {End}");
            }
        }
        Assert.Equal(2, found.Count(item => OpenEnded.Contains(item.Pattern)));
    }

    // "BoxName", "BoxConfig.association.name", "journal:singleLine", "journal:incident.name": a
    // schema, then its properties by name; a node without a pattern of its own is followed
    // through its $ref.
    private static string PatternOf(string name, JsonObject apiSchemas, JsonObject journalDefs)
    {
        var journal = name.StartsWith("journal:", StringComparison.Ordinal);
        var segments = (journal ? name["journal:".Length..] : name).Split('.');
        var node = (journal ? journalDefs : apiSchemas)[segments[0]] as JsonObject;
        foreach (var segment in segments.Skip(1))
        {
            node = (node?["properties"] as JsonObject)?[segment] as JsonObject;
        }
        for (var hops = 0; node is not null && hops < 4; hops++)
        {
            if (Fields.String(node, "pattern") is { } pattern)
            {
                return pattern;
            }
            var reference = Fields.String(node, "$ref");
            if (reference is null)
            {
                break;
            }
            if (reference.StartsWith("#/components/schemas/", StringComparison.Ordinal))
            {
                node = apiSchemas[reference["#/components/schemas/".Length..]] as JsonObject;
            }
            else
            {
                var at = reference.IndexOf("#/$defs/", StringComparison.Ordinal);
                Assert.True(at >= 0, $"{name}: unexpected $ref {reference}");
                node = journalDefs[reference[(at + "#/$defs/".Length)..]] as JsonObject;
            }
        }
        throw new InvalidDataException($"{name} names no pattern of the contract");
    }

    [Fact]
    public void The_hostile_values_are_judged_as_the_fixture_says()
    {
        var contract = OpenApiContract.Load(Fixtures.ContractDirectory);
        var apiSchemas = (JsonObject)((JsonObject)contract.Document["components"]!)["schemas"]!;
        var journalDefs = (JsonObject)JournalSchema()["$defs"]!;
        var fixture = Fields.ParseObject(File.ReadAllText(Path.Combine(Fixtures.ContractDirectory, "fixtures", "patterns-hostile.json")));
        var cases = (JsonArray)fixture["cases"]!;
        var compiled = new Dictionary<string, JsonSchema>(StringComparer.Ordinal);
        var wrong = new List<string>();
        foreach (var item in cases)
        {
            var one = (JsonObject)item!;
            var name = Fields.RequireString(one, "schema");
            var value = Fields.RequireString(one, "value");
            var expect = Fields.RequireString(one, "expect");
            Assert.Contains(expect, new[] { "accept", "refuse" });
            if (!compiled.TryGetValue(name, out var schema))
            {
                schema = JsonSchema.FromText(Fields.Serialize(new JsonObject { ["type"] = "string", ["pattern"] = PatternOf(name, apiSchemas, journalDefs) }));
                compiled[name] = schema;
            }
            var accepted = schema.Evaluate(JsonSerializer.SerializeToElement(value)).IsValid;
            if (accepted != (expect == "accept"))
            {
                wrong.Add($"{name} {JsonSerializer.Serialize(value)}: expected {expect}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.True(cases.Count >= 150, "the fixture lost its cases");
        // The three this task added a rule to, and the ones the box renders into root's files.
        foreach (var name in new[] { "Device.name", "journal:incident.name", "journal:incident.createdBy", "journal:device.name", "EnrollRequest.deviceName", "BoxName", "Timezone", "Apn", "BoxConfig.ssh.authorizedKey" })
        {
            Assert.True(compiled.ContainsKey(name), name);
        }
    }

    // The fixture carries no password hash (no hash literal in a fixture file); the same question
    // is asked here of a value built at run time.
    [Fact]
    public void A_password_hash_with_a_final_line_feed_is_refused()
    {
        var contract = OpenApiContract.Load(Fixtures.ContractDirectory);
        var hash = string.Join('$', "pbkdf2-sha256", "600000", "bm90LXJlYWw=", "bm90LXJlYWwtbm90LXJlYWw=");
        Assert.Null(contract.Check("PasswordHash", JsonValue.Create(hash)));
        Assert.NotNull(contract.Check("PasswordHash", JsonValue.Create(hash + "\n")));
    }

    // Whole shapes, through the validators the routes use: a control character in a device's
    // name, an operation's name or its creator's name is refused where it enters.
    [Fact]
    public void Control_characters_in_a_name_are_refused_in_the_shapes_that_carry_one()
    {
        var contract = OpenApiContract.Load(Fixtures.ContractDirectory);
        var key = new JsonObject { ["kty"] = "EC", ["crv"] = "P-256", ["x"] = new string('A', 43), ["y"] = new string('B', 43) };
        JsonObject Enrol(string deviceName)
        {
            return new JsonObject { ["code"] = "123456", ["deviceName"] = deviceName, ["publicKey"] = key.DeepClone() };
        }

        Assert.Null(contract.Check("EnrollRequest", Enrol("Annes iPad")));
        Assert.Equal("/deviceName", contract.Check("EnrollRequest", Enrol("Annes iPad\n"))!.Pointer);
        Assert.Equal("/deviceName", contract.Check("EnrollRequest", Enrol("Annes\u001b[31m iPad"))!.Pointer);

        var incident = (JsonObject)((JsonArray)Fixtures.Walkthrough()["incidents"]!)[0]!.DeepClone();
        Assert.Null(contract.Check("journal:incident", incident));
        var named = (JsonObject)incident.DeepClone();
        named["name"] = "Stormflod\u0007";
        Assert.Equal("/name", contract.Check("journal:incident", named)!.Pointer);
        var created = (JsonObject)incident.DeepClone();
        created["createdBy"] = "Anne\n";
        Assert.Equal("/createdBy", contract.Check("journal:incident", created)!.Pointer);
    }
}
