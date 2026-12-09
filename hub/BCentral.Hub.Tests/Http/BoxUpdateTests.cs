using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Box;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
using BCentral.Hub.Tests.Radio;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// The portal's Updates routes (P5-11) against a fake /data directory: the agent is a test that
// publishes updates.json, takes the install flag and answers through the result file, as
// box/agent/box_update.py does.
public sealed class BoxUpdateTests
{
    private static readonly string AgentGolden = Path.Combine(Path.GetDirectoryName(Fixtures.ContractDirectory)!, "box", "agent", "golden", "status-full.json");

    private static JsonObject Release(string version, string state, string? reasonCode = null, string? reason = null, bool prerelease = false)
    {
        return new JsonObject
        {
            ["tag"] = "v" + version,
            ["version"] = version,
            ["name"] = "BCentral " + version,
            ["publishedAt"] = "2026-12-01T10:00:00Z",
            ["prerelease"] = prerelease,
            ["notes"] = "What changed.",
            ["sizeBytes"] = 734003200,
            ["schemaVersion"] = reasonCode == "schema_older" ? 4 : 5,
            ["state"] = state,
            ["reasonCode"] = reasonCode,
            ["reason"] = reason,
        };
    }

    // What the agent publishes: the contract's BoxUpdates but for `operationOpen`.
    private static JsonObject Published()
    {
        return new JsonObject
        {
            ["running"] = new JsonObject { ["version"] = "1.4.0", ["slot"] = "a" },
            ["repository"] = "twinoak/twinoak.bcentral",
            ["checkedAt"] = "2026-12-05T10:00:00Z",
            ["checkError"] = null,
            ["dataSchemaVersion"] = 5,
            ["releases"] = new JsonArray
            {
                Release("1.5.0", "newer"),
                Release("1.5.0-rc.1", "newer", prerelease: true),
                Release("1.4.0", "installed"),
                Release("1.3.0", "older"),
                Release("1.2.0", "cannot_install", "schema_older", "The data on this box is at schema version 5; 1.2.0 knows version 4. An older version does not open newer data."),
            },
            ["last"] = null,
        };
    }

    // The agent's status with the given update state and uplink.
    private static void WriteStatus(BoxFiles files, string state = "idle", bool uplink = true)
    {
        var status = Fields.ParseObject(File.ReadAllText(AgentGolden));
        var update = (JsonObject)status["update"]!;
        update["state"] = state;
        if (state == "idle")
        {
            update["tag"] = null;
            update["progress"] = null;
        }
        ((JsonObject)status["uplink"]!)["up"] = uplink;
        files.WriteJson(files.Status, status);
    }

    // The agent's half of POST /box/updates/install: takes the flag, answers naming the request.
    // With `recordId` the agent keeps its record of the update first, as box_update.py does: the
    // request's id and device, `started`.
    private static Task<JsonObject?> FakeAgent(BoxFiles files, bool accepted = true, string? code = null, string? reason = null, string? reasonCode = null, bool record = false)
    {
        return Task.Run(async () =>
        {
            for (var i = 0; i < 3000; i++)
            {
                var request = files.ReadJson(files.UpdateInstallFlag);
                if (request is not null)
                {
                    files.Delete(files.UpdateInstallFlag);
                    if (record)
                    {
                        files.WriteJson(files.UpdateRecord, Record(Fields.String(request, "requestId")!, "started", Fields.String(request, "deviceId")));
                    }
                    files.WriteJson(files.UpdateInstallResult, new JsonObject
                    {
                        ["requestId"] = Fields.String(request, "requestId"),
                        ["accepted"] = accepted,
                        ["code"] = code,
                        ["reason"] = reason,
                        ["reasonCode"] = reasonCode,
                        ["at"] = Timestamps.Wire(DateTimeOffset.UtcNow),
                    });
                    return request;
                }
                await Task.Delay(20);
            }
            return null;
        });
    }

    // The agent's record of an update (box/agent/box_update.py, begin_record and end_record).
    private static JsonObject Record(string id, string state, string? deviceId, string? reasonCode = null, string from = "1.4.0", string to = "1.5.0")
    {
        return new JsonObject
        {
            ["id"] = id,
            ["tag"] = "v" + to,
            ["fromVersion"] = from,
            ["toVersion"] = to,
            ["deviceId"] = deviceId,
            ["state"] = state,
            ["reasonCode"] = reasonCode,
            ["startedAt"] = "2026-12-05T10:00:00Z",
            ["endedAt"] = state == "started" ? null : "2026-12-05T10:09:00Z",
        };
    }

