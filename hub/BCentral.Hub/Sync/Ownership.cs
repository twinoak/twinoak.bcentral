using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Store;

namespace BCentral.Hub.Sync;

// The contract's rules on POST /sync/entries and on a peer's page (sync-protocol.md, "The
// ownership rule", "The single-writer rule" and "Signatures"), judged entry by entry on an entry
// that passed the schema, in this order:
//   - the device the entry names is not enrolled here → unknown_device (there is no key to
//     check the signature against, and nothing says whether the device exists elsewhere)
//   - the signature does not verify against the device's keys (its current key and the ones a
//     re-enrolment replaced) → bad_signature; no signature while the association requires one →
//     signature_required (P4-16: the integrity check comes before the questions of who pushes);
//     from a staff or admin session, a signature that verifies only against a replaced key
//     whose validUntil has passed → key_rotated (P5-10) — a hub's push and a peer's page are
//     not asked: the hub that first took the entry judged it
//   - a staff or admin session pushes only its own device's entries → not_your_device
//   - a revoked device's entries, whatever their timestamp → device_revoked
//   - a radio fact (a mesh message_in; sent / delivered / given_up) from a device that is not a
//     hub → hub_only
// unknown_incident and device_seq_conflict are the store's (Core). Disposable: the parsed keys.
public sealed class Ownership : IDisposable
{
    private readonly Session session;
    private readonly bool requireSignatures;
    private readonly DateTimeOffset? previousKeysJudgedAt;
    private readonly Dictionary<string, JsonObject> devices;
    private readonly Dictionary<string, DeviceKeyRing> rings = new(StringComparer.Ordinal);
    // The hubs a spare box took over from (P5-12): revoked, and their entries still accepted
    // from a hub session — see Judge.
    private readonly HashSet<string> succeeded;

    // `now` is this hub's clock: what a previous key's validUntil is held against when the
    // session is a client's.
    public Ownership(Session session, IReadOnlyList<DeviceRow> devices, bool requireSignatures, DateTimeOffset now)
    {
        this.session = session;
        this.requireSignatures = requireSignatures;
        previousKeysJudgedAt = session.IsHub ? null : now;
        this.devices = devices.ToDictionary(d => Fields.RequireString(d.Device, "deviceId"), d => d.Device, StringComparer.Ordinal);
        succeeded = Devices.Succeeded(this.devices.Values);
    }

    public string? Judge(JsonObject entry)
    {
        var deviceId = Fields.RequireString(entry, "deviceId");
        if (!devices.TryGetValue(deviceId, out var device))
        {
            return RejectReasons.UnknownDevice;
        }
        var signature = Signatures.Judge(entry, Ring(deviceId, device), requireSignatures, previousKeysJudgedAt);
        if (signature is not null)
        {
            return signature;
        }
        if (!session.IsHub && deviceId != session.DeviceId)
        {
            return RejectReasons.NotYourDevice;
        }
        // A hub that was taken over (P5-12) is revoked so that it can never log in or write
        // again — but what it signed while it was the box is the journal: the copy the spare was
        // restored from may hold entries the internet hub never got, and the internet hub may
        // hold entries written after the copy. Those travel in a hub's round (never from a
        // client, and never from the dead box itself: its login is refused), signature checked
        // above.
        if (Devices.IsRevoked(device) && !(session.IsHub && succeeded.Contains(deviceId)))
        {
            return RejectReasons.DeviceRevoked;
        }
        if (IsRadioFact(entry) && Devices.Role(device) != Roles.Hub)
        {
            return RejectReasons.HubOnly;
        }
        return null;
    }

    private DeviceKeyRing Ring(string deviceId, JsonObject device)
    {
        if (!rings.TryGetValue(deviceId, out var ring))
        {
            ring = new DeviceKeyRing(device);
            rings[deviceId] = ring;
        }
        return ring;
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

    public void Dispose()
    {
        foreach (var ring in rings.Values)
        {
            ring.Dispose();
        }
        rings.Clear();
    }
}
