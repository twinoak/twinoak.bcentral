using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
using BCentral.Hub.Peers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// Pairing a box with an internet hub, both in process: the box's POST /peers/pair enrols the
// box's key on the internet hub with the CLI's pairing code; both then list each other.
public sealed class PeerTests
{
    [Fact]
    public async Task A_box_pairs_with_the_internet_hub_and_both_announce_each_other()
    {
        var association = Ulids.New();
        using var internet = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "hub");
        using var box = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        _ = internet.NewClient();

        // The internet hub's CLI: `bcentral box add gvf`.
        var (code, _) = internet.Services.GetRequiredService<Invitations>().MintPairing(association, "gvf");
        Assert.Matches("^[A-Z2-7]{16}$", code);

        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("box admin");
        var paired = await admin.Post("/peers/pair", new JsonObject { ["url"] = "https://hub.bcentral.dk", ["code"] = code });
        Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
        var peer = await HubClient.Json(paired);
        Assert.Equal(internet.HubId, Fields.String(peer, "hubId"));
        Assert.Equal("hub", Fields.String(peer, "name"));
        Assert.Equal(HubOptions.RoleInternet, Fields.String(peer, "role"));
        Assert.Equal("https://hub.bcentral.dk", Fields.String(peer, "url"));
        Assert.False(peer["syncing"]!.GetValue<bool>());
        Assert.Null(peer["lastAttempt"]);

        // The box lists the internet hub after itself.
        var me = await HubClient.Json(await admin.Get("/auth/me"));
        var hubs = me["hubs"]!.AsArray().Select(h => (JsonObject)h!).ToList();
        Assert.Equal(2, hubs.Count);
        Assert.Equal(box.HubId, Fields.String(hubs[0], "hubId"));
        Assert.Equal(internet.HubId, Fields.String(hubs[1], "hubId"));
        Assert.Equal("https://hub.bcentral.dk", Fields.String(hubs[1], "url"));
        var peers = await HubClient.JsonArray(await admin.Get("/peers"));
        Assert.Single(peers);

        // The internet hub holds the box as a device of role hub and as a peer under its name.
        var internetAdmin = internet.NewClient();
        await internetAdmin.EnrollWithAdminPassword("internet admin");
        var devices = await HubClient.JsonArray(await internetAdmin.Get("/admin/devices"));
        var boxDevice = devices.Select(d => (JsonObject)d!).Single(d => Fields.String(d, "role") == Roles.Hub && Fields.String(d, "name") == "gvf");
        Assert.Equal(Devices.EnrolledBy.Pairing, Fields.String((JsonObject)boxDevice["enrolledBy"]!, "kind"));
        var internetPeers = await HubClient.JsonArray(await internetAdmin.Get("/peers"));
        var boxPeer = (JsonObject)Assert.Single(internetPeers)!;
        Assert.Equal("https://gvf.box.bcentral.dk", Fields.String(boxPeer, "url"));
        Assert.Equal(HubOptions.RoleBox, Fields.String(boxPeer, "role"));
        Assert.Equal(Fields.String(boxDevice, "deviceId"), Fields.String(boxPeer, "hubId"));
        Assert.True(internet.Services.GetRequiredService<PeerDirectory>().IsAllowedOrigin("https://gvf.box.bcentral.dk"));
        var internetMe = await HubClient.Json(await internetAdmin.Get("/auth/me"));
        Assert.Equal("https://gvf.box.bcentral.dk", Fields.String((JsonObject)internetMe["hubs"]![1]!, "url"));

        // The box remembers the device it logs in as on the peer (P4-12's round).
        var loginDevice = box.Store.GetMeta(Peering.LoginDeviceKey(Fields.RequireString(peer, "id")));
        Assert.Equal(Fields.String(boxDevice, "deviceId"), loginDevice);

        // The box can log in there with its own key, no password (role hub).
        var asBox = internet.NewClient();
        asBox.Key.ImportParameters(DeviceKeys.FromPkcs8(box.Store.HubKey().Pkcs8PrivateKey).ExportParameters(true));
        asBox.DeviceId = loginDevice;
        var login = await asBox.LoginOrThrow();
        Assert.Equal(Roles.Hub, Fields.String(login, "role"));

        // Pairing twice is 409; a used code is 410 on a fresh box; sync-now is not built yet.
        var again = await admin.Post("/peers/pair", new JsonObject { ["url"] = "https://hub.bcentral.dk", ["code"] = code });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(ErrorCodes.AlreadyPaired, await HubClient.Code(again));
        var syncNow = await admin.Post($"/peers/{Fields.String(peer, "id")}/sync-now");
        Assert.Equal(HttpStatusCode.NotImplemented, syncNow.StatusCode);

        // Audit on both sides; removal on the box.
        var boxAudit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Contains(boxAudit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.PeerPaired);
        var internetAudit = await HubClient.Json(await internetAdmin.Get("/admin/audit?limit=50"));
        Assert.Contains(internetAudit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.PeerPaired);
        var removed = await admin.Delete("/peers/" + Fields.String(peer, "id"));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Empty(await HubClient.JsonArray(await admin.Get("/peers")));
    }

    [Fact]
    public async Task Pairing_with_a_wrong_code_or_an_unreachable_peer_fails_cleanly()
    {
        var association = Ulids.New();
        using var internet = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "hub");
        using var box = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        _ = internet.NewClient();
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();

        var wrong = await admin.Post("/peers/pair", new JsonObject { ["url"] = "https://hub.bcentral.dk", ["code"] = "AAAAAAAAAAAAAAAA" });
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal(ErrorCodes.BadCode, await HubClient.Code(wrong));

        var staff = box.NewClient();
        await staff.EnrollWithCode(await admin.Invite());
        var notAdmin = await staff.Post("/peers/pair", new JsonObject { ["url"] = "https://hub.bcentral.dk", ["code"] = "AAAAAAAAAAAAAAAA" });
        Assert.Equal(HttpStatusCode.Forbidden, notAdmin.StatusCode);
        Assert.Equal(ErrorCodes.AdminRoleRequired, await HubClient.Code(notAdmin));

        var http = await admin.Post("/peers/pair", new JsonObject { ["url"] = "http://hub.bcentral.dk", ["code"] = "AAAAAAAAAAAAAAAA" });
        Assert.Equal(HttpStatusCode.BadRequest, http.StatusCode);

        using var alone = new HubFixture(HubOptions.RoleBox, associationId: association, name: "solo");
        var soloAdmin = alone.NewClient();
        await soloAdmin.EnrollWithAdminPassword();
        var unreachable = await soloAdmin.Post("/peers/pair", new JsonObject { ["url"] = "https://127.0.0.1:19", ["code"] = "AAAAAAAAAAAAAAAA" });
        Assert.Equal(HttpStatusCode.BadGateway, unreachable.StatusCode);
        Assert.Equal(ErrorCodes.PeerUnreachable, await HubClient.Code(unreachable));
    }
}
