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
// box's key on the internet hub with the CLI's pairing code; both then list each other, and the
// box logs in there once to push the association's password hashes (P4-11).
public sealed class PeerTests
{
    private const string InternetUrl = "https://hub.bcentral.dk";

    // The internet hub's public origin is the url the box pairs with: the box signs it at login.
    private static HubFixture InternetHub(string association)
    {
        return new HubFixture(HubOptions.RoleInternet, associationId: association, name: "hub", extra: new Dictionary<string, string> { ["BCENTRAL_PUBLIC_URL"] = InternetUrl });
    }

    [Fact]
    public async Task A_box_pairs_with_the_internet_hub_and_both_announce_each_other()
    {
        var association = Ulids.New();
        using var internet = InternetHub(association);
        using var box = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        _ = internet.NewClient();

        // The internet hub's CLI: `bcentral box add gvf`.
        var (code, _) = internet.Services.GetRequiredService<Invitations>().MintPairing(association, "gvf");
        Assert.Matches("^[A-Z2-7]{16}$", code);

        // The association's passwords were set on the box (the wizard, POST /box/apply): the
        // internet hub was bootstrapped with other hashes and takes the box's at pairing.
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("box admin");
        var changed = await admin.Post("/admin/password", new JsonObject { ["role"] = Roles.Staff, ["newPassword"] = "stab-kaffe-lygte-9-nord" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        var boxHashes = box.Store.Association(association)!;
        Assert.NotEqual(boxHashes.StaffPasswordHash, internet.Store.Association(association)!.StaffPasswordHash);

        var paired = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
        Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
        var peer = await HubClient.Json(paired);
        Assert.Equal(internet.HubId, Fields.String(peer, "hubId"));
        Assert.Equal("hub", Fields.String(peer, "name"));
        Assert.Equal(HubOptions.RoleInternet, Fields.String(peer, "role"));
        Assert.Equal(InternetUrl, Fields.String(peer, "url"));
        Assert.False(peer["syncing"]!.GetValue<bool>());

        // The hashes were pushed in the same call: the peer row says so, and the internet hub now
        // holds the box's hashes, so the staff password typed at the table logs in there too.
        var attempt = (JsonObject)peer["lastAttempt"]!;
        Assert.True(attempt["ok"]!.GetValue<bool>(), Fields.Serialize(attempt));
        Assert.Equal(1, attempt["pushed"]!.GetValue<int>());
        Assert.NotNull(peer["lastSuccessAt"]);
        var internetHashes = internet.Store.Association(association)!;
        Assert.Equal(boxHashes.StaffPasswordHash, internetHashes.StaffPasswordHash);
        Assert.Equal(boxHashes.AdminPasswordHash, internetHashes.AdminPasswordHash);
        Assert.Equal(boxHashes.UpdatedAt, internetHashes.UpdatedAt);

        // The box lists the internet hub after itself.
        var me = await HubClient.Json(await admin.Get("/auth/me"));
        var hubs = me["hubs"]!.AsArray().Select(h => (JsonObject)h!).ToList();
        Assert.Equal(2, hubs.Count);
        Assert.Equal(box.HubId, Fields.String(hubs[0], "hubId"));
        Assert.Equal(internet.HubId, Fields.String(hubs[1], "hubId"));
        Assert.Equal(InternetUrl, Fields.String(hubs[1], "url"));
        var peers = await HubClient.JsonArray(await admin.Get("/peers"));
        Assert.Single(peers);

        // A staff device of the internet hub logs in with the password the box set.
        var internetAdmin = internet.NewClient();
        await internetAdmin.EnrollWithAdminPassword("internet admin");
        var remoteStaff = internet.NewClient();
        await remoteStaff.EnrollWithCode(await internetAdmin.Invite(), "a laptop at home");
        await remoteStaff.Post("/auth/logout");
        var wrong = await remoteStaff.Login(HubFixture.StaffPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(ErrorCodes.BadPassword, await HubClient.Code(wrong));
        var right = await remoteStaff.Login("stab-kaffe-lygte-9-nord");
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);

        // The internet hub holds the box as a device of role hub and as a peer under its name.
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
        // CORS now admits the box's name: a browser loaded from the box may call the internet hub.
        var cors = await internetAdmin.Send(HttpMethod.Get, "/healthz", null, request => request.Headers.Add("Origin", "https://gvf.box.bcentral.dk"));
        Assert.Equal("https://gvf.box.bcentral.dk", cors.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", cors.Headers.GetValues("Access-Control-Allow-Credentials").Single());

        // The box remembers the device it logs in as on the peer (P4-12's round).
        var loginDevice = box.Store.GetMeta(Peering.LoginDeviceKey(Fields.RequireString(peer, "id")));
        Assert.Equal(Fields.String(boxDevice, "deviceId"), loginDevice);

        // The box can log in there with its own key, no password (role hub).
        var asBox = internet.NewClient();
        asBox.Key.ImportParameters(DeviceKeys.FromPkcs8(box.Store.HubKey().Pkcs8PrivateKey).ExportParameters(true));
        asBox.DeviceId = loginDevice;
        var login = await asBox.LoginOrThrow();
        Assert.Equal(Roles.Hub, Fields.String(login, "role"));

        // Pairing twice is 409; a second use of the code, from another box, is 410 code_used;
        // sync-now on a box whose agent has not reported an uplink is 409 uplink_down (the round
        // itself is PeerSyncTests).
        var again = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(ErrorCodes.AlreadyPaired, await HubClient.Code(again));
        using var second = new HubFixture(HubOptions.RoleBox, associationId: association, name: "second") { PeerTarget = internet };
        var secondAdmin = second.NewClient();
        await secondAdmin.EnrollWithAdminPassword("second box admin");
        var reused = await secondAdmin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
        Assert.Equal(HttpStatusCode.Gone, reused.StatusCode);
        Assert.Equal(ErrorCodes.CodeUsed, await HubClient.Code(reused));
        Assert.Empty(await HubClient.JsonArray(await secondAdmin.Get("/peers")));
        var syncNow = await admin.Post($"/peers/{Fields.String(peer, "id")}/sync-now");
        Assert.Equal(HttpStatusCode.Conflict, syncNow.StatusCode);
        Assert.Equal(ErrorCodes.UplinkDown, await HubClient.Code(syncNow));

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
        using var internet = InternetHub(association);
        using var box = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        _ = internet.NewClient();
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();

        var wrong = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = "AAAAAAAAAAAAAAAA" });
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal(ErrorCodes.BadCode, await HubClient.Code(wrong));

        var staff = box.NewClient();
        await staff.EnrollWithCode(await admin.Invite());
        var notAdmin = await staff.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = "AAAAAAAAAAAAAAAA" });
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

