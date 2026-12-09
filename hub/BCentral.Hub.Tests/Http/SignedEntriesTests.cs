using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Http;
using BCentral.Hub.Sync;
using Microsoft.Extensions.DependencyInjection;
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
        // invitation from a colleague who picked this device (P5-10).
        var again = hub.NewClient();
        var response = await again.Post("/auth/enroll", new JsonObject
        {
            ["code"] = await admin.Invite(laptop.DeviceId),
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
        var previous = (JsonObject)Assert.Single(row["previousKeys"]!.AsArray())!;
        Assert.Equal(Fields.String(oldJwk, "x"), Fields.String(previous, "x"));
        Assert.Equal(Fields.String(oldJwk, "y"), Fields.String(previous, "y"));
        // validUntil: the rotation + seven days (P5-10), to the test's tolerance of a minute.
        var validUntil = Timestamps.Parse(Fields.RequireString(previous, Signing.ValidUntilField));
        Assert.InRange(validUntil - hub.Clock.Now, TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1), TimeSpan.FromDays(7));
        Assert.Null(hub.Services.GetRequiredService<BCentral.Hub.Contract.OpenApiContract>().Check("Device", row));
        Assert.Equal("Anne's laptop (again)", Fields.String(row, "name"));
        Assert.Equal(Devices.EnrolledBy.Invitation, Fields.String((JsonObject)row["enrolledBy"]!, "kind"));
        Assert.Equal(admin.DeviceId, Fields.String((JsonObject)row["enrolledBy"]!, "deviceId"));
        Assert.False(Devices.IsRevoked(row));
        var audit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.Enrolled && Fields.String((JsonObject)r!, "deviceId") == laptop.DeviceId && Fields.String((JsonObject)r!, "detail") == "invitation re-enrolled");

        // Old entries verify against the previous key; a new entry signed with the new key is
        // accepted; one signed with the old key (a stale browser) is accepted too, within the
        // week the old key has (the next test moves the clock past it).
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
        // The old key is a previous key of the device and its validUntil is a week away.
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

        // An id nobody enrolled. (The code is not spent by a refusal; one code serves the two.)
        var nobody = hub.NewClient();
        var plain = await admin.Invite();
        var unknown = await nobody.Post("/auth/enroll", new JsonObject { ["code"] = plain, ["deviceName"] = "x", ["publicKey"] = nobody.Jwk, ["deviceId"] = Ulids.New() });
        Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);
        Assert.Equal(ErrorCodes.DeviceNotEnrolled, await HubClient.Code(unknown));
        // A staff code cannot take over the admin's device.
        var wrongRole = await nobody.Post("/auth/enroll", new JsonObject { ["code"] = plain, ["deviceName"] = "x", ["publicKey"] = nobody.Jwk, ["deviceId"] = admin.DeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, wrongRole.StatusCode);
        Assert.Equal(ErrorCodes.RoleNotClaimable, await HubClient.Code(wrongRole));
        // The admin password can re-enrol the admin's device — the same role.
        var adminAgain = hub.NewClient();
        var ok = await adminAgain.Post("/auth/enroll", new JsonObject { ["adminPassword"] = HubFixture.AdminPassword, ["deviceName"] = "admin again", ["publicKey"] = adminAgain.Jwk, ["deviceId"] = admin.DeviceId });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(admin.DeviceId, Fields.String(await HubClient.Json(ok), "deviceId"));
        // A revoked device stays revoked: no new key for it — not with a code minted for it
        // before the revocation, and no code is minted for it after.
        adminAgain.DeviceId = admin.DeviceId;
        var forLaptop = await adminAgain.Invite(laptop.DeviceId);
        Assert.Equal(HttpStatusCode.OK, (await adminAgain.Delete("/admin/devices/" + laptop.DeviceId)).StatusCode);
        var revoked = await nobody.Post("/auth/enroll", new JsonObject { ["code"] = forLaptop, ["deviceName"] = "x", ["publicKey"] = nobody.Jwk, ["deviceId"] = laptop.DeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(revoked));
        var mintForRevoked = await adminAgain.Post("/auth/invitations", new JsonObject { ["forDeviceId"] = laptop.DeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, mintForRevoked.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(mintForRevoked));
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

        // No report before anyone asked for one (P5-10): the box does not read its journal
        // because a page was opened.
        var none = await admin.Get("/box/verify-journal");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal(ErrorCodes.NotFound, await HubClient.Code(none));

        var response = await admin.Post("/box/verify-journal");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = await HubClient.Json(response);
        Assert.True(report["ok"]!.GetValue<bool>());
        Assert.Equal(0, report["signedByRevoked"]!.GetValue<long>());
        Assert.Equal(10, report["entries"]!.GetValue<long>());
        Assert.Equal(10, report["verified"]!.GetValue<long>());
        Assert.Empty(report["failures"]!.AsArray());
        var devices = report["devices"]!.AsArray().Select(d => (JsonObject)d!).ToList();
        Assert.Equal(2, devices.Count);
        Assert.Contains(devices, d => Fields.String(d, "deviceId") == box.HubId && Fields.String(d, "role") == Roles.Hub && d["entries"]!.GetValue<long>() == 1);
        Assert.Contains(devices, d => Fields.String(d, "deviceId") == admin.DeviceId && Fields.String(d, "name") == "admin at the table" && d["verified"]!.GetValue<long>() == 9);
        // The admin's run has the hub_only gaps (3–5 and 13 were refused): the report says so.
        Assert.Contains(report["gaps"]!.AsArray(), g => Fields.String((JsonObject)g!, "deviceId") == admin.DeviceId && ((JsonObject)g!)["afterSeq"]!.GetValue<long>() == 2 && ((JsonObject)g!)["beforeSeq"]!.GetValue<long>() == 6);

        // An unsigned entry that got into the store (a trusted import) is named — by the next
        // run. Until then GET answers the report that was made, with its time, however the
        // journal has moved on.
        var unsigned = Note(admin.DeviceId!, 20, admin.Id(Fixtures.Incident), "imported unsigned");
        Union.Import(box.Store, box.HomeAssociationId, Fixtures.Envelope(admin.DeviceId!, [], [], [unsigned]));
        var kept = await HubClient.Json(await admin.Get("/box/verify-journal"));
        Assert.Equal(Fields.Serialize(report), Fields.Serialize(kept));
        Assert.True(kept["ok"]!.GetValue<bool>());
        box.Clock.Offset += TimeSpan.FromMinutes(5);
        var again = await HubClient.Json(await admin.Post("/box/verify-journal"));
        Assert.True(Timestamps.Parse(Fields.RequireString(again, "at")) >= Timestamps.Parse(Fields.RequireString(report, "at")) + TimeSpan.FromMinutes(5));
        Assert.Equal(Fields.Serialize(again), Fields.Serialize(await HubClient.Json(await admin.Get("/box/verify-journal"))));
        Assert.False(again["ok"]!.GetValue<bool>());
        Assert.Equal(1, again["unsigned"]!.GetValue<long>());
        var failure = Assert.Single(again["failures"]!.AsArray());
        Assert.Equal(Fields.String(unsigned, "id"), Fields.String((JsonObject)failure!, "id"));
        Assert.Equal("unsigned", Fields.String((JsonObject)failure!, "reason"));
        Assert.DoesNotContain("imported unsigned", Fields.Serialize(again), StringComparison.Ordinal);

        // Staff may read it and run it; a setup session may not.
        var staff = box.NewClient();
        await staff.EnrollWithCode(await admin.Invite(), "staff");
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/box/verify-journal")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.Post("/box/verify-journal")).StatusCode);

        // The staff device writes two notes and is then revoked (P5-10, docs/open-questions.md
        // 3.10): its entries still verify — the key is kept — and are counted beside the
        // verified ones as signed by a since-revoked device; `ok` is not theirs to change.
        var first = Note(staff.DeviceId!, 1, admin.Id(Fixtures.Incident), "before the revocation");
        var second = Note(staff.DeviceId!, 2, admin.Id(Fixtures.Incident), "also before");
        Assert.Equal(2, (await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [first, second])))["accepted"]!.GetValue<long>());
        var before = await HubClient.Json(await admin.Post("/box/verify-journal"));
        Assert.Equal(0, before["signedByRevoked"]!.GetValue<long>());
        Assert.Equal(HttpStatusCode.OK, (await admin.Delete("/admin/devices/" + staff.DeviceId)).StatusCode);
        var after = await HubClient.Json(await admin.Post("/box/verify-journal"));
        Assert.Equal(2, after["signedByRevoked"]!.GetValue<long>());
        Assert.Equal(before["verified"]!.GetValue<long>(), after["verified"]!.GetValue<long>());
        Assert.Equal(before["ok"]!.GetValue<bool>(), after["ok"]!.GetValue<bool>());
        var revokedRow = after["devices"]!.AsArray().Select(d => (JsonObject)d!).Single(d => Fields.String(d, "deviceId") == staff.DeviceId);
        Assert.True(revokedRow["revoked"]!.GetValue<bool>());
        Assert.Equal(2, revokedRow["verified"]!.GetValue<long>());
    }

    // docs/open-questions.md 3.8 (P5-10): the key a re-enrolment replaced writes for seven days
    // more and not a day longer — and reads for ever.
    [Fact]
    public async Task A_previous_key_is_accepted_on_day_six_and_refused_key_rotated_on_day_eight()
    {
        using var own = new HubFixture(HubOptions.RoleInternet, name: "hub");
        var admin = own.NewClient();
        await admin.EnrollWithAdminPassword("admin");
        var laptop = own.NewClient();
        await laptop.EnrollWithCode(await admin.Invite(), "Anne's laptop");
        await laptop.Push(laptop.OwnWalkthrough());
        var incident = laptop.Id(Fixtures.Incident);

        // The same id on another browser: the laptop's key is now a previous key.
        var again = own.NewClient();
        var enrolled = await again.Post("/auth/enroll", new JsonObject { ["code"] = await admin.Invite(laptop.DeviceId), ["deviceName"] = "Anne's laptop", ["publicKey"] = again.Jwk, ["deviceId"] = laptop.DeviceId });
        Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
        again.DeviceId = laptop.DeviceId;

        // Day 6: what the old key signed offline is still taken.
        own.Clock.Offset += TimeSpan.FromDays(6);
        var day6 = Note(laptop.DeviceId!, 14, incident, "written offline before the key moved");
        day6["signature"] = laptop.Sign(day6);
        var taken = await again.Push(Fixtures.Envelope(laptop.DeviceId!, [], [], [day6]));
        Assert.Equal(1, taken["accepted"]!.GetValue<long>());
        Assert.Empty(taken["rejected"]!.AsArray());

        // Day 8: the same key writes no more. The entry is refused by name and audited; the new
        // key still writes.
        own.Clock.Offset += TimeSpan.FromDays(2);
        var day8 = Note(laptop.DeviceId!, 15, incident, "signed with the old key, a day too late");
        day8["signature"] = laptop.Sign(day8);
        var current = Note(laptop.DeviceId!, 15, incident, "signed with the new key");
        var result = await again.Push(Fixtures.Envelope(laptop.DeviceId!, [], [], [day8, current]));
        Assert.Equal(1, result["accepted"]!.GetValue<long>());
        var rejection = (JsonObject)Assert.Single(result["rejected"]!.AsArray())!;
        Assert.Equal(Fields.String(day8, "id"), Fields.String(rejection, "id"));
        Assert.Equal(RejectReasons.KeyRotated, Fields.String(rejection, "reason"));
        Assert.Null(own.Store.Entry(own.HomeAssociationId, Fields.RequireString(day8, "id")));
        // The admin's session is eight days old and alive (30 days sliding).
        var audit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.EntryRejected && Fields.String((JsonObject)r!, "deviceId") == laptop.DeviceId && Fields.String((JsonObject)r!, "detail") == RejectReasons.KeyRotated + " " + Fields.String(day8, "id"));

        // P5-17: `known` before the signature. The day-6 note is in the store; the client that
        // pushes it again on day 8 — its outbox replayed after a restore, say — is answered
        // `known`, not key_rotated: nothing about an entry the hub holds is judged again.
        var rowsBefore = audit["rows"]!.AsArray().Count(r => Fields.String((JsonObject)r!, "event") == AuditEvents.EntryRejected);
        var replay = await again.Push(Fixtures.Envelope(laptop.DeviceId!, [], [], [day6]));
        Assert.Equal(0, replay["accepted"]!.GetValue<long>());
        Assert.Equal(1, replay["known"]!.GetValue<long>());
        Assert.Empty(replay["rejected"]!.AsArray());
        // The same id with other content is not the entry the hub holds: it is judged — the old
        // signature over a changed text is bad_signature, a fresh one by the old key key_rotated
        // — and the held entry stands.
        var altered = Fields.Clone(day6);
        altered["text"] = "the same id, another text";
        var resigned = Fields.Clone(altered);
        resigned.Remove("signature");
        resigned["signature"] = laptop.Sign(resigned);
        foreach (var (candidate, reason) in new[] { (altered, RejectReasons.BadSignature), (resigned, RejectReasons.KeyRotated) })
        {
            var judged = await again.Push(Fixtures.Envelope(laptop.DeviceId!, [], [], [candidate]));
            Assert.Equal(0, judged["known"]!.GetValue<long>());
            Assert.Equal(reason, Fields.String((JsonObject)Assert.Single(judged["rejected"]!.AsArray())!, "reason"));
        }
        Assert.Equal("written offline before the key moved", Fields.String(own.Store.Entry(own.HomeAssociationId, Fields.RequireString(day6, "id"))!, "text"));
        // The replay left no audit row; the two judged entries left one each.
        audit = await HubClient.Json(await admin.Get("/admin/audit?limit=50"));
        Assert.Equal(rowsBefore + 2, audit["rows"]!.AsArray().Count(r => Fields.String((JsonObject)r!, "event") == AuditEvents.EntryRejected));

        // validUntil is an ingest rule, not a verification rule: everything the old key signed
        // and the hub took — the walkthrough, the day-6 note — verifies on day 8 and for ever.
        var devices = own.Store.AllDevices(own.HomeAssociationId);
        var held = own.Store.AllEntries(own.HomeAssociationId).Where(e => Fields.String(e, "deviceId") == laptop.DeviceId).ToList();
        Assert.Equal(11, held.Count);
        var report = JournalVerifier.Verify(held, devices.Select(d => d.Device));
        Assert.True(report.Ok);
        Assert.Equal(11, report.Verified);

        // And it is a rule for a client's push: a hub handing the same entry over (a box that
        // was without uplink for the week) is not held to it — the hub that took it was.
        using var asClient = new Ownership(new Session(own.HomeAssociationId, laptop.DeviceId!, Roles.Staff, "Anne's laptop", "", own.Clock.Now), devices, true, own.Clock.Now);
        using var asHub = new Ownership(new Session(own.HomeAssociationId, own.HubId, Roles.Hub, "box", "", own.Clock.Now), devices, true, own.Clock.Now);
        Assert.Equal(RejectReasons.KeyRotated, asClient.Judge(day8));
        Assert.Null(asHub.Judge(day8));
        // A signature of no key of the device is bad_signature for both, as before.
        var forged = Note(laptop.DeviceId!, 16, incident, "forged");
        forged["signature"] = admin.Sign(forged);
        Assert.Equal(RejectReasons.BadSignature, asClient.Judge(forged));
        Assert.Equal(RejectReasons.BadSignature, asHub.Judge(forged));
    }

    // docs/open-questions.md 3.9 (P5-10): an invitation keeps an id only for the device the
    // voucher named.
    [Fact]
    public async Task A_code_keeps_an_id_only_for_the_device_it_was_minted_for()
    {
        using var own = new HubFixture(HubOptions.RoleInternet, name: "hub");
        var admin = own.NewClient();
        await admin.EnrollWithAdminPassword("admin");
        var laptop = own.NewClient();
        await laptop.EnrollWithCode(await admin.Invite(), "Anne's laptop");
        var ipad = own.NewClient();
        await ipad.EnrollWithCode(await admin.Invite(), "Bo's iPad");

        // A code minted for nobody, and a body that names a known id: refused, by name, and the
        // device row untouched. The code is not spent: the same code enrols a new device.
        var plain = await admin.Invite();
        var thief = own.NewClient();
        var refused = await thief.Post("/auth/enroll", new JsonObject { ["code"] = plain, ["deviceName"] = "Anne's laptop", ["publicKey"] = thief.Jwk, ["deviceId"] = laptop.DeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(ErrorCodes.CodeNotForDevice, await HubClient.Code(refused));
        Assert.Null(thief.Cookie);
        var untouched = own.Store.Device(own.HomeAssociationId, laptop.DeviceId!)!.Device;
        Assert.Equal(Fields.Serialize(laptop.Jwk), Fields.Serialize(untouched["publicKey"]!));
        Assert.Null(untouched["previousKeys"]);
        var asNew = await thief.EnrollWithCode(plain, "a new device");
        Assert.NotEqual(laptop.DeviceId, Fields.String(asNew, "deviceId"));

        // A code minted for the iPad does not move the laptop's key either.
        var forIpad = await admin.Invite(ipad.DeviceId);
        var other = own.NewClient();
        var wrongDevice = await other.Post("/auth/enroll", new JsonObject { ["code"] = forIpad, ["deviceName"] = "x", ["publicKey"] = other.Jwk, ["deviceId"] = laptop.DeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, wrongDevice.StatusCode);
        Assert.Equal(ErrorCodes.CodeNotForDevice, await HubClient.Code(wrongDevice));
        // The same code with no deviceId — a browser that lost the id with the key — is the
        // iPad again: the voucher named it, the code decides.
        var back = await other.Post("/auth/enroll", new JsonObject { ["code"] = forIpad, ["deviceName"] = "Bo's iPad", ["publicKey"] = other.Jwk });
        Assert.Equal(HttpStatusCode.Created, back.StatusCode);
        Assert.Equal(ipad.DeviceId, Fields.String(await HubClient.Json(back), "deviceId"));
        var rotated = own.Store.Device(own.HomeAssociationId, ipad.DeviceId!)!.Device;
        Assert.Equal(Fields.Serialize(other.Jwk), Fields.Serialize(rotated["publicKey"]!));
        Assert.Single(rotated["previousKeys"]!.AsArray());

        // The mint: the answer names the device, and the audit names both — the voucher and the
        // device on the mint, and again on the enrolment.
        var minted = await admin.Post("/auth/invitations", new JsonObject { ["forDeviceId"] = laptop.DeviceId });
        Assert.Equal(HttpStatusCode.Created, minted.StatusCode);
        Assert.Equal(laptop.DeviceId, Fields.String(await HubClient.Json(minted), "forDeviceId"));
        var newcomer = await HubClient.Json(await admin.Post("/auth/invitations", new JsonObject()));
        Assert.Null(newcomer["forDeviceId"]);
        var audit = (await HubClient.Json(await admin.Get("/admin/audit?limit=100")))["rows"]!.AsArray().Select(r => (JsonObject)r!).ToList();
        Assert.Contains(audit, r => Fields.String(r, "event") == AuditEvents.InvitationMinted && Fields.String(r, "deviceId") == admin.DeviceId && Fields.String(r, "detail") == "for device " + ipad.DeviceId);
        Assert.Contains(audit, r => Fields.String(r, "event") == AuditEvents.Enrolled && Fields.String(r, "deviceId") == ipad.DeviceId && Fields.String(r, "voucherDeviceId") == admin.DeviceId && Fields.String(r, "detail") == "invitation re-enrolled");
        Assert.Contains(audit, r => Fields.String(r, "event") == AuditEvents.EnrolFailed && Fields.String(r, "deviceId") == laptop.DeviceId && Fields.String(r, "detail") == ErrorCodes.CodeNotForDevice);

        // What a code cannot be minted for: an id nobody has here, a device of another role,
        // a body of another shape.
        var unknown = await admin.Post("/auth/invitations", new JsonObject { ["forDeviceId"] = Ulids.New() });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var adminDevice = await admin.Post("/auth/invitations", new JsonObject { ["forDeviceId"] = admin.DeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, adminDevice.StatusCode);
        Assert.Equal(ErrorCodes.RoleNotClaimable, await HubClient.Code(adminDevice));
        var badShape = await admin.Post("/auth/invitations", new JsonObject { ["forDeviceId"] = "not-an-id" });
        Assert.Equal(HttpStatusCode.BadRequest, badShape.StatusCode);
        var extra = await admin.Post("/auth/invitations", new JsonObject { ["role"] = Roles.Admin });
        Assert.Equal(HttpStatusCode.BadRequest, extra.StatusCode);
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
