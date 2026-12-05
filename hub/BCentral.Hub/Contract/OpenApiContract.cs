using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Config;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Validation;
using Json.Schema;

namespace BCentral.Hub.Contract;

// contract/sync-api.openapi.yaml as the hub reads it: the document served at /openapi.json, the
// schemas every request body is validated against (and, in the tests, every response), and the
// index of operations the equality test compares the routes with. The file is read from the
// contract directory and never copied into hub/ (tasks/CONVENTIONS.md).
//
// Schema references are spelled in one short form on both sides of the equality test:
//   "X"                 → #/components/schemas/X
//   "X[]"               → an inline array of X
//   "journal"           → ./journal.schema.json (the envelope)
//   "journal:name"      → ./journal.schema.json#/$defs/name
//   "oneOf:A|B"         → an inline oneOf of two references
public sealed class OpenApiContract
{
    public const string FileName = "sync-api.openapi.yaml";
    private const string JournalId = "https://github.com/twinoak/twinoak.bcentral/contract/journal.schema.json";
    private const string ApiId = "https://github.com/twinoak/twinoak.bcentral/contract/sync-api.openapi.yaml";

    private readonly JsonSchema root;
    private readonly EvaluationOptions options;
    private readonly Dictionary<string, JsonSchema> compiled = new(StringComparer.Ordinal);
    private readonly object gate = new();

    // One per file per process, for the same reason as SchemaValidator.Load.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, OpenApiContract> Loaded = new(StringComparer.Ordinal);