    // P4-18: a pairing code is minted for one box name; a box of another name is told so, the code
    // is kept for the right box and counts as no wrong guess.
    [Fact]
    public async Task A_code_minted_for_another_box_name_is_name_mismatch_and_the_code_survives()
    {
        var association = Ulids.New();
        using var internet = InternetHub(association);
        using var wrongBox = new HubFixture(HubOptions.RoleBox, associationId: association, name: "second") { PeerTarget = internet };
        using var rightBox = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        _ = internet.NewClient();
        var (code, _) = internet.Services.GetRequiredService<Invitations>().MintPairing(association, "gvf");

        var wrongAdmin = wrongBox.NewClient();
        await wrongAdmin.EnrollWithAdminPassword();
        var refused = await wrongAdmin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(ErrorCodes.NameMismatch, await HubClient.Code(refused));
        Assert.Empty(await HubClient.JsonArray(await wrongAdmin.Get("/peers")));
        Assert.Empty(internet.Store.Peers(association));
        var internetAdmin = internet.NewClient();
        await internetAdmin.EnrollWithAdminPassword("internet admin");
        var audit = await HubClient.Json(await internetAdmin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.EnrolFailed && Fields.String((JsonObject)r!, "detail") == ErrorCodes.NameMismatch);

        // The right box pairs with the same code afterwards.
        var rightAdmin = rightBox.NewClient();
        await rightAdmin.EnrollWithAdminPassword();
        var paired = await rightAdmin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
        Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
        Assert.Equal("https://gvf.box.bcentral.dk", Fields.String(Assert.Single(internet.Store.Peers(association)), "url"));
    }

    // The pairing is kept when the hashes cannot be pushed: the peer row says why (P4-12's round
    // pushes them again). Here the box pairs with a url that is not the peer's public origin, so
    // the peer refuses the signed login.
    [Fact]
    public async Task A_failed_password_push_leaves_the_pairing_and_records_the_error()
    {
        var association = Ulids.New();
        using var internet = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "hub");
        using var box = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        _ = internet.NewClient();
        var (code, _) = internet.Services.GetRequiredService<Invitations>().MintPairing(association, "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var paired = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
        Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
        var peer = await HubClient.Json(paired);
        var attempt = (JsonObject)peer["lastAttempt"]!;
        Assert.False(attempt["ok"]!.GetValue<bool>());
        Assert.Equal(ErrorCodes.BadSignature, Fields.String(attempt, "error"));
        Assert.Null(peer["lastSuccessAt"]);
        Assert.Single(await HubClient.JsonArray(await admin.Get("/peers")));
        var audit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.PeerSyncFailed && (Fields.String((JsonObject)r!, "detail") ?? "").StartsWith("passwords ", StringComparison.Ordinal));
    }
}

// POST /sync/passwords on its own: who may push, the newest-wins rule, the logout of a changed role.
public sealed class PasswordSyncTests : IClassFixture<HubFixture>
{
    private readonly HubFixture hub;

    public PasswordSyncTests(HubFixture hub)
    {
        this.hub = hub;
    }

