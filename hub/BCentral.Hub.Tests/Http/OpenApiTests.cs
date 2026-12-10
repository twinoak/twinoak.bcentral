using System.Text.Json.Nodes;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// The contract is the law: the document the hub generates about its routes equals
// contract/sync-api.openapi.yaml — paths, methods, operationIds, parameters, request and response
// shapes by reference — and the served document is the contract file.
public sealed class OpenApiTests : IClassFixture<HubFixture>
{
    private readonly HubFixture hub;

    public OpenApiTests(HubFixture hub)
    {
        this.hub = hub;
    }

    [Fact]
    public void The_routes_equal_the_contract()
    {
        var contract = hub.Services.GetRequiredService<OpenApiContract>();
        var endpoints = hub.Services.GetRequiredService<EndpointDataSource>();
        // No exemption (P5-02): GET /openapi.json is an operation of the contract like the rest.
        var differences = HubOpenApi.Differences(contract.Index(), HubOpenApi.Generate(endpoints), []);
        Assert.True(differences.Count == 0, string.Join("\n", differences));
        // 38 operations (P4-01) plus POST /sync/passwords (P4-11; POST /sync/association since
        // P5-02), GET /box/verify-journal (P4-16), GET /box/presence and
        // POST /box/certificate/renew (P4-18), GET /openapi.json (P5-02), and
        // POST /box/verify-journal beside the GET, which now answers the last report (P5-10), and
        // the three /box/updates routes (P5-11).
        Assert.Equal(54, contract.Index().Count);
        Assert.Contains("POST /box/updates/install", contract.Index().Select(pair => pair.Key));
        Assert.Contains("POST /box/verify-journal", contract.Index().Select(pair => pair.Key));
        Assert.Contains("GET /openapi.json", contract.Index().Select(pair => pair.Key));
        Assert.Contains("POST /sync/association", contract.Index().Select(pair => pair.Key));
        Assert.DoesNotContain("POST /sync/passwords", contract.Index().Select(pair => pair.Key));
    }

    // P5-25: docs/security.md's first row names every route that answers without a session, and
    // that is exactly the contract's operations with `security: []` — a route opened in the
    // contract and not in the document, or the other way round, fails here.
    [Fact]
    public void The_security_tables_open_routes_are_the_contracts_operations_without_security()
    {
        var contract = hub.Services.GetRequiredService<OpenApiContract>();
        var open = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in (JsonObject)contract.Document["paths"]!)
        {
            foreach (var pair in (JsonObject)path.Value!)
            {
                if (pair.Value is JsonObject operation && operation["security"] is JsonArray { Count: 0 })
                {
                    open.Add($"{pair.Key.ToUpperInvariant()} {path.Key}");
                }
            }
        }
        Assert.Equal(10, open.Count);

