using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// The sync routes and the ownership rule (sync-protocol.md), tenant isolation per route family,
// and the round between two hubs' devices.
public sealed class SyncTests : IClassFixture<HubFixture>
{
    private readonly HubFixture hub;

    public SyncTests(HubFixture hub)
    {
        this.hub = hub;
    }

    [Fact]
    public async Task A_staff_push_of_another_device_s_entry_is_not_your_device_or_bad_signature_entry_by_entry()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var other = hub.NewClient();
        await other.EnrollWithCode(await client.Invite(), "the other laptop");
        var envelope = client.OwnWalkthrough();
        // The first entry claims the other device's id and carries that device's own, valid
        // signature (a relayed entry): the signature holds, but a staff session pushes only its
        // own device's entries.
        var relayed = (JsonObject)envelope["entries"]![0]!;
        relayed["deviceId"] = other.DeviceId;
        relayed["signature"] = other.Sign(relayed);
        // The second claims the other device's id and is signed by this device's key: the claimed
        // device never made that signature (P4-16; the acceptance's "an entry claiming another
        // device's id is rejected with bad_signature").
        var forged = (JsonObject)envelope["entries"]![1]!;
        forged["deviceId"] = other.DeviceId;
        forged["signature"] = client.Sign(forged);
        // The sixth claims a device nobody enrolled: there is no key to check, unknown_device.
        var stranger = (JsonObject)envelope["entries"]![5]!;
        stranger["deviceId"] = Fixtures.Device;
        var result = await client.Push(envelope);
        var rejected = result["rejected"]!.AsArray().Select(r => (JsonObject)r!).ToDictionary(r => Fields.RequireString(r, "id"), r => Fields.RequireString(r, "reason"));
        Assert.Equal(RejectReasons.NotYourDevice, rejected[client.Id(Fixtures.W.Order1)]);
        Assert.Equal(RejectReasons.BadSignature, rejected[client.Id(Fixtures.W.Order1Pending)]);
        Assert.Equal(RejectReasons.UnknownDevice, rejected[client.Id(Fixtures.W.Note)]);
        Assert.All(result["rejected"]!.AsArray(), r => Assert.Equal(RejectKinds.Entry, Fields.String((JsonObject)r!, "kind")));
        // The rest was stored: the batch is never rejected for one bad object.
        Assert.True(result["accepted"]!.GetValue<long>() >= 6);
        Assert.Null(hub.Store.Entry(hub.HomeAssociationId, client.Id(Fixtures.W.Order1Pending)));
        // Every rejection is an audit row naming the reason and the id, never the entry.
        var audit = await HubClient.Json(await client.Get("/admin/audit?limit=100"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.EntryRejected && Fields.String((JsonObject)r!, "detail") == RejectReasons.BadSignature + " " + client.Id(Fixtures.W.Order1Pending));
    }

    [Fact]
    public async Task A_modified_or_unsigned_entry_is_refused_and_the_flag_lets_an_unsigned_one_through()
    {
        var association = Ulids.New();
        using var own = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "sig");
        var client = own.NewClient();
        await client.EnrollWithAdminPassword();
        var envelope = client.OwnWalkthrough();
        // Signed, then changed: the signature no longer covers the bytes.
        var changed = (JsonObject)envelope["entries"]![5]!;
        changed["text"] = Fields.RequireString(changed, "text") + " (edited after signing)";
        // Never signed.
        var unsigned = (JsonObject)envelope["entries"]![6]!;
        unsigned.Remove("signature");
        var result = await client.Post("/sync/entries", envelope);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var body = await HubClient.Json(result);
        var rejected = body["rejected"]!.AsArray().Select(r => (JsonObject)r!).ToDictionary(r => Fields.RequireString(r, "id"), r => Fields.RequireString(r, "reason"));
        Assert.Equal(RejectReasons.BadSignature, rejected[client.Id(Fixtures.W.Note)]);
        Assert.Equal(RejectReasons.SignatureRequired, rejected[client.Id(Fixtures.W.Courier2)]);
        Assert.Null(own.Store.Entry(association, client.Id(Fixtures.W.Note)));
        Assert.Null(own.Store.Entry(association, client.Id(Fixtures.W.Courier2)));
        // The signed, unchanged entries went in.
        Assert.NotNull(own.Store.Entry(association, client.Id(Fixtures.W.Order1)));
        Assert.True(own.Store.Association(association)!.RequireSignatures);

