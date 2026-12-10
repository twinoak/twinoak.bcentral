using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Box;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Events;
using BCentral.Hub.Http;

namespace BCentral.Hub.Peers;

// POST /peers/succession (P5-12; sync-protocol.md, "Box lifecycle": the takeover). A spare box
// that took over from a backup has a new hubId and key (Takeover). The one proof that it is the
// association's box is the key of the box it replaces, which came with the backup: with that key
// it logs in here once, as the old box, and names its successor. This hub then enrols the
// successor as a hub device, moves the box's peer row to it, and revokes the old device — its
// sessions die with this request, its key is refused from now on, and its entries still verify
// and still travel between hubs (Ownership). The audit row says who took over from which copy.
public static class Succession
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/peers/succession", Succeed)
            .Operation("succeedHub", [(201, "EnrollResponse"), (400, "Error"), (401, "Error"), (403, "Error"), (409, "Error"), (503, "Error")], body: "SuccessionRequest");
    }

    private static async Task<IResult> Succeed(HttpContext context, SqliteStore store, PeerDirectory peers, EventBus events, Audit audit, HubIdentityInfo hub, TimeProvider clock, ILogger<PeerSyncService> logger)
    {
        var (session, error) = Guard.Hub(context);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "SuccessionRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var associationId = session!.AssociationId;
        var previousId = session.DeviceId;
        var deviceId = Fields.RequireString(body!, "deviceId");
        var publicKey = (JsonObject)body!["publicKey"]!;
        using var parsed = DeviceKeys.FromJwk(publicKey);
        if (parsed is null)
        {
            return Errors.InvalidBody("/publicKey", "publicKey is not a P-256 point.");
        }
        var previous = store.Device(associationId, previousId);
        if (previous is null)
        {
            return Errors.Forbidden(ErrorCodes.DeviceNotEnrolled, "The device of this session is not enrolled here.");
        }
        // Login names a device and no tenant: the successor's id must be nobody's, and its key
        // nobody's, on this hub.
        var thumbprint = DeviceKeys.Thumbprint(publicKey);
        if (deviceId == previousId || store.DeviceAnyTenant(deviceId) is not null)
        {
            return Errors.Forbidden(ErrorCodes.RoleNotClaimable, "This id cannot be the successor.");
        }
        if (store.DeviceByPublicKey(associationId, thumbprint) is not null)
        {
            return Errors.Conflict(ErrorCodes.PublicKeyInUse, "This key is already an enrolled device.");
        }

        var now = clock.GetUtcNow();
        var backupAt = Fields.RequireString(body, "backupAt");
        var name = Fields.RequireString(body, "deviceName");
        var successor = Devices.New(deviceId, associationId, name, Roles.Hub, publicKey, now, Devices.EnrolledBy.Takeover, previousId, hub.HubId);
        store.UpsertDevice(associationId, successor, thumbprint);
        var revoked = Devices.Revoked(previous.Device, now);
        store.UpsertDevice(associationId, revoked, DeviceKeys.Thumbprint(Devices.PublicKey(revoked)));
        store.DeleteSessionsForDevice(associationId, previousId);
        audit.Write(context, associationId, AuditEvents.HubTakenOver, previousId, role: Roles.Hub, detail: Takeover.AuditDetail(deviceId, backupAt));
        events.Publish(associationId, EventNames.Device, successor);
        events.Publish(associationId, EventNames.Device, revoked);

        // The box's peer row (its name, its address) is the successor's now.
        if (store.PeerByHubId(associationId, previousId) is { } peer)
        {
            peer["hubId"] = deviceId;
            peer["publicKey"] = Fields.Clone(publicKey);
            peer["updatedAt"] = Timestamps.Wire(now);
            store.UpsertPeer(associationId, peer);
            peers.Invalidate();
            events.Publish(associationId, EventNames.Peer, peer);
        }
        logger.LogWarning("hub {Previous} was taken over by {Successor} from the backup of {BackupAt}; {Previous} is revoked", previousId, deviceId, backupAt, previousId);
        return Wire.Ok(new JsonObject { ["deviceId"] = deviceId, ["role"] = Roles.Hub, ["associationId"] = associationId }, 201);
    }

    // The spare's side, before its first round with `peer`: log in as the box it took over from
    // — that box's key, kept in the store by the takeover for this — and name the successor.
    // Null when the peer knows the successor (now, or already: a lost answer is found out by
    // logging in as the successor); else the error code the round reports.
    public static async Task<string?> Announce(SqliteStore store, string associationId, JsonObject peer, HubIdentityInfo hub, HttpClient client, TimeProvider clock, ILogger logger, CancellationToken cancel)
    {
        var peerId = Fields.RequireString(peer, "id");
        var url = Fields.RequireString(peer, "url");
        var name = Fields.RequireString(peer, "name");
        var previousHubId = store.GetMeta(Takeover.MetaPreviousHubId);
        var previousKey = store.GetMeta(Takeover.MetaPreviousKey);
        if (string.IsNullOrEmpty(previousHubId) || string.IsNullOrEmpty(previousKey))
        {
            logger.LogWarning("peer {Peer}: a succession is pending and the previous hub's key is gone; pair again", name);
            return ErrorCodes.PeerUnreachable;
        }
        using var key = DeviceKeys.FromPkcs8(Convert.FromBase64String(previousKey));
        var (cookie, loginError) = await PeerClient.Login(client, url, previousHubId, key, clock, cancel);
        if (loginError == ErrorCodes.PeerUnreachable)
        {
            return loginError;
        }
        if (loginError is not null)
        {
            // The old box is refused there. Either the succession's answer was lost — then the
            // successor logs in — or the old box was revoked by an admin before the takeover,
            // and only a new pairing code helps.
            var (_, successorError) = await PeerClient.Login(client, url, hub.HubId, hub, clock, cancel);
            if (successorError is null)
            {
                Takeover.Announced(store, associationId, peerId);
                logger.LogInformation("peer {Peer}: knows this hub as the successor of {Previous} already", name, previousHubId);
                return null;
            }
            logger.LogWarning("peer {Peer}: refuses the box this one took over from ({Error}) and does not know the successor; pair this box again", name, loginError);
            return loginError;
        }
        var body = new JsonObject
        {
            ["deviceId"] = hub.HubId,
            ["deviceName"] = hub.Name,
            ["publicKey"] = Fields.Clone(hub.PublicKey),
            ["backupAt"] = store.GetMeta(Takeover.MetaBackupAt),
        };
        var answer = await PeerClient.PostJson(client, url + "/peers/succession", body, cookie!, cancel);
        if (!answer.Ok)
        {
            logger.LogWarning("peer {Peer}: the succession was refused: {Error}", name, answer.Error);
            return answer.Error;
        }
        Takeover.Announced(store, associationId, peerId);
        store.AppendAudit(associationId, AuditEvents.HubTakenOver, clock.GetUtcNow(), previousHubId, role: Roles.Hub, detail: "announced to peer " + Fields.RequireString(peer, "hubId"));
        logger.LogWarning("peer {Peer}: now knows this hub as the successor of {Previous}, which it has revoked", name, previousHubId);
        return null;
    }
}
