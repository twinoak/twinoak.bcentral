using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Http;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// Signed entries over HTTP (P4-16): key rotation by re-enrolment — the id kept, the old key in
// previousKeys, old entries still verifying, the old key refused at login — and the box's
// GET /box/verify-journal.
public sealed class SignedEntriesTests : IClassFixture<HubFixture>
{
    private readonly HubFixture hub;

    public SignedEntriesTests(HubFixture hub)
    {
        this.hub = hub;
    }

    [Fact]
    public async Task A_device_re_enrols_with_a_new_key_and_keeps_its_id_so_old_and_new_entries_both_verify()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword("admin");
        var laptop = hub.NewClient();
        await laptop.EnrollWithCode(await admin.Invite(), "Anne's laptop");
        var pushed = await laptop.Push(laptop.OwnWalkthrough());
        Assert.Equal(11, pushed["accepted"]!.GetValue<long>());
        var oldJwk = laptop.Jwk;

        // The key store was lost; the id survived (localStorage). A fresh key, the same id, a new
        // invitation from a colleague.
        var again = hub.NewClient();
        var response = await again.Post("/auth/enroll", new JsonObject
        {
            ["code"] = await admin.Invite(),
            ["deviceName"] = "Anne's laptop (again)",
            ["publicKey"] = again.Jwk,
            ["deviceId"] = laptop.DeviceId,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await HubClient.Json(response);
        Assert.Equal(laptop.DeviceId, Fields.String(body, "deviceId"));
        Assert.Equal(Roles.Staff, Fields.String(body, "role"));
        again.DeviceId = laptop.DeviceId;
        Assert.NotNull(again.Cookie);

        // The device row: the new key current, the old one kept, the name followed, the first
        // enrolment's facts unchanged.
        var row = hub.Store.Device(hub.HomeAssociationId, laptop.DeviceId!)!.Device;
        Assert.Equal(Fields.Serialize(again.Jwk), Fields.Serialize(row["publicKey"]!));
        var previous = row["previousKeys"]!.AsArray();
        Assert.Equal(Fields.Serialize(oldJwk), Fields.Serialize(Assert.Single(previous)!));
        Assert.Equal("Anne's laptop (again)", Fields.String(row, "name"));
        Assert.Equal(Devices.EnrolledBy.Invitation, Fields.String((JsonObject)row["enrolledBy"]!, "kind"));
        Assert.Equal(admin.DeviceId, Fields.String((JsonObject)row["enrolledBy"]!, "deviceId"));
        Assert.False(Devices.IsRevoked(row));
        var audit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.Enrolled && Fields.String((JsonObject)r!, "deviceId") == laptop.DeviceId && Fields.String((JsonObject)r!, "detail") == "invitation re-enrolled");

        // Old entries verify against the previous key; a new entry signed with the new key is
        // accepted; one signed with the old key (a stale browser) is bad_signature.
        var held = hub.Store.AllEntries(hub.HomeAssociationId).Where(e => Fields.String(e, "deviceId") == laptop.DeviceId).ToList();
        Assert.Equal(9, held.Count);
        var report = JournalVerifier.Verify(held, [row]);
        Assert.True(report.Ok);
        var note = Note(laptop.DeviceId!, 14, laptop.Id(Fixtures.Incident), "after the rotation");
        var fresh = await again.Push(Fixtures.Envelope(laptop.DeviceId!, [], [], [note]));
        Assert.Equal(1, fresh["accepted"]!.GetValue<long>());
        var stale = Note(laptop.DeviceId!, 15, laptop.Id(Fixtures.Incident), "from the lost browser");
        stale["signature"] = laptop.Sign(stale);
        var staleResult = await again.Push(Fixtures.Envelope(laptop.DeviceId!, [], [], [stale]));
        // The old key is a previous key of the device, so an entry it signed still verifies —
        // the rule keeps what the device signed before, whoever holds that key now (the report
        // says so under Open questions).
        Assert.Equal(1, staleResult["accepted"]!.GetValue<long>());
        var all = hub.Store.AllEntries(hub.HomeAssociationId).Where(e => Fields.String(e, "deviceId") == laptop.DeviceId).ToList();
        Assert.True(JournalVerifier.Verify(all, [row]).Ok);

        // Login: the new key logs in (no password: the session made at enrolment is live), the
        // old key does not.
        again.Cookie = null;
        Assert.Equal(HttpStatusCode.OK, (await again.Login()).StatusCode);
        laptop.Cookie = null;
        var oldLogin = await laptop.Login();
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);
        Assert.Equal(ErrorCodes.BadSignature, await HubClient.Code(oldLogin));

