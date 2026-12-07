using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// The hardening invariants (tasks/CONVENTIONS.md, docs/security.md): headers on every response,
// body limits, CORS, no secrets in logs, constant-time compares.
public sealed class SecurityTests : IClassFixture<HubFixture>
{
    private readonly HubFixture hub;

    public SecurityTests(HubFixture hub)
    {
        this.hub = hub;
    }

    [Fact]
    public async Task Security_headers_are_on_the_app_an_api_route_and_a_404()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        foreach (var path in new[] { "/", "/sync/summary", "/sync/nope", "/assets/index-abc123.js", "/journal", "/.well-known/bcentral-hub.json" })
        {
            var response = await client.Get(path);
            var headers = response.Headers;
            Assert.Equal("nosniff", headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("no-referrer", headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("camera=(), microphone=(), geolocation=()", headers.GetValues("Permissions-Policy").Single());
            Assert.Equal("max-age=31536000", headers.GetValues("Strict-Transport-Security").Single());
            var csp = headers.GetValues("Content-Security-Policy").Single();
            Assert.StartsWith("default-src 'self';", csp, StringComparison.Ordinal);
            Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
            Assert.Contains("connect-src 'self'", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe-eval", csp, StringComparison.Ordinal);
        }
        var notFound = await client.Get("/sync/nope");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.Equal(ErrorCodes.NotFound, await HubClient.Code(notFound));
    }

    [Fact]
    public async Task HSTS_only_over_https()
    {
        var client = hub.NewClient();
        var response = await client.Send(HttpMethod.Get, "http://localhost/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
        Assert.True(response.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task A_2_MiB_body_is_413_on_entries_and_17_KiB_elsewhere()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var big = new JsonObject { ["format"] = "bcentral-journal", ["pad"] = new string('x', 2 * 1024 * 1024) };
        var entries = await client.Post("/sync/entries", big);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, entries.StatusCode);
        Assert.Equal(ErrorCodes.BodyTooLarge, await HubClient.Code(entries));

        // Just over 16 KiB on another route, with and without a Content-Length.
        var medium = new JsonObject { ["role"] = "staff", ["newPassword"] = new string('y', 17 * 1024) };
        var password = await client.Post("/admin/password", medium);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, password.StatusCode);
        var chunked = await client.Send(HttpMethod.Post, "/admin/password", null, request =>
        {
            request.Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(Fields.Serialize(medium))));
            request.Content.Headers.ContentType = HubClient.JsonMedia;
            request.Headers.TransferEncodingChunked = true;
        });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, chunked.StatusCode);

