using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Tests.Http;
using Xunit;

namespace BCentral.Hub.Tests.Adversarial;

// docs/threat-model.md, "Headers and cookies": every response of a walk over the contract's route
// table carries P4-03's headers; the cookie's flags; HSTS over HTTPS only; the CSP without
// unsafe-inline or unsafe-eval.
[Collection(AdversarialCollection.Name)]
public sealed class HeadersAndCookiesTests
{
    private readonly AdversarialRig rig;

    public HeadersAndCookiesTests(AdversarialRig rig)
    {
        this.rig = rig;
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response, string what)
    {
        var headers = response.Headers;
        Assert.True(headers.Contains("X-Content-Type-Options"), $"{what}: no X-Content-Type-Options");
        Assert.Equal("nosniff", headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("camera=(), microphone=(), geolocation=()", headers.GetValues("Permissions-Policy").Single());
        Assert.Equal("same-origin", headers.GetValues("Cross-Origin-Opener-Policy").Single());
        var csp = headers.GetValues("Content-Security-Policy").Single();
        Assert.StartsWith("default-src 'self';", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("object-src 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("base-uri 'self'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-eval", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("*", csp, StringComparison.Ordinal);
        // The fixture's origin is https: HSTS is on every response.
        Assert.Equal("max-age=31536000", headers.GetValues("Strict-Transport-Security").Single());
    }

    [Fact]
    public async Task Every_response_of_a_route_table_walk_carries_the_security_headers()
    {
        // A staff device of its own (the walk logs it out), and nobody.
        var staff = rig.Hub.NewClient();
        await staff.EnrollWithCode(await rig.AdminA.Invite(), "walks the routes");
        rig.Secret(staff.Cookie);
        var nobody = rig.Hub.NewClient();
        var walked = 0;
        foreach (var client in new[] { staff, nobody })
        {
            foreach (var (method, path) in rig.ContractOperations())
            {
                var target = path.Replace("{deviceId}", Ulids.New(), StringComparison.Ordinal).Replace("{peerId}", Ulids.New(), StringComparison.Ordinal);
                if (path == "/events")
                {
                    // The stream: its headers go out with the first bytes; read them and let go.
                    using var stream = await client.Send(HttpMethod.Get, target, null, null, HttpCompletionOption.ResponseHeadersRead);
                    AssertSecurityHeaders(stream, $"{method} {path}");
                }
                else
                {
                    using var response = await client.Send(new HttpMethod(method), target, method == "GET" ? null : new JsonObject());
                    AssertSecurityHeaders(response, $"{method} {path} → {(int)response.StatusCode}");
                }
                walked++;
            }
        }
        Assert.True(walked >= 80, $"{walked} responses walked");
        // And the routes outside the contract: the app's entry, an asset, the fallback, a 404, the
        // served document, a 405.
        foreach (var path in new[] { "/", "/index.html", "/assets/index-abc123.js", "/journal", "/sync/nope", "/openapi.json", "/manifest.webmanifest" })
        {
            using var response = await nobody.Get(path);
            AssertSecurityHeaders(response, $"GET {path} → {(int)response.StatusCode}");
        }
        using var wrongMethod = await nobody.Send(HttpMethod.Put, "/healthz", new JsonObject());
        AssertSecurityHeaders(wrongMethod, "PUT /healthz");
        using var options = await nobody.Send(HttpMethod.Options, "/sync/summary", null, request => request.Headers.Remove("X-BCentral-Request"));
        AssertSecurityHeaders(options, "OPTIONS /sync/summary");
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task The_cookie_is_Host_bcentral_with_HttpOnly_Secure_SameSite_Strict()
    {
        var device = rig.Hub.NewClient();
        var enrolled = await device.Post("/auth/enroll", new JsonObject { ["code"] = await rig.AdminA.Invite(), ["deviceName"] = "cookie", ["publicKey"] = device.Jwk });
        Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
        device.DeviceId = Fields.String(await HubClient.Json(enrolled), "deviceId");
        AssertCookie(enrolled.Headers.GetValues("Set-Cookie").Single());
        rig.Secret(device.Cookie);
        // The login sets it the same way; the logout clears it with the same flags and no value.
        device.Cookie = null;
        var login = await device.Login();
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        AssertCookie(login.Headers.GetValues("Set-Cookie").Single());
        rig.Secret(device.Cookie);
        var logout = await device.Post("/auth/logout");
        var cleared = logout.Headers.GetValues("Set-Cookie").Single();
        Assert.StartsWith("__Host-bcentral=;", cleared, StringComparison.Ordinal);
        Assert.Contains("httponly", cleared, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cleared, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cleared, StringComparison.OrdinalIgnoreCase);
        // No other response sets a cookie: a failed login, a refusal, a page.
        var stranger = rig.Hub.NewClient();
        foreach (var response in new[]
        {
            await stranger.Login(deviceId: Ulids.New()),
            await stranger.Get("/sync/summary"),
            await stranger.Get("/"),
            await stranger.Post("/auth/enroll", new JsonObject { ["code"] = "000000", ["deviceName"] = "x", ["publicKey"] = stranger.Jwk }),
        })
        {
            Assert.False(response.Headers.Contains("Set-Cookie"), $"{response.RequestMessage?.RequestUri} set a cookie");
        }
        rig.AssertNoSecretLogged();
    }

    private static void AssertCookie(string setCookie)
    {
        Assert.StartsWith("__Host-bcentral=", setCookie, StringComparison.Ordinal);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", setCookie, StringComparison.OrdinalIgnoreCase);
        // No other cookie name is ever set (the setup cookie belongs to setup mode).
        Assert.DoesNotContain(Sessions.SetupCookieName, setCookie, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HSTS_is_present_over_HTTPS_and_absent_over_HTTP()
    {
        var anyone = rig.Hub.NewClient();
        var https = await anyone.Get("/healthz");
        Assert.Equal("max-age=31536000", https.Headers.GetValues("Strict-Transport-Security").Single());
        var http = await anyone.Send(HttpMethod.Get, "http://localhost/healthz");
        Assert.Equal(HttpStatusCode.OK, http.StatusCode);
        Assert.False(http.Headers.Contains("Strict-Transport-Security"), "HSTS over plain HTTP would be ignored by browsers and is wrong to send");
        // The other headers are there over HTTP too.
        Assert.True(http.Headers.Contains("Content-Security-Policy"));
        Assert.Equal("nosniff", http.Headers.GetValues("X-Content-Type-Options").Single());
        // A box in setup mode (plain HTTP by design) sends no HSTS either.
        using var setup = new HubFixture(BCentral.Hub.Http.HubOptions.RoleBox, BCentral.Hub.Http.HubOptions.ModeSetup, name: "gvf", extra: new Dictionary<string, string> { ["BCENTRAL_PUBLIC_URL"] = "http://192.168.4.1" });
        var wizard = setup.NewClient();
        var portal = await wizard.Send(HttpMethod.Get, "http://192.168.4.1/healthz");
        Assert.Equal(HttpStatusCode.OK, portal.StatusCode);
        Assert.False(portal.Headers.Contains("Strict-Transport-Security"));
        rig.AssertNoSecretLogged();
    }

    // The setup portal (P5-23): a box in setup mode is plain HTTP on http://192.168.4.1, and it
    // serves the wizard under the very policy an operational hub serves — no hub named in
    // connect-src, because a box that is not set up has no peer. On the page, on what the gate
    // lets through, on what it answers 503 or 404 to.
    [Fact]
    public async Task A_box_in_setup_mode_serves_the_same_policy_with_no_hub_named()
    {
        using var setup = new HubFixture(BCentral.Hub.Http.HubOptions.RoleBox, BCentral.Hub.Http.HubOptions.ModeSetup, name: "gvf", extra: new Dictionary<string, string> { ["BCENTRAL_PUBLIC_URL"] = "http://192.168.4.1" });
        var wizard = setup.NewClient();
        var expected = BCentral.Hub.Http.SecurityHeaders.Csp([]);
        Assert.Contains("connect-src 'self';", expected, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", expected, StringComparison.Ordinal);
        foreach (var path in new[] { "/", "/healthz", "/box/presence", "/auth/me", "/sync/summary", "/sw.js", "/assets/index-abc123.js" })
        {
            var response = await wizard.Send(HttpMethod.Get, "http://192.168.4.1" + path);
            Assert.Equal(expected, response.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
            Assert.False(response.Headers.Contains("Strict-Transport-Security"), path);
        }
    }

    [Fact]
    public async Task The_CSP_contains_neither_unsafe_inline_nor_unsafe_eval()
    {
        var anyone = rig.Hub.NewClient();
        foreach (var path in new[] { "/", "/journal", "/assets/index-abc123.js", "/auth/me", "/sync/summary" })
        {
            var response = await anyone.Get(path);
            var csp = response.Headers.GetValues("Content-Security-Policy").Single();
            Assert.DoesNotContain("unsafe", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("data:", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("blob:", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("http:", csp, StringComparison.Ordinal);
            // Every source is 'self' or a paired hub's https origin.
            foreach (var directive in csp.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = directive.Split(' ');
                foreach (var source in parts.Skip(1))
                {
                    Assert.True(source is "'self'" or "'none'" || source.StartsWith("https://", StringComparison.Ordinal), $"{directive}: {source}");
                }
            }
        }
        rig.AssertNoSecretLogged();
    }
}