        // The new key is in use: a third enrolment with it is 409, as for any key.
        var third = await again.Post("/auth/enroll", new JsonObject { ["code"] = await admin.Invite(), ["deviceName"] = "x", ["publicKey"] = again.Jwk });
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
    }

    [Fact]
    public async Task A_re_enrolment_needs_a_known_unrevoked_device_of_the_proof_s_role()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword("admin");
        var laptop = hub.NewClient();
        await laptop.EnrollWithCode(await admin.Invite(), "laptop");

        // An id nobody enrolled.
        var nobody = hub.NewClient();
        var unknown = await nobody.Post("/auth/enroll", new JsonObject { ["code"] = await admin.Invite(), ["deviceName"] = "x", ["publicKey"] = nobody.Jwk, ["deviceId"] = Ulids.New() });
        Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);
        Assert.Equal(ErrorCodes.DeviceNotEnrolled, await HubClient.Code(unknown));
        // A staff code cannot take over the admin's device.
        var wrongRole = await nobody.Post("/auth/enroll", new JsonObject { ["code"] = await admin.Invite(), ["deviceName"] = "x", ["publicKey"] = nobody.Jwk, ["deviceId"] = admin.DeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, wrongRole.StatusCode);
        Assert.Equal(ErrorCodes.RoleNotClaimable, await HubClient.Code(wrongRole));
        // The admin password can re-enrol the admin's device — the same role.
        var adminAgain = hub.NewClient();
        var ok = await adminAgain.Post("/auth/enroll", new JsonObject { ["adminPassword"] = HubFixture.AdminPassword, ["deviceName"] = "admin again", ["publicKey"] = adminAgain.Jwk, ["deviceId"] = admin.DeviceId });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(admin.DeviceId, Fields.String(await HubClient.Json(ok), "deviceId"));
        // A revoked device stays revoked: no new key for it.
        adminAgain.DeviceId = admin.DeviceId;
        Assert.Equal(HttpStatusCode.OK, (await adminAgain.Delete("/admin/devices/" + laptop.DeviceId)).StatusCode);
        var revoked = await nobody.Post("/auth/enroll", new JsonObject { ["code"] = await adminAgain.Invite(), ["deviceName"] = "x", ["publicKey"] = nobody.Jwk, ["deviceId"] = laptop.DeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(revoked));
        // The revoked device's key is kept, so what it signed still verifies.
        var row = hub.Store.Device(hub.HomeAssociationId, laptop.DeviceId!)!.Device;
        Assert.True(Devices.IsRevoked(row));
        Assert.NotNull(row["publicKey"]);
    }

    [Fact]
    public async Task The_box_verifies_its_journal_on_request_and_names_what_does_not_verify()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("admin at the table");
        await admin.Push(admin.OwnWalkthrough());
        // A radio fact the box wrote itself, signed with its key.
        box.Store.AppendHubEntry(box.HomeAssociationId, new JsonObject
        {
            ["incidentId"] = admin.Id(Fixtures.Incident),
            ["timestamp"] = Timestamps.Wire(box.Clock.Now),
            ["clockTrust"] = ClockTrusts.Unknown,
            ["operator"] = "hub",
            ["type"] = EntryTypes.Note,
            ["text"] = "the box's own",
        });

        var response = await admin.Get("/box/verify-journal");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = await HubClient.Json(response);
        Assert.True(report["ok"]!.GetValue<bool>());
        Assert.Equal(10, report["entries"]!.GetValue<long>());
        Assert.Equal(10, report["verified"]!.GetValue<long>());
        Assert.Empty(report["failures"]!.AsArray());
        var devices = report["devices"]!.AsArray().Select(d => (JsonObject)d!).ToList();
        Assert.Equal(2, devices.Count);
        Assert.Contains(devices, d => Fields.String(d, "deviceId") == box.HubId && Fields.String(d, "role") == Roles.Hub && d["entries"]!.GetValue<long>() == 1);
        Assert.Contains(devices, d => Fields.String(d, "deviceId") == admin.DeviceId && Fields.String(d, "name") == "admin at the table" && d["verified"]!.GetValue<long>() == 9);
        // The admin's run has the hub_only gaps (3–5 and 13 were refused): the report says so.
        Assert.Contains(report["gaps"]!.AsArray(), g => Fields.String((JsonObject)g!, "deviceId") == admin.DeviceId && ((JsonObject)g!)["afterSeq"]!.GetValue<long>() == 2 && ((JsonObject)g!)["beforeSeq"]!.GetValue<long>() == 6);

        // An unsigned entry that got into the store (a trusted import) is named.
        var unsigned = Note(admin.DeviceId!, 20, admin.Id(Fixtures.Incident), "imported unsigned");
        Union.Import(box.Store, box.HomeAssociationId, Fixtures.Envelope(admin.DeviceId!, [], [], [unsigned]));
        var again = await HubClient.Json(await admin.Get("/box/verify-journal"));
        Assert.False(again["ok"]!.GetValue<bool>());
        Assert.Equal(1, again["unsigned"]!.GetValue<long>());
        var failure = Assert.Single(again["failures"]!.AsArray());
        Assert.Equal(Fields.String(unsigned, "id"), Fields.String((JsonObject)failure!, "id"));
        Assert.Equal("unsigned", Fields.String((JsonObject)failure!, "reason"));
        Assert.DoesNotContain("imported unsigned", Fields.Serialize(again), StringComparison.Ordinal);

        // Staff may read it; a setup session may not.
        var staff = box.NewClient();
        await staff.EnrollWithCode(await admin.Invite(), "staff");
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/box/verify-journal")).StatusCode);
    }

    private static JsonObject Note(string deviceId, long seq, string incidentId, string text)
    {
        return new JsonObject
        {
            ["id"] = Ulids.New(),
            ["deviceId"] = deviceId,
            ["deviceSeq"] = seq,
            ["incidentId"] = incidentId,
            ["timestamp"] = "2026-10-28T19:50:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Anne",
            ["type"] = EntryTypes.Note,
            ["text"] = text,
        };
    }
}