    private OpenApiContract(string path, JsonObject document)
    {
        Path = path;
        Document = document;
        Version = Fields.RequireString((JsonObject)document["info"]!, "version");
        var schemas = (JsonObject)((JsonObject)document["components"]!)["schemas"]!;
        var defs = new JsonObject();
        foreach (var pair in schemas)
        {
            defs[pair.Key] = Rewrite(pair.Value);
        }
        root = JsonSchema.FromText(Fields.Serialize(new JsonObject { ["$id"] = ApiId, ["$defs"] = defs }));
        options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
            RequireFormatValidation = true,
        };
        // JsonSchema.Net 9 resolves $refs through the process-wide registry, where FromText has
        // just put the root under its $id; the journal schema is there since SchemaValidator.Load.
    }

    public string Path { get; }
    public JsonObject Document { get; }
    // info.version: the contractVersion of GET /version.
    public string Version { get; }

    public static OpenApiContract Load(string? contractDirectory)
    {
        var directory = ContractLocator.Resolve(contractDirectory);
        // The journal schema the $refs point into is registered by the validator's load.
        SchemaValidator.Load(directory);
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, FileName));
        // One at a time: two hubs starting together must not both register the root schema.
        lock (Loaded)
        {
            return Loaded.GetOrAdd(path, p =>
            {
                var node = Yaml.ToJson(File.ReadAllText(p)) as JsonObject
                    ?? throw new InvalidDataException($"{p} is not a YAML mapping");
                return new OpenApiContract(p, node);
            });
        }
    }

    // The request body (or response) does not have the contract's shape: the pointer names the
    // field. `reference` is the short form above.
    public ValidationFailure? Check(string reference, JsonNode? body)
    {
        var schema = SchemaFor(reference);
        var results = schema.Evaluate(JsonSerializer.SerializeToElement(body), options);
        if (results.IsValid)
        {
            return null;
        }
        var (pointer, message) = SchemaValidator.Explain(results);
        var id = body is JsonObject obj ? Fields.String(obj, "id") : null;
        return new ValidationFailure(SchemaShape.Envelope, id, pointer, message);
    }

    public bool HasSchema(string name)
    {
        var schemas = (JsonObject)((JsonObject)Document["components"]!)["schemas"]!;
        return schemas.ContainsKey(name);
    }

    private JsonSchema SchemaFor(string reference)
    {
        lock (gate)
        {
            if (compiled.TryGetValue(reference, out var found))
            {
                return found;
            }
            // The $refs are absolute, so the wrapper needs no $id of its own.
            var schema = JsonSchema.FromText(Fields.Serialize(NodeFor(reference)));
            compiled[reference] = schema;
            return schema;
        }
    }

    // The schema node for a short reference, with $refs spelled absolutely so they resolve from
    // anywhere.
    private static JsonNode NodeFor(string reference)
    {
        if (reference.StartsWith("oneOf:", StringComparison.Ordinal))
        {
            var branches = new JsonArray();
            foreach (var part in reference["oneOf:".Length..].Split('|'))
            {
                branches.Add(NodeFor(part));
            }
            return new JsonObject { ["oneOf"] = branches };
        }
        if (reference.EndsWith("[]", StringComparison.Ordinal))
        {
            return new JsonObject { ["type"] = "array", ["items"] = NodeFor(reference[..^2]) };
        }
        return new JsonObject { ["$ref"] = Absolute(reference) };
    }

    private static string Absolute(string reference)
    {
        if (reference == "journal")
        {
            return JournalId;
        }
        if (reference.StartsWith("journal:", StringComparison.Ordinal))
        {
            return JournalId + "#/$defs/" + reference["journal:".Length..];
        }
        return ApiId + "#/$defs/" + reference;
    }

    // A deep copy of a schema node with the contract's $refs rewritten to the absolute spelling.
    private static JsonNode? Rewrite(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                {
                    var copy = new JsonObject();
                    foreach (var pair in obj)
                    {
                        if (pair.Key == "$ref" && pair.Value is JsonValue value && value.GetValueKind() == JsonValueKind.String)
                        {
                            copy["$ref"] = AbsoluteRef(value.GetValue<string>());
                        }
                        else
                        {
                            copy[pair.Key] = Rewrite(pair.Value);
                        }
                    }
                    return copy;
                }
            case JsonArray array:
                {
                    var copy = new JsonArray();
                    foreach (var child in array)
                    {
                        copy.Add(Rewrite(child));
                    }
                    return copy;
                }
            default:
                return node?.DeepClone();
        }
    }

    private static string AbsoluteRef(string reference)
    {
        if (reference.StartsWith("#/components/schemas/", StringComparison.Ordinal))
        {
            return ApiId + "#/$defs/" + reference["#/components/schemas/".Length..];
        }
        if (reference.StartsWith("./journal.schema.json", StringComparison.Ordinal))
        {
            return JournalId + reference["./journal.schema.json".Length..];
        }
        throw new InvalidDataException($"unexpected $ref {reference} in {FileName}");
    }

    // --- the index the equality test compares the routes with ----------------------------------

    // Every operation of the contract in the shape HubOpenApi.Generate produces for the routes:
    // "METHOD /path" → {operationId, parameters, requestBody, responses}.
    public JsonObject Index()
    {
        var result = new JsonObject();
        var paths = (JsonObject)Document["paths"]!;
        foreach (var path in paths)
        {
            var item = (JsonObject)path.Value!;
            var pathParameters = item["parameters"] as JsonArray;
            foreach (var pair in item)
            {
                if (pair.Key is "parameters" or "summary" or "description")
                {
                    continue;
                }
                var operation = (JsonObject)pair.Value!;
                var parameters = new List<JsonObject>();
                foreach (var source in new[] { pathParameters, operation["parameters"] as JsonArray })
                {
                    if (source is null)
                    {
                        continue;
                    }
                    foreach (var parameter in source)
                    {
                        parameters.Add(Parameter((JsonObject)parameter!));
                    }
                }
                var responses = new JsonObject();
                foreach (var response in (JsonObject)operation["responses"]!)
                {
                    responses[response.Key] = ResponseReference((JsonObject)response.Value!);
                }
                result[pair.Key.ToUpperInvariant() + " " + path.Key] = Operation(
                    Fields.RequireString(operation, "operationId"),
                    parameters,
                    operation["requestBody"] is JsonObject body ? ShortReference((JsonObject)((JsonObject)((JsonObject)body["content"]!)["application/json"]!)["schema"]!) : null,
                    responses);
            }
        }
        return result;
    }

    // The same shape, built by the route metadata (HubOpenApi) and by the contract (Index).
    public static JsonObject Operation(string operationId, IEnumerable<JsonObject> parameters, string? requestBody, JsonObject responses)
    {
        var sorted = new JsonArray(parameters
            .OrderBy(p => Fields.RequireString(p, "in"), StringComparer.Ordinal)
            .ThenBy(p => Fields.RequireString(p, "name"), StringComparer.Ordinal)
            .Select(p => (JsonNode)p.DeepClone())
            .ToArray());
        var orderedResponses = new JsonObject();
        foreach (var pair in responses.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            orderedResponses[pair.Key] = pair.Value?.DeepClone();
        }
        return new JsonObject
        {
            ["operationId"] = operationId,
            ["parameters"] = sorted,
            ["requestBody"] = requestBody,
            ["responses"] = orderedResponses,
        };
    }

    public static JsonObject Parameter(string name, string location, bool required)
    {
        return new JsonObject { ["name"] = name, ["in"] = location, ["required"] = required };
    }

    private JsonObject Parameter(JsonObject node)
    {
        var resolved = node["$ref"] is JsonValue reference ? Resolve(reference.GetValue<string>()) : node;
        return Parameter(Fields.RequireString(resolved, "name"), Fields.RequireString(resolved, "in"), Fields.Boolean(resolved, "required") ?? false);
    }

    private string? ResponseReference(JsonObject response)
    {
        var resolved = response["$ref"] is JsonValue reference ? Resolve(reference.GetValue<string>()) : response;
        if (resolved["content"] is not JsonObject content)
        {
            return null;
        }
        var media = content["application/json"] as JsonObject ?? content["text/event-stream"] as JsonObject
            ?? throw new InvalidDataException("a response with content that is neither JSON nor an event stream");
        return ShortReference((JsonObject)media["schema"]!);
    }

    // #/components/<kind>/<name> → the node.
    private JsonObject Resolve(string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"unexpected reference {reference}");
        }
        JsonNode? node = Document;
        foreach (var segment in reference[2..].Split('/'))
        {
            node = node is JsonObject obj ? obj[segment] : null;
        }
        return node as JsonObject ?? throw new InvalidDataException($"{reference} is not in the contract");
    }

    // The short form of a schema node: a reference, an array of references, or a oneOf.
    public static string ShortReference(JsonObject schema)
    {
        if (schema["$ref"] is JsonValue reference)
        {
            return Short(reference.GetValue<string>());
        }
        if (Fields.String(schema, "type") == "array" && schema["items"] is JsonObject items)
        {
            return ShortReference(items) + "[]";
        }
        if (schema["oneOf"] is JsonArray branches)
        {
            return "oneOf:" + string.Join('|', branches.Select(b => ShortReference((JsonObject)b!)));
        }
        throw new InvalidDataException($"a schema that is not a reference: {Fields.Serialize(schema)}");
    }

    private static string Short(string reference)
    {
        if (reference.StartsWith("#/components/schemas/", StringComparison.Ordinal))
        {
            return reference["#/components/schemas/".Length..];
        }
        if (reference == "./journal.schema.json")
        {
            return "journal";
        }
        if (reference.StartsWith("./journal.schema.json#/$defs/", StringComparison.Ordinal))
        {
            return "journal:" + reference["./journal.schema.json#/$defs/".Length..];
        }
        throw new InvalidDataException($"unexpected $ref {reference}");
    }

    public static string Code(int status)
    {
        return status.ToString(CultureInfo.InvariantCulture);
    }
}