    private static async Task<List<JsonObject>> UpdateRows(HubClient admin, OpenApiContract contract)
    {
        var page = await HubClient.Json(await admin.Get("/admin/audit?limit=200"));
        var rows = page["rows"]!.AsArray().Select(r => (JsonObject)r!).Where(r => (Fields.String(r, "event") ?? "").StartsWith("box_update_", StringComparison.Ordinal)).ToList();
        foreach (var row in rows)
        {
            Assert.Null(contract.Check("AuditRow", row));
        }
        // Oldest first: the page is newest first.
        rows.Reverse();
        return rows;
    }

    private static async Task OpenAnIncident(HubClient admin)
    {
        await admin.Push(Fixtures.Envelope(admin.DeviceId!, [new JsonObject
        {
            ["id"] = Ulids.New(),
            ["name"] = "Strømsvigt",
            ["createdAt"] = "2026-12-05T10:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = admin.DeviceId,
            ["updatedAt"] = "2026-12-05T10:00:00Z",
            ["createdBy"] = "Thomas",
        }], [], []));
    }

    [Fact]
    public async Task On_an_internet_hub_the_update_routes_are_501_and_on_a_box_they_are_the_admins()
    {
        using var hub = new HubFixture();
        var internetAdmin = hub.NewClient();
        await internetAdmin.EnrollWithAdminPassword();
        foreach (var (method, path, body) in new (HttpMethod, string, JsonNode?)[]
        {
            (HttpMethod.Get, "/box/updates", null),
            (HttpMethod.Post, "/box/updates/check", null),
            (HttpMethod.Post, "/box/updates/install", new JsonObject { ["tag"] = "v1.5.0" }),
        })
        {
            var response = await internetAdmin.Send(method, path, body);
            Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
            Assert.Equal(ErrorCodes.NotABox, await HubClient.Code(response));
            Assert.Equal(HttpStatusCode.Unauthorized, (await hub.NewClient().Send(method, path, body)).StatusCode);
        }

        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var files = box.Services.GetRequiredService<BoxFiles>();
        files.WriteJson(files.Updates, Published());
        WriteStatus(files);
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var staff = box.NewClient();
        await staff.EnrollWithCode(await admin.Invite());
        foreach (var (method, path, body) in new (HttpMethod, string, JsonNode?)[]
        {
            (HttpMethod.Get, "/box/updates", null),
            (HttpMethod.Post, "/box/updates/check", null),
            (HttpMethod.Post, "/box/updates/install", new JsonObject { ["tag"] = "v1.5.0" }),
        })
        {
            var response = await staff.Send(method, path, body);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(ErrorCodes.AdminRoleRequired, await HubClient.Code(response));
        }
        Assert.False(files.Exists(files.UpdateCheckFlag));
        Assert.False(files.Exists(files.UpdateInstallFlag));
    }

    [Fact]
    public async Task The_list_is_the_agents_file_with_whether_an_operation_is_open()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var files = box.Services.GetRequiredService<BoxFiles>();
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();

        // Nothing published yet.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Get("/box/updates")).StatusCode);

        files.WriteJson(files.Updates, Published());
        var response = await admin.Get("/box/updates");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = await HubClient.Json(response);
        Assert.False(list["operationOpen"]!.GetValue<bool>());
        Assert.Equal("1.4.0", Fields.String((JsonObject)list["running"]!, "version"));
        Assert.Equal(["v1.5.0", "v1.5.0-rc.1", "v1.4.0", "v1.3.0", "v1.2.0"], list["releases"]!.AsArray().Select(r => Fields.String((JsonObject)r!, "tag")));
        Assert.Null(box.Services.GetRequiredService<OpenApiContract>().Check("BoxUpdates", list));

