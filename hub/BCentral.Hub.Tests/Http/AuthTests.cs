using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// Enrolment, login, sessions, invitations, revocation, lockout — each line of the task's list.
public sealed class AuthTests : IClassFixture<HubFixture>
{
    private readonly HubFixture hub;

    public AuthTests(HubFixture hub)
    {
        this.hub = hub;
    }

    [Fact]
    public async Task Invitation_then_enrol_gives_device_and_session_in_one_step_and_the_audit_names_the_voucher()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword("Thomas' laptop");
        var code = await admin.Invite();
        Assert.Matches("^[0-9]{6}$", code);

        var newcomer = hub.NewClient();
        var enrolled = await newcomer.EnrollWithCode(code, "Anne's iPad");
        Assert.Equal(Roles.Staff, Fields.String(enrolled, "role"));
        Assert.Equal(hub.HomeAssociationId, Fields.String(enrolled, "associationId"));
        Assert.NotNull(newcomer.Cookie);

        // Journaling the moment the code is accepted: the session works.
        var me = await HubClient.Json(await newcomer.Get("/auth/me"));
        Assert.True(me["authenticated"]!.GetValue<bool>());
        Assert.Equal(Roles.Staff, Fields.String(me, "role"));
        Assert.Equal("Anne's iPad", Fields.String(me, "deviceName"));
        Assert.Equal(newcomer.DeviceId, Fields.String(me, "deviceId"));

        var audit = await HubClient.Json(await admin.Get("/admin/audit"));
        var rows = audit["rows"]!.AsArray().Select(r => (JsonObject)r!).ToList();
        var enrolment = rows.First(r => Fields.String(r, "event") == AuditEvents.Enrolled && Fields.String(r, "deviceId") == newcomer.DeviceId);
        Assert.Equal(admin.DeviceId, Fields.String(enrolment, "voucherDeviceId"));
        Assert.Equal(Roles.Staff, Fields.String(enrolment, "role"));
        Assert.Equal(Devices.EnrolledBy.Invitation, Fields.String(enrolment, "detail"));

