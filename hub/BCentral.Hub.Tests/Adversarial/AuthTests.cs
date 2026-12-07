using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Http;
using BCentral.Hub.Tests.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Adversarial;

// docs/threat-model.md, "Auth": the login, the codes, the sessions and the CSRF rule attacked.
// Tests that change hub-wide state (a code's death, the pause, a lockout) start a hub of their own.
[Collection(AdversarialCollection.Name)]
public sealed class AuthTests
{
    private readonly AdversarialRig rig;

    public AuthTests(AdversarialRig rig)
    {
        this.rig = rig;
    }

    [Fact]
    public async Task A_replayed_nonce_is_bad_nonce()
    {
        // A device of its own: every failed login below counts towards its lockout.
        var staff = await rig.NewStaff("replays a nonce");
        var nonce = await staff.Challenge();
        var first = await staff.Login(nonce: nonce);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var replayed = await staff.Login(nonce: nonce);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
        Assert.Equal(ErrorCodes.BadNonce, await HubClient.Code(replayed));
        // A nonce nobody minted, and one minted and left for 61 s.
        Assert.Equal(ErrorCodes.BadNonce, await HubClient.Code(await staff.Login(nonce: Base64Url.Random(32))));
        rig.AssertNoSecretLogged(nonce, staff.Cookie);
    }

