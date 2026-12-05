using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;

namespace BCentral.Hub.Box;

// The desired configuration as PUT /box/config accepts it: the contract's BoxConfig schema first
// (a failing pattern, length or enum is the field's own rule → 400 invalid_field with the pointer;
// a wrong shape → 400 invalid_body), then the rules the agent applies too (box/agent/
// box_agent_config.py): an SSID is at most 32 bytes of UTF-8, and nothing the renderers would have
// to escape is accepted. The agent validates the same file again on its own side.
public static class BoxConfigs
{
    public const string StaffPassword = "staffPassword";
    public const string AdminPassword = "adminPassword";
    public const int SsidMaxBytes = 32;

    // A keyword the schema reports when the value, not the shape, is wrong.
    private static readonly string[] FieldKeywords = ["pattern", "minLength", "maxLength", "enum", "const"];
    // What a hostapd or NetworkManager file would need escaped (the agent's list, verbatim).
    private const string SsidUnsafe = "\"#\\;";
    private const string PassphraseUnsafe = "\\;";

    public static IResult? Validate(OpenApiContract contract, JsonObject body)
    {
        var failure = contract.Check("BoxConfig", body);
        if (failure is not null)
        {
            var keyword = failure.Message.Split(':')[0];
            var code = FieldKeywords.Contains(keyword, StringComparer.Ordinal) ? ErrorCodes.InvalidField : ErrorCodes.InvalidBody;
            return new ErrorResult(400, code, failure.Message, new JsonObject { ["pointer"] = failure.Pointer });
        }
        foreach (var (pointer, unsafeChars, maxBytes) in new[]
        {
            ("/wifi/ssid", SsidUnsafe, SsidMaxBytes),
            ("/wifi/passphrase", PassphraseUnsafe, 0),
            ("/uplink/wifi/ssid", SsidUnsafe, SsidMaxBytes),
            ("/uplink/wifi/passphrase", PassphraseUnsafe, 0),
        })
        {
            var text = At(body, pointer);
            if (text is null)
            {
                continue;
            }
            var problem = TextProblem(text, unsafeChars, maxBytes);
            if (problem is not null)
            {
                return new ErrorResult(400, ErrorCodes.InvalidField, $"{pointer} {problem}", new JsonObject { ["pointer"] = pointer });
            }
        }
        return null;
    }

    // Null when the text may be rendered as it is; else why not.
    public static string? TextProblem(string text, string unsafeChars, int maxBytes)
    {
        if (maxBytes > 0 && Encoding.UTF8.GetByteCount(text) > maxBytes)
        {
            return $"is more than {maxBytes} bytes of UTF-8";
        }
        var bad = text.Where(unsafeChars.Contains).Distinct().OrderBy(c => c).ToList();
        if (bad.Count > 0)
        {
            return "contains " + string.Join(", ", bad.Select(c => $"'{c}'")) + ", which would need escaping";
        }
        if (text != text.Trim(' '))
        {
            return "starts or ends with a space";
        }
        return null;
    }

    private static string? At(JsonObject body, string pointer)
    {
        JsonNode? node = body;
        foreach (var segment in pointer.Split('/').Skip(1))
        {
            node = node is JsonObject obj ? obj[segment] : null;
        }
        return node is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String ? value.GetValue<string>() : null;
    }

    // The stored file without the write-only fields, as GET /box/config and the PUT answer show
    // it: the passwords are never in the file; the token is, for the agent, and is stripped here.
    public static JsonObject Readable(JsonObject stored)
    {
        var copy = Fields.Clone(stored);
        copy.Remove(StaffPassword);
        copy.Remove(AdminPassword);
        if (copy["certificate"] is JsonObject certificate)
        {
            certificate.Remove("token");
        }
        return copy;
    }

    // A PUT without the token keeps the stored one (the portal never sees it, so it cannot send it
    // back) as long as the provider is the same.
    public static void KeepStoredToken(JsonObject incoming, JsonObject? stored)
    {
        if (incoming["certificate"] is not JsonObject certificate || certificate.ContainsKey("token"))
        {
            return;
        }
        if (stored?["certificate"] is JsonObject old
            && Fields.String(old, "provider") == Fields.String(certificate, "provider")
            && Fields.String(old, "token") is { } token)
        {
            certificate["token"] = token;
        }
    }
}