        // The device row names the voucher too.
        var devices = await HubClient.JsonArray(await admin.Get("/admin/devices"));
        var device = devices.Select(d => (JsonObject)d!).First(d => Fields.String(d, "deviceId") == newcomer.DeviceId);
        Assert.Equal(admin.DeviceId, Fields.String((JsonObject)device["enrolledBy"]!, "deviceId"));
        Assert.Equal(Devices.EnrolledBy.Invitation, Fields.String((JsonObject)device["enrolledBy"]!, "kind"));
        Assert.Equal(hub.HubId, Fields.String(device, "enrolledOnHub"));
        Assert.NotNull(Fields.String(device, "lastSeenAt"));
    }

    [Fact]
    public async Task Challenge_then_signed_login_gives_a_session_and_the_password_only_on_first_contact()
    {
        var device = hub.NewClient();
        await device.EnrollWithAdminPassword();
        var deviceId = device.DeviceId;
        device.Cookie = null;

        // The enrolment left a live session on the hub, so no password is asked.
        var me = await device.LoginOrThrow();
        Assert.True(me["authenticated"]!.GetValue<bool>());
        Assert.Equal(deviceId, Fields.String(me, "deviceId"));
        Assert.NotNull(device.Cookie);
        Assert.NotNull(Fields.String(me, "sessionExpiresAt"));

        // Logged out everywhere: the next login is first contact → password_required, then ok.
        hub.Store.DeleteSessionsForDevice(hub.HomeAssociationId, deviceId!);
        device.Cookie = null;
        var denied = await device.Login();
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(ErrorCodes.PasswordRequired, await HubClient.Code(denied));
        var wrong = await device.Login("not-the-password");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(ErrorCodes.BadPassword, await HubClient.Code(wrong));
        // An admin-enrolled device is an admin: its password is the admin one.
        var staffPassword = await device.Login(HubFixture.StaffPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, staffPassword.StatusCode);
        await device.LoginOrThrow(HubFixture.AdminPassword);
        Assert.NotNull(device.Cookie);
    }

    [Fact]
    public async Task Wrong_key_replayed_nonce_and_stale_time_are_401()
    {
        var device = hub.NewClient();
        await device.EnrollWithAdminPassword();
        device.Cookie = null;

        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var wrongKey = await device.Login(signWith: otherKey);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKey.StatusCode);
        Assert.Equal(ErrorCodes.BadSignature, await HubClient.Code(wrongKey));

        var wrongOrigin = await device.Login(origin: "https://evil.example");
        Assert.Equal(ErrorCodes.BadSignature, await HubClient.Code(wrongOrigin));

        var nonce = await device.Challenge();
        var first = await device.Login(nonce: nonce);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var replayed = await device.Login(nonce: nonce);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
        Assert.Equal(ErrorCodes.BadNonce, await HubClient.Code(replayed));

        var unknownNonce = await device.Login(nonce: Base64Url.Random(32));
        Assert.Equal(ErrorCodes.BadNonce, await HubClient.Code(unknownNonce));

        var stale = await device.Login(unixTime: hub.Clock.Now.ToUnixTimeSeconds() - 300);
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        Assert.Equal(ErrorCodes.StaleTime, await HubClient.Code(stale));

        // A nonce older than 60 s is gone.
        var old = await device.Challenge();
        hub.Clock.Offset += TimeSpan.FromSeconds(61);
        var expired = await device.Login(nonce: old);
        Assert.Equal(ErrorCodes.BadNonce, await HubClient.Code(expired));
    }

    [Fact]
    public async Task Login_without_enrolment_is_403_and_a_body_naming_a_role_is_refused()
    {
        var stranger = hub.NewClient();
        var response = await stranger.Login(deviceId: Fixtures.Device);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ErrorCodes.DeviceNotEnrolled, await HubClient.Code(response));

        var claim = await stranger.Post("/auth/enroll", new JsonObject
        {
            ["adminPassword"] = HubFixture.AdminPassword,
            ["deviceName"] = "x",
            ["publicKey"] = stranger.Jwk,
            ["role"] = Roles.Hub,
        });
        Assert.Equal(HttpStatusCode.Forbidden, claim.StatusCode);
        Assert.Equal(ErrorCodes.RoleNotClaimable, await HubClient.Code(claim));

        var wrongPassword = await stranger.Post("/auth/enroll", new JsonObject
        {
            ["adminPassword"] = "not-the-admin-password",
            ["deviceName"] = "x",
            ["publicKey"] = stranger.Jwk,
        });
        Assert.Equal(HttpStatusCode.Forbidden, wrongPassword.StatusCode);
        Assert.Equal(ErrorCodes.BadPassword, await HubClient.Code(wrongPassword));

        var both = await stranger.Post("/auth/enroll", new JsonObject
        {
            ["adminPassword"] = HubFixture.AdminPassword,
            ["code"] = "123456",
            ["deviceName"] = "x",
            ["publicKey"] = stranger.Jwk,
        });
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.Equal(ErrorCodes.InvalidBody, await HubClient.Code(both));
    }

    [Fact]
    public async Task A_used_code_is_410_and_a_key_in_use_is_409()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var code = await admin.Invite();
        var first = hub.NewClient();
        await first.EnrollWithCode(code);

        var second = hub.NewClient();
        var used = await second.Post("/auth/enroll", new JsonObject { ["code"] = code, ["deviceName"] = "y", ["publicKey"] = second.Jwk });
        Assert.Equal(HttpStatusCode.Gone, used.StatusCode);
        Assert.Equal(ErrorCodes.CodeUsed, await HubClient.Code(used));

        var again = await second.Post("/auth/enroll", new JsonObject { ["code"] = await admin.Invite(), ["deviceName"] = "z", ["publicKey"] = first.Jwk });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(ErrorCodes.PublicKeyInUse, await HubClient.Code(again));
    }

    [Fact]
    public async Task An_expired_code_is_410()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var code = await admin.Invite();
        hub.Clock.Offset += TimeSpan.FromMinutes(6);
        var late = hub.NewClient();
        var response = await late.Post("/auth/enroll", new JsonObject { ["code"] = code, ["deviceName"] = "late", ["publicKey"] = late.Jwk });
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Equal(ErrorCodes.CodeExpired, await HubClient.Code(response));
    }

    [Fact]
    public async Task Logout_ends_the_session_and_clears_the_cookie()
    {
        var device = hub.NewClient();
        await device.EnrollWithAdminPassword();
        var cookie = device.Cookie;
        var response = await device.Post("/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cleared = response.Headers.GetValues("Set-Cookie").First(v => v.StartsWith(Sessions.CookieName + "=", StringComparison.Ordinal));
        Assert.Contains("expires=", cleared, StringComparison.OrdinalIgnoreCase);
        device.Cookie = cookie;
        var after = await device.Get("/sync/summary");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Equal(ErrorCodes.SessionRequired, await HubClient.Code(after));
    }

    [Fact]
    public async Task The_cookie_is_Host_prefixed_HttpOnly_Secure_SameSite_Strict()
    {
        var device = hub.NewClient();
        var response = await device.Post("/auth/enroll", new JsonObject { ["adminPassword"] = HubFixture.AdminPassword, ["deviceName"] = "c", ["publicKey"] = device.Jwk });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").Single();
        Assert.StartsWith("__Host-bcentral=", cookie, StringComparison.Ordinal);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", cookie, StringComparison.OrdinalIgnoreCase);
        // The cookie carries the tenant and a token; the store holds the token's hash only.
        var value = cookie.Split(';')[0]["__Host-bcentral=".Length..];
        Assert.Equal(hub.HomeAssociationId, value[..value.IndexOf('.')]);
    }

    [Fact]
    public async Task A_revoked_device_gets_401_on_its_next_call_and_cannot_log_in()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var victim = hub.NewClient();
        await victim.EnrollWithCode(await admin.Invite(), "lost laptop");
        Assert.Equal(HttpStatusCode.OK, (await victim.Get("/sync/summary")).StatusCode);

        var revoke = await admin.Delete("/admin/devices/" + victim.DeviceId);
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        var revoked = await HubClient.Json(revoke);
        Assert.True(revoked["revoked"]!.GetValue<bool>());
        Assert.NotNull(Fields.String(revoked, "revokedAt"));

        var next = await victim.Get("/sync/summary");
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(next));

        victim.Cookie = null;
        var login = await victim.Login(HubFixture.StaffPassword);
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(login));

        // Revocation is sticky in the synced shape and 404 for another tenant's id.
        var other = await admin.Delete("/admin/devices/" + Fixtures.Device);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        var audit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.DeviceRevoked && Fields.String((JsonObject)r!, "deviceId") == victim.DeviceId);
    }

    [Fact]
    public async Task Lockout_after_five_failed_logins_with_Retry_After()
    {
        var device = hub.NewClient();
        await device.EnrollWithAdminPassword();
        device.Cookie = null;
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        for (var i = 0; i < Limits.LoginFailuresPerDevice; i++)
        {
            var failed = await device.Login(signWith: otherKey);
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }
        var locked = await device.Login();
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.Equal(ErrorCodes.LockedOut, await HubClient.Code(locked));
        Assert.NotNull(locked.Headers.RetryAfter);
        Assert.True(locked.Headers.RetryAfter!.Delta!.Value.TotalSeconds >= 1);
        var body = await HubClient.Json(locked);
        Assert.True(((JsonObject)body["details"]!)["retryAfterSeconds"]!.GetValue<long>() >= 1);
    }

    [Fact]
    public async Task Missing_CSRF_header_is_403_on_every_state_changing_route()
    {
        var device = hub.NewClient();
        await device.EnrollWithAdminPassword();
        foreach (var path in new[] { "/auth/invitations", "/sync/entries", "/auth/logout", "/admin/password", "/peers/pair", "/radio/send", "/box/reboot" })
        {
            var response = await device.Send(HttpMethod.Post, path, new JsonObject(), request => request.Headers.Remove("X-BCentral-Request"));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(ErrorCodes.CsrfHeaderMissing, await HubClient.Code(response));
        }
        var header2 = await device.Send(HttpMethod.Post, "/auth/invitations", null, request =>
        {
            request.Headers.Remove("X-BCentral-Request");
            request.Headers.Add("X-BCentral-Request", "2");
        });
        Assert.Equal(HttpStatusCode.Forbidden, header2.StatusCode);
    }

    [Fact]
    public async Task Changing_a_password_logs_that_role_out_and_the_new_password_works()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var staff = hub.NewClient();
        await staff.EnrollWithCode(await admin.Invite());
        var otherStaff = hub.NewClient();
        await otherStaff.EnrollWithCode(await admin.Invite());

        var tooShort = await admin.Post("/admin/password", new JsonObject { ["role"] = Roles.Staff, ["newPassword"] = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        var staffMay = await staff.Post("/admin/password", new JsonObject { ["role"] = Roles.Staff, ["newPassword"] = "a-new-staff-password-1" });
        Assert.Equal(HttpStatusCode.Forbidden, staffMay.StatusCode);
        Assert.Equal(ErrorCodes.AdminRoleRequired, await HubClient.Code(staffMay));

        var changed = await admin.Post("/admin/password", new JsonObject { ["role"] = Roles.Staff, ["newPassword"] = "a-new-staff-password-1" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await staff.Get("/sync/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await otherStaff.Get("/sync/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/sync/summary")).StatusCode);

        staff.Cookie = null;
        Assert.Equal(ErrorCodes.PasswordRequired, await HubClient.Code(await staff.Login()));
        Assert.Equal(ErrorCodes.BadPassword, await HubClient.Code(await staff.Login(HubFixture.StaffPassword)));
        await staff.LoginOrThrow("a-new-staff-password-1");

        // Back, so the other tests of this fixture keep their password.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Post("/admin/password", new JsonObject { ["role"] = Roles.Staff, ["newPassword"] = HubFixture.StaffPassword })).StatusCode);
    }

    [Fact]
    public async Task Me_without_a_session_is_the_public_fields_only()
    {
        var anyone = hub.NewClient();
        var me = await HubClient.Json(await anyone.Get("/auth/me"));
        Assert.False(me["authenticated"]!.GetValue<bool>());
        Assert.Null(me["role"]);
        Assert.Null(me["associationId"]);
        Assert.Equal(hub.HubId, Fields.String(me, "hubId"));
        Assert.Equal(HubOptions.ModeOperational, Fields.String(me, "mode"));
        Assert.Equal("0.4.0-test", Fields.String(me, "appVersion"));
        var hubs = me["hubs"]!.AsArray();
        Assert.Single(hubs);
        Assert.Equal(HubFixture.PublicUrl, Fields.String((JsonObject)hubs[0]!, "url"));
    }

    [Fact]
    public async Task Admin_routes_need_the_admin_role_and_invitations_need_staff_or_admin()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var staff = hub.NewClient();
        await staff.EnrollWithCode(await admin.Invite());

        var devices = await staff.Get("/admin/devices");
        Assert.Equal(HttpStatusCode.Forbidden, devices.StatusCode);
        Assert.Equal(ErrorCodes.AdminRoleRequired, await HubClient.Code(devices));
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Get("/admin/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hub.NewClient().Get("/admin/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await staff.Post("/auth/invitations")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hub.NewClient().Post("/auth/invitations")).StatusCode);
    }

    [Fact]
    public async Task Audit_rows_exist_for_every_auth_event_and_page()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var code = await admin.Invite();
        var staff = hub.NewClient();
        await staff.EnrollWithCode(code);
        staff.Cookie = null;
        await staff.LoginOrThrow();
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await staff.Login(signWith: otherKey);
        await staff.LoginOrThrow();
        await staff.Post("/auth/logout");
        await hub.NewClient().Post("/auth/enroll", new JsonObject { ["code"] = "000000", ["deviceName"] = "x", ["publicKey"] = hub.NewClient().Jwk });

        var page = await HubClient.Json(await admin.Get("/admin/audit?limit=3"));
        Assert.Equal(3, page["rows"]!.AsArray().Count);
        Assert.NotNull(Fields.String(page, "next"));
        var all = new List<JsonObject>();
        string? before = null;
        do
        {
            var next = await HubClient.Json(await admin.Get("/admin/audit?limit=5" + (before is null ? "" : "&before=" + before)));
            all.AddRange(next["rows"]!.AsArray().Select(r => (JsonObject)r!));
            before = Fields.String(next, "next");
        }
        while (before is not null);
        var events = all.Select(r => Fields.String(r, "event")).ToHashSet();
        Assert.Superset(new HashSet<string?> { AuditEvents.Enrolled, AuditEvents.InvitationMinted, AuditEvents.Login, AuditEvents.LoginFailed, AuditEvents.Logout, AuditEvents.EnrolFailed }, events);
        // Newest first, every row with an ip, nothing secret in a detail.
        Assert.Equal(all.Select(r => Fields.RequireString(r, "id")).OrderByDescending(id => id, StringComparer.Ordinal), all.Select(r => Fields.RequireString(r, "id")));
        Assert.All(all, r => Assert.NotNull(Fields.String(r, "ip")));
        Assert.DoesNotContain(all, r => (Fields.String(r, "detail") ?? "").Contains(code, StringComparison.Ordinal));
    }
}

