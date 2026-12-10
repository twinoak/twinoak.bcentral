using System.Text.Json.Nodes;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Events;
using BCentral.Hub.Http;
using BCentral.Hub.Peers;

namespace BCentral.Hub.Auth;

// /auth/*: the challenge, enrolment, login, logout, me, invitations (sync-api.openapi.yaml, auth).
public static class AuthRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/auth/challenge", Challenge)
            .Operation("getChallenge", [(200, "Challenge"), (429, "Error")]);
        app.MapPost("/auth/enroll", Enroll)
            .Operation("enroll", [(201, "EnrollResponse"), (400, "Error"), (403, "Error"), (409, "Error"), (410, "Error"), (429, "Error"), (503, "Error")], body: "EnrollRequest");
        app.MapPost("/auth/login", Login)
            .Operation("login", [(200, "Me"), (400, "Error"), (401, "Error"), (403, "Error"), (429, "Error"), (503, "Error")], body: "oneOf:LoginRequest|SetupLoginRequest");
        app.MapPost("/auth/logout", Logout)
            .Operation("logout", [(204, null), (401, "Error"), (403, "Error"), (503, "Error")]);
        app.MapGet("/auth/me", Me)
            .Operation("getMe", [(200, "Me"), (503, "Error")]);
        app.MapPost("/auth/invitations", CreateInvitation)
            .Operation("createInvitation", [(201, "Invitation"), (400, "Error"), (401, "Error"), (403, "Error"), (404, "Error"), (429, "Error"), (503, "Error")], body: "InvitationRequest");
    }

    private static IResult Challenge(HttpContext context, Nonces nonces, TimeProvider clock)
    {
        var nonce = nonces.Mint(clock.GetUtcNow(), out var expiresAt);
        return Wire.Ok(new JsonObject { ["nonce"] = nonce, ["expiresAt"] = Timestamps.Wire(expiresAt) });
    }

    private static async Task<IResult> Enroll(
        HttpContext context,
        SqliteStore store,
        OpenApiContract contract,
        Invitations invitations,
        Sessions sessions,
        Audit audit,
        EventBus events,
        HubIdentityInfo hub,
        HubOptions options,
        HomeAssociation home,
        PeerDirectory peers,
        RateLimits limits,
        TimeProvider clock)
    {
        var read = await Bodies.Json(context);
        if (read.Error is not null)
        {
            return read.Error;
        }
        if (read.Node is JsonObject raw && raw.ContainsKey("role"))
        {
            return Errors.Forbidden(ErrorCodes.RoleNotClaimable, "The role comes from the code, never from the body.");
        }
        var failure = contract.Check("EnrollRequest", read.Node);
        if (failure is not null)
        {
            return Errors.InvalidBody(failure.Pointer, failure.Message);
        }
        var body = (JsonObject)read.Node!;
        var publicKey = (JsonObject)body["publicKey"]!;
        using var parsedKey = DeviceKeys.FromJwk(publicKey);
        if (parsedKey is null)
        {
            return Errors.InvalidBody("/publicKey", "publicKey is not a P-256 point.");
        }
        var deviceName = Fields.RequireString(body, "deviceName");
        var ip = Audit.ClientIp(context);
        var now = clock.GetUtcNow();

        string associationId;
        string role;
        string enrolledBy;
        string? voucherDeviceId = null;
        InvitationRow? invitation = null;
        var code = Fields.String(body, "code");
        var adminPassword = Fields.String(body, "adminPassword");
        if (code is not null)
        {
            var lockKey = "enrol-ip:" + ip;
            if (limits.Count(lockKey, Limits.LockoutWindow, now) >= Limits.LoginFailuresPerIp)
            {
                return Errors.TooMany(ErrorCodes.LockedOut, "Too many failed attempts from this address.", limits.RetryAfterSeconds(lockKey, Limits.LockoutWindow, now));
            }
            var redemption = invitations.Redeem(code);
            switch (redemption.Outcome)
            {
                case Invitations.Outcome.Used:
                    audit.Write(context, redemption.Invitation!.AssociationId, AuditEvents.EnrolFailed, detail: ErrorCodes.CodeUsed);
                    return Errors.Gone(ErrorCodes.CodeUsed, "This code has been used.");
                case Invitations.Outcome.Expired:
                    audit.Write(context, redemption.Invitation!.AssociationId, AuditEvents.EnrolFailed, detail: ErrorCodes.CodeExpired);
                    return Errors.Gone(ErrorCodes.CodeExpired, "This code has expired.");
                case Invitations.Outcome.Wrong:
                case Invitations.Outcome.Paused:
                    limits.Hit(lockKey, Limits.LockoutWindow, now);
                    audit.Write(context, home.AssociationId, AuditEvents.EnrolFailed, detail: ErrorCodes.BadCode);
                    return Errors.Forbidden(ErrorCodes.BadCode, "Wrong code.");
            }
            invitation = redemption.Invitation!;
            associationId = invitation.AssociationId;
            role = invitation.Role;
            enrolledBy = role == Roles.Hub ? Devices.EnrolledBy.Pairing : Devices.EnrolledBy.Invitation;
            voucherDeviceId = invitation.VoucherDeviceId;
            if (role == Roles.Hub && invitation.Name is not null && invitation.Name != deviceName)
            {
                // A pairing code is minted for one box name (`bcentral box add <short>`): a box of
                // another name is told so (P4-18), and the code is kept for the right box — it
                // was the right code, so it is no wrong guess either.
                audit.Write(context, associationId, AuditEvents.EnrolFailed, detail: ErrorCodes.NameMismatch);
                return Errors.Forbidden(ErrorCodes.NameMismatch, "The pairing code was minted for another box name.");
            }
        }
        else if (adminPassword is not null)
        {
            var lockKey = "enrol-ip:" + ip;
            if (limits.Count(lockKey, Limits.LockoutWindow, now) >= Limits.LoginFailuresPerIp)
            {
                return Errors.TooMany(ErrorCodes.LockedOut, "Too many failed attempts from this address.", limits.RetryAfterSeconds(lockKey, Limits.LockoutWindow, now));
            }
            associationId = home.AssociationId;
            var association = store.Association(associationId);
            if (!Passwords.Verify(adminPassword, association?.AdminPasswordHash))
            {
                limits.Hit(lockKey, Limits.LockoutWindow, now);
                audit.Write(context, associationId, AuditEvents.EnrolFailed, detail: ErrorCodes.BadPassword);
                return Errors.Forbidden(ErrorCodes.BadPassword, "Wrong admin password.");
            }
            role = Roles.Admin;
            enrolledBy = Devices.EnrolledBy.Admin;
        }
        else
        {
            // The contract's schema demands one of the two; a setup session is no proof (P4-18:
            // the wizard enrols nobody, the first device comes in with the admin password).
            return Errors.InvalidBody("", "One of code or adminPassword is required.");
        }

        // A hub pairs under its own hubId (P5-02): the pairing code's enrol body names the id the
        // box's entries carry, so the row made here is that row — one key, one row on every hub
        // of the association. A box that pairs again with the id and the key this hub already
        // holds (a new code after its peer row was removed, or its own row arrived by sync
        // first) is the same device and is taken as it is, not as a key in use.
        //
        // A staff invitation that names a device (P5-10: the voucher picked it from the devices
        // list, `forDeviceId`) decides the id: the newcomer is that device with a new key,
        // whether its body claims the id (a browser that kept it) or not (one that lost it with
        // the key). An invitation that names none keeps no id.
        var thumbprint = DeviceKeys.Thumbprint(publicKey);
        var named = invitation?.ForDeviceId;
        var claimed = Fields.String(body, "deviceId") ?? named;
        var claimedRow = claimed is null ? null : store.Device(associationId, claimed);
        var keyHolder = store.DeviceByPublicKey(associationId, thumbprint);
        var samePairing = role == Roles.Hub && claimedRow is not null && keyHolder is not null && Fields.RequireString(keyHolder, "deviceId") == claimed;
        if (keyHolder is not null && !samePairing)
        {
            return Errors.Conflict(ErrorCodes.PublicKeyInUse, "This key is already an enrolled device.");
        }

        // A re-enrolment (P4-16): the body names the deviceId the device had, and the proof above
        // let it into that device's association. The device keeps its id, the key it had goes to
        // previousKeys so its old entries still verify, and the new key signs from now on. The
        // claimed device must exist here — a hub's may be new — not be revoked, and have the role
        // the proof gives; and an invitation must have been minted for it (P5-10,
        // docs/open-questions.md 3.9): six digits read out across a table do not take over an
        // enrolled device's id unless the voucher named that device. The admin password still
        // re-enrols an admin device by itself — it is more than a code.
        JsonObject? known = null;
        if (claimed is not null)
        {
            var row = claimedRow;
            if (row is null && role == Roles.Hub)
            {
                // New here. Login names a device and no tenant, so an id is one device hub-wide:
                // an id that is someone's already cannot be claimed, whoever's it is.
                if (store.DeviceAnyTenant(claimed) is not null)
                {
                    audit.Write(context, associationId, AuditEvents.EnrolFailed, detail: ErrorCodes.RoleNotClaimable);
                    return Errors.Forbidden(ErrorCodes.RoleNotClaimable, "This id cannot be claimed with this proof.");
                }
            }
            else if (row is null)
            {
                audit.Write(context, associationId, AuditEvents.EnrolFailed, claimed, detail: ErrorCodes.DeviceNotEnrolled);
                return Errors.Forbidden(ErrorCodes.DeviceNotEnrolled, "No device with this id is enrolled here; enrol without deviceId for a new one.");
            }
            else if (Devices.IsRevoked(row.Device))
            {
                audit.Write(context, associationId, AuditEvents.EnrolFailed, claimed, detail: ErrorCodes.DeviceRevoked);
                return Errors.Forbidden(ErrorCodes.DeviceRevoked, "This device has been revoked.");
            }
            else if (Devices.Role(row.Device) != role)
            {
                audit.Write(context, associationId, AuditEvents.EnrolFailed, claimed, detail: ErrorCodes.RoleNotClaimable);
                return Errors.Forbidden(ErrorCodes.RoleNotClaimable, "The proof gives another role than this device has.");
            }
            else if (invitation is not null && role != Roles.Hub && claimed != named)
            {
                // The code stays open: the same code enrols this browser as a new device.
                audit.Write(context, associationId, AuditEvents.EnrolFailed, claimed, voucherDeviceId, detail: ErrorCodes.CodeNotForDevice);
                return Errors.Forbidden(ErrorCodes.CodeNotForDevice, "This code was not minted for this device; enrol without deviceId for a new one, or ask for a code that names it.");
            }
            known = row?.Device;
        }

        var deviceId = claimed ?? Ulids.New();
        JsonObject device;
        string how;
        if (known is null)
        {
            device = Devices.New(deviceId, associationId, deviceName, role, publicKey, now, enrolledBy, voucherDeviceId, hub.HubId);
            how = enrolledBy;
        }
        else if (samePairing)
        {
            device = known;
            how = enrolledBy + " again";
        }
        else
        {
            device = Devices.Rotated(known, publicKey, deviceName, now);
            how = enrolledBy + " re-enrolled";
        }
        if (!samePairing)
        {
            store.UpsertDevice(associationId, device, thumbprint);
        }
        store.TouchDevice(associationId, deviceId, now);
        if (invitation is not null)
        {
            invitations.MarkUsed(invitation);
        }
        audit.Write(context, associationId, AuditEvents.Enrolled, deviceId, voucherDeviceId, role, how);
        if (!samePairing)
        {
            events.Publish(associationId, EventNames.Device, device);
        }

        if (role == Roles.Hub && store.PeerByHubId(associationId, deviceId) is null)
        {
            // The internet hub side of pairing: the box is listed as a peer under its name
            // (CORS allowlist, /auth/me hubs). Its hubId here is the box's own hubId — the device
            // the box logs in as and the one its entries carry (P5-02).
            var peer = Peering.NewPeer(
                url: $"https://{invitation!.Name}.box.{options.Domain}",
                hubId: deviceId,
                name: invitation.Name ?? deviceName,
                role: HubOptions.RoleBox,
                publicKey: publicKey,
                now: now);
            store.UpsertPeer(associationId, peer);
            peers.Invalidate();
            audit.Write(context, associationId, AuditEvents.PeerPaired, deviceId, detail: Fields.RequireString(peer, "id"));
            events.Publish(associationId, EventNames.Peer, peer);
        }
        else if (role != Roles.Hub)
        {
            sessions.Create(context, associationId, device);
        }
        return Wire.Ok(new JsonObject { ["deviceId"] = deviceId, ["role"] = role, ["associationId"] = associationId }, 201);
    }

    private static async Task<IResult> Login(
        HttpContext context,
        SqliteStore store,
        OpenApiContract contract,
        Nonces nonces,
        Sessions sessions,
        Audit audit,
        HubOptions options,
        HomeAssociation home,
        RateLimits limits,
        Presence presence,
        TimeProvider clock)
    {
        var (body, error) = await Bodies.Shaped(context, "oneOf:LoginRequest|SetupLoginRequest");
        if (error is not null)
        {
            return error;
        }
        var now = clock.GetUtcNow();
        var ip = Audit.ClientIp(context);

        if (body!.ContainsKey("setupPassword"))
        {
            if (!options.IsSetup)
            {
                return Errors.InvalidBody("/setupPassword", "A setup login is accepted in setup mode only.");
            }
            if (!presence.IsOpen(now))
            {
                return Errors.Forbidden(ErrorCodes.PresenceRequired, "Press the box's button and try again within ten minutes.");
            }
            var ipKey = "login-ip:" + ip;
            if (limits.Count(ipKey, Limits.LockoutWindow, now) >= Limits.LoginFailuresPerIp)
            {
                return Errors.TooMany(ErrorCodes.LockedOut, "Too many failed logins from this address.", limits.RetryAfterSeconds(ipKey, Limits.LockoutWindow, now));
            }
            if (!Passwords.Verify(Fields.RequireString(body, "setupPassword"), options.SetupPasswordHash))
            {
                limits.Hit(ipKey, Limits.LockoutWindow, now);
                audit.Write(context, home.AssociationId, AuditEvents.LoginFailed, role: Roles.Setup, detail: ErrorCodes.BadPassword);
                return Errors.Unauthorized(ErrorCodes.BadPassword, "Wrong setup password.");
            }
            var setup = sessions.CreateSetup(context);
            audit.Write(context, home.AssociationId, AuditEvents.Login, role: Roles.Setup);
            return Wire.Ok(MeRoutes.Build(context, setup));
        }

        var deviceId = Fields.RequireString(body, "deviceId");
        var ipLock = "login-ip:" + ip;
        var deviceLock = "login-device:" + deviceId;
        if (limits.Count(ipLock, Limits.LockoutWindow, now) >= Limits.LoginFailuresPerIp)
        {
            return Errors.TooMany(ErrorCodes.LockedOut, "Too many failed logins from this address.", limits.RetryAfterSeconds(ipLock, Limits.LockoutWindow, now));
        }
        if (limits.Count(deviceLock, Limits.LockoutWindow, now) >= Limits.LoginFailuresPerDevice)
        {
            return Errors.TooMany(ErrorCodes.LockedOut, "Too many failed logins for this device.", limits.RetryAfterSeconds(deviceLock, Limits.LockoutWindow, now));
        }

        IResult Failed(string associationId, string code, int status, string message)
        {
            limits.Hit(ipLock, Limits.LockoutWindow, now);
            limits.Hit(deviceLock, Limits.LockoutWindow, now);
            audit.Write(context, associationId, AuditEvents.LoginFailed, deviceId, detail: code);
            return new ErrorResult(status, code, message);
        }

        var row = store.DeviceAnyTenant(deviceId);
        if (row is null)
        {
            return Failed(home.AssociationId, ErrorCodes.DeviceNotEnrolled, 403, "This device is not enrolled on this hub.");
        }
        var device = row.Device;
        var associationId = row.AssociationId;
        var nonce = Fields.RequireString(body, "nonce");
        if (!nonces.Consume(nonce, now))
        {
            return Failed(associationId, ErrorCodes.BadNonce, 401, "The nonce is unknown, used or expired.");
        }
        var unixTime = Fields.RequireInteger(body, "unixTime");
        if (Math.Abs(unixTime - now.ToUnixTimeSeconds()) > Limits.ClockSkew.TotalSeconds)
        {
            return Failed(associationId, ErrorCodes.StaleTime, 401, "unixTime is outside the window.");
        }
        var message = DeviceKeys.LoginMessage(nonce, options.PublicUrl, unixTime);
        if (!DeviceKeys.Verify(Devices.PublicKey(device), message, Fields.RequireString(body, "signature")))
        {
            return Failed(associationId, ErrorCodes.BadSignature, 401, "The signature does not verify against this device's key.");
        }
        if (Devices.IsRevoked(device))
        {
            audit.Write(context, associationId, AuditEvents.LoginFailed, deviceId, detail: ErrorCodes.DeviceRevoked);
            return Errors.Forbidden(ErrorCodes.DeviceRevoked, "This device has been revoked.");
        }
        var role = Devices.Role(device);
        if (role != Roles.Hub && !store.HasLiveSession(associationId, deviceId, now))
        {
            var password = Fields.String(body, "password");
            if (password is null)
            {
                return Errors.Unauthorized(ErrorCodes.PasswordRequired, role == Roles.Admin ? "Send the admin password." : "Send the staff password.");
            }
            var association = store.Association(associationId);
            var hash = role == Roles.Admin ? association?.AdminPasswordHash : association?.StaffPasswordHash;
            if (!Passwords.Verify(password, hash))
            {
                return Failed(associationId, ErrorCodes.BadPassword, 401, "Wrong password.");
            }
        }
        store.DeleteExpiredSessions(associationId, now);
        var session = sessions.Create(context, associationId, device);
        store.TouchDevice(associationId, deviceId, now);
        limits.Clear(deviceLock);
        audit.Write(context, associationId, AuditEvents.Login, deviceId, role: role);
        return Wire.Ok(MeRoutes.Build(context, session));
    }

    private static IResult Logout(HttpContext context, Sessions sessions, Audit audit)
    {
        var resolution = sessions.Resolve(context);
        if (resolution.Session is null)
        {
            return resolution.Unauthorized();
        }
        sessions.Delete(resolution.Session);
        sessions.Clear(context);
        audit.Write(context, resolution.Session.AssociationId, AuditEvents.Logout, resolution.Session.IsSetup ? null : resolution.Session.DeviceId, role: resolution.Session.Role);
        return Results.NoContent();
    }

    private static IResult Me(HttpContext context, Sessions sessions)
    {
        var resolution = sessions.Resolve(context);
        return Wire.Ok(MeRoutes.Build(context, resolution.Session));
    }

    // The body is optional: none, or {} — a code for a newcomer; {forDeviceId} — a code that lets
    // that enrolled staff device back in under its id (P5-10). The device is one of the caller's
    // association (else 404), not revoked (403 device_revoked) and of role staff, the role every
    // invitation gives (403 role_not_claimable).
    private static async Task<IResult> CreateInvitation(HttpContext context, Invitations invitations, Audit audit, SqliteStore store, OpenApiContract contract)
    {
        var (session, error) = Guard.StaffOrAdmin(context);
        if (error is not null)
        {
            return error;
        }
        var read = await Bodies.Json(context, optional: true);
        if (read.Error is not null)
        {
            return read.Error;
        }
        string? forDeviceId = null;
        if (read.Node is not null || context.Request.ContentLength > 0)
        {
            var failure = contract.Check("InvitationRequest", read.Node);
            if (failure is not null)
            {
                return Errors.InvalidBody(failure.Pointer, failure.Message);
            }
            forDeviceId = Fields.String((JsonObject)read.Node!, "forDeviceId");
        }
        if (forDeviceId is not null)
        {
            var named = store.Device(session!.AssociationId, forDeviceId);
            if (named is null)
            {
                return Errors.NotFound();
            }
            if (Devices.IsRevoked(named.Device))
            {
                return Errors.Forbidden(ErrorCodes.DeviceRevoked, "This device has been revoked.");
            }
            if (Devices.Role(named.Device) != Roles.Staff)
            {
                return Errors.Forbidden(ErrorCodes.RoleNotClaimable, "An invitation gives the staff role; this device has another.");
            }
        }
        var paused = invitations.PausedForSeconds();
        if (paused is not null)
        {
            return Errors.TooMany(ErrorCodes.InvitationsPaused, "Ten wrong codes in fifteen minutes; invitations are paused.", paused.Value);
        }
        // The caps on open codes (P5-02): six digits against five guesses a code is only as good
        // as the number of codes open at once.
        var capped = invitations.CappedForSeconds(session!.AssociationId, session.DeviceId);
        if (capped is not null)
        {
            // One row when the pause begins, with the device that hit the cap (P5-17); the
            // refusals that follow in the same pause add nothing to the audit.
            if (invitations.CapPauseBegins(session.DeviceId, capped.Value))
            {
                audit.Write(context, session.AssociationId, AuditEvents.InvitationsPaused, session.DeviceId, role: session.Role, detail: AuditEvents.OpenCodesAtTheCap);
            }
            return Errors.TooMany(ErrorCodes.InvitationsPaused, "Too many open invitation codes; use one, or wait for one to expire.", capped.Value);
        }
        var (code, expiresAt) = invitations.MintStaff(session.AssociationId, session.DeviceId, forDeviceId);
        // The row names both devices: the voucher in deviceId, the device it vouched for in detail.
        audit.Write(context, session.AssociationId, AuditEvents.InvitationMinted, session.DeviceId, role: Roles.Staff, detail: forDeviceId is null ? null : AuditEvents.ForDevice + forDeviceId);
        var invitation = new JsonObject { ["code"] = code, ["expiresAt"] = Timestamps.Wire(expiresAt), ["role"] = Roles.Staff };
        if (forDeviceId is not null)
        {
            invitation["forDeviceId"] = forDeviceId;
        }
        return Wire.Ok(invitation, 201);
    }
}