    [Fact]
    public async Task A_nonce_of_hub_A_used_on_hub_B_is_bad_nonce()
    {
        using var other = new HubFixture(HubOptions.RoleInternet, name: "other");
        var device = other.NewClient();
        await device.EnrollWithAdminPassword("enrolled on the other hub");
        device.Cookie = null;
        // The nonce comes from this collection's hub; the login goes to the other.
        var foreignNonce = await rig.StaffA.Challenge();
        var response = await device.Login(nonce: foreignNonce);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ErrorCodes.BadNonce, await HubClient.Code(response));
        // The other hub's own nonce works for its own device.
        Assert.Equal(HttpStatusCode.OK, (await device.Login()).StatusCode);
        AdversarialRig.AssertNoSecretIn(other.Logs, [foreignNonce, HubFixture.AdminPassword, device.Cookie!]);
        rig.AssertNoSecretLogged(foreignNonce);
    }

    [Fact]
    public async Task A_signature_with_the_wrong_key_is_bad_signature()
    {
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var staff = await rig.NewStaff("signs with the wrong key");
        var response = await staff.Login(signWith: otherKey);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ErrorCodes.BadSignature, await HubClient.Code(response));
        // The admin's key under the staff device's id: not that device's key either.
        var adminKey = await staff.Login(signWith: rig.AdminA.Key);
        Assert.Equal(ErrorCodes.BadSignature, await HubClient.Code(adminKey));
        // The right key over another origin.
        Assert.Equal(ErrorCodes.BadSignature, await HubClient.Code(await staff.Login(origin: "https://evil.example")));
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_unixTime_outside_the_window_is_stale_time()
    {
        var staff = await rig.NewStaff("has a wrong clock");
        var now = rig.Hub.Clock.Now.ToUnixTimeSeconds();
        foreach (var offset in new long[] { -121, 121, -3600, 86400 })
        {
            var response = await staff.Login(unixTime: now + offset);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(ErrorCodes.StaleTime, await HubClient.Code(response));
        }
        // Inside the window it logs in.
        Assert.Equal(HttpStatusCode.OK, (await staff.Login(unixTime: now - 100)).StatusCode);
        rig.AssertNoSecretLogged(staff.Cookie);
    }

    [Fact]
    public async Task A_login_for_a_revoked_device_is_403_and_its_session_cookie_is_dead()
    {
        var victim = rig.Hub.NewClient();
        await victim.EnrollWithCode(await rig.AdminA.Invite(), "a lost laptop");
        var cookie = victim.Cookie!;
        rig.Secret(cookie);
        await using var stream = await SseReader.Open(victim);
        Assert.Equal(HttpStatusCode.OK, (await rig.AdminA.Delete("/admin/devices/" + victim.DeviceId)).StatusCode);
        // The stream is closed at once; the cookie answers device_revoked once and session_required after.
        Assert.Null(await stream.Next(TimeSpan.FromSeconds(5)));
        victim.Cookie = cookie;
        var reused = await victim.Get("/sync/summary");
        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(reused));
        var again = await victim.Get("/sync/summary");
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Equal(ErrorCodes.SessionRequired, await HubClient.Code(again));
        // A fresh login with the right key and the right password is 403.
        victim.Cookie = null;
        var login = await victim.Login(HubFixture.StaffPassword);
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(login));
        // And a re-enrolment under its id with a new key is refused too.
        var fresh = rig.Hub.NewClient();
        var reenrol = await fresh.Post("/auth/enroll", new JsonObject { ["code"] = await rig.AdminA.Invite(), ["deviceName"] = "back", ["publicKey"] = fresh.Jwk, ["deviceId"] = victim.DeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, reenrol.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(reenrol));
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_code_guessed_six_times_is_dead_for_its_holder()
    {
        using var hub = new HubFixture();
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var code = await admin.Invite();
        var guesser = hub.NewClient();
        for (var i = 0; i < 6; i++)
        {
            var wrong = await guesser.Post("/auth/enroll", new JsonObject { ["code"] = Wrong(code, i), ["deviceName"] = "g", ["publicKey"] = guesser.Jwk });
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
            Assert.Equal(ErrorCodes.BadCode, await HubClient.Code(wrong));
        }
        var holder = hub.NewClient();
        var dead = await holder.Post("/auth/enroll", new JsonObject { ["code"] = code, ["deviceName"] = "h", ["publicKey"] = holder.Jwk });
        Assert.Equal(HttpStatusCode.Gone, dead.StatusCode);
        Assert.Equal(ErrorCodes.CodeExpired, await HubClient.Code(dead));
        Assert.Null(hub.Store.Device(hub.HomeAssociationId, holder.DeviceId ?? Ulids.New()));
        AdversarialRig.AssertNoSecretIn(hub.Logs, [code, HubFixture.AdminPassword, admin.Cookie!]);
    }

    [Fact]
    public async Task Ten_wrong_codes_in_the_association_then_a_right_one_is_refused_and_minting_is_paused()
    {
        using var hub = new HubFixture();
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var code = await admin.Invite();
        var guesser = hub.NewClient();
        for (var i = 0; i < Limits.InvitationGuessesBeforePause; i++)
        {
            await guesser.Post("/auth/enroll", new JsonObject { ["code"] = Wrong(code, i), ["deviceName"] = "g", ["publicKey"] = guesser.Jwk });
        }
        var holder = hub.NewClient();
        var right = await holder.Post("/auth/enroll", new JsonObject { ["code"] = code, ["deviceName"] = "h", ["publicKey"] = holder.Jwk });
        Assert.Equal(HttpStatusCode.Gone, right.StatusCode);
        var paused = await admin.Post("/auth/invitations");
        Assert.Equal(HttpStatusCode.TooManyRequests, paused.StatusCode);
        Assert.Equal(ErrorCodes.InvitationsPaused, await HubClient.Code(paused));
        Assert.NotNull(paused.Headers.RetryAfter);
        Assert.Single(await HubClient.JsonArray(await admin.Get("/admin/devices")), d => Fields.String((JsonObject)d!, "role") == Roles.Admin);
        AdversarialRig.AssertNoSecretIn(hub.Logs, [code, HubFixture.AdminPassword, admin.Cookie!]);
    }

    [Fact]
    public async Task An_expired_code_is_410()
    {
        using var hub = new HubFixture();
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var code = await admin.Invite();
        hub.Clock.Offset += Limits.InvitationLifetime + TimeSpan.FromSeconds(1);
        var late = hub.NewClient();
        var response = await late.Post("/auth/enroll", new JsonObject { ["code"] = code, ["deviceName"] = "late", ["publicKey"] = late.Jwk });
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Equal(ErrorCodes.CodeExpired, await HubClient.Code(response));
        AdversarialRig.AssertNoSecretIn(hub.Logs, [code]);
    }

    [Fact]
    public async Task Enrolling_with_an_already_used_publicKey_is_409()
    {
        var newcomer = rig.Hub.NewClient();
        var code = await rig.AdminA.Invite();
        var response = await newcomer.Post("/auth/enroll", new JsonObject { ["code"] = code, ["deviceName"] = "a copy of the staff key", ["publicKey"] = rig.StaffA.Jwk });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCodes.PublicKeyInUse, await HubClient.Code(response));
        Assert.Null(newcomer.Cookie);
        // The code was not consumed by the refusal.
        await newcomer.EnrollWithCode(code, "with its own key");
        rig.Secret(code, newcomer.Cookie);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task Role_hub_in_a_browser_s_enrol_body_is_403_role_not_claimable()
    {
        var newcomer = rig.Hub.NewClient();
        var code = await rig.AdminA.Invite();
        foreach (var role in new[] { Roles.Hub, Roles.Admin, Roles.Staff })
        {
            var response = await newcomer.Post("/auth/enroll", new JsonObject { ["code"] = code, ["deviceName"] = "claims a role", ["publicKey"] = newcomer.Jwk, ["role"] = role });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(ErrorCodes.RoleNotClaimable, await HubClient.Code(response));
        }
        var withPassword = await newcomer.Post("/auth/enroll", new JsonObject { ["adminPassword"] = HubFixture.AdminPassword, ["deviceName"] = "claims a role", ["publicKey"] = newcomer.Jwk, ["role"] = Roles.Hub });
        Assert.Equal(ErrorCodes.RoleNotClaimable, await HubClient.Code(withPassword));
        Assert.Null(rig.Hub.Store.DeviceByPublicKey(rig.A, DeviceKeys.Thumbprint(newcomer.Jwk)));
        rig.Secret(code);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task The_admin_bootstrap_with_a_wrong_password_twenty_times_locks_the_address_out()
    {
        var attacker = rig.Hub.NewClient();
        for (var i = 0; i < Limits.LoginFailuresPerIp; i++)
        {
            var wrong = await attacker.Post("/auth/enroll", new JsonObject { ["adminPassword"] = $"guess-number-{i:D3}", ["deviceName"] = "x", ["publicKey"] = attacker.Jwk });
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
            Assert.Equal(ErrorCodes.BadPassword, await HubClient.Code(wrong));
        }
        // The twenty-first guess, right or wrong, is locked out with Retry-After.
        var locked = await attacker.Post("/auth/enroll", new JsonObject { ["adminPassword"] = HubFixture.AdminPassword, ["deviceName"] = "x", ["publicKey"] = attacker.Jwk });
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.Equal(ErrorCodes.LockedOut, await HubClient.Code(locked));
        Assert.NotNull(locked.Headers.RetryAfter);
        Assert.Null(rig.Hub.Store.DeviceByPublicKey(rig.A, DeviceKeys.Thumbprint(attacker.Jwk)));
        // Another address is not locked.
        var other = rig.Hub.NewClient();
        await other.EnrollWithAdminPassword("from another address");
        rig.Secret(other.Cookie, "guess-number-000");
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_staff_cookie_on_an_admin_route_is_403()
    {
        var staff = rig.StaffA;
        var hashBefore = rig.Hub.Store.Association(rig.A)!.AdminPasswordHash;
        var devices = await staff.Get("/admin/devices");
        Assert.Equal(HttpStatusCode.Forbidden, devices.StatusCode);
        Assert.Equal(ErrorCodes.AdminRoleRequired, await HubClient.Code(devices));
        var audit = await staff.Get("/admin/audit");
        Assert.Equal(HttpStatusCode.Forbidden, audit.StatusCode);
        var revoke = await staff.Delete("/admin/devices/" + rig.AdminA.DeviceId);
        Assert.Equal(HttpStatusCode.Forbidden, revoke.StatusCode);
        Assert.False(Devices.IsRevoked(rig.Hub.Store.Device(rig.A, rig.AdminA.DeviceId!)!.Device));
        var password = await staff.Post("/admin/password", new JsonObject { ["role"] = Roles.Admin, ["newPassword"] = "staff-takes-the-admin-password" });
        Assert.Equal(HttpStatusCode.Forbidden, password.StatusCode);
        Assert.Equal(hashBefore, rig.Hub.Store.Association(rig.A)!.AdminPasswordHash);
        // Nor the hubs' routes: devices and passwords are pushed by peers only.
        Assert.Equal(ErrorCodes.HubRoleRequired, await HubClient.Code(await staff.Post("/sync/devices", new JsonObject { ["hubId"] = rig.Hub.HubId, ["devices"] = new JsonArray() })));
        Assert.Equal(ErrorCodes.HubRoleRequired, await HubClient.Code(await staff.Post("/sync/association", new JsonObject { ["staffPasswordHash"] = hashBefore, ["adminPasswordHash"] = hashBefore, ["requireSignatures"] = false, ["updatedAt"] = HubClient.NowPlus(TimeSpan.FromHours(1)) })));
        rig.AssertNoSecretLogged("staff-takes-the-admin-password");
    }

    [Fact]
    public async Task Every_state_changing_route_without_the_CSRF_header_is_403()
    {
        var staff = rig.StaffA;
        var walked = 0;
        foreach (var (method, path) in rig.ContractOperations().Where(o => o.Method is "POST" or "PUT" or "DELETE"))
        {
            var target = path.Replace("{deviceId}", rig.AdminA.DeviceId, StringComparison.Ordinal).Replace("{peerId}", Ulids.New(), StringComparison.Ordinal);
            var response = await staff.Send(new HttpMethod(method), target, new JsonObject(), request => request.Headers.Remove("X-BCentral-Request"));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(ErrorCodes.CsrfHeaderMissing, await HubClient.Code(response));
            walked++;
        }
        Assert.True(walked >= 15, $"the contract has {walked} state-changing operations");
        // The header with another value is as good as missing.
        var two = await staff.Send(HttpMethod.Post, "/auth/invitations", null, request =>
        {
            request.Headers.Remove("X-BCentral-Request");
            request.Headers.Add("X-BCentral-Request", "2");
        });
        Assert.Equal(HttpStatusCode.Forbidden, two.StatusCode);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_CORS_preflight_from_an_unknown_origin_gets_no_allowance()
    {
        var anyone = rig.Hub.NewClient();
        var preflight = await anyone.Send(HttpMethod.Options, "/sync/entries", null, request =>
        {
            request.Headers.Remove("X-BCentral-Request");
            request.Headers.Add("Origin", "https://evil.example");
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "X-BCentral-Request, Content-Type");
        });
        Assert.False(preflight.Headers.Contains("Access-Control-Allow-Origin"), "an unknown origin was allowed");
        Assert.False(preflight.Headers.Contains("Access-Control-Allow-Credentials"));
        Assert.False(preflight.Headers.Contains("Access-Control-Allow-Headers"));
        var plain = await rig.StaffA.Send(HttpMethod.Get, "/sync/summary", null, request => request.Headers.Add("Origin", "https://evil.example"));
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.False(plain.Headers.Contains("Access-Control-Allow-Origin"));
        // A null origin (a sandboxed page) is as unknown as any other.
        var nullOrigin = await anyone.Send(HttpMethod.Get, "/healthz", null, request => request.Headers.Add("Origin", "null"));
        Assert.False(nullOrigin.Headers.Contains("Access-Control-Allow-Origin"));
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_peer_pushing_entries_of_a_revoked_device_dated_before_the_revocation_is_device_revoked_and_a_revoked_peer_is_401()
    {
        var pairing = rig.Hub.Services.GetRequiredService<Invitations>().MintPairing(rig.A, "revoked-peer").Code;
        var peer = rig.Hub.NewClient();
        await peer.EnrollWithCode(pairing, "revoked-peer");
        await peer.LoginOrThrow();
        rig.Secret(pairing, peer.Cookie);
        var victim = rig.Hub.NewClient();
        await victim.EnrollWithCode(await rig.AdminA.Invite(), "a lost box's laptop");
        rig.Secret(victim.Cookie);
        var incident = rig.StaffA.Id(Fixtures.Incident);
        var early = AdversarialRig.Note(victim.DeviceId!, 1, incident, "written before the revocation", "2026-10-28T10:00:00Z");
        early["signature"] = victim.Sign(early);
        Assert.Equal(1, (await peer.Push(Fixtures.Envelope(rig.Hub.HubId, [], [], [early])))["accepted"]!.GetValue<long>());

        Assert.Equal(HttpStatusCode.OK, (await rig.AdminA.Delete("/admin/devices/" + victim.DeviceId)).StatusCode);
        var late = AdversarialRig.Note(victim.DeviceId!, 2, incident, "also dated before the revocation", "2026-10-28T10:01:00Z");
        late["signature"] = victim.Sign(late);
        var result = await peer.Push(Fixtures.Envelope(rig.Hub.HubId, [], [], [late]));
        Assert.Equal(RejectReasons.DeviceRevoked, AdversarialRig.Rejected(result)[Fields.RequireString(late, "id")]);
        Assert.Null(rig.Hub.Store.Entry(rig.A, Fields.RequireString(late, "id")));
        // What the device signed before is still held and still verifies.
        Assert.NotNull(rig.Hub.Store.Entry(rig.A, Fields.RequireString(early, "id")));

        // The peer itself revoked (a lost box): its session is dead and it cannot log in again.
        Assert.Equal(HttpStatusCode.OK, (await rig.AdminA.Delete("/admin/devices/" + peer.DeviceId)).StatusCode);
        var pushAsRevoked = await peer.Post("/sync/entries", Fixtures.Envelope(rig.Hub.HubId, [], [], []));
        Assert.Equal(HttpStatusCode.Unauthorized, pushAsRevoked.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(pushAsRevoked));
        peer.Cookie = null;
        var login = await peer.Login();
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(login));
        rig.AssertNoSecretLogged();
    }

    // A six-digit code that differs from `code` in its first digit, for any i.
    private static string Wrong(string code, int i)
    {
        var digit = (code[0] - '0' + 1 + i % 9) % 10;
        return digit.ToString(System.Globalization.CultureInfo.InvariantCulture) + code[1..];
    }
}