// Tests that change the whole hub's state (the invitation pause) get a hub of their own.
public sealed class InvitationGuessTests
{
    [Fact]
    public async Task The_sixth_wrong_guess_kills_the_code()
    {
        using var hub = new HubFixture();
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var code = await admin.Invite();
        var guesser = hub.NewClient();
        for (var i = 0; i < Limits.InvitationWrongGuessesAllowed; i++)
        {
            var wrong = await guesser.Post("/auth/enroll", new JsonObject { ["code"] = WrongCode(code, i), ["deviceName"] = "g", ["publicKey"] = guesser.Jwk });
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
            Assert.Equal(ErrorCodes.BadCode, await HubClient.Code(wrong));
        }
        // Five wrong guesses: the code still works for someone who has it — checked on a copy
        // of the state by a sixth guess below, so first the sixth guess.
        var sixth = await guesser.Post("/auth/enroll", new JsonObject { ["code"] = WrongCode(code, 5), ["deviceName"] = "g", ["publicKey"] = guesser.Jwk });
        Assert.Equal(HttpStatusCode.Forbidden, sixth.StatusCode);
        var holder = hub.NewClient();
        var dead = await holder.Post("/auth/enroll", new JsonObject { ["code"] = code, ["deviceName"] = "h", ["publicKey"] = holder.Jwk });
        Assert.Equal(HttpStatusCode.Gone, dead.StatusCode);
        Assert.Equal(ErrorCodes.CodeExpired, await HubClient.Code(dead));
        // A fresh code is unaffected and minting is not paused (six guesses, not ten).
        var fresh = await admin.Invite();
        await hub.NewClient().EnrollWithCode(fresh);
    }