// The Me shape, with the hubs list in failover priority order: this hub, then its peers.
public static class MeRoutes
{
    public static JsonObject Build(HttpContext context, Session? session)
    {
        var services = context.RequestServices;
        var options = services.GetRequiredService<HubOptions>();
        var hub = services.GetRequiredService<HubIdentityInfo>();
        var app = services.GetRequiredService<AppInfo>();
        var store = services.GetRequiredService<SqliteStore>();

        var hubs = new JsonArray
        {
            new JsonObject { ["url"] = options.PublicUrl, ["role"] = options.Role, ["name"] = options.Name, ["hubId"] = hub.HubId },
        };
        var me = new JsonObject
        {
            ["authenticated"] = session is not null,
            ["hubId"] = hub.HubId,
            ["hubRole"] = options.Role,
            ["mode"] = options.Mode,
            ["appVersion"] = app.Version,
            ["hasRadio"] = services.GetRequiredService<Core.Radio.RadioSupervisor>().HasRadio,
            // The hub's own clock trust (P4-15): a client whose hub says ntp takes its clock from it.
            ["clockTrust"] = services.GetRequiredService<Core.Journal.HostClock>().ClockTrust,
        };
        if (session is not null)
        {
            if (!session.IsSetup)
            {
                me["role"] = session.Role;
                me["deviceId"] = session.DeviceId;
                me["deviceName"] = session.DeviceName;
            }
            me["associationId"] = session.AssociationId;
            me["sessionExpiresAt"] = Timestamps.Wire(session.ExpiresAt);
            foreach (var peer in store.Peers(session.AssociationId).OrderBy(p => Fields.RequireString(p, "pairedAt"), StringComparer.Ordinal))
            {
                hubs.Add(new JsonObject
                {
                    ["url"] = Fields.RequireString(peer, "url"),
                    ["role"] = Fields.RequireString(peer, "role"),
                    ["name"] = Fields.RequireString(peer, "name"),
                    ["hubId"] = Fields.RequireString(peer, "hubId"),
                });
            }
        }
        me["hubs"] = hubs;
        return me;
    }
}

// The box's presence window (a press on its button within the last ten minutes), read from the
// agent's status.json under the data directory (P4-09 writes it: {"presence": {"until": …}}).
public sealed class Presence
{
    private readonly string path;

    public Presence(HubOptions options)
    {
        path = Path.Combine(options.Data, "status.json");
    }

    public bool IsOpen(DateTimeOffset now)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        try
        {
            var status = Fields.ParseObject(File.ReadAllText(path));
            var until = status["presence"] is JsonObject presence ? Fields.String(presence, "until") : null;
            return until is not null && Timestamps.TryParse(until, out var at) && at > now;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
