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
        var differences = HubOpenApi.Differences(contract.Index(), HubOpenApi.Generate(endpoints), ["GET /openapi.json"]);
        Assert.True(differences.Count == 0, string.Join("\n", differences));
        // 38 operations (P4-01) plus POST /sync/passwords (P4-11), GET /box/verify-journal (P4-16),
        // GET /box/presence and POST /box/certificate/renew (P4-18).
        Assert.Equal(42, contract.Index().Count);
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