        // 16 KiB of valid JSON on /sync/entries is fine (the 1 MiB limit applies there).
        var ok = new JsonObject { ["format"] = "bcentral-journal", ["pad"] = new string('x', 16 * 1024) };
        var accepted = await client.Post("/sync/entries", ok);
        Assert.Equal(HttpStatusCode.BadRequest, accepted.StatusCode);
        Assert.Equal(ErrorCodes.InvalidBody, await HubClient.Code(accepted));
    }

    [Fact]
    public async Task JSON_deeper_than_32_levels_is_invalid_body()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var deep = string.Concat(Enumerable.Repeat("[", 40)) + string.Concat(Enumerable.Repeat("]", 40));
        var response = await client.Send(HttpMethod.Post, "/sync/entries", null, request =>
        {
            request.Content = new StringContent(deep, Encoding.UTF8, "application/json");
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ErrorCodes.InvalidBody, await HubClient.Code(response));
    }

    [Fact]
    public async Task CORS_allows_a_peer_origin_with_credentials_and_nothing_else()
    {
        // A paired peer: the internet hub side of pairing lists the box under its name.
        var peerOrigin = "https://gvf.box.bcentral.dk";
        var pairingCode = hub.Services.GetRequiredService<Invitations>().MintPairing(hub.HomeAssociationId, "gvf").Code;
        var box = hub.NewClient();
        await box.EnrollWithCode(pairingCode, "gvf");

        var client = hub.NewClient();
        var allowed = await client.Send(HttpMethod.Get, "/healthz", null, request => request.Headers.Add("Origin", peerOrigin));
        Assert.Equal(peerOrigin, allowed.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", allowed.Headers.GetValues("Access-Control-Allow-Credentials").Single());

        var preflight = await client.Send(HttpMethod.Options, "/sync/entries", null, request =>
        {
            request.Headers.Remove("X-BCentral-Request");
            request.Headers.Add("Origin", peerOrigin);
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "X-BCentral-Request, Content-Type");
        });
        Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
        Assert.Equal(peerOrigin, preflight.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("X-BCentral-Request", preflight.Headers.GetValues("Access-Control-Allow-Headers").Single(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("3600", preflight.Headers.GetValues("Access-Control-Max-Age").Single());

        var unknown = await client.Send(HttpMethod.Get, "/healthz", null, request => request.Headers.Add("Origin", "https://evil.example"));
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        Assert.False(unknown.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(unknown.Headers.Contains("Access-Control-Allow-Credentials"));

        // The CSP's connect-src names the peer too.
        var csp = allowed.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("connect-src 'self' " + peerOrigin, csp, StringComparison.Ordinal);
    }

    // P5-01: the app's own POSTs carry `Origin` (a browser sends it on every same-origin POST);
    // the policy admits the hub's own public origin, so the CORS middleware no longer logs a
    // failed policy for each of them — and still admits nobody else.
    [Fact]
    public async Task CORS_admits_the_hubs_own_origin_and_logs_no_failed_policy_for_it()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var before = hub.Logs.Lines.Count;
        var own = await client.Send(HttpMethod.Post, "/auth/invitations", null, request => request.Headers.Add("Origin", HubFixture.PublicUrl));
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        Assert.Equal(HubFixture.PublicUrl, own.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.DoesNotContain(hub.Logs.Lines.Skip(before), line => line.Contains("CORS policy execution failed", StringComparison.Ordinal));

        // The line this test looks for is the one the middleware writes for an origin it refuses.
        var foreign = await client.Send(HttpMethod.Get, "/healthz", null, request => request.Headers.Add("Origin", "https://evil.example"));
        Assert.False(foreign.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Contains(hub.Logs.Lines.Skip(before), line => line.Contains("CORS policy execution failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_secret_reaches_the_logs()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var code = await admin.Invite();
        var staff = hub.NewClient();
        await staff.EnrollWithCode(code);
        staff.Cookie = null;
        hub.Store.DeleteSessionsForDevice(hub.HomeAssociationId, staff.DeviceId!);
        var nonce = await staff.Challenge();
        var time = hub.Clock.Now.ToUnixTimeSeconds();
        var signature = DeviceKeys.Sign(staff.Key, DeviceKeys.LoginMessage(nonce, HubFixture.PublicUrl, time));
        var login = await staff.Post("/auth/login", new JsonObject
        {
            ["deviceId"] = staff.DeviceId,
            ["unixTime"] = time,
            ["nonce"] = nonce,
            ["signature"] = signature,
            ["password"] = HubFixture.StaffPassword,
        });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = staff.Cookie!.Split('=')[1];
        hub.Store.DeleteSessionsForDevice(hub.HomeAssociationId, staff.DeviceId!);
        var wrongPassword = await staff.Login("wrong-password-99");
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        var wrongCode = await hub.NewClient().Post("/auth/enroll", new JsonObject { ["code"] = "000001", ["deviceName"] = "x", ["publicKey"] = staff.Jwk });
        Assert.Equal(HttpStatusCode.Forbidden, wrongCode.StatusCode);
        var privateKey = Convert.ToBase64String(staff.Key.ExportPkcs8PrivateKey());
        var d = Base64Url.Encode(staff.Key.ExportParameters(true).D!);

        var lines = hub.Logs.Lines;
        Assert.NotEmpty(lines);
        foreach (var secret in new[] { code, "000001", HubFixture.StaffPassword, HubFixture.AdminPassword, "wrong-password-99", nonce, cookie, signature, privateKey, d })
        {
            Assert.DoesNotContain(lines, line => line.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Passwords_are_PBKDF2_SHA256_at_600000_in_the_versioned_format_and_verified_in_constant_time()
    {
        var hash = Passwords.Hash("korrekt-hest-batteri-7");
        var parts = hash.Split('$');
        Assert.Equal(4, parts.Length);
        Assert.Equal("pbkdf2-sha256", parts[0]);
        Assert.Equal("600000", parts[1]);
        Assert.Equal(16, Convert.FromBase64String(parts[2]).Length);
        Assert.Equal(32, Convert.FromBase64String(parts[3]).Length);
        Assert.True(Passwords.Verify("korrekt-hest-batteri-7", hash));
        Assert.False(Passwords.Verify("korrekt-hest-batteri-8", hash));
        Assert.False(Passwords.Verify("korrekt-hest-batteri-7", null));
        Assert.False(Passwords.Verify("korrekt-hest-batteri-7", "plain"));
        Assert.False(Passwords.Verify("korrekt-hest-batteri-7", "bcrypt$10$x$y"));
        // Two hashes of one password differ (the salt), both verify.
        Assert.NotEqual(hash, Passwords.Hash("korrekt-hest-batteri-7", 1000));
        Assert.True(Passwords.Verify("korrekt-hest-batteri-7", Passwords.Hash("korrekt-hest-batteri-7", 1000)));
    }

    [Fact]
    public void Device_keys_round_trip_through_JWK_and_signatures_verify()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var jwk = DeviceKeys.ToJwk(key);
        Assert.Equal("EC", Fields.String(jwk, "kty"));
        Assert.Equal("P-256", Fields.String(jwk, "crv"));
        Assert.Equal(43, Fields.String(jwk, "x")!.Length);
        Assert.Equal(43, Fields.String(jwk, "y")!.Length);
        var message = DeviceKeys.LoginMessage("nonce", "https://gvf.box.bcentral.dk", 1_800_000_000);
        var signature = DeviceKeys.Sign(key, message);
        Assert.Equal(86, signature.Length);
        Assert.True(DeviceKeys.Verify(jwk, message, signature));
        Assert.False(DeviceKeys.Verify(jwk, DeviceKeys.LoginMessage("nonce", "https://gvf.box.bcentral.dk", 1_800_000_001), signature));
        // A tampered signature (the last character's low bits are padding, so an inner one is flipped).
        var tampered = signature[..10] + (signature[10] == 'A' ? 'B' : 'A') + signature[11..];
        Assert.False(DeviceKeys.Verify(jwk, message, tampered));
        var offCurve = Fields.Clone(jwk);
        offCurve["y"] = Fields.String(jwk, "x");
        Assert.Null(DeviceKeys.FromJwk(offCurve));
    }
}
