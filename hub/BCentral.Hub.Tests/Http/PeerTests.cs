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
        // Under the box's own hubId (P5-02): the row its entries carry, not a second id.
        Assert.Equal(box.HubId, Fields.String(boxDevice, "deviceId"));
        // Device.sessions (P5-02): the box logged in once at pairing; the laptop holds one too.
        Assert.Equal(1, boxDevice["sessions"]!.GetValue<long>());
        Assert.Equal(1, devices.Select(d => (JsonObject)d!).Single(d => Fields.String(d, "deviceId") == remoteStaff.DeviceId)["sessions"]!.GetValue<long>());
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
        Assert.Equal(box.HubId, loginDevice);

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
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.PeerSyncFailed && (Fields.String((JsonObject)r!, "detail") ?? "").StartsWith("association ", StringComparison.Ordinal));
    }

    // P5-02: the identity document carries the association, and a box that holds a journal
    // refuses a peer of another one before it spends the code or sends anything of its own
    // (P4-12 let the pairing through and every round after it failed). A box without a journal
    // takes the peer's id instead (P5-15, AssociationAdoptionTests).
    [Fact]
    public async Task Pairing_two_hubs_of_different_associations_is_association_mismatch_and_nothing_is_spent()
    {
        var association = Ulids.New();
        using var internet = InternetHub(association);
        using var stranger = new HubFixture(HubOptions.RoleBox, associationId: Ulids.New(), name: "gvf") { PeerTarget = internet };
        _ = internet.NewClient();
        var identity = await HubClient.Json(await internet.NewClient().Get("/.well-known/bcentral-hub.json"));
        Assert.Equal(association, Fields.String(identity, "associationId"));
        var (code, _) = internet.Services.GetRequiredService<Invitations>().MintPairing(association, "gvf");

        var admin = stranger.NewClient();
        await admin.EnrollWithAdminPassword();
        // The stranger has been in use: one contact in its register.
        var contact = new JsonObject { ["id"] = Ulids.New(), ["label"] = "Hans", ["createdAt"] = "2026-12-09T10:00:00Z", ["createdOnDevice"] = admin.DeviceId, ["updatedAt"] = "2026-12-09T10:00:00Z" };
        Assert.Empty((await admin.Push(Fixtures.Envelope(admin.DeviceId!, [], [contact], [])))["rejected"]!.AsArray());
        stranger.ResetPeerRequests();
        var refused = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ErrorCodes.AssociationMismatch, await HubClient.Code(refused));
        // One call left the box — the identity document — and no enrolment was tried.
        Assert.Equal(1, stranger.PeerRequests);
        Assert.Empty(await HubClient.JsonArray(await admin.Get("/peers")));
        Assert.Empty(internet.Store.Peers(association));
        Assert.DoesNotContain(internet.Store.AllDevices(association), d => Fields.String(d.Device, "deviceId") == stranger.HubId);
        var open = Assert.Single(internet.Store.RecentInvitations(internet.Clock.Now), i => i.Role == Roles.Hub);
        Assert.False(open.Used);
        Assert.Equal(0, open.WrongGuesses);

        // The code is still good for the box it was minted for.
        using var box = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        var boxAdmin = box.NewClient();
        await boxAdmin.EnrollWithAdminPassword();
        Assert.Equal(HttpStatusCode.Created, (await boxAdmin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code })).StatusCode);
    }

    // P5-02: a box that pairs again — its peer row removed, a new code — is the device the
    // internet hub already holds, taken as it is; a revoked box is refused whatever its code.
    [Fact]
    public async Task A_box_pairs_again_as_the_same_device_and_a_revoked_box_does_not()
    {
        var association = Ulids.New();
        using var internet = InternetHub(association);
        using var box = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        _ = internet.NewClient();
        var invitations = internet.Services.GetRequiredService<Invitations>();
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var first = await HubClient.Json(await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = invitations.MintPairing(association, "gvf").Code }));
        var row = internet.Store.Device(association, box.HubId)!;

        // Removed on the box and on the internet hub's side, then paired again with a new code.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Delete("/peers/" + Fields.String(first, "id"))).StatusCode);
        internet.Store.DeletePeer(association, Fields.RequireString(Assert.Single(internet.Store.Peers(association)), "id"));
        var again = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = invitations.MintPairing(association, "gvf").Code });
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        // The same row, untouched: no second device, no key moved to previousKeys.
        Assert.Equal(Fields.Serialize(row.Device), Fields.Serialize(internet.Store.Device(association, box.HubId)!.Device));
        Assert.Single(internet.Store.AllDevices(association), d => Devices.Role(d.Device) == Roles.Hub && Fields.String(d.Device, "name") == "gvf");
        Assert.Equal(box.HubId, Fields.String(Assert.Single(internet.Store.Peers(association)), "hubId"));
        Assert.True(((JsonObject)(await HubClient.Json(again))["lastAttempt"]!)["ok"]!.GetValue<bool>());

        // Revoked on the internet hub: a new code does not let the box back in.
        var internetAdmin = internet.NewClient();
        await internetAdmin.EnrollWithAdminPassword("internet admin");
        // The association data came from the box at pairing; the admin password is unchanged.
        Assert.Equal(HttpStatusCode.OK, (await internetAdmin.Delete("/admin/devices/" + box.HubId)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Delete("/peers/" + Fields.String(await HubClient.Json(again), "id"))).StatusCode);
        var refused = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = invitations.MintPairing(association, "gvf").Code });
        // The box hears the peer's 403 as a refused code (the pairing route's one word for it).
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Empty(await HubClient.JsonArray(await admin.Get("/peers")));

        // A staff device cannot take an id with a pairing code's deviceId trick either way: an id
        // that is a device of another role is not claimable.
        var staffId = internetAdmin.DeviceId!;
        var impostor = internet.NewClient();
        var claim = await impostor.Post("/auth/enroll", new JsonObject { ["code"] = invitations.MintPairing(association, "evil").Code, ["deviceName"] = "evil", ["deviceId"] = staffId, ["publicKey"] = impostor.Jwk });
        Assert.Equal(HttpStatusCode.Forbidden, claim.StatusCode);
        Assert.Equal(ErrorCodes.RoleNotClaimable, await HubClient.Code(claim));
    }
}

