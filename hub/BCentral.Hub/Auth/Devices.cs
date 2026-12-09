using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;

namespace BCentral.Hub.Auth;

// The Device shape of the contract (sync-api.openapi.yaml, Device), built and edited here only.
public static class Devices
{
    public static class EnrolledBy
    {
        public const string Invitation = "invitation";
        public const string Pairing = "pairing";
        public const string Setup = "setup";
        public const string Admin = "admin";
        // P5-12: the hub device of a spare box that took over from a backup; the row's
        // enrolledBy.deviceId is the hub it succeeds.
        public const string Takeover = "takeover";
    }

    // The hubs that were taken over (P5-12): every device a live `takeover` row names as its
    // predecessor. Such a hub is revoked, and what it signed before still travels between hubs.
    public static HashSet<string> Succeeded(IEnumerable<JsonObject> devices)
    {
        var succeeded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in devices)
        {
            if (!IsRevoked(device) && device["enrolledBy"] is JsonObject by && Fields.String(by, "kind") == EnrolledBy.Takeover && Fields.String(by, "deviceId") is { } predecessor)
            {
                succeeded.Add(predecessor);
            }
        }
        return succeeded;
    }

    public static JsonObject New(string deviceId, string associationId, string name, string role, JsonObject publicKey, DateTimeOffset now, string enrolledByKind, string? voucherDeviceId, string hubId)
    {
        var enrolledBy = new JsonObject { ["kind"] = enrolledByKind };
        if (voucherDeviceId is not null)
        {
            enrolledBy["deviceId"] = voucherDeviceId;
        }
        return new JsonObject
        {
            ["deviceId"] = deviceId,
            ["associationId"] = associationId,
            ["name"] = name,
            ["role"] = role,
            ["publicKey"] = Fields.Clone(publicKey),
            ["enrolledAt"] = Timestamps.Wire(now),
            ["enrolledBy"] = enrolledBy,
            ["enrolledOnHub"] = hubId,
            ["revoked"] = false,
            ["updatedAt"] = Timestamps.Wire(now),
        };
    }

    // A re-enrolment of a known device with a new key (P4-16, sync-protocol.md "Signatures": "a
    // device that re-enrols keeps its deviceId, and the hub keeps its previous keys, so old
    // entries still verify"): the current key goes to the end of previousKeys with `validUntil`
    // = now + seven days (P5-10: until then a client may still push what that key signed; after
    // it such an entry is key_rotated, and the key verifies old entries for ever), the new one
    // takes its place, the name follows the newcomer's, and nothing else of the row changes —
    // the enrolment that first let the device in stays in enrolledBy and enrolledAt.
    public static JsonObject Rotated(JsonObject device, JsonObject newPublicKey, string name, DateTimeOffset now)
    {
        var copy = Fields.Clone(device);
        var previous = copy["previousKeys"] is JsonArray held ? held : new JsonArray();
        var replaced = Fields.Clone(PublicKey(device));
        replaced[Signing.ValidUntilField] = Timestamps.Wire(now + Signing.PreviousKeyLifetime);
        previous.Add(replaced);
        copy["previousKeys"] = previous;
        copy["publicKey"] = Fields.Clone(newPublicKey);
        copy["name"] = name;
        copy["updatedAt"] = Timestamps.Wire(now);
        return copy;
    }

    public static JsonObject Revoked(JsonObject device, DateTimeOffset now)
    {
        var copy = Fields.Clone(device);
        copy["revoked"] = true;
        copy["revokedAt"] = Timestamps.Wire(now);
        copy["updatedAt"] = Timestamps.Wire(now);
        return copy;
    }

    // The admin list carries this hub's own facts about a device — its last-seen time and the
    // number of live sessions it holds here (P5-02); the synced shape carries neither.
    public static JsonObject ForAdmin(DeviceRow row, long sessions)
    {
        var copy = Fields.Clone(row.Device);
        if (row.LastSeenAt is not null)
        {
            copy["lastSeenAt"] = row.LastSeenAt;
        }
        copy["sessions"] = IsRevoked(row.Device) ? 0 : sessions;
        return copy;
    }

    public static string Role(JsonObject device)
    {
        return Fields.RequireString(device, "role");
    }

    public static bool IsRevoked(JsonObject device)
    {
        return Fields.Boolean(device, "revoked") ?? false;
    }

    public static JsonObject PublicKey(JsonObject device)
    {
        return (JsonObject)device["publicKey"]!;
    }
}
