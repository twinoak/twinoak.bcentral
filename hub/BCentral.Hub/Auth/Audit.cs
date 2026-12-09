using BCentral.Hub.Core.Store;

namespace BCentral.Hub.Auth;

// The audit events (sync-api.openapi.yaml, AuditRow.event) and one way to write them. `detail`
// is a reason code, a role or an id — never a code, password, nonce, cookie, signature or key.
public static class AuditEvents
{
    public const string Login = "login";
    public const string LoginFailed = "login_failed";
    public const string Logout = "logout";
    public const string Enrolled = "enrolled";
    public const string EnrolFailed = "enrol_failed";
    public const string InvitationMinted = "invitation_minted";
    public const string InvitationsPaused = "invitations_paused";
    public const string DeviceRevoked = "device_revoked";
    public const string PasswordChanged = "password_changed";
    public const string PeerPaired = "peer_paired";
    public const string PeerRemoved = "peer_removed";
    public const string PeerSyncFailed = "peer_sync_failed";
    public const string EntryRejected = "entry_rejected";
    public const string FactoryReset = "factory_reset";
    // P5-10: `bcentral signatures on|off` on this hub's store; the detail is `on` or `off`.
    public const string SignaturesChanged = "signatures_changed";
    // P5-12: a spare box took over from a backup. The row's device is the hub that was taken
    // over, the detail "taken over by <new hubId> from backup <time>"; written on the spare by
    // `bcentral takeover` and on the internet hub by POST /peers/succession.
    public const string HubTakenOver = "hub_taken_over";
    // P5-15: a box took its internet hub's association id at pairing; the detail is
    // "from <old id> to <new id>", written by the store in the adoption's transaction.
    public const string AssociationAdopted = "association_adopted";
    // P5-19: a box's own update, written from the agent's record of it (Box/UpdateAudit.cs), each
    // once per update: started ("from <version> to <version>", the admin's device), then
    // committed, or — "<reason code>, from <version> to <version>" — rolled back (a trial boot
    // that was undone) or failed (P5-24: the update never reached the trial boot).
    public const string BoxUpdateStarted = "box_update_started";
    public const string BoxUpdateCommitted = "box_update_committed";
    public const string BoxUpdateRolledBack = "box_update_rolled_back";
    public const string BoxUpdateFailed = "box_update_failed";

    // The detail of an invitation minted for a device (P5-10): "for device <deviceId>".
    public const string ForDevice = "for device ";
    // The two details of invitations_paused: ten wrong guesses in the association (no device:
    // nobody is logged in when a code is guessed), and a cap on open codes (P5-17: one row when
    // the pause begins, with the device that hit it).
    public const string TenWrongGuesses = "ten wrong guesses";
    public const string OpenCodesAtTheCap = "open invitation codes at the cap";
}

public sealed class Audit
{
    private readonly SqliteStore store;
    private readonly TimeProvider clock;

    public Audit(SqliteStore store, TimeProvider clock)
    {
        this.store = store;
        this.clock = clock;
    }

    public void Write(HttpContext context, string associationId, string eventName, string? deviceId = null, string? voucherDeviceId = null, string? role = null, string? detail = null)
    {
        store.AppendAudit(associationId, eventName, clock.GetUtcNow(), deviceId, voucherDeviceId, role, ClientIp(context), detail);
    }

    public static string ClientIp(HttpContext context)
    {
        return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }
}