    private static JsonObject Hashes(string staff, string admin, string updatedAt)
    {
        return new JsonObject { ["staffPasswordHash"] = staff, ["adminPasswordHash"] = admin, ["updatedAt"] = updatedAt };
    }

    // A hub-role session: a pairing code redeemed by a client that then logs in by signature alone.
    private async Task<HubClient> HubSession()
    {
        var code = hub.Services.GetRequiredService<Invitations>().MintPairing(hub.HomeAssociationId, "sync").Code;
        var client = hub.NewClient();
        await client.EnrollWithCode(code, "sync");
        await client.LoginOrThrow();
        return client;
    }

    [Fact]
    public async Task Only_a_hub_session_pushes_and_the_shape_is_checked()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var staff = hub.NewClient();
        await staff.EnrollWithCode(await admin.Invite());
        var held = hub.Store.Association(hub.HomeAssociationId)!;
        var body = Hashes(Passwords.Hash("x-staff-123456", 1000), Passwords.Hash("x-admin-123456", 1000), HubClient.NowPlus(TimeSpan.FromHours(1)));

        var asStaff = await staff.Post("/sync/passwords", body);
        Assert.Equal(HttpStatusCode.Forbidden, asStaff.StatusCode);
        Assert.Equal(ErrorCodes.HubRoleRequired, await HubClient.Code(asStaff));
        var asAdmin = await admin.Post("/sync/passwords", body);
        Assert.Equal(HttpStatusCode.Forbidden, asAdmin.StatusCode);
        var anonymous = await hub.NewClient().Post("/sync/passwords", body);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(held.StaffPasswordHash, hub.Store.Association(hub.HomeAssociationId)!.StaffPasswordHash);

        var peer = await HubSession();
        var notAHash = await peer.Post("/sync/passwords", Hashes("plain-text-password", Fields.RequireString(body, "adminPasswordHash"), Fields.RequireString(body, "updatedAt")));
        Assert.Equal(HttpStatusCode.BadRequest, notAHash.StatusCode);
        var error = await HubClient.Json(notAHash);
        Assert.Equal(ErrorCodes.InvalidBody, Fields.String(error, "code"));
        Assert.Equal("/staffPasswordHash", Fields.String((JsonObject)error["details"]!, "pointer"));
        Assert.Equal(held.StaffPasswordHash, hub.Store.Association(hub.HomeAssociationId)!.StaffPasswordHash);
    }

    [Fact]
    public async Task The_newest_version_wins_and_a_changed_role_is_logged_out()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var staff = hub.NewClient();
        await staff.EnrollWithCode(await admin.Invite());
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/sync/summary")).StatusCode);
        var held = hub.Store.Association(hub.HomeAssociationId)!;
        var peer = await HubSession();

        // Older than what is held: ignored, 204, nothing changes, the staff session lives.
        var older = await peer.Post("/sync/passwords", Hashes(Passwords.Hash("old-staff-123456", 1000), Passwords.Hash("old-admin-123456", 1000), "2020-01-01T00:00:00.000Z"));
        Assert.Equal(HttpStatusCode.NoContent, older.StatusCode);
        Assert.Equal(held.StaffPasswordHash, hub.Store.Association(hub.HomeAssociationId)!.StaffPasswordHash);
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/sync/summary")).StatusCode);

        // Newer, with a new staff hash and the admin hash as held: taken, the staff role logged
        // out here and nobody else, the staff password now the new one.
        var newStaff = Passwords.Hash("new-staff-123456", 1000);
        var when = HubClient.NowPlus(TimeSpan.FromMinutes(1));
        var newer = await peer.Post("/sync/passwords", Hashes(newStaff, held.AdminPasswordHash!, when));
        Assert.Equal(HttpStatusCode.NoContent, newer.StatusCode);
        var now = hub.Store.Association(hub.HomeAssociationId)!;
        Assert.Equal(newStaff, now.StaffPasswordHash);
        Assert.Equal(held.AdminPasswordHash, now.AdminPasswordHash);
        Assert.Equal(Timestamps.Wire(Timestamps.Parse(when)), now.UpdatedAt);
        var loggedOut = await staff.Get("/sync/summary");
        Assert.Equal(HttpStatusCode.Unauthorized, loggedOut.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/sync/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await peer.Get("/sync/summary")).StatusCode);
        var wrong = await staff.Login(HubFixture.StaffPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(ErrorCodes.BadPassword, await HubClient.Code(wrong));
        Assert.Equal(HttpStatusCode.OK, (await staff.Login("new-staff-123456")).StatusCode);

        // The same version again is 204 and changes nothing (idempotent).
        var same = await peer.Post("/sync/passwords", Hashes(newStaff, held.AdminPasswordHash!, when));
        Assert.Equal(HttpStatusCode.NoContent, same.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/sync/summary")).StatusCode);

        var audit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.PasswordChanged && Fields.String((JsonObject)r!, "role") == Roles.Staff && (Fields.String((JsonObject)r!, "detail") ?? "").StartsWith("synced from peer", StringComparison.Ordinal));
    }
}