        // The flag off: the unsigned entry is taken, the modified one is still refused — a
        // signature that is there must verify.
        own.Store.SetRequireSignatures(association, false, own.Clock.Now);
        var again = await HubClient.Json(await client.Post("/sync/entries", envelope));
        var rejectedAgain = again["rejected"]!.AsArray().Select(r => (JsonObject)r!).ToDictionary(r => Fields.RequireString(r, "id"), r => Fields.RequireString(r, "reason"));
        Assert.Equal(RejectReasons.BadSignature, rejectedAgain[client.Id(Fixtures.W.Note)]);
        Assert.False(rejectedAgain.ContainsKey(client.Id(Fixtures.W.Courier2)));
        Assert.NotNull(own.Store.Entry(association, client.Id(Fixtures.W.Courier2)));
        own.Store.SetRequireSignatures(association, true, own.Clock.Now);
        Assert.True(own.Store.Association(association)!.RequireSignatures);
    }

    [Fact]
    public async Task The_hub_s_own_entries_carry_its_signature_and_verify_against_its_published_key()
    {
        // A hub of its own: the shared fixture's deviceSeq run under the hub's id is taken by the
        // peer test above.
        using var hub = new HubFixture(HubOptions.RoleInternet, name: "own");
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        await client.Push(client.OwnWalkthrough());
        var stored = hub.Store.AppendHubEntry(hub.HomeAssociationId, new JsonObject
        {
            ["incidentId"] = client.Id(Fixtures.Incident),
            ["timestamp"] = Timestamps.Wire(hub.Clock.Now),
            ["clockTrust"] = ClockTrusts.Unknown,
            ["operator"] = "hub",
            ["type"] = EntryTypes.Note,
            ["text"] = "the hub's own",
        });
        var identity = await HubClient.Json(await hub.NewClient().Get("/.well-known/bcentral-hub.json"));
        using var key = DeviceKeys.FromJwk((JsonObject)identity["publicKey"]!)!;
        Assert.True(Signing.VerifyEntry(stored, [key]));
        // Read back through /sync/since exactly as stored, signature included.
        var page = await HubClient.Json(await client.Get($"/sync/since?device={hub.HubId}&seq=0"));
        var read = page["entries"]!.AsArray().Select(e => (JsonObject)e!).Single(e => Fields.String(e, "id") == Fields.String(stored, "id"));
        Assert.Equal(Fields.String(stored, "signature"), Fields.String(read, "signature"));
        // And the hub's device row carries the same key, so a peer verifies them too.
        var devices = await HubClient.Json(await client.Get("/sync/devices"));
        var self = devices["devices"]!.AsArray().Select(d => (JsonObject)d!).Single(d => Fields.String(d, "deviceId") == hub.HubId);
        Assert.Equal(Fields.Serialize(identity["publicKey"]!), Fields.Serialize(self["publicKey"]!));
    }

    [Fact]
    public async Task Radio_facts_from_a_staff_device_are_hub_only_and_the_rest_is_stored()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var result = await client.Push(client.OwnWalkthrough());
        var rejected = result["rejected"]!.AsArray().Select(r => (JsonObject)r!).ToDictionary(r => Fields.RequireString(r, "id"), r => Fields.RequireString(r, "reason"));
        // The mesh message_in and the radio's sent / delivered are the hub's to write; pending,
        // the courier record, the note, the point, the correction and the closes are the device's.
        Assert.Equal(new Dictionary<string, string>
        {
            [client.Id(Fixtures.W.Order1Sent)] = RejectReasons.HubOnly,
            [client.Id(Fixtures.W.Order1Delivered)] = RejectReasons.HubOnly,
            [client.Id(Fixtures.W.FreeTextIn)] = RejectReasons.HubOnly,
            [client.Id(Fixtures.W.TaggedIn)] = RejectReasons.HubOnly,
        }, rejected);
        // 1 incident + 1 register entry + 9 entries (the assignment is the device's, P4-14).
        Assert.Equal(11, result["accepted"]!.GetValue<long>());
        Assert.Equal(0, result["known"]!.GetValue<long>());

        // Pushed again: everything known, the same four rejected.
        var again = await client.Push(client.OwnWalkthrough());
        Assert.Equal(0, again["accepted"]!.GetValue<long>());
        Assert.Equal(11, again["known"]!.GetValue<long>());
        Assert.Equal(4, again["rejected"]!.AsArray().Count);

        // Audit rows name the rejections, never the entry's text.
        var audit = await HubClient.Json(await client.Get("/admin/audit?limit=100"));
        var rows = audit["rows"]!.AsArray().Select(r => (JsonObject)r!).Where(r => Fields.String(r, "event") == AuditEvents.EntryRejected).ToList();
        Assert.Contains(rows, r => Fields.String(r, "detail") == RejectReasons.HubOnly + " " + client.Id(Fixtures.W.FreeTextIn));
    }

    [Fact]
    public async Task An_unknown_or_foreign_incident_is_unknown_incident()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var envelope = client.OwnWalkthrough();
        envelope["incidents"] = new JsonArray();
        var result = await client.Push(envelope);
        Assert.All(result["rejected"]!.AsArray(), r => Assert.Contains(Fields.String((JsonObject)r!, "reason"), new[] { RejectReasons.UnknownIncident, RejectReasons.HubOnly }));
        Assert.Contains(result["rejected"]!.AsArray(), r => Fields.String((JsonObject)r!, "id") == client.Id(Fixtures.W.Note) && Fields.String((JsonObject)r!, "reason") == RejectReasons.UnknownIncident);

        // Another tenant's incident is just as unknown: a second association on this hub holds
        // this very incident; this device's push still says unknown_incident.
        var tenantB = Fixtures.OtherTenant;
        var theirs = client.OwnWalkthrough();
        theirs["deviceId"] = Fixtures.Device;
        foreach (var entry in theirs["entries"]!.AsArray())
        {
            entry!["deviceId"] = Fixtures.Device;
        }
        Union.Import(hub.Store, tenantB, theirs);
        Assert.NotNull(hub.Store.Incident(tenantB, client.Id(Fixtures.Incident)));
        var foreign = await client.Push(envelope);
        Assert.Contains(foreign["rejected"]!.AsArray(), r => Fields.String((JsonObject)r!, "id") == client.Id(Fixtures.W.Note) && Fields.String((JsonObject)r!, "reason") == RejectReasons.UnknownIncident);
    }

    [Fact]
    public async Task A_bad_envelope_is_400_with_a_pointer_and_a_bad_object_is_rejected_with_one()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var noFormat = client.OwnWalkthrough();
        noFormat.Remove("exportedAt");
        var response = await client.Post("/sync/entries", noFormat);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await HubClient.Json(response);
        Assert.Equal(ErrorCodes.InvalidBody, Fields.String(error, "code"));
        Assert.Equal("/exportedAt", Fields.String((JsonObject)error["details"]!, "pointer"));

        var badEntry = client.OwnWalkthrough();
        badEntry["entries"]![5]!.AsObject().Remove("text");
        var result = await client.Push(badEntry);
        var invalid = Assert.Single(result["rejected"]!.AsArray().Select(r => (JsonObject)r!), r => Fields.String(r, "reason") == RejectReasons.InvalidSchema);
        Assert.Equal(client.Id(Fixtures.W.Note), Fields.String(invalid, "id"));
        Assert.Equal("/text", Fields.String(invalid, "pointer"));
    }

    [Fact]
    public async Task Summary_since_and_the_mutable_shapes_read_back_what_was_pushed()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var before = hub.Clock.Now.AddSeconds(-1);
        await client.Push(client.OwnWalkthrough());

        var summary = await HubClient.Json(await client.Get("/sync/summary"));
        Assert.Equal(hub.HubId, Fields.String(summary, "hubId"));
        var mine = summary["devices"]!.AsArray().Select(d => (JsonObject)d!).Single(d => Fields.String(d, "deviceId") == client.DeviceId);
        Assert.Equal(12, mine["maxSeq"]!.GetValue<long>());
        // The newest stamps are the hub's own (P5-02), not the walkthrough's 18:00 and 18:05.
        Assert.True(Timestamps.Parse(Fields.RequireString(summary, "incidentsUpdatedAt")) > before);
        Assert.True(Timestamps.Parse(Fields.RequireString(summary, "registerUpdatedAt")) > before);
        Assert.NotNull(Fields.String(summary, "devicesUpdatedAt"));
        Assert.True(summary["eventSeq"]!.GetValue<long>() > 0);

        var page1 = await HubClient.Json(await client.Get($"/sync/since?device={client.DeviceId}&seq=0&limit=5"));
        Assert.Equal(5, page1["entries"]!.AsArray().Count);
        // The page holds deviceSeq 1, 2, 6, 7, 8 (3–5 were hub_only); nextSeq is the last one.
        Assert.Equal(8, page1["nextSeq"]!.GetValue<long>());
        var page2 = await HubClient.Json(await client.Get($"/sync/since?device={client.DeviceId}&seq=8&limit=5"));
        // 9, 10, 11, 12: the tagged message_in (13) is hub_only too.
        Assert.Equal(4, page2["entries"]!.AsArray().Count);
        Assert.Null(page2["nextSeq"]);
        Assert.Equal(client.Id(Fixtures.W.IncidentClosed), Fields.String((JsonObject)page2["entries"]![2]!, "id"));

        var incidents = await HubClient.Json(await client.Get("/sync/incidents"));
        var incident = incidents["incidents"]!.AsArray().Select(i => (JsonObject)i!).Single(i => Fields.String(i, "id") == client.Id(Fixtures.Incident));
        Assert.Null(incidents["next"]);
        // `since` is the hub's stamp: after the incident's own, it is not on the page.
        var after = await HubClient.Json(await client.Get("/sync/incidents?since=" + Uri.EscapeDataString(Fields.RequireString(incident, "updatedAt"))));
        Assert.DoesNotContain(after["incidents"]!.AsArray(), i => Fields.String((JsonObject)i!, "id") == client.Id(Fixtures.Incident));
        var register = await HubClient.Json(await client.Get("/sync/register?since=2026-10-28T18:00:00Z"));
        Assert.Contains(register["register"]!.AsArray(), r => Fields.String((JsonObject)r!, "id") == client.Id(Fixtures.Hans) && Fields.String((JsonObject)r!, "label") == "Hans");

        var devices = await HubClient.Json(await client.Get("/sync/devices"));
        var device = devices["devices"]!.AsArray().Select(d => (JsonObject)d!).Single(d => Fields.String(d, "deviceId") == client.DeviceId);
        Assert.Equal("Thomas' laptop", Fields.String(device, "name"));
        Assert.Equal(Roles.Admin, Fields.String(device, "role"));
        Assert.NotNull(device["publicKey"]);
        Assert.Null(device["lastSeenAt"]);
        Assert.DoesNotContain("secret", Fields.Serialize(device), StringComparison.OrdinalIgnoreCase);
        // The hub itself is a device of role hub.
        Assert.Contains(devices["devices"]!.AsArray(), d => Fields.String((JsonObject)d!, "deviceId") == hub.HubId && Fields.String((JsonObject)d!, "role") == Roles.Hub);

        // Bad parameters are 400 with the parameter as pointer; an unknown device is 404.
        var badSeq = await client.Get($"/sync/since?device={client.DeviceId}&seq=-1");
        Assert.Equal(HttpStatusCode.BadRequest, badSeq.StatusCode);
        Assert.Equal("/seq", Fields.String((JsonObject)(await HubClient.Json(badSeq))["details"]!, "pointer"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Get("/sync/since?seq=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Get("/sync/incidents?since=yesterday")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Get("/sync/register?next=not-a-cursor")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get($"/sync/since?device={Fixtures.Device}&seq=0")).StatusCode);
    }

    [Fact]
    public async Task A_client_s_updatedAt_is_ignored_the_hub_stamps_and_a_hub_s_stamp_is_kept()
    {
        // A hub of its own: the Debug lines and the stamps are this test's alone.
        var association = Ulids.New();
        using var own = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "stamp");
        var client = own.NewClient();
        await client.EnrollWithAdminPassword();
        var before = own.Clock.Now.AddSeconds(-1);
        var envelope = client.OwnWalkthrough();
        await client.Push(envelope);
        var hansId = client.Id(Fixtures.Hans);
        var incidentId = client.Id(Fixtures.Incident);

        // Stored under the hub's stamp, not the walkthrough's 18:05 and 18:00.
        var first = Stamp(own.Store.RegisterEntry(association, hansId)!);
        Assert.True(first > before && first <= own.Clock.Now.AddSeconds(1));
        var incidentStamp = Stamp(own.Store.Incident(association, incidentId)!);
        Assert.True(incidentStamp > before && incidentStamp <= own.Clock.Now.AddSeconds(1));
        // The pull gives the stamp out, and the client's value is logged at Debug and nowhere above.
        var pulled = (await HubClient.Json(await client.Get("/sync/register")))["register"]!.AsArray().Select(r => (JsonObject)r!).Single(r => Fields.String(r, "id") == hansId);
        Assert.Equal(first, Stamp(pulled));
        Assert.Contains(own.Logs.Lines, line => line.StartsWith("Debug ", StringComparison.Ordinal) && line.Contains(hansId, StringComparison.Ordinal) && line.Contains("2026-10-28T18:05:00Z", StringComparison.Ordinal) && line.Contains("ignored", StringComparison.Ordinal));
        Assert.DoesNotContain(own.Logs.Lines, line => !line.StartsWith("Debug ", StringComparison.Ordinal) && !line.StartsWith("Trace ", StringComparison.Ordinal) && line.Contains("2026-10-28T18:05:00Z", StringComparison.Ordinal));

        // The same content again — whatever updatedAt it claims — is known, and the stamp stays.
        var same = Fields.Clone((JsonObject)envelope["register"]![0]!);
        same["updatedAt"] = "2099-01-01T00:00:00Z";
        var known = await client.Push(Fixtures.Envelope(client.DeviceId!, [], [same], []));
        Assert.Equal(0, known["accepted"]!.GetValue<long>());
        Assert.Equal(1, known["known"]!.GetValue<long>());
        Assert.Equal(first, Stamp(own.Store.RegisterEntry(association, hansId)!));
        // The answer says under which stamp the hub holds it (P5-16), known or accepted alike.
        var knownStamp = (JsonObject)Assert.Single(known["stamped"]!.AsArray())!;
        Assert.Equal(hansId, Fields.String(knownStamp, "id"));
        Assert.Equal(RejectKinds.Register, Fields.String(knownStamp, "kind"));
        Assert.Equal(first, Stamp(knownStamp));

        // An edit from a laptop whose clock is a lifetime ahead is stamped now, not in 2099.
        var ahead = Fields.Clone(same);
        ahead["street"] = "Strandvejen 4";
        var taken = await client.Push(Fixtures.Envelope(client.DeviceId!, [], [ahead], []));
        Assert.Equal(1, taken["accepted"]!.GetValue<long>());
        var second = Stamp(own.Store.RegisterEntry(association, hansId)!);
        Assert.True(second > first && second <= own.Clock.Now.AddSeconds(1));
        Assert.Equal(second, Stamp((JsonObject)Assert.Single(taken["stamped"]!.AsArray())!));
        Assert.Equal("Strandvejen 4", Fields.String(own.Store.RegisterEntry(association, hansId)!, "street"));

        // An edit from a laptop whose clock stopped in 2000 is the newest all the same: the last
        // write to arrive wins, and its stamp is after the one it replaces.
        var behind = Fields.Clone(same);
        behind["street"] = "Strandvejen 6";
        behind["updatedAt"] = "2000-01-01T00:00:00Z";
        var late = await client.Push(Fixtures.Envelope(client.DeviceId!, [], [behind], []));
        Assert.Equal(1, late["accepted"]!.GetValue<long>());
        var third = Stamp(own.Store.RegisterEntry(association, hansId)!);
        Assert.True(third > second);
        Assert.Equal("Strandvejen 6", Fields.String(own.Store.RegisterEntry(association, hansId)!, "street"));

        // An incident: a rename is stamped, a flipped drill flag is refused as before.
        var renamed = Fields.Clone((JsonObject)envelope["incidents"]![0]!);
        renamed["name"] = "Skybrud, omdøbt";
        renamed["updatedAt"] = "2001-01-01T00:00:00Z";
        var renamedResult = await client.Push(Fixtures.Envelope(client.DeviceId!, [renamed], [], []));
        Assert.Equal(1, renamedResult["accepted"]!.GetValue<long>());
        Assert.True(Stamp(own.Store.Incident(association, incidentId)!) > incidentStamp);
        var renamedStamp = (JsonObject)Assert.Single(renamedResult["stamped"]!.AsArray())!;
        Assert.Equal(incidentId, Fields.String(renamedStamp, "id"));
        Assert.Equal(RejectKinds.Incident, Fields.String(renamedStamp, "kind"));
        Assert.Equal(Stamp(own.Store.Incident(association, incidentId)!), Stamp(renamedStamp));
        var flipped = Fields.Clone(renamed);
        flipped["drill"] = !(Fields.Boolean(renamed, "drill") ?? false);
        var refused = (JsonObject)Assert.Single((await client.Push(Fixtures.Envelope(client.DeviceId!, [flipped], [], [])))["rejected"]!.AsArray())!;
        Assert.Equal("/drill", Fields.String(refused, "pointer"));

        // Between hubs the stamp is kept and the newest wins: a hub session's older version is
        // known, its newer one is stored exactly as stamped.
        var pairing = own.Services.GetRequiredService<Invitations>().MintPairing(association, "boxs").Code;
        var peer = own.NewClient();
        await peer.EnrollWithCode(pairing, "boxs");
        await peer.LoginOrThrow();
        var older = Fields.Clone(behind);
        older["street"] = "Strandvejen 8";
        older["updatedAt"] = Timestamps.Wire(third.AddMinutes(-1));
        var stale = await peer.Push(Fixtures.Envelope(peer.DeviceId!, [], [older], []));
        Assert.Equal(1, stale["known"]!.GetValue<long>());
        Assert.Equal("Strandvejen 6", Fields.String(own.Store.RegisterEntry(association, hansId)!, "street"));
        var newer = Fields.Clone(older);
        newer["updatedAt"] = "2099-06-01T12:00:00.000Z";
        var fresh = await peer.Push(Fixtures.Envelope(peer.DeviceId!, [], [newer], []));
        Assert.Equal(1, fresh["accepted"]!.GetValue<long>());
        Assert.Equal("2099-06-01T12:00:00.000Z", Fields.String(own.Store.RegisterEntry(association, hansId)!, "updatedAt"));
        // A hub's push is answered no stamps: the ones it sent are kept.
        Assert.Empty(stale["stamped"]!.AsArray());
        Assert.Empty(fresh["stamped"]!.AsArray());

        // And a client's edit after that is still the newest: one millisecond after the stamp it
        // replaces when the hub's clock is not ahead of it.
        var last = Fields.Clone(same);
        last["street"] = "Strandvejen 10";
        Assert.Equal(1, (await client.Push(Fixtures.Envelope(client.DeviceId!, [], [last], [])))["accepted"]!.GetValue<long>());
        Assert.Equal("2099-06-01T12:00:00.001Z", Fields.String(own.Store.RegisterEntry(association, hansId)!, "updatedAt"));
    }

    private static DateTimeOffset Stamp(JsonObject obj)
    {
        return Timestamps.Parse(Fields.RequireString(obj, "updatedAt"));
    }

    [Fact]
    public async Task Cross_tenant_ids_are_404_and_tenants_cannot_read_write_or_enumerate_each_other()
    {
        // Tenant A: this hub's home association. Tenant B: a second association on the same hub,
        // with a staff device enrolled through an invitation row of its own.
        var a = hub.NewClient();
        await a.EnrollWithAdminPassword();
        await a.Push(a.OwnWalkthrough());

        var tenantB = Ulids.New();
        hub.Store.EnsureAssociation(tenantB, Passwords.Hash(HubFixture.StaffPassword, 1000), Passwords.Hash(HubFixture.AdminPassword, 1000), hub.Clock.Now);
        hub.Store.CreateInvitation(tenantB, "777777", Roles.Staff, null, null, hub.Clock.Now, hub.Clock.Now.AddMinutes(5));
        var b = hub.NewClient();
        var enrolled = await b.EnrollWithCode("777777", "B's laptop");
        Assert.Equal(tenantB, Fields.String(enrolled, "associationId"));

        // Entries: B's summary is empty of A's device; A's device is 404 in B.
        var summary = await HubClient.Json(await b.Get("/sync/summary"));
        Assert.DoesNotContain(summary["devices"]!.AsArray(), d => Fields.String((JsonObject)d!, "deviceId") == a.DeviceId);
        Assert.Null(summary["incidentsUpdatedAt"]);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Get($"/sync/since?device={a.DeviceId}&seq=0")).StatusCode);
        // Register and incidents: nothing of A's.
        Assert.Empty((await HubClient.Json(await b.Get("/sync/register")))["register"]!.AsArray());
        Assert.Empty((await HubClient.Json(await b.Get("/sync/incidents")))["incidents"]!.AsArray());
        // Devices: only B's.
        var devices = (await HubClient.Json(await b.Get("/sync/devices")))["devices"]!.AsArray();
        Assert.All(devices, d => Assert.Equal(tenantB, Fields.String((JsonObject)d!, "associationId")));
        Assert.DoesNotContain(devices, d => Fields.String((JsonObject)d!, "deviceId") == a.DeviceId);
        // Writes: B pushing A's incident id gets unknown_incident, and A's store is untouched.
        var push = b.OwnWalkthrough();
        push["incidents"] = new JsonArray();
        var result = await b.Push(push);
        Assert.All(result["rejected"]!.AsArray(), r => Assert.NotEqual(RejectReasons.NotYourDevice, Fields.String((JsonObject)r!, "reason")));
        Assert.Equal(9, hub.Store.AllEntries(hub.HomeAssociationId).Count(e => Fields.String(e, "deviceId") == a.DeviceId));
        Assert.DoesNotContain(hub.Store.AllEntries(tenantB), e => Fields.String(e, "deviceId") == a.DeviceId);
        // Admin and peers: B's staff cannot read A's devices (403 is the role, and the list
        // would be B's anyway); A's admin cannot revoke B's device (404).
        Assert.Equal(HttpStatusCode.NotFound, (await a.Delete("/admin/devices/" + b.DeviceId)).StatusCode);
        var aDevices = await HubClient.JsonArray(await a.Get("/admin/devices"));
        Assert.DoesNotContain(aDevices, d => Fields.String((JsonObject)d!, "deviceId") == b.DeviceId);
        Assert.Empty(await HubClient.JsonArray(await b.Get("/peers")));
        Assert.Equal(HttpStatusCode.NotFound, (await a.Delete("/peers/" + Ulids.New())).StatusCode);
        // B's cookie carries B's tenant; a cookie that names A's tenant with B's token is nobody.
        var forged = a.Cookie!.Split('.')[0] + "." + b.Cookie!.Split('.')[1];
        var stranger = hub.NewClient();
        stranger.Cookie = forged;
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.Get("/sync/summary")).StatusCode);
    }

    [Fact]
    public async Task A_full_round_client_A_pushes_client_B_summary_since_has_it()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var a = hub.NewClient();
        await a.EnrollWithCode(await admin.Invite(), "laptop A");
        var b = hub.NewClient();
        await b.EnrollWithCode(await admin.Invite(), "laptop B");

        var pushed = await a.Push(a.OwnWalkthrough());
        Assert.Equal(11, pushed["accepted"]!.GetValue<long>());

        // B's round: summary, the mutable shapes, then entries per device above its watermark.
        var summary = await HubClient.Json(await b.Get("/sync/summary"));
        var aMark = summary["devices"]!.AsArray().Select(d => (JsonObject)d!).Single(d => Fields.String(d, "deviceId") == a.DeviceId);
        Assert.Equal(12, aMark["maxSeq"]!.GetValue<long>());
        var register = await HubClient.Json(await b.Get("/sync/register"));
        Assert.Contains(register["register"]!.AsArray(), r => Fields.String((JsonObject)r!, "id") == a.Id(Fixtures.Hans));
        var incidents = await HubClient.Json(await b.Get("/sync/incidents"));
        Assert.Contains(incidents["incidents"]!.AsArray(), i => Fields.String((JsonObject)i!, "id") == a.Id(Fixtures.Incident));
        var entries = new List<JsonObject>();
        long seq = 0;
        while (true)
        {
            var page = await HubClient.Json(await b.Get($"/sync/since?device={a.DeviceId}&seq={seq}&limit=3"));
            entries.AddRange(page["entries"]!.AsArray().Select(e => (JsonObject)e!));
            if (page["nextSeq"] is null)
            {
                break;
            }
            seq = page["nextSeq"]!.GetValue<long>();
        }
        Assert.Equal(9, entries.Count);
        Assert.Equal(new[] { 1L, 2, 6, 7, 8, 9, 10, 11, 12 }, entries.Select(e => Fields.RequireInteger(e, "deviceSeq")));
        // Exactly as stored: the entry B reads equals the entry A pushed.
        var expected = a.OwnWalkthrough()["entries"]!.AsArray().Select(e => (JsonObject)e!).First(e => Fields.String(e, "id") == a.Id(Fixtures.W.Note));
        Assert.Equal(Jcs.Serialize(expected), Jcs.Serialize(entries.First(e => Fields.String(e, "id") == a.Id(Fixtures.W.Note))));
    }

    [Fact]
    public async Task Devices_sync_as_tenant_data_and_an_enrolled_device_logs_in_on_the_second_hub()
    {
        // Two hubs of one association: the device enrolled on A is pushed to B by a hub-role
        // session (as the peer round does), then logs in on B with the staff password.
        var association = Ulids.New();
        using var hubA = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "a");
        using var hubB = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "b");
        var admin = hubA.NewClient();
        await admin.EnrollWithAdminPassword();
        var laptop = hubA.NewClient();
        await laptop.EnrollWithCode(await admin.Invite(), "laptop");

        var devices = await HubClient.Json(await laptop.Get("/sync/devices"));
        var mine = devices["devices"]!.AsArray().Select(d => (JsonObject)d!).Single(d => Fields.String(d, "deviceId") == laptop.DeviceId);

        // Not yet known on B.
        var onB = hubB.NewClient();
        onB.Key.ImportParameters(laptop.Key.ExportParameters(true));
        onB.DeviceId = laptop.DeviceId;
        var before = await onB.Login(HubFixture.StaffPassword);
        Assert.Equal(HttpStatusCode.Forbidden, before.StatusCode);
        Assert.Equal(ErrorCodes.DeviceNotEnrolled, await HubClient.Code(before));

        // A peer (role hub) pushes the device row; a staff session may not.
        // The code is minted for a box name and the box enrols under it (P4-18: name_mismatch otherwise).
        var pairing = hubB.Services.GetRequiredService<Invitations>().MintPairing(association, "boxa").Code;
        var peer = hubB.NewClient();
        await peer.EnrollWithCode(pairing, "boxa");
        await peer.LoginOrThrow();
        var me = await HubClient.Json(await peer.Get("/auth/me"));
        Assert.Equal(Roles.Hub, Fields.String(me, "role"));
        var push = new JsonObject { ["hubId"] = hubA.HubId, ["devices"] = new JsonArray(Fields.Clone(mine)) };
        var staffPush = await hubB.NewClient().Post("/sync/devices", push);
        Assert.Equal(HttpStatusCode.Unauthorized, staffPush.StatusCode);
        var result = await HubClient.Json(await peer.Post("/sync/devices", push));
        Assert.Equal(1, result["accepted"]!.GetValue<long>());
        var again = await HubClient.Json(await peer.Post("/sync/devices", push));
        Assert.Equal(1, again["known"]!.GetValue<long>());

        // Now the laptop logs in on B: first contact asks for the password once.
        var first = await onB.Login();
        Assert.Equal(ErrorCodes.PasswordRequired, await HubClient.Code(first));
        await onB.LoginOrThrow(HubFixture.StaffPassword);
        var meB = await HubClient.Json(await onB.Get("/auth/me"));
        Assert.Equal(laptop.DeviceId, Fields.String(meB, "deviceId"));
        Assert.Equal(Roles.Staff, Fields.String(meB, "role"));

        // A revocation pushed from A is sticky on B and ends the laptop's session there.
        var revoked = Fields.Clone(mine);
        revoked["revoked"] = true;
        revoked["revokedAt"] = Timestamps.Wire(hubB.Clock.Now);
        revoked["updatedAt"] = Timestamps.Wire(hubB.Clock.Now.AddSeconds(1));
        await peer.Post("/sync/devices", new JsonObject { ["hubId"] = hubA.HubId, ["devices"] = new JsonArray(revoked) });
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(await onB.Get("/sync/summary")));
        var rename = Fields.Clone(mine);
        rename["name"] = "renamed";
        rename["updatedAt"] = Timestamps.Wire(hubB.Clock.Now.AddMinutes(1));
        var renamed = await HubClient.Json(await peer.Post("/sync/devices", new JsonObject { ["hubId"] = hubA.HubId, ["devices"] = new JsonArray(rename) }));
        Assert.Equal(1, renamed["known"]!.GetValue<long>());

        // A device of another association is rejected without a word about it.
        var foreign = Fields.Clone(mine);
        foreign["associationId"] = Fixtures.OtherTenant;
        foreign["deviceId"] = Ulids.New();
        var foreignResult = await HubClient.Json(await peer.Post("/sync/devices", new JsonObject { ["hubId"] = hubA.HubId, ["devices"] = new JsonArray(foreign) }));
        var rejection = Assert.Single(foreignResult["rejected"]!.AsArray());
        Assert.Equal("/associationId", Fields.String((JsonObject)rejection!, "pointer"));
    }

    [Fact]
    public async Task A_hub_session_pushes_any_enrolled_device_and_an_unknown_one_is_unknown_device()
    {
        var pairing = hub.Services.GetRequiredService<Invitations>().MintPairing(hub.HomeAssociationId, "boxx").Code;
        var peer = hub.NewClient();
        await peer.EnrollWithCode(pairing, "boxx");
        var loginWithPassword = await peer.Login(HubFixture.StaffPassword);
        Assert.Equal(HttpStatusCode.OK, loginWithPassword.StatusCode);
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();

        // The admin's entries, pushed by the peer: accepted (incl. the radio facts? no — the
        // admin's device is not a hub, so those are hub_only even from a peer).
        var envelope = admin.OwnWalkthrough();
        var result = await peer.Push(envelope);
        Assert.Equal(11, result["accepted"]!.GetValue<long>());
        Assert.Equal(4, result["rejected"]!.AsArray().Count);

        // Under the hub's own device id and signed with the hub's key, the radio facts pass: the
        // hub writes them.
        var hubs = Fixtures.Walkthrough();
        hubs["deviceId"] = hub.HubId;
        foreach (var entry in hubs["entries"]!.AsArray())
        {
            entry!["deviceId"] = hub.HubId;
            entry["id"] = Ulids.New();
            if (entry["refersTo"] is not null && Fields.String((JsonObject)entry, "refersTo") != Fixtures.Incident)
            {
                entry.AsObject().Remove("refersTo");
                entry["type"] = EntryTypes.Note;
                entry.AsObject().Remove("newStatus");
                // The assignment (P4-14) turned into a note loses what only an assignment has.
                entry.AsObject().Remove("counterpartyId");
                entry.AsObject().Remove("assigned");
                entry["text"] = "x";
            }
        }
        using var hubKey = DeviceKeys.FromPkcs8(hub.Store.HubKey().Pkcs8PrivateKey);
        HubClient.SignAll(hubs, hubKey);
        var ownResult = await peer.Push(hubs);
        Assert.Empty(ownResult["rejected"]!.AsArray());

        // The same facts under the hub's id but signed by the peer's own key: bad_signature,
        // every one — a peer cannot write in the hub's name.
        var forged = Fixtures.Walkthrough();
        forged["deviceId"] = hub.HubId;
        foreach (var entry in forged["entries"]!.AsArray())
        {
            entry!["deviceId"] = hub.HubId;
            entry["id"] = Ulids.New();
        }
        HubClient.SignAll(forged, peer.Key);
        var forgedResult = await peer.Push(forged);
        Assert.Equal(13, forgedResult["rejected"]!.AsArray().Count);
        Assert.All(forgedResult["rejected"]!.AsArray(), r => Assert.Equal(RejectReasons.BadSignature, Fields.String((JsonObject)r!, "reason")));

        var unknown = admin.OwnWalkthrough();
        var strangerId = Ulids.New();
        unknown["entries"]![5]!["deviceId"] = strangerId;
        unknown["entries"]![5]!["id"] = Ulids.New();
        var unknownResult = await peer.Push(unknown);
        var rejected = Assert.Single(unknownResult["rejected"]!.AsArray().Select(r => (JsonObject)r!), r => Fields.String(r, "id") == Fields.String((JsonObject)unknown["entries"]![5]!, "id"));
        Assert.Equal(RejectReasons.UnknownDevice, Fields.String(rejected, "reason"));
    }

    [Fact]
    public async Task Radio_routes_answer_no_radio_here_and_box_routes_not_a_box()
    {
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var state = await client.Get("/radio/state");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, state.StatusCode);
        Assert.Equal(ErrorCodes.NoRadioHere, await HubClient.Code(state));
        var send = await client.Post("/radio/send", new JsonObject { ["incidentId"] = Fixtures.Incident, ["counterpartyId"] = Fixtures.Hans, ["text"] = "x", ["operator"] = "T" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, send.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hub.NewClient().Get("/radio/state")).StatusCode);

        var status = await client.Get("/box/status");
        Assert.Equal(HttpStatusCode.NotImplemented, status.StatusCode);
        Assert.Equal(ErrorCodes.NotABox, await HubClient.Code(status));
        Assert.Equal(HttpStatusCode.NotImplemented, (await client.Post("/box/reboot")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await client.Get("/box/verify-journal")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hub.NewClient().Get("/box/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hub.NewClient().Get("/box/verify-journal")).StatusCode);
    }
}
