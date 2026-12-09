using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Box;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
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
    private static Task<JsonObject?> FakeAgent(BoxFiles files, bool accepted = true, string? code = null, string? reason = null)
    {
        return Task.Run(async () =>
        {
            for (var i = 0; i < 3000; i++)
            {
                var request = files.ReadJson(files.UpdateInstallFlag);
                if (request is not null)
                {
                    files.Delete(files.UpdateInstallFlag);
                    files.WriteJson(files.UpdateInstallResult, new JsonObject
                    {
                        ["requestId"] = Fields.String(request, "requestId"),
                        ["accepted"] = accepted,
                        ["code"] = code,
                        ["reason"] = reason,
                        ["at"] = Timestamps.Wire(DateTimeOffset.UtcNow),
                    });
                    return request;
                }
                await Task.Delay(20);
            }
            return null;
        });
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
        var refusing = FakeAgent(files, accepted: false, code: "cannot_install", reason: "The disk has one slot: this box was not installed from an image.");
        var refused = await admin.Post("/box/updates/install", Ask("v1.5.0"));
        await refusing;
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var refusal = await HubClient.Json(refused);
        Assert.Equal(ErrorCodes.CannotInstall, Fields.String(refusal, "code"));
        Assert.Contains("one slot", Fields.String(refusal, "message"), StringComparison.Ordinal);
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
