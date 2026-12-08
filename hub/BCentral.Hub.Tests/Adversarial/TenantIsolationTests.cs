using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Events;
using BCentral.Hub.Http;
using BCentral.Hub.Tests.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Adversarial;

// docs/threat-model.md, "Tenant isolation": association A's devices attack association B's data
// on the same hub through every route of the contract, with B's ids, and get 404 (or an
// `unknown_*` reason) and nothing of B's — and B's rows stay as they were.
[Collection(AdversarialCollection.Name)]
public sealed class TenantIsolationTests
{
    private readonly AdversarialRig rig;

    public TenantIsolationTests(AdversarialRig rig)
    {
        this.rig = rig;
    }

    // Every id of B's an attacker could have learnt (a leaked export, a shared table).
    private string[] IdsOfB => [rig.StaffB.DeviceId!, rig.IdB(Fixtures.Incident), rig.IdB(Fixtures.Hans), rig.IdB(Fixtures.W.Note), rig.IdB(Fixtures.W.Order1), rig.PeerB, rig.InvitationCodeB];

    [Fact]
    public async Task Every_route_called_with_A_s_session_and_B_s_ids_is_404_and_touches_no_row_of_B()
    {
        var before = rig.SnapshotOf(rig.B);
        var admin = rig.AdminA;

        // Entries: B's device is unknown to A's tenant.
        var since = await admin.Get($"/sync/since?device={rig.StaffB.DeviceId}&seq=0");
        Assert.Equal(HttpStatusCode.NotFound, since.StatusCode);
        Assert.Equal(ErrorCodes.NotFound, await HubClient.Code(since));
        // Devices: A's admin cannot revoke B's device.
        var revoke = await admin.Delete("/admin/devices/" + rig.StaffB.DeviceId);
        Assert.Equal(HttpStatusCode.NotFound, revoke.StatusCode);
        Assert.False(Devices.IsRevoked(rig.Hub.Store.Device(rig.B, rig.StaffB.DeviceId!)!.Device));
        // Peers: B's peer row is not A's to remove or to sync.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Delete("/peers/" + rig.PeerB)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Post($"/peers/{rig.PeerB}/sync-now")).StatusCode);
        Assert.NotNull(rig.Hub.Store.Peer(rig.B, rig.PeerB));
        // Audit: paging from one of B's row ids gives A's rows only, none naming B's device.
        var auditOfB = rig.Hub.Store.AuditPage(rig.B, null, 1);
        var auditBefore = Fields.RequireString(auditOfB[0], "id");
        var audit = await HubClient.Json(await admin.Get($"/admin/audit?before={auditBefore}&limit=1000"));
        Assert.DoesNotContain(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "deviceId") == rig.StaffB.DeviceId || Fields.String((JsonObject)r!, "voucherDeviceId") == rig.StaffB.DeviceId);
        // Incidents and the register: a push naming B's incident is unknown_incident, and an
        // entry of B's device (its own valid signature) is unknown_device — nothing says B exists.
        var staff = rig.StaffA;
        var foreignIncident = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), rig.IdB(Fixtures.Incident), "into B's incident");
        foreignIncident["signature"] = staff.Sign(foreignIncident);
        var foreignDevice = AdversarialRig.Note(rig.StaffB.DeviceId!, rig.NextSeqB(), rig.IdB(Fixtures.Incident), "as B's device");
        foreignDevice["signature"] = rig.StaffB.Sign(foreignDevice);
        var pushed = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [foreignIncident, foreignDevice]));
        var rejected = AdversarialRig.Rejected(pushed);
        Assert.Equal(RejectReasons.UnknownIncident, rejected[Fields.RequireString(foreignIncident, "id")]);
        Assert.Equal(RejectReasons.UnknownDevice, rejected[Fields.RequireString(foreignDevice, "id")]);
        Assert.Equal(0, pushed["accepted"]!.GetValue<long>());
        // Devices pushed by a hub-role session of A naming B's association: refused without a word.
        var pairing = rig.Hub.Services.GetRequiredService<Invitations>().MintPairing(rig.A, "iso").Code;
        var peer = rig.Hub.NewClient();
        await peer.EnrollWithCode(pairing, "iso");
        await peer.LoginOrThrow();
        rig.Secret(pairing, peer.Cookie);
        var deviceOfB = Fields.Clone(rig.Hub.Store.Device(rig.B, rig.StaffB.DeviceId!)!.Device);
        deviceOfB["name"] = "renamed by A";
        deviceOfB["updatedAt"] = Timestamps.Wire(rig.Hub.Clock.Now.AddMinutes(1));
        var devicesPush = await HubClient.Json(await peer.Post("/sync/devices", new JsonObject { ["hubId"] = rig.Hub.HubId, ["devices"] = new JsonArray(deviceOfB) }));
        var rejection = (JsonObject)Assert.Single(devicesPush["rejected"]!.AsArray())!;
        Assert.Equal(RejectReasons.InvalidSchema, Fields.String(rejection, "reason"));
        Assert.Equal("/associationId", Fields.String(rejection, "pointer"));
        Assert.Equal("B's laptop", Fields.String(rig.Hub.Store.Device(rig.B, rig.StaffB.DeviceId!)!.Device, "name"));

        // The whole route table, read with A's session and B's ids in every path parameter: no
        // answer carries an id of B's.
        foreach (var (method, path) in rig.ContractOperations().Where(o => o.Method == "GET" && o.Path != "/events"))
        {
            var target = path.Replace("{deviceId}", rig.StaffB.DeviceId, StringComparison.Ordinal).Replace("{peerId}", rig.PeerB, StringComparison.Ordinal);
            var response = await admin.Get(target);
            var text = await response.Content.ReadAsStringAsync();
            foreach (var id in IdsOfB)
            {
                Assert.False(text.Contains(id, StringComparison.Ordinal), $"{method} {target} answered with an id of B's: {id}");
            }
        }

        var after = rig.SnapshotOf(rig.B);
        before.AssertRowsUnchanged(after);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task Sync_summary_and_since_never_list_the_other_association_s_devices()
    {
        var summaryA = await HubClient.Json(await rig.StaffA.Get("/sync/summary"));
        var devicesA = summaryA["devices"]!.AsArray().Select(d => Fields.RequireString((JsonObject)d!, "deviceId")).ToList();
        Assert.Contains(rig.StaffA.DeviceId, devicesA);
        Assert.DoesNotContain(rig.StaffB.DeviceId, devicesA);
        var summaryB = await HubClient.Json(await rig.StaffB.Get("/sync/summary"));
        var devicesB = summaryB["devices"]!.AsArray().Select(d => Fields.RequireString((JsonObject)d!, "deviceId")).ToList();
        Assert.Contains(rig.StaffB.DeviceId, devicesB);
        Assert.DoesNotContain(rig.StaffA.DeviceId, devicesB);
        Assert.DoesNotContain(rig.AdminA.DeviceId, devicesB);
        // The device lists: each tenant's own, the hub's own device row in its home association only.
        var listA = (await HubClient.Json(await rig.StaffA.Get("/sync/devices")))["devices"]!.AsArray().Select(d => (JsonObject)d!).ToList();
        var listB = (await HubClient.Json(await rig.StaffB.Get("/sync/devices")))["devices"]!.AsArray().Select(d => (JsonObject)d!).ToList();
        Assert.All(listA, d => Assert.Equal(rig.A, Fields.String(d, "associationId")));
        Assert.All(listB, d => Assert.Equal(rig.B, Fields.String(d, "associationId")));
        Assert.DoesNotContain(listA, d => Fields.String(d, "deviceId") == rig.StaffB.DeviceId);
        Assert.DoesNotContain(listB, d => Fields.String(d, "deviceId") == rig.StaffA.DeviceId || Fields.String(d, "deviceId") == rig.Hub.HubId);
        // since: each other's devices are 404, both ways.
        Assert.Equal(HttpStatusCode.NotFound, (await rig.StaffA.Get($"/sync/since?device={rig.StaffB.DeviceId}&seq=0")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.StaffB.Get($"/sync/since?device={rig.StaffA.DeviceId}&seq=0")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.StaffB.Get($"/sync/since?device={rig.Hub.HubId}&seq=0")).StatusCode);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task SSE_for_A_never_carries_an_event_of_B()
    {
        await using var stream = await SseReader.Open(rig.StaffA);
        // B writes: a note of its own, and B's device enrols another device (a device event).
        var noteB = AdversarialRig.Note(rig.StaffB.DeviceId!, rig.NextSeqB(), rig.IdB(Fixtures.Incident), "B's note, not for A");
        var pushedB = await rig.StaffB.Push(Fixtures.Envelope(rig.StaffB.DeviceId!, [], [], [noteB]));
        Assert.Equal(1, pushedB["accepted"]!.GetValue<long>());
        var newcomerB = rig.Hub.NewClient();
        await newcomerB.EnrollWithCode(await rig.StaffB.Invite(), "B's second laptop");
        rig.Secret(newcomerB.Cookie);
        // Then A writes one note: the first thing on A's stream is that note, and nothing of B's.
        var noteA = AdversarialRig.Note(rig.StaffA.DeviceId!, rig.NextSeqA(), rig.StaffA.Id(Fixtures.Incident), "A's note");
        await rig.StaffA.Push(Fixtures.Envelope(rig.StaffA.DeviceId!, [], [], [noteA]));
        var first = await stream.Next();
        Assert.NotNull(first);
        Assert.Equal(EventNames.Entry, first!.Event);
        Assert.Equal(Fields.String(noteA, "id"), Fields.String((JsonObject)first.Data, "id"));
        Assert.Equal(rig.StaffA.DeviceId, Fields.String((JsonObject)first.Data, "deviceId"));
        // The ring A replays from holds nothing of B's either.
        await using var replay = await SseReader.Open(rig.StaffA, "/events?lastEventId=0");
        var seen = new List<string>();
        while (true)
        {
            var message = await replay.Next();
            if (message is null || message.Event == EventNames.Heartbeat)
            {
                break;
            }
            seen.Add(Fields.Serialize(message.Data));
            if (Fields.String((JsonObject)message.Data, "id") == Fields.String(noteA, "id"))
            {
                break;
            }
        }
        Assert.NotEmpty(seen);
        Assert.DoesNotContain(seen, text => text.Contains(rig.StaffB.DeviceId!, StringComparison.Ordinal) || text.Contains("B's note, not for A", StringComparison.Ordinal) || text.Contains(newcomerB.DeviceId!, StringComparison.Ordinal));
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task B_s_invitation_code_enrols_into_B_only_and_A_cannot_touch_the_newcomer()
    {
        // A code is a tenant's secret: whoever types it lands in that tenant and nowhere else.
        var newcomer = rig.Hub.NewClient();
        var enrolled = await newcomer.EnrollWithCode(rig.InvitationCodeB, "typed B's code");
        rig.Secret(newcomer.Cookie);
        Assert.Equal(rig.B, Fields.String(enrolled, "associationId"));
        Assert.Null(rig.Hub.Store.Device(rig.A, newcomer.DeviceId!));
        Assert.Equal(HttpStatusCode.NotFound, (await rig.AdminA.Delete("/admin/devices/" + newcomer.DeviceId)).StatusCode);
        var listA = await HubClient.JsonArray(await rig.AdminA.Get("/admin/devices"));
        Assert.DoesNotContain(listA, d => Fields.String((JsonObject)d!, "deviceId") == newcomer.DeviceId);
        // The newcomer's summary is B's.
        var summary = await HubClient.Json(await newcomer.Get("/sync/summary"));
        Assert.DoesNotContain(summary["devices"]!.AsArray(), d => Fields.String((JsonObject)d!, "deviceId") == rig.StaffA.DeviceId);
        rig.AssertNoSecretLogged();
    }

    // The radio is a box's and the box belongs to one association: a request from another tenant's
    // device, or naming another tenant's ids, must neither send nor read anything.
    [Fact]
    public async Task Radio_routes_with_the_other_association_s_ids_are_404_and_from_its_device_no_radio_here()
    {
        await using var radio = await RadioRig.StartAsync();
        var box = radio.Hub;
        var tenantB = Ulids.New();
        box.Store.EnsureAssociation(tenantB, Passwords.Hash(HubFixture.StaffPassword, 1000), Passwords.Hash(HubFixture.AdminPassword, 1000), box.Clock.Now);
        box.Store.CreateInvitation(tenantB, "888888", Roles.Staff, null, null, box.Clock.Now, box.Clock.Now.AddMinutes(5));
        var staffB = box.NewClient();
        await staffB.EnrollWithCode("888888", "B on the box");
        await staffB.Push(staffB.OwnWalkthrough());
        var before = Snapshot(box, tenantB);
        var sendsBefore = radio.Script.Sends.Count;

        // A's admin with B's ids: 404 on every route that takes an id.
        var admin = radio.Admin;
        await AdversarialRig.AssertStatus(HttpStatusCode.NotFound, await radio.Send(radio.Hans, "Meld status", incidentId: staffB.Id(Fixtures.Incident)));
        await AdversarialRig.AssertStatus(HttpStatusCode.NotFound, await radio.Send(staffB.Id(Fixtures.Hans), "Meld status"));
        var sendAll = await admin.Post("/radio/send-all", new JsonObject { ["incidentId"] = radio.IncidentId, ["counterpartyIds"] = new JsonArray(radio.Hans, staffB.Id(Fixtures.Hans)), ["text"] = "Meld status", ["operator"] = "T" });
        await AdversarialRig.AssertStatus(HttpStatusCode.NotFound, sendAll);
        foreach (var route in new[] { "/radio/retry", "/radio/cancel", "/radio/give-up" })
        {
            // The give-up carries the operator's reason; the other two bodies are the MessageAction.
            var response = await radio.Action(route, staffB.Id(Fixtures.W.Order1), text: route == "/radio/give-up" ? "reason" : null);
            await AdversarialRig.AssertStatus(HttpStatusCode.NotFound, response);
            Assert.Equal(ErrorCodes.NotFound, await HubClient.Code(response));
        }
        Assert.Equal(sendsBefore, radio.Script.Sends.Count);

        // B's device on A's box: the radio is not B's — no state, no contacts, no send, even with
        // A's own ids. Nothing is transmitted and nothing is written in A's journal.
        var entriesA = box.Store.AllEntries(radio.Tenant).Count;
        foreach (var path in new[] { "/radio/state", "/radio/contacts" })
        {
            var response = await staffB.Get(path);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(ErrorCodes.NoRadioHere, await HubClient.Code(response));
        }
        var sendAsB = await staffB.Post("/radio/send", new JsonObject { ["incidentId"] = radio.IncidentId, ["counterpartyId"] = radio.Hans, ["text"] = "sent by B in A's name", ["operator"] = "B" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, sendAsB.StatusCode);
        Assert.Equal(ErrorCodes.NoRadioHere, await HubClient.Code(sendAsB));
        Assert.Equal(sendsBefore, radio.Script.Sends.Count);
        Assert.Equal(entriesA, box.Store.AllEntries(radio.Tenant).Count);
        Assert.Equal(before, Snapshot(box, tenantB));
        AdversarialRig.AssertNoSecretIn(box.Logs, ["888888", HubFixture.StaffPassword, HubFixture.AdminPassword, staffB.Cookie!, admin.Cookie!]);
    }

    // The box portal's routes belong to the box's own association: a device of another tenant on a
    // box (a store with two associations) reads and changes nothing of the box.
    [Fact]
    public async Task Box_routes_from_a_device_of_another_association_are_404()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("A's admin at the table");
        var tenantB = Ulids.New();
        box.Store.EnsureAssociation(tenantB, Passwords.Hash(HubFixture.StaffPassword, 1000), Passwords.Hash(HubFixture.AdminPassword, 1000), box.Clock.Now);
        box.Store.CreateInvitation(tenantB, "999999", Roles.Staff, null, null, box.Clock.Now, box.Clock.Now.AddMinutes(5));
        var staffB = box.NewClient();
        await staffB.EnrollWithCode("999999", "B's laptop");
        // B's admin: the role is read off the device row on every request.
        var adminB = box.NewClient();
        await adminB.EnrollWithCode(await staffB.Invite(), "B's admin");
        var row = Fields.Clone(box.Store.Device(tenantB, adminB.DeviceId!)!.Device);
        row["role"] = Roles.Admin;
        row["updatedAt"] = Timestamps.Wire(box.Clock.Now.AddSeconds(1));
        box.Store.UpsertDevice(tenantB, row, DeviceKeys.Thumbprint(Devices.PublicKey(row)));
        Assert.Equal(Roles.Admin, Fields.String(await HubClient.Json(await adminB.Get("/auth/me")), "role"));

        var files = box.Services.GetRequiredService<Box.BoxFiles>();
        var config = new JsonObject
        {
            ["association"] = new JsonObject { ["name"] = "B takes the box", ["boxName"] = "evil" },
            ["wifi"] = new JsonObject { ["ssid"] = "Evil", ["passphrase"] = "evil-passphrase-1" },
            ["uplink"] = new JsonObject { ["kind"] = "none" },
            ["certificate"] = new JsonObject { ["provider"] = "manual" },
            ["timezone"] = "Europe/Copenhagen",
        };
        foreach (var client in new[] { staffB, adminB })
        {
            foreach (var (method, path, body, adminOnly) in new (HttpMethod, string, JsonNode?, bool)[]
            {
                (HttpMethod.Get, "/box/status", null, false),
                (HttpMethod.Get, "/box/config", null, true),
                (HttpMethod.Put, "/box/config", config, true),
                (HttpMethod.Post, "/box/apply", null, true),
                (HttpMethod.Post, "/box/reboot", null, true),
                (HttpMethod.Post, "/box/factory-reset", new JsonObject { ["confirm"] = "factory reset" }, true),
                (HttpMethod.Get, "/box/verify-journal", null, false),
                (HttpMethod.Post, "/box/verify-journal", null, false),
            })
            {
                var response = await client.Send(method, path, body);
                // B's staff device hits the role first on the admin routes (403, as any staff
                // device does); B's admin, and B's staff where staff may read, get the 404 that
                // says nothing.
                if (client == staffB && adminOnly)
                {
                    await AdversarialRig.AssertStatus(HttpStatusCode.Forbidden, response);
                }
                else
                {
                    await AdversarialRig.AssertStatus(HttpStatusCode.NotFound, response);
                    Assert.Equal(ErrorCodes.NotFound, await HubClient.Code(response));
                }
            }
        }
        Assert.False(files.Exists(files.Config), "B's configuration was not written");
        Assert.False(files.Exists(files.RebootFlag));
        Assert.False(files.Exists(files.FactoryResetFlag));
        Assert.False(files.Exists(files.ApplyFlag));
        // The box's own admin still has its portal.
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/box/status")).StatusCode);
        // B's POST ran nothing: the box holds no report until its own admin asks for one.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Get("/box/verify-journal")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Post("/box/verify-journal")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/box/verify-journal")).StatusCode);
        AdversarialRig.AssertNoSecretIn(box.Logs, ["999999", "evil-passphrase-1", staffB.Cookie!, adminB.Cookie!, admin.Cookie!]);
    }

    private static string Snapshot(HubFixture hub, string associationId)
    {
        return string.Join("\n", hub.Store.AllEntries(associationId).Select(Fields.Serialize))
            + "\n" + string.Join("\n", hub.Store.AllIncidents(associationId).Select(Fields.Serialize))
            + "\n" + string.Join("\n", hub.Store.AllRegisterEntries(associationId).Select(Fields.Serialize));
    }
}
