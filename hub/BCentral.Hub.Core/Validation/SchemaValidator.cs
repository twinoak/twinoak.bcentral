using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Config;
using BCentral.Hub.Core.Journal;
using Json.Schema;

namespace BCentral.Hub.Core.Validation;

public enum SchemaShape
{
    Envelope,
    Incident,
    RegisterEntry,
    JournalEntry,
}

// Why an object failed the schema: which shape, its id when it has one, the JSON pointer of
// the failing field and the validator's message.
public sealed record ValidationFailure(SchemaShape Shape, string? Id, string Pointer, string Message)
{
    public override string ToString()
    {
        var id = Id is null ? "" : $" {Id}";
        return $"{Shape}{id} does not match contract/journal.schema.json at '{Pointer}': {Message}";
    }
}

public sealed class ValidationError : Exception
{
    public ValidationError(ValidationFailure failure)
        : base(failure.ToString())
    {
        Failure = failure;
    }

    public ValidationFailure Failure { get; }
    public SchemaShape Shape => Failure.Shape;
    public string? Id => Failure.Id;
    public string Pointer => Failure.Pointer;
}

// contract/journal.schema.json compiled once; every object that enters the store passes
// through Check or Assert first (tasks/CONVENTIONS.md). Formats (date-time) are enforced, as
// ajv does in the app.
public sealed class SchemaValidator
{
    private readonly JsonSchema envelope;
    private readonly JsonSchema incident;
    private readonly JsonSchema registerEntry;
    private readonly JsonSchema journalEntry;
    private readonly EvaluationOptions options;

    private SchemaValidator(string schemaPath)
    {
        SchemaPath = schemaPath;
        envelope = JsonSchema.FromFile(schemaPath);
        SchemaRegistry.Global.Register(envelope);
        incident = Subschema("#/$defs/incident");
        registerEntry = Subschema("#/$defs/registerEntry");
        journalEntry = Subschema("#/$defs/journalEntry");
        options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
            RequireFormatValidation = true,
        };
    }

    public string SchemaPath { get; }

    // One validator per schema file per process: JsonSchema.Net registers a schema under its $id
    // in the process-wide registry and refuses a second registration, and the file does not
    // change while the hub runs (several hubs in one test process load it many times).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SchemaValidator> Loaded = new(StringComparer.Ordinal);

    // `contractDirectory` null: ContractLocator decides (BCENTRAL_CONTRACT, /contract, the tree).
    public static SchemaValidator Load(string? contractDirectory = null)
    {
        var directory = ContractLocator.Resolve(contractDirectory);
        var path = Path.GetFullPath(Path.Combine(directory, ContractLocator.SchemaFileName));
        lock (Loaded)
        {
            return Loaded.GetOrAdd(path, p => new SchemaValidator(p));
        }
    }

    public ValidationFailure? Check(SchemaShape shape, JsonNode node)
    {
        var schema = shape switch
        {
            SchemaShape.Envelope => envelope,
            SchemaShape.Incident => incident,
            SchemaShape.RegisterEntry => registerEntry,
            SchemaShape.JournalEntry => journalEntry,
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
        var results = schema.Evaluate(JsonSerializer.SerializeToElement(node), options);
        if (results.IsValid)
        {
            return null;
        }
        var id = node is JsonObject obj ? Fields.String(obj, "id") : null;
        var (pointer, message) = Explain(results);
        return new ValidationFailure(shape, id, pointer, message);
    }

    public void Assert(SchemaShape shape, JsonNode node)
    {
        var failure = Check(shape, node);
        if (failure is not null)
        {
            throw new ValidationError(failure);
        }
    }

    private JsonSchema Subschema(string fragment)
    {
        return new JsonSchemaBuilder().Ref(new Uri(envelope.BaseUri, fragment)).Build();
    }

    // The one error worth telling. The list output has every failing node; most are noise: the
    // six oneOf branches whose `type` did not match, the subschemas under a `not`, which read
    // backwards, and an `if` that did not match (BoxConfig's "kind wifi needs wifi"), which is a
    // condition, not an error. What is kept: the errors outside the oneOf (a bad field of the
    // common envelope), or, when the branch whose `type` matched is itself invalid, that branch's
    // errors. Of those, the deepest instance location wins; a `required` message names the
    // missing property, which becomes the pointer's last segment.
    // Also used by the HTTP layer for the API's request bodies (sync-api.openapi.yaml shapes).
    // Whether a schema path passes through the keyword as a whole segment: `/not/…` or `…/not`.
    // (A plain substring test took `/properties/notes` for a `not` and lost the pointer of
    // every error in a register entry's notes — found by P5-02's pattern.)
    private static bool IsUnder(string path, string keyword)
    {
        return path.Contains("/" + keyword + "/", StringComparison.Ordinal) || path.EndsWith("/" + keyword, StringComparison.Ordinal);
    }

    public static (string Pointer, string Message) Explain(EvaluationResults results)
    {
        var details = new List<EvaluationResults>();
        Flatten(results, details);
        var errors = details.Where(d => !d.IsValid && d.Errors is { Count: > 0 }).ToList();
        if (errors.Count == 0)
        {
            return ("", "does not match the schema");
        }
        var outsideNot = errors.Where(d => !IsUnder(PathOf(d), "not") && !IsUnder(PathOf(d), "if")).ToList();
        if (outsideNot.Count > 0)
        {
            errors = outsideNot;
        }

        var outer = errors.Where(d => !PathOf(d).Contains("/oneOf/", StringComparison.Ordinal) && !PathOf(d).EndsWith("/oneOf", StringComparison.Ordinal) && PathOf(d) != "" && PathOf(d) != "/$ref").ToList();
        var matchedBranch = details
            .Where(d => d.IsValid && PathOf(d).EndsWith("/properties/type", StringComparison.Ordinal) && PathOf(d).Contains("/oneOf/", StringComparison.Ordinal))
            .Select(d => PathOf(d)[..PathOf(d).LastIndexOf("/properties/type", StringComparison.Ordinal)])
            .FirstOrDefault(prefix => errors.Any(e => PathOf(e) == prefix));
        var candidates = outer;
        if (candidates.Count == 0 && matchedBranch is not null)
        {
            candidates = errors.Where(d => PathOf(d).StartsWith(matchedBranch, StringComparison.Ordinal)).ToList();
        }
        if (candidates.Count == 0)
        {
            candidates = errors;
        }

        var chosen = candidates
            .OrderByDescending(d => d.InstanceLocation.ToString().Length)
            .First();
        var pointer = chosen.InstanceLocation.ToString();
        var (keyword, text) = chosen.Errors!.First();
        if (keyword == "required")
        {
            var missing = MissingProperty(text);
            if (missing is not null)
            {
                pointer = pointer + "/" + missing;
            }
        }
        if (keyword == "")
        {
            // The false schema of additionalProperties reports under its parent's keyword.
            keyword = PathOf(chosen)[(PathOf(chosen).LastIndexOf('/') + 1)..];
        }
        return (pointer, $"{keyword}: {text}");
    }

    private static string PathOf(EvaluationResults detail)
    {
        return detail.EvaluationPath.ToString();
    }

    private static void Flatten(EvaluationResults results, List<EvaluationResults> into)
    {
        into.Add(results);
        if (results.Details is null)
        {
            return;
        }
        foreach (var detail in results.Details)
        {
            Flatten(detail, into);
        }
    }

    // `Required properties ["text"] are not present` → text.
    private static string? MissingProperty(string message)
    {
        var start = message.IndexOf("[\"", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }
        var end = message.IndexOf('"', start + 2);
        return end < 0 ? null : message[(start + 2)..end];
    }
}
