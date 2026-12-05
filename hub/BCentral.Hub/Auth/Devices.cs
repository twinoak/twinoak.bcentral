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

    public static JsonObject Revoked(JsonObject device, DateTimeOffset now)
    {
        var copy = Fields.Clone(device);
        copy["revoked"] = true;
        copy["revokedAt"] = Timestamps.Wire(now);
        copy["updatedAt"] = Timestamps.Wire(now);
        return copy;
    }

    // The admin list carries this hub's last-seen time; the synced shape does not.
    public static JsonObject WithLastSeen(DeviceRow row)
    {
        var copy = Fields.Clone(row.Device);
        if (row.LastSeenAt is not null)
        {
            copy["lastSeenAt"] = row.LastSeenAt;
        }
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