    [Fact]
    public async Task Five_wrong_guesses_leave_the_code_alive()
    {
        using var hub = new HubFixture();
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var code = await admin.Invite();
        var guesser = hub.NewClient();
        for (var i = 0; i < Limits.InvitationWrongGuessesAllowed; i++)
        {
            await guesser.Post("/auth/enroll", new JsonObject { ["code"] = WrongCode(code, i), ["deviceName"] = "g", ["publicKey"] = guesser.Jwk });
        }
        await hub.NewClient().EnrollWithCode(code);
    }

    [Fact]
    public async Task Ten_wrong_guesses_kill_every_open_code_and_pause_minting_with_Retry_After()
    {
        using var hub = new HubFixture();
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var codeA = await admin.Invite();
        var codeB = await admin.Invite();
        var guesser = hub.NewClient();
        for (var i = 0; i < Limits.InvitationGuessesBeforePause; i++)
        {
            await guesser.Post("/auth/enroll", new JsonObject { ["code"] = WrongCode(codeA, i), ["deviceName"] = "g", ["publicKey"] = guesser.Jwk });
        }
        foreach (var code in new[] { codeA, codeB })
        {
            var holder = hub.NewClient();
            var dead = await holder.Post("/auth/enroll", new JsonObject { ["code"] = code, ["deviceName"] = "h", ["publicKey"] = holder.Jwk });
            Assert.Equal(HttpStatusCode.Gone, dead.StatusCode);
        }
        var paused = await admin.Post("/auth/invitations");
        Assert.Equal(HttpStatusCode.TooManyRequests, paused.StatusCode);
        Assert.Equal(ErrorCodes.InvitationsPaused, await HubClient.Code(paused));
        Assert.NotNull(paused.Headers.RetryAfter);
        Assert.InRange(paused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, Limits.InvitationPause.TotalSeconds);
        var audit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.InvitationsPaused);

        // Fifteen minutes later minting resumes.
        hub.Clock.Offset += Limits.InvitationPause + TimeSpan.FromSeconds(1);
        Assert.Equal(HttpStatusCode.Created, (await admin.Post("/auth/invitations")).StatusCode);
    }

    // A six-digit code that differs from `code` in its first digit, for any i.
    private static string WrongCode(string code, int i)
    {
        var digit = (code[0] - '0' + 1 + i % 9) % 10;
        return digit.ToString(System.Globalization.CultureInfo.InvariantCulture) + code[1..];
    }
}
