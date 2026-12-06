using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BCentral.Hub.Core.Journal;

// How the hub reads and writes JSON. Objects travel as JsonObject end to end — what the contract
// says is what is stored, nothing is mapped into a class and back — and are serialised without
// indentation and without escaping non-ASCII, so "Nørregade" is stored as it was typed.
public static class Fields
{
    public static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static string Serialize(JsonNode node)
    {
        return node.ToJsonString(Compact);
    }

    public static JsonObject ParseObject(string text)
    {
        var node = JsonNode.Parse(text) ?? throw new JsonException("expected a JSON object, got null");
        return node as JsonObject ?? throw new JsonException($"expected a JSON object, got {node.GetValueKind()}");
    }

    // A deep copy, so a caller's object is never mutated by the store.
    public static JsonObject Clone(JsonObject value)
    {
        return (JsonObject)value.DeepClone();
    }

    public static string? String(JsonObject value, string name)
    {
        var node = value[name];
        if (node is null)
        {
            return null;
        }
        return node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
    }

    // A number node may wrap a parsed JsonElement or a CLR int or long; the JSON text of the
    // value is the one reading that works for all of them.
    public static long? Integer(JsonObject value, string name)
    {
        var node = value[name];
        if (node is null || node.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }
        return long.TryParse(node.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out var result) ? result : null;
    }

    public static bool? Boolean(JsonObject value, string name)
    {
        var node = value[name];
        return node?.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    // An array of strings; empty when the field is absent or not an array of strings (the schema
    // has refused anything else before an entry is read here).
    public static IReadOnlyList<string> Strings(JsonObject value, string name)
    {
        if (value[name] is not JsonArray array)
        {
            return [];
        }
        var items = new List<string>(array.Count);
        foreach (var node in array)
        {
            if (node is not null && node.GetValueKind() == JsonValueKind.String)
            {
                items.Add(node.GetValue<string>());
            }
        }
        return items;
    }

    public static string RequireString(JsonObject value, string name)
    {
        return String(value, name) ?? throw new ArgumentException($"'{name}' is missing or not a string", nameof(value));
    }

    public static long RequireInteger(JsonObject value, string name)
    {
        return Integer(value, name) ?? throw new ArgumentException($"'{name}' is missing or not an integer", nameof(value));
    }
}
