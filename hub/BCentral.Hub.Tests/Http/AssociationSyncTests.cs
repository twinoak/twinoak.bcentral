using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
using BCentral.Hub.Sync;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// POST /sync/association on its own (P4-11's POST /sync/passwords, with requireSignatures and an
// answer since P5-02): who may push, the newest-wins rule, the logout of a changed role, the
// answer that carries the receiver's version back, and the flag that travels with the hashes.
public sealed class AssociationSyncTests : IClassFixture<HubFixture>
{
    private readonly HubFixture hub;

    public AssociationSyncTests(HubFixture hub)
    {
        this.hub = hub;
    }

    private static JsonObject Data(string staff, string admin, string updatedAt, bool requireSignatures = true)
    {
        return new JsonObject { ["staffPasswordHash"] = staff, ["adminPasswordHash"] = admin, ["requireSignatures"] = requireSignatures, ["updatedAt"] = updatedAt };
    }

    // A hub-role session: a pairing code redeemed by a client that then logs in by signature alone.
    private static async Task<HubClient> HubSession(HubFixture on, string name)
    {
        var code = on.Services.GetRequiredService<Invitations>().MintPairing(on.HomeAssociationId, name).Code;
        var client = on.NewClient();
        await client.EnrollWithCode(code, name);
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
        var body = Data(Passwords.Hash("x-staff-123456", 1000), Passwords.Hash("x-admin-123456", 1000), HubClient.NowPlus(TimeSpan.FromHours(1)));

        var asStaff = await staff.Post("/sync/association", body);
        Assert.Equal(HttpStatusCode.Forbidden, asStaff.StatusCode);
        Assert.Equal(ErrorCodes.HubRoleRequired, await HubClient.Code(asStaff));
        var asAdmin = await admin.Post("/sync/association", body);
        Assert.Equal(HttpStatusCode.Forbidden, asAdmin.StatusCode);
        var anonymous = await hub.NewClient().Post("/sync/association", body);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(held.StaffPasswordHash, hub.Store.Association(hub.HomeAssociationId)!.StaffPasswordHash);

        var peer = await HubSession(hub, "shape");
        var notAHash = await peer.Post("/sync/association", Data("plain-text-password", Fields.RequireString(body, "adminPasswordHash"), Fields.RequireString(body, "updatedAt")));
        Assert.Equal(HttpStatusCode.BadRequest, notAHash.StatusCode);
        var error = await HubClient.Json(notAHash);
        Assert.Equal(ErrorCodes.InvalidBody, Fields.String(error, "code"));
        Assert.Equal("/staffPasswordHash", Fields.String((JsonObject)error["details"]!, "pointer"));
        // The flag is part of the version: a body without it is P4-11's shape and is refused.
        var withoutFlag = Fields.Clone(body);
        withoutFlag.Remove("requireSignatures");
        Assert.Equal(HttpStatusCode.BadRequest, (await peer.Post("/sync/association", withoutFlag)).StatusCode);
        Assert.Equal(held.StaffPasswordHash, hub.Store.Association(hub.HomeAssociationId)!.StaffPasswordHash);
        // The old route is gone.
        Assert.Equal(HttpStatusCode.NotFound, (await peer.Post("/sync/passwords", body)).StatusCode);
    }

    [Fact]
    public async Task The_newest_version_wins_a_changed_role_is_logged_out_and_the_answer_is_what_the_hub_holds()
    {
        // A hub of its own: this test changes the staff password and the signature rule.
        using var own = new HubFixture(HubOptions.RoleInternet, associationId: Ulids.New(), name: "assoc");
        var association = own.HomeAssociationId;
        var admin = own.NewClient();
        await admin.EnrollWithAdminPassword();
        var staff = own.NewClient();
        await staff.EnrollWithCode(await admin.Invite());
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/sync/summary")).StatusCode);
        var held = own.Store.Association(association)!;
        var peer = await HubSession(own, "sync");

        // Older than what is held: nothing changes, the staff session lives, and the answer is
        // this hub's own, newer version — the caller takes it by the same rule.
        var older = await peer.Post("/sync/association", Data(Passwords.Hash("old-staff-123456", 1000), Passwords.Hash("old-admin-123456", 1000), "2020-01-01T00:00:00.000Z", requireSignatures: false));
        Assert.Equal(HttpStatusCode.OK, older.StatusCode);
        var answer = await HubClient.Json(older);
        Assert.Equal(held.StaffPasswordHash, Fields.String(answer, "staffPasswordHash"));
        Assert.Equal(held.AdminPasswordHash, Fields.String(answer, "adminPasswordHash"));
        Assert.Equal(held.UpdatedAt, Fields.String(answer, "updatedAt"));
        Assert.True(answer["requireSignatures"]!.GetValue<bool>());
        Assert.True(own.Store.Association(association)!.RequireSignatures);
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/sync/summary")).StatusCode);

        // Newer, with a new staff hash and the admin hash as held: taken, the staff role logged
        // out here and nobody else, the staff password now the new one, and the answer is the body.
        var newStaff = Passwords.Hash("new-staff-123456", 1000);
        var when = HubClient.NowPlus(TimeSpan.FromMinutes(1));
        var newer = await peer.Post("/sync/association", Data(newStaff, held.AdminPasswordHash!, when));
        Assert.Equal(HttpStatusCode.OK, newer.StatusCode);
        var taken = await HubClient.Json(newer);
        Assert.Equal(newStaff, Fields.String(taken, "staffPasswordHash"));
        Assert.Equal(Timestamps.Wire(Timestamps.Parse(when)), Fields.String(taken, "updatedAt"));
        var now = own.Store.Association(association)!;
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

        // The same version again changes nothing (idempotent).
        var same = await peer.Post("/sync/association", Data(newStaff, held.AdminPasswordHash!, when));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/sync/summary")).StatusCode);

        var audit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.PasswordChanged && Fields.String((JsonObject)r!, "role") == Roles.Staff && (Fields.String((JsonObject)r!, "detail") ?? "").StartsWith("synced from peer", StringComparison.Ordinal));

