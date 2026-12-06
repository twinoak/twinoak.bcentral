using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// Serving the app, discovery, and setup mode.
public sealed class AppTests : IClassFixture<HubFixture>
{
    private readonly HubFixture hub;

    public AppTests(HubFixture hub)
    {
        this.hub = hub;
    }

    [Fact]
    public async Task Index_html_is_served_at_the_root_with_the_mode_tag_and_as_the_SPA_fallback()
    {
        var client = hub.NewClient();
        foreach (var path in new[] { "/", "/journal", "/settings/box", "/index.html" })
        {
            var response = await client.Get(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal("no-cache", response.Headers.CacheControl!.ToString());
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("<meta name=\"bcentral-mode\" content=\"operational\" />", html, StringComparison.Ordinal);
            Assert.Contains("<div id=\"app\">", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Hashed_assets_are_immutable_and_other_files_are_not_cached()
    {
        var client = hub.NewClient();
        var asset = await client.Get("/assets/index-abc123.js");
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal("public, max-age=31536000, immutable", asset.Headers.CacheControl!.ToString());
        var sw = await client.Get("/sw.js");
        Assert.Equal(HttpStatusCode.OK, sw.StatusCode);
        Assert.Equal("no-cache", sw.Headers.CacheControl!.ToString());
        var manifest = await client.Get("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        // A missing file and an API-looking path are 404 JSON, never the entry page.
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get("/assets/missing.js")).StatusCode);
        var api = await client.Get("/sync/nothing");
        Assert.Equal(HttpStatusCode.NotFound, api.StatusCode);
        Assert.Equal("application/json", api.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task The_real_app_build_is_served_when_it_exists()
    {
        var dist = Path.Combine(Path.GetDirectoryName(Fixtures.ContractDirectory)!, "app", "dist");
        if (!File.Exists(Path.Combine(dist, "index.html")))
        {
            // No build in this checkout (CI builds the app before the hub tests); the fixture
            // build above is what the other tests use.
            return;
        }
        using var real = new HubFixture(HubOptions.RoleInternet, appDirectory: dist);
        var response = await real.NewClient().Get("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<title>BCentral</title>", html, StringComparison.Ordinal);
        Assert.Contains("bcentral-mode", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Discovery_routes_are_public()
    {
        var client = hub.NewClient();
        var health = await HubClient.Json(await client.Get("/healthz"));
        Assert.True(health["ok"]!.GetValue<bool>());
        var version = await HubClient.Json(await client.Get("/version"));
        Assert.Equal("1.0.0", Fields.String(version, "contractVersion"));
        Assert.Equal("0.4.0-test", Fields.String(version, "appVersion"));
        Assert.Null(version["imageVersion"]);
        var identity = await HubClient.Json(await client.Get("/.well-known/bcentral-hub.json"));
        Assert.Equal(hub.HubId, Fields.String(identity, "hubId"));
        Assert.Equal("hub", Fields.String(identity, "name"));
        Assert.Equal(HubOptions.RoleInternet, Fields.String(identity, "hubRole"));
        Assert.Equal("bcentral.dk", Fields.String(identity, "domain"));
        var key = (JsonObject)identity["publicKey"]!;
        Assert.Equal("P-256", Fields.String(key, "crv"));
        // The same key across a restart: it is in the store.
        Assert.Equal(Fields.Serialize(key), Fields.Serialize(DeviceKeys.ToJwk(DeviceKeys.FromPkcs8(hub.Store.HubKey().Pkcs8PrivateKey))));
    }
}

// A box in setup mode: the portal routes only, the setup cookie, presence.
public sealed class SetupModeTests
{
    [Fact]
    public async Task Setup_mode_serves_the_portal_and_auth_and_box_routes_and_503s_the_rest()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var client = box.NewClient();
        var root = await client.Get("/");
        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
        Assert.Contains("content=\"setup\"", await root.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.Get("/assets/index-abc123.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get("/sw.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get("/manifest.webmanifest")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.Get("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.Get("/.well-known/bcentral-hub.json")).StatusCode);
        var me = await HubClient.Json(await client.Get("/auth/me"));
        Assert.Equal(HubOptions.ModeSetup, Fields.String(me, "mode"));
        Assert.Equal(HubOptions.RoleBox, Fields.String(me, "hubRole"));
        foreach (var path in new[] { "/sync/summary", "/events", "/peers", "/admin/devices", "/radio/state" })
        {
            var response = await client.Get(path);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(ErrorCodes.SetupMode, await HubClient.Code(response));
        }
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.Post("/sync/entries", new JsonObject())).StatusCode);
        // Box routes answer: a session is required first.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.Get("/box/status")).StatusCode);
    }

    [Fact]
    public async Task Setup_login_needs_the_presence_window_and_sets_the_setup_cookie()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var client = box.NewClient();
        var closed = await client.Post("/auth/login", new JsonObject { ["setupPassword"] = HubFixture.SetupPassword });
        Assert.Equal(HttpStatusCode.Forbidden, closed.StatusCode);
        Assert.Equal(ErrorCodes.PresenceRequired, await HubClient.Code(closed));

        // The agent's status.json says the button was pressed (P4-09 writes it).
        File.WriteAllText(Path.Combine(box.DataDirectory, "status.json"), Fields.Serialize(new JsonObject
        {
            ["mode"] = "setup",
            ["presence"] = new JsonObject { ["open"] = true, ["until"] = Timestamps.Wire(box.Clock.Now.AddMinutes(10)) },
        }));
        var wrong = await client.Post("/auth/login", new JsonObject { ["setupPassword"] = "not-the-setup-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(ErrorCodes.BadPassword, await HubClient.Code(wrong));
        var login = await client.Post("/auth/login", new JsonObject { ["setupPassword"] = HubFixture.SetupPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").Single();
        Assert.StartsWith("bcentral_setup=", cookie, StringComparison.Ordinal);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);
        var me = await HubClient.Json(await client.Get("/auth/me"));
        Assert.True(me["authenticated"]!.GetValue<bool>());
        Assert.Null(me["role"]);
        Assert.Equal(box.HomeAssociationId, Fields.String(me, "associationId"));

        // The setup session reaches the box routes (the wizard polls the presence window) and
        // nothing else.
        var status = await client.Get("/box/status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        var presence = (JsonObject)(await HubClient.Json(status))["presence"]!;
        Assert.True(presence["open"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.Get("/sync/summary")).StatusCode);

        // The setup session is no enrolment proof (P4-18): the wizard enrols nobody. The first
        // device comes in with the admin password, here as everywhere, and is an admin.
        var noProof = await client.Post("/auth/enroll", new JsonObject { ["deviceName"] = "wizard iPad", ["publicKey"] = client.Jwk });
        Assert.Equal(HttpStatusCode.BadRequest, noProof.StatusCode);
        Assert.Equal(ErrorCodes.InvalidBody, await HubClient.Code(noProof));
        Assert.DoesNotContain(box.Store.AllDevices(box.HomeAssociationId), d => Fields.String(d.Device, "name") == "wizard iPad");
        var first = box.NewClient();
        var enrolled = await first.EnrollWithAdminPassword("first iPad");
        Assert.Equal(Roles.Admin, Fields.String(enrolled, "role"));
        var devices = box.Store.AllDevices(box.HomeAssociationId);
        var device = devices.Single(d => Fields.String(d.Device, "name") == "first iPad");
        Assert.Equal(Devices.EnrolledBy.Admin, Fields.String((JsonObject)device.Device["enrolledBy"]!, "kind"));
    }

    [Fact]
    public async Task A_setup_login_outside_setup_mode_is_refused_and_the_setup_cookie_is_ignored_in_operation()
    {
        using var hub = new HubFixture();
        var client = hub.NewClient();
        var response = await client.Post("/auth/login", new JsonObject { ["setupPassword"] = HubFixture.SetupPassword });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        client.Cookie = "bcentral_setup=anything";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.Get("/sync/summary")).StatusCode);
    }
}