        await OpenAnIncident(admin);
        Assert.True((await HubClient.Json(await admin.Get("/box/updates")))["operationOpen"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_check_is_a_flag_for_the_agent_and_is_refused_without_uplink_or_during_an_install()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var files = box.Services.GetRequiredService<BoxFiles>();
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();

        // No status from the agent: no uplink that anyone knows of.
        var blind = await admin.Post("/box/updates/check");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blind.StatusCode);
        Assert.Equal(ErrorCodes.NoUplink, await HubClient.Code(blind));

        WriteStatus(files, uplink: false);
        Assert.Equal(ErrorCodes.NoUplink, await HubClient.Code(await admin.Post("/box/updates/check")));
        Assert.False(files.Exists(files.UpdateCheckFlag));

        WriteStatus(files);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.Post("/box/updates/check")).StatusCode);
        Assert.True(files.Exists(files.UpdateCheckFlag));
        files.Delete(files.UpdateCheckFlag);

        WriteStatus(files, state: "writing");
        var running = await admin.Post("/box/updates/check");
        Assert.Equal(HttpStatusCode.Conflict, running.StatusCode);
        Assert.Equal(ErrorCodes.UpdateRunning, await HubClient.Code(running));
        Assert.False(files.Exists(files.UpdateCheckFlag));
    }

    [Fact]
    public async Task Install_hands_the_tag_to_the_agent_and_every_refusal_has_its_code()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var files = box.Services.GetRequiredService<BoxFiles>();
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        JsonObject Ask(string tag, string? confirm = null)
        {
            var body = new JsonObject { ["tag"] = tag };
            if (confirm is not null)
            {
                body["confirmOpenOperation"] = confirm;
            }
            return body;
        }

        // Nothing published: no such release.
        WriteStatus(files);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Post("/box/updates/install", Ask("v1.5.0"))).StatusCode);
        files.WriteJson(files.Updates, Published());

        // The body: a tag, shaped as one.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/box/updates/install", new JsonObject())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/box/updates/install", Ask("1.5.0; reboot"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/box/updates/install", Ask("v1.5.0", "ja"))).StatusCode);
        // A tag the list does not have.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Post("/box/updates/install", Ask("v9.9.9"))).StatusCode);

        // The running version, and one whose schema is older than the data: named, not started.
        var same = await admin.Post("/box/updates/install", Ask("v1.4.0"));
        Assert.Equal(HttpStatusCode.Conflict, same.StatusCode);
        Assert.Equal(ErrorCodes.CannotInstall, await HubClient.Code(same));
        var tooOld = await admin.Post("/box/updates/install", Ask("v1.2.0"));
        Assert.Equal(ErrorCodes.CannotInstall, await HubClient.Code(tooOld));
        Assert.Contains("schema version 5", Fields.String(await HubClient.Json(tooOld), "message"), StringComparison.Ordinal);

        // No uplink.
        WriteStatus(files, uplink: false);
        var offline = await admin.Post("/box/updates/install", Ask("v1.5.0"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, offline.StatusCode);
        Assert.Equal(ErrorCodes.NoUplink, await HubClient.Code(offline));

        // One under way.
        WriteStatus(files, state: "downloading");
        var running = await admin.Post("/box/updates/install", Ask("v1.5.0"));
        Assert.Equal(HttpStatusCode.Conflict, running.StatusCode);
        Assert.Equal(ErrorCodes.UpdateRunning, await HubClient.Code(running));
        Assert.False(files.Exists(files.UpdateInstallFlag));
        WriteStatus(files);

        // The agent accepts: 202, and the flag named the tag.
        var agent = FakeAgent(files);
        var started = await admin.Post("/box/updates/install", Ask("v1.5.0"));
        var request = await agent;
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        Assert.Equal("v1.5.0", Fields.String(request!, "tag"));
        Assert.True(Ulids.IsValid(Fields.String(request!, "requestId")!));
        Assert.False(files.Exists(files.UpdateInstallFlag));

        // An older release is the admin's choice too (a rollback): the same road.
        var back = FakeAgent(files);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.Post("/box/updates/install", Ask("v1.3.0"))).StatusCode);
        Assert.Equal("v1.3.0", Fields.String((await back)!, "tag"));

        // The agent judges again, and its refusal is the answer.
        var refusing = FakeAgent(files, accepted: false, code: "cannot_install", reason: "The disk has one slot: this box was not installed from an image.", reasonCode: "no_second_slot");
        var refused = await admin.Post("/box/updates/install", Ask("v1.5.0"));
        await refusing;
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var refusal = await HubClient.Json(refused);
        Assert.Equal(ErrorCodes.CannotInstall, Fields.String(refusal, "code"));
        Assert.Contains("one slot", Fields.String(refusal, "message"), StringComparison.Ordinal);
        // The reason as a code too (P5-19), the agent's and the list's.
        Assert.Equal("no_second_slot", Fields.String((JsonObject)refusal["details"]!, "reasonCode"));
        Assert.Null(box.Services.GetRequiredService<OpenApiContract>().Check("Error", refusal));
        Assert.Equal("schema_older", Fields.String((JsonObject)(await HubClient.Json(tooOld))["details"]!, "reasonCode"));
        Assert.Equal("already_installed", Fields.String((JsonObject)(await HubClient.Json(same))["details"]!, "reasonCode"));
        // Nothing started: no record, no row.
        Assert.DoesNotContain(box.Store.AuditPage(box.HomeAssociationId, null, 200), row => (Fields.String(row, "event") ?? "").StartsWith("box_update_", StringComparison.Ordinal));
        var busy = FakeAgent(files, accepted: false, code: "update_running", reason: "busy");
        Assert.Equal(ErrorCodes.UpdateRunning, await HubClient.Code(await admin.Post("/box/updates/install", Ask("v1.5.0"))));
        await busy;

        // An operation is open: the typed sentence, exactly, or nothing starts.
        await OpenAnIncident(admin);
        var open = await admin.Post("/box/updates/install", Ask("v1.5.0"));
        Assert.Equal(HttpStatusCode.Conflict, open.StatusCode);
        Assert.Equal(ErrorCodes.OperationOpen, await HubClient.Code(open));
        Assert.False(files.Exists(files.UpdateInstallFlag));
        var confirmed = FakeAgent(files);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.Post("/box/updates/install", Ask("v1.5.0", BoxUpdateRoutes.OpenOperationConfirmation))).StatusCode);
        await confirmed;
    }

    // P5-19 (open-questions 4.16): the update is in the audit log, from the agent's record of it.
    [Fact]
    public async Task An_update_is_rows_of_the_audit_log_each_written_once_per_record()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var files = box.Services.GetRequiredService<BoxFiles>();
        var contract = box.Services.GetRequiredService<OpenApiContract>();
        files.WriteJson(files.Updates, Published());
        WriteStatus(files);
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();

        // The admin starts it: the flag names the device, the agent's record keeps it, and the
        // started row is there when the answer is.
        var agent = FakeAgent(files, record: true);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.Post("/box/updates/install", new JsonObject { ["tag"] = "v1.5.0" })).StatusCode);
        var request = (await agent)!;
        Assert.Equal(admin.DeviceId, Fields.String(request, "deviceId"));
        var id = Fields.RequireString(request, "requestId");
        var started = Assert.Single(await UpdateRows(admin, contract));
        Assert.Equal(AuditEvents.BoxUpdateStarted, Fields.String(started, "event"));
        Assert.Equal(admin.DeviceId, Fields.String(started, "deviceId"));
        Assert.Equal(Roles.Admin, Fields.String(started, "role"));
        Assert.Equal("from 1.4.0 to 1.5.0", Fields.String(started, "detail"));

        // The box reboots, the trial is kept, the agent's record says so: whichever hub is
        // running then — here the watcher of this one — writes the row, once.
        files.WriteJson(files.UpdateRecord, Record(id, "committed", admin.DeviceId));
        await Wait.Until(() => box.Store.GetMeta(UpdateAudit.MetaKey(id)) == "committed", "the committed row from the watcher");
        var rows = await UpdateRows(admin, contract);
        Assert.Equal([AuditEvents.BoxUpdateStarted, AuditEvents.BoxUpdateCommitted], rows.Select(r => Fields.String(r, "event")));
        Assert.Null(Fields.String(rows[1], "deviceId"));
        Assert.Equal("from 1.4.0 to 1.5.0", Fields.String(rows[1], "detail"));
        // Read again, by the other slot's hub too (the store is on /data, the key with it): nothing.
        Assert.Equal(0, UpdateAudit.Write(box.Store, box.HomeAssociationId, files.ReadJson(files.UpdateRecord), DateTimeOffset.UtcNow));
        Assert.Equal(0, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record(id, "rolled_back", admin.DeviceId, "trial_hub_unhealthy"), DateTimeOffset.UtcNow));
        Assert.Equal(2, (await UpdateRows(admin, contract)).Count);

        // An update this hub never saw start (it was down while the image was written) and that
        // did not come up: both rows, the reason as its code.
        var second = Ulids.New();
        Assert.Equal(2, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record(second, "rolled_back", admin.DeviceId, "trial_hub_unhealthy", "1.5.0", "1.6.0-rc.1"), DateTimeOffset.UtcNow));
        rows = await UpdateRows(admin, contract);
        Assert.Equal([AuditEvents.BoxUpdateStarted, AuditEvents.BoxUpdateCommitted, AuditEvents.BoxUpdateStarted, AuditEvents.BoxUpdateRolledBack], rows.Select(r => Fields.String(r, "event")));
        Assert.Equal(admin.DeviceId, Fields.String(rows[2], "deviceId"));
        Assert.Equal("trial_hub_unhealthy, from 1.5.0 to 1.6.0-rc.1", Fields.String(rows[3], "detail"));

        // A download that failed never reached a trial boot: started, then failed — the fourth
        // event (P5-24; open-questions 4.29), not a rollback.
        var third = Ulids.New();
        Assert.Equal(1, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record(third, "started", admin.DeviceId), DateTimeOffset.UtcNow));
        Assert.Equal(0, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record(third, "started", admin.DeviceId), DateTimeOffset.UtcNow));
        Assert.Equal(1, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record(third, "failed", admin.DeviceId, "trust_root_unreachable"), DateTimeOffset.UtcNow));
        rows = await UpdateRows(admin, contract);
        Assert.Equal(AuditEvents.BoxUpdateFailed, Fields.String(rows[^1], "event"));
        Assert.Equal("trust_root_unreachable, from 1.4.0 to 1.5.0", Fields.String(rows[^1], "detail"));
        // Ended once: neither the same end again nor another one writes a row.
        Assert.Equal(0, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record(third, "failed", admin.DeviceId, "trust_root_unreachable"), DateTimeOffset.UtcNow));
        Assert.Equal(0, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record(third, "rolled_back", admin.DeviceId, "trial_hub_unhealthy"), DateTimeOffset.UtcNow));

        // A record that shows an end and is not whole — no reason code, no time of the end —
        // writes nothing, not even the started row: the row of an end is written once, so it is
        // written when its reason is there (P5-24). The whole record then writes both.
        var fourth = Ulids.New();
        var noCode = Record(fourth, "failed", admin.DeviceId);
        var noEnd = Record(fourth, "rolled_back", admin.DeviceId, "trial_agent_silent");
        noEnd["endedAt"] = null;
        var committedNoEnd = Record(fourth, "committed", admin.DeviceId);
        committedNoEnd.Remove("endedAt");
        foreach (var partial in new[] { noCode, noEnd, committedNoEnd })
        {
            Assert.False(UpdateAudit.IsWhole(partial));
            Assert.Equal(0, UpdateAudit.Write(box.Store, box.HomeAssociationId, partial, DateTimeOffset.UtcNow));
        }
        Assert.Null(box.Store.GetMeta(UpdateAudit.MetaKey(fourth)));
        Assert.Equal(2, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record(fourth, "failed", admin.DeviceId, "no_space"), DateTimeOffset.UtcNow));
        rows = await UpdateRows(admin, contract);
        Assert.Equal([AuditEvents.BoxUpdateStarted, AuditEvents.BoxUpdateFailed], rows.TakeLast(2).Select(r => Fields.String(r, "event")));
        Assert.Equal("no_space, from 1.4.0 to 1.5.0", Fields.String(rows[^1], "detail"));

        // The agent is trusted with the box, not with the log's words: what is not a version, a
        // code or a device is not written as one; what is not a record writes nothing.
        var odd = Record(Ulids.New(), "rolled_back", "the admin", "Robert'); DROP TABLE audit;--", "1.4.0\nsecond line", "<b>");
        Assert.Equal(2, UpdateAudit.Write(box.Store, box.HomeAssociationId, odd, DateTimeOffset.UtcNow));
        rows = await UpdateRows(admin, contract);
        Assert.Null(Fields.String(rows[^2], "deviceId"));
        Assert.Null(Fields.String(rows[^2], "role"));
        Assert.Equal("from ? to ?", Fields.String(rows[^2], "detail"));
        Assert.Equal("unknown, from ? to ?", Fields.String(rows[^1], "detail"));
        var count = rows.Count;
        Assert.Equal(0, UpdateAudit.Write(box.Store, box.HomeAssociationId, null, DateTimeOffset.UtcNow));
        Assert.Equal(0, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record("not-an-id", "committed", null), DateTimeOffset.UtcNow));
        Assert.Equal(0, UpdateAudit.Write(box.Store, box.HomeAssociationId, Record(Ulids.New(), "writing", null), DateTimeOffset.UtcNow));
        files.WriteText(files.UpdateRecord, "{ not json");
        await Task.Delay(Limits.BoxStatusPoll + TimeSpan.FromMilliseconds(500));
        Assert.Equal(count, (await UpdateRows(admin, contract)).Count);

        // No journal entry anywhere: the journal is the staff's.
        Assert.Empty(box.Store.AllEntries(box.HomeAssociationId));
    }

    // P5-24: the log is read by id, newest first, and a row's id was a fresh ULID — a millisecond
    // and 80 random bits — so two rows written within one millisecond stood in either order, and
    // an update's started row could follow the row that ended it. Rows now stand in the order
    // they were written however close that is, also when the clock steps back between them.
    [Fact]
    public void Audit_rows_stand_in_the_order_they_were_written_within_one_millisecond_and_across_a_clock_step()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var at = DateTimeOffset.UtcNow;
        var written = new List<string>();
        for (var i = 0; i < 400; i++)
        {
            // The clock's word is the row's `at`; halfway it steps back a day.
            written.Add(box.Store.AppendAudit(box.HomeAssociationId, AuditEvents.BoxUpdateStarted, i < 200 ? at : at.AddDays(-1), detail: $"row {i}"));
        }
        Assert.All(written, id => Assert.True(Ulids.IsValid(id)));
        Assert.Equal(written.Count, written.Distinct().Count());
        var page = box.Store.AuditPage(box.HomeAssociationId, null, 1000).Where(row => (Fields.String(row, "detail") ?? "").StartsWith("row ", StringComparison.Ordinal)).ToList();
        Assert.Equal(Enumerable.Range(0, 400).Reverse().Select(i => $"row {i}"), page.Select(row => Fields.String(row, "detail")));
        Assert.Equal(written.AsEnumerable().Reverse(), page.Select(row => Fields.String(row, "id")));

        // Two hands at once (the route that started an update and the watcher): one started row.
        var record = Record(Ulids.New(), "started", null);
        var counts = new int[8];
        Parallel.For(0, counts.Length, i => counts[i] = UpdateAudit.Write(box.Store, box.HomeAssociationId, Fields.Clone(record), DateTimeOffset.UtcNow));
        Assert.Equal(1, counts.Sum());

        // The id above an id, where the last characters carry.
        Assert.Equal("01ARZ3NDEKTSV4RRFFQ69G5FB0", Ulids.After("01ARZ3NDEKTSV4RRFFQ69G5FAZ"));
        Assert.Equal("01ARZ3NDEKTSV4RRFFQ69G6000", Ulids.After("01ARZ3NDEKTSV4RRFFQ69G5ZZZ"));
        Assert.Throws<ArgumentException>(() => Ulids.After("ZZZZZZZZZZZZZZZZZZZZZZZZZZ"));
    }

    [Fact]
    public async Task An_agent_that_does_not_answer_is_504_and_the_request_is_withdrawn()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf", extra: new Dictionary<string, string> { ["BCENTRAL_APPLY_TIMEOUT_SECONDS"] = "0.6" });
        var files = box.Services.GetRequiredService<BoxFiles>();
        files.WriteJson(files.Updates, Published());
        WriteStatus(files);
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var silent = await admin.Post("/box/updates/install", new JsonObject { ["tag"] = "v1.5.0" });
        Assert.Equal(HttpStatusCode.GatewayTimeout, silent.StatusCode);
        Assert.Equal(ErrorCodes.AgentTimeout, await HubClient.Code(silent));
        Assert.False(files.Exists(files.UpdateInstallFlag));
    }
}