        // requireSignatures rides the same version. Turned off here by the operator, the change
        // is stamped — it is the newest version now and what a peer is answered.
        own.Clock.Offset = TimeSpan.FromMinutes(5);
        own.Store.SetRequireSignatures(association, false, own.Clock.Now);
        var off = own.Store.Association(association)!;
        Assert.False(off.RequireSignatures);
        Assert.True(Timestamps.Parse(off.UpdatedAt) > Timestamps.Parse(now.UpdatedAt));
        var stale = await HubClient.Json(await peer.Post("/sync/association", Data(newStaff, held.AdminPasswordHash!, when)));
        Assert.False(stale["requireSignatures"]!.GetValue<bool>());
        Assert.Equal(off.UpdatedAt, Fields.String(stale, "updatedAt"));
        Assert.False(own.Store.Association(association)!.RequireSignatures);

        // On equal stamps each side keeps its own hashes, and the requirement is on if either
        // has it on: a peer turns it on without being newer, never off.
        var otherStaff = Passwords.Hash("other-staff-123456", 1000);
        var equal = await HubClient.Json(await peer.Post("/sync/association", Data(otherStaff, held.AdminPasswordHash!, off.UpdatedAt, requireSignatures: true)));
        Assert.True(equal["requireSignatures"]!.GetValue<bool>());
        Assert.Equal(newStaff, Fields.String(equal, "staffPasswordHash"));
        Assert.Equal(off.UpdatedAt, Fields.String(equal, "updatedAt"));
        Assert.True(own.Store.Association(association)!.RequireSignatures);
        var notOff = await HubClient.Json(await peer.Post("/sync/association", Data(newStaff, held.AdminPasswordHash!, off.UpdatedAt, requireSignatures: false)));
        Assert.True(notOff["requireSignatures"]!.GetValue<bool>());
        Assert.True(own.Store.Association(association)!.RequireSignatures);

        // A newer version from the peer that has it off is the association's newest: taken whole.
        var later = Timestamps.Wire(own.Clock.Now.AddMinutes(1));
        var turnedOff = await HubClient.Json(await peer.Post("/sync/association", Data(newStaff, held.AdminPasswordHash!, later, requireSignatures: false)));
        Assert.False(turnedOff["requireSignatures"]!.GetValue<bool>());
        Assert.False(own.Store.Association(association)!.RequireSignatures);
        Assert.Equal(later, own.Store.Association(association)!.UpdatedAt);
        // No password changed with it, so nobody was logged out.
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/sync/summary")).StatusCode);
    }

    [Fact]
    public void A_hub_without_a_hash_takes_the_peer_s_version_whatever_the_stamps()
    {
        // An association row bootstrapped without passwords (an internet hub started without the
        // two hash variables) has no version of its own: its row is newer than the box's, and
        // P4-11's rule would have kept it empty for ever.
        var association = Ulids.New();
        hub.Store.EnsureAssociation(association, null, null, hub.Clock.Now);
        Assert.Null(AssociationSync.Body(hub.Store.Association(association)));
        var staff = Passwords.Hash("box-staff-123456", 1000);
        var admin = Passwords.Hash("box-admin-123456", 1000);
        var outcome = AssociationSync.Take(hub.Store, association, Data(staff, admin, "2020-01-01T00:00:00.000Z"));
        Assert.True(outcome.Taken);
        var held = hub.Store.Association(association)!;
        Assert.Equal(staff, held.StaffPasswordHash);
        Assert.Equal(admin, held.AdminPasswordHash);
        Assert.Equal("2020-01-01T00:00:00.000Z", held.UpdatedAt);
        Assert.True(held.RequireSignatures);
        // With both hashes held the stamps decide again: an older version is not taken.
        var again = AssociationSync.Take(hub.Store, association, Data(Passwords.Hash("older-staff-123456", 1000), admin, "2019-01-01T00:00:00.000Z"));
        Assert.False(again.Taken);
        Assert.Equal(staff, hub.Store.Association(association)!.StaffPasswordHash);
        Assert.Equal(Fields.Serialize(Data(staff, admin, "2020-01-01T00:00:00.000Z")), Fields.Serialize(AssociationSync.Body(hub.Store.Association(association))!));
    }
}