        var security = Path.Combine(Path.GetDirectoryName(Fixtures.ContractDirectory)!, "docs", "security.md");
        var row = File.ReadAllLines(security).Single(line => line.StartsWith("| Anyone on the internet", StringComparison.Ordinal));
        var listed = new SortedSet<string>(
            System.Text.RegularExpressions.Regex.Matches(row, "`((GET|POST|PUT|PATCH|DELETE) /[^`]*)`").Select(match => match.Groups[1].Value),
            StringComparer.Ordinal);
        Assert.Equal(string.Join("\n", open), string.Join("\n", listed));
    }

    // P5-26: a write that does not get its turn at the store is 503 store_unavailable, so every
    // route that writes lists a 503. A route that takes a session writes — the session's expiry
    // slides and the device's last-seen is stamped — and of the ten open routes three do: the
    // two that make a session, and /healthz, which answers 503 for a store that does not open.
    [Fact]
    public void Every_route_that_writes_lists_a_503()
    {
        var contract = hub.Services.GetRequiredService<OpenApiContract>();
        var openWith503 = new SortedSet<string>(StringComparer.Ordinal);
        var sessions = 0;
        foreach (var path in (JsonObject)contract.Document["paths"]!)
        {
            foreach (var pair in (JsonObject)path.Value!)
            {
                if (pair.Value is not JsonObject operation || operation["responses"] is not JsonObject responses)
                {
                    continue;
                }
                var name = $"{pair.Key.ToUpperInvariant()} {path.Key}";
                if (operation["security"] is JsonArray { Count: 0 })
                {
                    if (responses.ContainsKey("503"))
                    {
                        openWith503.Add(name);
                    }
                    continue;
                }
                sessions++;
                Assert.True(responses.ContainsKey("503"), $"{name} takes a session and lists no 503");
            }
        }
        Assert.Equal(44, sessions);
        Assert.Equal(new[] { "GET /healthz", "POST /auth/enroll", "POST /auth/login" }, openWith503);
        // The response the routes refer to carries Retry-After.
        var unavailable = (JsonObject)contract.Document["components"]!["responses"]!["Unavailable"]!;
        Assert.NotNull(unavailable["headers"]!["Retry-After"]);
        Assert.Contains("store_unavailable", Fields.RequireString(unavailable, "description"), StringComparison.Ordinal);
    }

    // The patterns the contract spells for text (P5-02), judged by the hub's validator exactly
    // as the app's ajv judges them: no control characters, the line ends in multi-line fields
    // only, and a single-line pattern that ends at the end of the string — .NET's `$` would let
    // a final line feed through, so the schema does not use it there.
    [Fact]
    public void The_text_patterns_refuse_control_characters_in_every_request_shape()
    {
        var contract = hub.Services.GetRequiredService<OpenApiContract>();
        JsonObject Send(string text, string operatorName)
        {
            return new JsonObject { ["incidentId"] = Fixtures.Incident, ["counterpartyId"] = Fixtures.Hans, ["text"] = text, ["operator"] = operatorName };
        }

        Assert.Null(contract.Check("SendRequest", Send("Kom til nr. 4\nmed pumpen\t(stor)", "Anne")));
        Assert.Equal("/text", contract.Check("SendRequest", Send("Kom\u0007", "Anne"))!.Pointer);
        Assert.Equal("/text", contract.Check("SendRequest", Send("Kom\u001b[31m", "Anne"))!.Pointer);
        Assert.Equal("/text", contract.Check("SendRequest", Send("", "Anne"))!.Pointer);
        Assert.Equal("/operator", contract.Check("SendRequest", Send("Kom", "Anne\n"))!.Pointer);
        Assert.Equal("/operator", contract.Check("SendRequest", Send("Kom", "An\tne"))!.Pointer);
        Assert.Equal("/operator", contract.Check("SendRequest", Send("Kom", "Anne\u0000"))!.Pointer);
        var all = new JsonObject { ["incidentId"] = Fixtures.Incident, ["counterpartyIds"] = new JsonArray(Fixtures.Hans), ["text"] = "Alle\u007f", ["operator"] = "Anne" };
        Assert.Equal("/text", contract.Check("SendAllRequest", all)!.Pointer);
        Assert.Equal("/text", contract.Check("GiveUpRequest", new JsonObject { ["messageId"] = Ulids.New(), ["operator"] = "Anne", ["text"] = "ingen kontakt\u0008" })!.Pointer);
        Assert.Null(contract.Check("GiveUpRequest", new JsonObject { ["messageId"] = Ulids.New(), ["operator"] = "Anne", ["text"] = "ingen kontakt" }));

        // The wifi patterns spell the agent's rule (P4-09): no `"`, `#`, `\` or `;` in an SSID,
        // no `\` or `;` in a passphrase, no space at either end, no control character anywhere.
        foreach (var ssid in new[] { "GVF stab", "Værket-5G", "a" })
        {
            Assert.Null(contract.Check("Ssid", JsonValue.Create(ssid)));
        }
        foreach (var ssid in new[] { " GVF", "GVF ", "GVF\"stab", "GVF#1", "GVF\\1", "GVF;1", "GVF\n", "GVF\u0007", "", new string('a', 33) })
        {
            Assert.NotNull(contract.Check("Ssid", JsonValue.Create(ssid)));
        }
        foreach (var passphrase in new[] { "korrekt-hest-batteri-7", "med mellemrum og \"citat\" #1" })
        {
            Assert.Null(contract.Check("Passphrase", JsonValue.Create(passphrase)));
        }
        foreach (var passphrase in new[] { " korrekt-hest", "korrekt-hest ", "korrekt\\hest", "korrekt;hest", "korrekt-hest\n", "kort", "korrekt-hæst-7", new string('a', 64) })
        {
            Assert.NotNull(contract.Check("Passphrase", JsonValue.Create(passphrase)));
        }
    }

    [Fact]
    public async Task The_served_document_is_the_contract_file()
    {
        var client = hub.NewClient();
        var response = await client.Get("/openapi.json");
        var served = await HubClient.Json(response);
        var contract = hub.Services.GetRequiredService<OpenApiContract>();
        Assert.Equal(Fields.Serialize(contract.Document), Fields.Serialize(served));
        Assert.Equal("3.1.0", Fields.String(served, "openapi"));
        Assert.Equal("1.0.0", Fields.String((JsonObject)served["info"]!, "version"));
        // The YAML's types survive: a quoted "1.0.0" stays a string, maxLength is a number, a
        // const "1" is a string, additionalProperties false is a boolean.
        var schemas = (JsonObject)((JsonObject)served["components"]!)["schemas"]!;
        Assert.Equal(200, (int)((JsonObject)((JsonObject)served["components"]!)["parameters"]!["next"]!["schema"]!)["maxLength"]!.GetValue<long>());
        Assert.Equal("1", ((JsonObject)((JsonObject)served["components"]!)["parameters"]!["csrfHeader"]!["schema"]!)["const"]!.GetValue<string>());
        Assert.False(schemas["Error"]!["additionalProperties"]!.GetValue<bool>());
        Assert.Null(((JsonArray)schemas["RadioState"]!["properties"]!["reason"]!["enum"]!)[4]);
    }

    [Fact]
    public void Every_contract_shape_compiles_and_the_examples_validate()
    {
        var contract = hub.Services.GetRequiredService<OpenApiContract>();
        var examples = (JsonObject)((JsonObject)contract.Document["components"]!)["examples"]!;
        Assert.Null(contract.Check("HubIdentity", examples["hubIdentityBox"]!["value"]));
        Assert.Null(contract.Check("Me", examples["meStaffOnBox"]!["value"]));
        Assert.Null(contract.Check("SyncSummary", examples["syncSummary"]!["value"]));
        Assert.Null(contract.Check("PushResult", examples["pushResult"]!["value"]));
        Assert.Null(contract.Check("Error", examples["textTooLong"]!["value"]));
        Assert.Null(contract.Check("RadioState", examples["radioState"]!["value"]));
        Assert.Null(contract.Check("BoxConfig", examples["boxConfig"]!["value"]));
        Assert.Null(contract.Check("journal", Fixtures.Walkthrough()));
        Assert.Null(contract.Check("journal:journalEntry", Fixtures.WalkthroughEntry(Fixtures.W.Note)));
        var bad = contract.Check("EnrollRequest", new JsonObject { ["deviceName"] = "x", ["publicKey"] = new JsonObject { ["kty"] = "EC", ["crv"] = "P-256", ["x"] = "short", ["y"] = "short" } });
        Assert.NotNull(bad);
        Assert.StartsWith("/publicKey/", bad!.Pointer, StringComparison.Ordinal);
    }

    [Fact]
    public void Yaml_scalars_follow_the_core_schema()
    {
        var node = (JsonObject)Yaml.ToJson("a: 1\nb: \"1\"\nc: true\nd: null\ne: ~\nf: 1.5\ng: text\n\"200\": ok\nh: [x, 2, null]\ni: |\n  two\n  lines\n")!;
        Assert.Equal(1, node["a"]!.GetValue<long>());
        Assert.Equal("1", node["b"]!.GetValue<string>());
        Assert.True(node["c"]!.GetValue<bool>());
        Assert.Null(node["d"]);
        Assert.Null(node["e"]);
        Assert.Equal(1.5, node["f"]!.GetValue<double>());
        Assert.Equal("text", node["g"]!.GetValue<string>());
        Assert.Equal("ok", node["200"]!.GetValue<string>());
        Assert.Equal(2, ((JsonArray)node["h"]!)[1]!.GetValue<long>());
        Assert.Null(((JsonArray)node["h"]!)[2]);
        Assert.Equal("two\nlines\n", node["i"]!.GetValue<string>());
    }
}
