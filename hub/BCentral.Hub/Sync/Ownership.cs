using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Store;

namespace BCentral.Hub.Sync;

// The contract's ownership rule on POST /sync/entries (sync-protocol.md, "The ownership rule" and
// "The single-writer rule"), judged entry by entry on an entry that passed the schema:
//   - a staff or admin session pushes only its own device's entries → not_your_device
//   - a hub session pushes any enrolled device's entries → unknown_device otherwise
//   - a revoked device's entries, whatever their timestamp → device_revoked
//   - a radio fact (a mesh message_in; sent / delivered / given_up) from a device that is not a
//     hub → hub_only
// unknown_incident and device_seq_conflict are the store's (Core). Signatures are P4-16's.
public sealed class Ownership
{
    private readonly Session session;
    private readonly Dictionary<string, JsonObject> devices;

    public Ownership(Session session, IReadOnlyList<DeviceRow> devices)
    {
        this.session = session;
        this.devices = devices.ToDictionary(d => Fields.RequireString(d.Device, "deviceId"), d => d.Device, StringComparer.Ordinal);
    }

    public string? Judge(JsonObject entry)
    {
        var deviceId = Fields.RequireString(entry, "deviceId");
        if (!session.IsHub && deviceId != session.DeviceId)
        {
            return RejectReasons.NotYourDevice;
        }
        if (!devices.TryGetValue(deviceId, out var device))
        {
            return RejectReasons.UnknownDevice;
        }
        if (Devices.IsRevoked(device))
        {
            return RejectReasons.DeviceRevoked;
        }
        if (IsRadioFact(entry) && Devices.Role(device) != Roles.Hub)
        {
            return RejectReasons.HubOnly;
        }
        return null;
    }

    // What only the hub that owns the radio writes: an incoming mesh message, and the receipts of
    // an outgoing one (the schema allows sent / delivered / given_up on a mesh message_out only).
    public static bool IsRadioFact(JsonObject entry)
    {
        var type = Fields.String(entry, "type");
        if (type == EntryTypes.MessageIn)
        {
            return Fields.String(entry, "transport") == Transports.Mesh;
        }
        if (type == EntryTypes.StatusChange)
        {
            return Fields.String(entry, "newStatus") is Statuses.Sent or Statuses.Delivered or Statuses.GivenUp;
        }
        return false;
    }
}
