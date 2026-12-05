using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using Microsoft.AspNetCore.Routing.Patterns;

namespace BCentral.Hub.Contract;

// What a route says about itself, in the contract's terms: its operationId, the parameters it
// reads, the shape it accepts and the shapes it answers with (short references, see
// OpenApiContract). Three things hang off it: the equality test compares the generated document
// with the contract; the request body is validated against RequestBody before a handler sees
// it; and with BCENTRAL_CHECK_RESPONSES=1 (the tests) every JSON response is validated against
// its declared shape. A route without this metadata is not served.
public sealed record ContractOperation(
    string OperationId,
    IReadOnlyList<ContractParameter> Parameters,
    string? RequestBody,
    IReadOnlyDictionary<int, string?> Responses);

public sealed record ContractParameter(string Name, string In, bool Required);

public static class ContractRouteExtensions
{
    public const string CsrfHeader = "X-BCentral-Request";

    // `query` and `headers` name the parameters the handler reads; a trailing "!" marks a
    // required one. Path parameters come from the route template, the CSRF header from the
    // method (every POST, PUT and DELETE requires it). `responses` maps a status to the short
    // reference of its body, null for no body.
    public static RouteHandlerBuilder Operation(
        this RouteHandlerBuilder builder,
        string operationId,
        (int Status, string? Body)[] responses,
        string? body = null,
        string[]? query = null,
        string[]? headers = null)
    {
        var parameters = new List<ContractParameter>();
        foreach (var name in query ?? [])
        {
            parameters.Add(Parse(name, "query"));
        }
        foreach (var name in headers ?? [])
        {
            parameters.Add(Parse(name, "header"));
        }
        var map = new Dictionary<int, string?>();
        foreach (var (status, shape) in responses)
        {
            map[status] = shape;
        }
        return builder.WithMetadata(new ContractOperation(operationId, parameters, body, map));
    }

    private static ContractParameter Parse(string spec, string location)
    {
        var required = spec.EndsWith('!');
        return new ContractParameter(required ? spec[..^1] : spec, location, required);
    }
}

// The document the hub generates about its own routes, in the index shape of OpenApiContract.
public static class HubOpenApi
{
    public static JsonObject Generate(EndpointDataSource endpoints)
    {
        var result = new JsonObject();
        foreach (var endpoint in endpoints.Endpoints.OfType<RouteEndpoint>())
        {
            var operation = endpoint.Metadata.GetMetadata<ContractOperation>();
            if (operation is null)
            {
                continue;
            }
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
            foreach (var method in methods)
            {
                var parameters = new List<JsonObject>();
                foreach (var part in endpoint.RoutePattern.Parameters)
                {
                    parameters.Add(OpenApiContract.Parameter(part.Name, "path", true));
                }
                if (method is "POST" or "PUT" or "DELETE")
                {
                    parameters.Add(OpenApiContract.Parameter(ContractRouteExtensions.CsrfHeader, "header", true));
                }
                foreach (var parameter in operation.Parameters)
                {
                    parameters.Add(OpenApiContract.Parameter(parameter.Name, parameter.In, parameter.Required));
                }
                var responses = new JsonObject();
                foreach (var pair in operation.Responses)
                {
                    responses[OpenApiContract.Code(pair.Key)] = pair.Value;
                }
                result[method + " " + Template(endpoint.RoutePattern)] = OpenApiContract.Operation(operation.OperationId, parameters, operation.RequestBody, responses);
            }
        }
        return result;
    }

    // "/admin/devices/{deviceId}" as the contract spells it.
    private static string Template(RoutePattern pattern)
    {
        return "/" + pattern.RawText!.TrimStart('/');
    }

    // Every route the hub serves that is not in the contract, and every contract operation the
    // hub does not serve; empty when they agree. `exempt` lists the hub's own routes outside the
    // contract (the served document itself).
    public static IReadOnlyList<string> Differences(JsonObject contract, JsonObject hub, IEnumerable<string> exempt)
    {
        var lines = new List<string>();
        var skip = exempt.ToHashSet(StringComparer.Ordinal);
        foreach (var pair in contract)
        {
            if (!hub.ContainsKey(pair.Key))
            {
                lines.Add($"not served: {pair.Key} ({Fields.RequireString((JsonObject)pair.Value!, "operationId")})");
                continue;
            }
            var expected = Fields.Serialize(pair.Value!);
            var actual = Fields.Serialize(hub[pair.Key]!);
            if (expected != actual)
            {
                lines.Add($"differs: {pair.Key}\n  contract: {expected}\n  hub:      {actual}");
            }
        }
        foreach (var pair in hub)
        {
            if (!contract.ContainsKey(pair.Key) && !skip.Contains(pair.Key))
            {
                lines.Add($"not in the contract: {pair.Key}");
            }
        }
        return lines;
    }
}
