using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Box;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Events;
using BCentral.Hub.Http;
using BCentral.Hub.Tests.Radio;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// The box portal's routes (P4-09) against a fake /data directory: the agent is a test that
// watches for the apply flag and answers through the result file, exactly as box/agent does.
public sealed class BoxTests
{
    private static readonly string AgentGolden = Path.Combine(Path.GetDirectoryName(Fixtures.ContractDirectory)!, "box", "agent", "golden", "status-full.json");

    // The contract's boxConfig example: what the wizard saves.
    private static JsonObject WizardConfig()
    {
        return new JsonObject
        {
            ["association"] = new JsonObject { ["name"] = "Grundejerforeningen Vestre Fælled", ["boxName"] = "gvf" },
            ["wifi"] = new JsonObject { ["ssid"] = "BCentral-GVF", ["passphrase"] = "korrekt-hest-batteri-7" },
            ["uplink"] = new JsonObject { ["kind"] = "wifi", ["wifi"] = new JsonObject { ["ssid"] = "Hjemmenet", ["passphrase"] = "sommerhus2026" } },
            ["staffPassword"] = "stab-kaffe-lygte-9-nord",
            ["adminPassword"] = "admin-regn-kort-4-vest",
            ["certificate"] = new JsonObject { ["provider"] = "desec", ["token"] = "test-desec-token-not-real-0001" },
            ["timezone"] = "Europe/Copenhagen",
            ["ssh"] = new JsonObject { ["enabled"] = false },
        };
    }

    private static void WritePresence(HubFixture box, bool open)
    {
        File.WriteAllText(Path.Combine(box.DataDirectory, "status.json"), Fields.Serialize(new JsonObject
        {
            ["mode"] = "setup",
            ["at"] = Timestamps.Wire(box.Clock.Now),
            ["presence"] = new JsonObject { ["open"] = open, ["until"] = open ? Timestamps.Wire(box.Clock.Now.AddMinutes(10)) : null },
        }));
    }

    // The wizard's session on a box in setup mode: the button, then the admin card's setup password.
    private static async Task<HubClient> SetupSession(HubFixture box)
    {
        WritePresence(box, open: true);
        var client = box.NewClient();
        var login = await client.Post("/auth/login", new JsonObject { ["setupPassword"] = HubFixture.SetupPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return client;
    }

    // The agent's half of POST /box/apply: takes the flag, writes the result naming the request.
    private static Task FakeAgent(HubFixture box, string result = "applied", bool needsReboot = false, string reason = "the test said so")
    {
        var files = box.Services.GetRequiredService<BoxFiles>();
        return Task.Run(async () =>
        {
            for (var i = 0; i < 1200; i++)
            {
                var request = files.ReadText(files.ApplyFlag);
                if (request is not null)
                {
                    files.Delete(files.ApplyFlag);
                    var items = new JsonArray();
                    foreach (var item in new[] { "association", "wifi", "uplink", "passwords", "certificate", "timezone", "ssh", "mode" })
                    {
                        items.Add(new JsonObject { ["item"] = item, ["result"] = item == "passwords" ? "unchanged" : result, ["reason"] = result == "failed" ? reason : null });
                    }
                    files.WriteJson(files.ApplyResult, new JsonObject
                    {
                        ["requestId"] = request.Trim(),
                        ["at"] = Timestamps.Wire(DateTimeOffset.UtcNow),
                        ["items"] = items,
                        ["needsReboot"] = needsReboot,
                    });
                    return;
                }
                await Task.Delay(50);
            }
        });
    }

    [Fact]
    public async Task On_an_internet_hub_every_box_route_is_501_not_a_box()
    {
        using var hub = new HubFixture();
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        foreach (var (method, path, body) in new (HttpMethod, string, JsonNode?)[]
        {
            (HttpMethod.Get, "/box/status", null),
            (HttpMethod.Get, "/box/config", null),
            (HttpMethod.Put, "/box/config", WizardConfig()),
            (HttpMethod.Post, "/box/apply", null),
            (HttpMethod.Post, "/box/certificate/renew", null),
            (HttpMethod.Post, "/box/reboot", null),
            (HttpMethod.Post, "/box/factory-reset", new JsonObject { ["confirm"] = "factory reset" }),
        })
        {
            var response = await admin.Send(method, path, body);
            Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
            Assert.Equal(ErrorCodes.NotABox, await HubClient.Code(response));
        }
        // A session first, as the contract orders the answers.
        Assert.Equal(HttpStatusCode.Unauthorized, (await hub.NewClient().Get("/box/status")).StatusCode);
    }

    [Fact]
    public async Task The_configuration_is_validated_field_by_field_stored_without_its_secrets_and_read_back()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var wizard = await SetupSession(box);
        var files = box.Services.GetRequiredService<BoxFiles>();

        // A fresh box has nothing saved.
        var none = await wizard.Get("/box/config");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);

        // The field's own rule: 400 invalid_field naming the pointer.
        foreach (var (pointer, value) in new (string, JsonNode)[]
        {
            ("/wifi/ssid", "BCentral#GVF"),
            ("/wifi/ssid", "BCentral\nGVF"),
            ("/wifi/ssid", new string('æ', 16) + "a"),
            ("/wifi/ssid", "BCentral GVF "),
            ("/wifi/passphrase", "kort-77"),
            ("/uplink/wifi/passphrase", "sommer\\shus"),
            ("/association/boxName", "GVF"),
            ("/association/boxName", "gvf.evil"),
            ("/timezone", "Europe/../etc"),
            ("/certificate/provider", "letsencrypt"),
            ("/uplink/kind", "satellite"),
        })
        {
            var config = WizardConfig();
            JsonNode target = config;
            var parts = pointer.Split('/').Skip(1).ToArray();
            foreach (var part in parts[..^1])
            {
                target = target[part]!;
            }
            target[parts[^1]] = value;
            var response = await wizard.Send(HttpMethod.Put, "/box/config", config);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var error = await HubClient.Json(response);
            Assert.Equal(ErrorCodes.InvalidField, Fields.String(error, "code"));
            Assert.Equal(pointer, Fields.String((JsonObject)error["details"]!, "pointer"));
        }
        // The shape: 400 invalid_body.
        var noUplink = WizardConfig();
        noUplink.Remove("uplink");
        Assert.Equal(ErrorCodes.InvalidBody, await HubClient.Code(await wizard.Send(HttpMethod.Put, "/box/config", noUplink)));
        var withUrl = WizardConfig();
        withUrl["url"] = "http://evil.example";
        Assert.Equal(ErrorCodes.InvalidBody, await HubClient.Code(await wizard.Send(HttpMethod.Put, "/box/config", withUrl)));
        var wifiWithoutWifi = WizardConfig();
        wifiWithoutWifi["uplink"] = new JsonObject { ["kind"] = "wifi" };
        Assert.Equal(ErrorCodes.InvalidBody, await HubClient.Code(await wizard.Send(HttpMethod.Put, "/box/config", wifiWithoutWifi)));
        Assert.False(files.Exists(files.Config), "nothing was stored");

        // The example: stored without the passwords, answered without the token.
        var saved = await wizard.Send(HttpMethod.Put, "/box/config", WizardConfig());
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var answer = await HubClient.Json(saved);
        Assert.Null(answer["staffPassword"]);
        Assert.Null(answer["adminPassword"]);
        Assert.Null(answer["certificate"]!["token"]);
        Assert.Equal("desec", Fields.String((JsonObject)answer["certificate"]!, "provider"));
        var onDisk = Fields.ParseObject(File.ReadAllText(files.Config));
        Assert.Null(onDisk["staffPassword"]);
        Assert.Null(onDisk["adminPassword"]);
        Assert.Equal("test-desec-token-not-real-0001", Fields.String((JsonObject)onDisk["certificate"]!, "token"));
        var read = await HubClient.Json(await wizard.Get("/box/config"));
        Assert.Equal(Fields.Serialize(answer), Fields.Serialize(read));

        // A second PUT without the token (the portal never saw it) keeps the stored one.
        var again = WizardConfig();
        again.Remove("staffPassword");
        again.Remove("adminPassword");
        ((JsonObject)again["certificate"]!).Remove("token");
        Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", again)).StatusCode);
        Assert.Equal("test-desec-token-not-real-0001", Fields.String((JsonObject)Fields.ParseObject(File.ReadAllText(files.Config))["certificate"]!, "token"));
        // A new provider without a token: no token.
        again["certificate"] = new JsonObject { ["provider"] = "manual" };
        Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", again)).StatusCode);
        Assert.Null(Fields.ParseObject(File.ReadAllText(files.Config))["certificate"]!["token"]);
        // The certificate's contact address (P5-02) is stored and read back; one that is not an
        // address is refused.
        again["certificate"] = new JsonObject { ["provider"] = "manual", ["email"] = "vagt@gvf.example" };
        Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", again)).StatusCode);
        Assert.Equal("vagt@gvf.example", Fields.String((JsonObject)Fields.ParseObject(File.ReadAllText(files.Config))["certificate"]!, "email"));
        Assert.Equal("vagt@gvf.example", Fields.String((JsonObject)(await HubClient.Json(await wizard.Get("/box/config")))["certificate"]!, "email"));
        again["certificate"] = new JsonObject { ["provider"] = "manual", ["email"] = "vagt uden snabel-a\n" };
        Assert.Equal(HttpStatusCode.BadRequest, (await wizard.Send(HttpMethod.Put, "/box/config", again)).StatusCode);

        // The display and the UPS's power-loss pin (P5-13): stored and read back as they were
        // sent; a model the contract does not name, a pin off the header and a field the
        // contract does not have are refused.
        again["certificate"] = new JsonObject { ["provider"] = "manual" };
        again["display"] = new JsonObject { ["model"] = "waveshare-5in", ["showWifiQr"] = false };
        again["power"] = new JsonObject { ["lossGpio"] = 6 };
        Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", again)).StatusCode);
        var withPanel = await HubClient.Json(await wizard.Get("/box/config"));
        Assert.Equal("""{"model":"waveshare-5in","showWifiQr":false}""", Fields.Serialize((JsonObject)withPanel["display"]!));
        Assert.Equal("""{"lossGpio":6}""", Fields.Serialize((JsonObject)withPanel["power"]!));
        Assert.Equal("""{"lossGpio":6}""", Fields.Serialize((JsonObject)Fields.ParseObject(File.ReadAllText(files.Config))["power"]!));
        // The display's rotation (P5-18): 0 or 180, stored and read back as sent.
        foreach (var rotation in new[] { 180, 0 })
        {
            again["display"] = new JsonObject { ["model"] = "waveshare-5in", ["showWifiQr"] = false, ["rotation"] = rotation };
            Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", again)).StatusCode);
            var turned = $$"""{"model":"waveshare-5in","showWifiQr":false,"rotation":{{rotation}}}""";
            Assert.Equal(turned, Fields.Serialize((JsonObject)(await HubClient.Json(await wizard.Get("/box/config")))["display"]!));
            Assert.Equal(turned, Fields.Serialize((JsonObject)Fields.ParseObject(File.ReadAllText(files.Config))["display"]!));
        }
        // The screens' language (P5-21): da or en, stored and read back as sent.
        foreach (var language in new[] { "en", "da" })
        {
            again["display"] = new JsonObject { ["model"] = "waveshare-5in", ["showWifiQr"] = true, ["language"] = language };
            Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", again)).StatusCode);
            var spoken = $$"""{"model":"waveshare-5in","showWifiQr":true,"language":"{{language}}"}""";
            Assert.Equal(spoken, Fields.Serialize((JsonObject)(await HubClient.Json(await wizard.Get("/box/config")))["display"]!));
            Assert.Equal(spoken, Fields.Serialize((JsonObject)Fields.ParseObject(File.ReadAllText(files.Config))["display"]!));
        }
        again["power"] = new JsonObject { ["lossGpio"] = null };
        again["display"] = new JsonObject { ["model"] = "none" };
        Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", again)).StatusCode);
        Assert.Equal("""{"lossGpio":null}""", Fields.Serialize((JsonObject)Fields.ParseObject(File.ReadAllText(files.Config))["power"]!));
        foreach (var (key, bad) in new (string, JsonObject)[]
        {
            ("display", new JsonObject { ["model"] = "waveshare-7in5" }),
            ("display", new JsonObject { ["model"] = "waveshare-5in", ["showWifiQr"] = "yes" }),
            ("display", new JsonObject { ["model"] = "none", ["rotate"] = 90 }),
            ("display", new JsonObject { ["model"] = "waveshare-5in", ["rotation"] = 90 }),
            ("display", new JsonObject { ["model"] = "waveshare-5in", ["rotation"] = 270 }),
            ("display", new JsonObject { ["model"] = "waveshare-5in", ["rotation"] = -180 }),
            ("display", new JsonObject { ["model"] = "waveshare-5in", ["rotation"] = "180" }),
            ("display", new JsonObject { ["model"] = "waveshare-5in", ["rotation"] = true }),
            ("display", new JsonObject { ["rotation"] = null }),
            ("display", new JsonObject { ["model"] = "waveshare-5in", ["language"] = "de" }),
            ("display", new JsonObject { ["model"] = "waveshare-5in", ["language"] = "da-DK" }),
            ("display", new JsonObject { ["model"] = "waveshare-5in", ["language"] = "DA" }),
            ("display", new JsonObject { ["language"] = null }),
            ("power", new JsonObject { ["lossGpio"] = 28 }),
            ("power", new JsonObject { ["lossGpio"] = -1 }),
            ("power", new JsonObject { ["lossGpio"] = "6" }),
            ("power", new JsonObject { ["lossGpio"] = 6, ["chargeGpio"] = 16 }),
        })
        {
            var config = (JsonObject)again.DeepClone();
            config[key] = bad;
            Assert.Equal(HttpStatusCode.BadRequest, (await wizard.Send(HttpMethod.Put, "/box/config", config)).StatusCode);
        }
        Assert.Equal("""{"model":"none"}""", Fields.Serialize((JsonObject)Fields.ParseObject(File.ReadAllText(files.Config))["display"]!));

        // No secret in the logs.
        foreach (var secret in new[] { "stab-kaffe-lygte-9-nord", "admin-regn-kort-4-vest", "test-desec-token-not-real-0001", "korrekt-hest-batteri-7", "sommerhus2026" })
        {
            Assert.DoesNotContain(box.Logs.Lines, line => line.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Apply_hands_the_file_to_the_agent_and_merges_the_passwords_outcome()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var wizard = await SetupSession(box);
        var files = box.Services.GetRequiredService<BoxFiles>();

        // Nothing saved: nothing to apply.
        Assert.Equal(HttpStatusCode.NotFound, (await wizard.Post("/box/apply")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", WizardConfig())).StatusCode);
        // Saved is not applied: the fixture's bootstrap passwords still stand.
        Assert.True(Passwords.Verify(HubFixture.StaffPassword, box.Store.Association(box.HomeAssociationId)!.StaffPasswordHash));

        var agent = FakeAgent(box);
        var applied = await wizard.Post("/box/apply");
        await agent;
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        var result = await HubClient.Json(applied);
        Assert.Null(result["requestId"]);
        Assert.False(result["needsReboot"]!.GetValue<bool>());
        var items = result["items"]!.AsArray().Select(i => (JsonObject)i!).ToDictionary(i => Fields.RequireString(i, "item"), i => Fields.RequireString(i, "result"));
        Assert.Equal("applied", items["wifi"]);
        Assert.Equal("applied", items["passwords"]);
        Assert.Equal(8, items.Count);
        Assert.False(files.Exists(files.ApplyFlag));

        // The passwords are the association's now: a device enrolled by the wizard logs in with them.
        var association = box.Store.Association(box.HomeAssociationId)!;
        Assert.True(Passwords.Verify("stab-kaffe-lygte-9-nord", association.StaffPasswordHash));
        Assert.True(Passwords.Verify("admin-regn-kort-4-vest", association.AdminPasswordHash));
        Assert.False(Passwords.Verify(HubFixture.StaffPassword, association.StaffPasswordHash));

        // A second apply with nothing pending: the agent's own `unchanged` stands.
        var secondAgent = FakeAgent(box, "unchanged");
        var second = await HubClient.Json(await wizard.Post("/box/apply"));
        await secondAgent;
        Assert.All(second["items"]!.AsArray(), i => Assert.Equal("unchanged", Fields.String((JsonObject)i!, "result")));

        // An agent that refuses the file reports it item by item.
        var failing = FakeAgent(box, "failed");
        var failed = await HubClient.Json(await wizard.Post("/box/apply"));
        await failing;
        Assert.Equal("the test said so", Fields.String((JsonObject)failed["items"]![0]!, "reason"));
    }

    // What the apply's log line holds (P5-38; CodeQL alert 20 reads the variable `passwords` as a
    // password): each item's name and its result word, and nothing else of the result. The
    // agent's reasons are free text; a marker in every one of them reaches the answer and not the
    // log, and neither does any password or token of the configuration applied.
    [Fact]
    public async Task The_apply_s_log_line_holds_item_names_and_result_words_and_no_reason()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var wizard = await SetupSession(box);
        Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", WizardConfig())).StatusCode);
        const string marker = "P5-38-MARKER-REASON";

        var agent = FakeAgent(box, "failed", reason: marker + " the agent's own words");
        var answer = await HubClient.Json(await wizard.Post("/box/apply"));
        await agent;
        // The marker was in the result the hub read: the answer carries it.
        Assert.Equal(marker + " the agent's own words", Fields.String((JsonObject)answer["items"]![0]!, "reason"));

        const string expected = "box configuration applied: association failed, wifi failed, uplink failed, passwords applied, certificate failed, timezone failed, ssh failed, mode failed";
        Assert.Single(box.Logs.Lines, line => line.Contains("box configuration applied: ", StringComparison.Ordinal));
        var console = Assert.Single(box.ConsoleLog.Lines, line => line.Contains("box configuration applied: ", StringComparison.Ordinal));
        Assert.EndsWith(": " + expected, console, StringComparison.Ordinal);
        foreach (var kept in new[] { marker, "stab-kaffe-lygte-9-nord", "admin-regn-kort-4-vest", "test-desec-token-not-real-0001", "korrekt-hest-batteri-7", "sommerhus2026" })
        {
            Assert.DoesNotContain(box.Logs.Lines, line => line.Contains(kept, StringComparison.Ordinal));
            Assert.DoesNotContain(box.ConsoleLog.Lines, line => line.Contains(kept, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Apply_is_409_while_one_runs_and_504_when_the_agent_does_not_answer()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf", extra: new Dictionary<string, string> { ["BCENTRAL_APPLY_TIMEOUT_SECONDS"] = "0.6" });
        var wizard = await SetupSession(box);
        var files = box.Services.GetRequiredService<BoxFiles>();
        Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", WizardConfig())).StatusCode);

        files.WriteText(files.ApplyFlag, Ulids.New() + "\n");
        var running = await wizard.Post("/box/apply");
        Assert.Equal(HttpStatusCode.Conflict, running.StatusCode);
        Assert.Equal(ErrorCodes.ApplyRunning, await HubClient.Code(running));
        files.Delete(files.ApplyFlag);

        var silent = await wizard.Post("/box/apply");
        Assert.Equal(HttpStatusCode.GatewayTimeout, silent.StatusCode);
        Assert.Equal(ErrorCodes.AgentTimeout, await HubClient.Code(silent));
        Assert.False(files.Exists(files.ApplyFlag), "the untaken flag is removed so the next apply is accepted");
        // A stale result for another request never counts.
        files.WriteJson(files.ApplyResult, new JsonObject { ["requestId"] = Ulids.New(), ["at"] = Timestamps.Wire(DateTimeOffset.UtcNow), ["items"] = new JsonArray(), ["needsReboot"] = false });
        Assert.Equal(HttpStatusCode.GatewayTimeout, (await wizard.Post("/box/apply")).StatusCode);
    }

    // P5-35: the apply restarts the box's wifi, and the browser that asked is gone before the agent
    // answers (the first setup on the real box, 2026-12-19). The hub still waits for the result and
    // makes the passwords the association's, and the status's lastApply carries the hub's answer —
    // the passwords item included — for the wizard that lost it.
    [Fact]
    public async Task An_apply_whose_browser_went_away_still_applies_the_passwords_and_the_status_carries_the_answer()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var wizard = await SetupSession(box);
        var files = box.Services.GetRequiredService<BoxFiles>();
        Assert.Equal(HttpStatusCode.OK, (await wizard.Send(HttpMethod.Put, "/box/config", WizardConfig())).StatusCode);

        using var gone = new CancellationTokenSource();
        var asked = wizard.Send(HttpMethod.Post, "/box/apply", cancel: gone.Token);
        string? requestId = null;
        for (var i = 0; i < 400 && requestId is null; i++)
        {
            requestId = files.ReadText(files.ApplyFlag)?.Trim();
            if (requestId is null)
            {
                await Task.Delay(25);
            }
        }
        Assert.NotNull(requestId);
        // The browser leaves: the request is aborted on the hub's side (context.RequestAborted),
        // and the agent has not answered yet. A second for the abort to reach the route.
        gone.Cancel();
        for (var i = 0; i < 40 && !asked.IsCompleted; i++)
        {
            await Task.Delay(25);
        }

        // The agent answers after the browser has left, and writes its status in the same step with
        // its own copy of the result (the passwords `unchanged`: it never sees one).
        var at = Timestamps.Wire(box.Clock.Now);
        JsonArray Items(string passwords)
        {
            var items = new JsonArray();
            foreach (var item in new[] { "association", "wifi", "uplink", "passwords", "certificate", "timezone", "ssh", "mode" })
            {
                items.Add(new JsonObject { ["item"] = item, ["result"] = item == "passwords" ? passwords : "applied", ["reason"] = null });
            }
            return items;
        }
        void WriteStatus(string applyAt)
        {
            File.WriteAllText(Path.Combine(box.DataDirectory, "status.json"), Fields.Serialize(new JsonObject
            {
                ["mode"] = "setup",
                ["at"] = at,
                ["presence"] = new JsonObject { ["open"] = false, ["until"] = null },
                ["lastApply"] = new JsonObject { ["at"] = applyAt, ["items"] = Items("unchanged"), ["needsReboot"] = false },
            }));
        }
        files.Delete(files.ApplyFlag);
        files.WriteJson(files.ApplyResult, new JsonObject { ["requestId"] = requestId, ["at"] = at, ["items"] = Items("unchanged"), ["needsReboot"] = false });
        WriteStatus(at);

        // The hub took the result although nobody waits for its answer: the passwords are the
        // association's (the admin card's admin password lets the first device in).
        for (var i = 0; i < 400 && box.Logs.Lines.All(line => !line.Contains("box configuration applied", StringComparison.Ordinal)); i++)
        {
            await Task.Delay(25);
        }
        var association = box.Store.Association(box.HomeAssociationId)!;
        Assert.True(Passwords.Verify("admin-regn-kort-4-vest", association.AdminPasswordHash));
        Assert.True(Passwords.Verify("stab-kaffe-lygte-9-nord", association.StaffPasswordHash));
        // The browser itself never got the answer.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);

        // The status names the same apply: it carries the hub's answer, passwords `applied`.
        var status = await HubClient.Json(await wizard.Get("/box/status"));
        var lastApply = status["lastApply"]!.AsObject();
        Assert.Equal(at, Fields.String(lastApply, "at"));
        Assert.Null(lastApply["requestId"]);
        var results = lastApply["items"]!.AsArray().Select(i => (JsonObject)i!).ToDictionary(i => Fields.RequireString(i, "item"), i => Fields.RequireString(i, "result"));
        Assert.Equal("applied", results["passwords"]);
        Assert.Equal("applied", results["wifi"]);
        Assert.Equal(8, results.Count);

        // Another apply in the status (the agent's at its next boot): the agent's copy stands.
        var boot = Timestamps.Wire(box.Clock.Now.AddMinutes(5));
        WriteStatus(boot);
        var later = await HubClient.Json(await wizard.Get("/box/status"));
        var agentCopy = later["lastApply"]!.AsObject();
        Assert.Equal(boot, Fields.String(agentCopy, "at"));
        Assert.Equal("unchanged", Fields.String((JsonObject)agentCopy["items"]![3]!, "result"));
    }

    [Fact]
    public async Task Reboot_and_factory_reset_are_flags_the_admin_writes_and_the_reset_needs_the_button()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var wizard = await SetupSession(box);
        var files = box.Services.GetRequiredService<BoxFiles>();

        // The wizard's setup session is not an admin device: the two routes want one.
        Assert.Equal(HttpStatusCode.Unauthorized, (await wizard.Post("/box/reboot")).StatusCode);
        // The association's first admin comes in with the admin password (P4-18: the setup
        // session enrols nobody).
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("first iPad");

        var reboot = await admin.Post("/box/reboot");
        Assert.Equal(HttpStatusCode.Accepted, reboot.StatusCode);
        Assert.True(files.Exists(files.RebootFlag));
        Assert.Equal("", await reboot.Content.ReadAsStringAsync());

        var wrongWord = await admin.Post("/box/factory-reset", new JsonObject { ["confirm"] = "reset" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongWord.StatusCode);
        Assert.Equal(ErrorCodes.InvalidBody, await HubClient.Code(wrongWord));

        WritePresence(box, open: false);
        var closed = await admin.Post("/box/factory-reset", new JsonObject { ["confirm"] = "factory reset" });
        Assert.Equal(HttpStatusCode.Forbidden, closed.StatusCode);
        Assert.Equal(ErrorCodes.PresenceRequired, await HubClient.Code(closed));
        Assert.False(files.Exists(files.FactoryResetFlag));

        WritePresence(box, open: true);
        var reset = await admin.Post("/box/factory-reset", new JsonObject { ["confirm"] = "factory reset" });
        Assert.Equal(HttpStatusCode.Accepted, reset.StatusCode);
        Assert.True(files.Exists(files.FactoryResetFlag));
        var audit = box.Store.AuditPage(box.HomeAssociationId, null, 50);
        Assert.Contains(audit, row => Fields.String(row, "event") == AuditEvents.FactoryReset && Fields.String(row, "deviceId") == admin.DeviceId);
    }

    // P4-18: the presence window without a session, on a box in setup mode only.
    [Fact]
    public async Task Presence_is_public_in_setup_mode_and_404_everywhere_else()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var nobody = box.NewClient();
        // Before the agent wrote anything: closed.
        var early = await nobody.Get("/box/presence");
        Assert.Equal(HttpStatusCode.OK, early.StatusCode);
        Assert.Equal(new JsonObject { ["open"] = false, ["until"] = null }.ToJsonString(), (await HubClient.Json(early)).ToJsonString());
        Assert.False(early.Headers.Contains("Set-Cookie"));
        // P5-04: the route reads a file on every call, without a session; two seconds of cache
        // (the agent's own rhythm) take a page polling it off the disk.
        Assert.Equal("max-age=2", early.Headers.CacheControl?.ToString());
        WritePresence(box, open: true);
        var open = await HubClient.Json(await nobody.Get("/box/presence"));
        Assert.True(open["open"]!.GetValue<bool>());
        var until = Timestamps.Parse(Fields.RequireString(open, "until"));
        Assert.InRange((until - box.Clock.Now.AddMinutes(10)).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(2));
        // Only the window: nothing else of the status.
        Assert.Equal(2, open.Count);
        WritePresence(box, open: false);
        Assert.False((await HubClient.Json(await nobody.Get("/box/presence")))["open"]!.GetValue<bool>());

        // An operational box and an internet hub: 404, with or without a session.
        using var operational = new HubFixture(HubOptions.RoleBox, name: "gvf");
        WritePresence(operational, open: true);
        var closedDoor = await operational.NewClient().Get("/box/presence");
        Assert.Equal(HttpStatusCode.NotFound, closedDoor.StatusCode);
        Assert.Equal(ErrorCodes.NotFound, await HubClient.Code(closedDoor));
        Assert.NotEqual("max-age=2", closedDoor.Headers.CacheControl?.ToString());
        var admin = operational.NewClient();
        await admin.EnrollWithAdminPassword();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Get("/box/presence")).StatusCode);
        using var internet = new HubFixture();
        Assert.Equal(HttpStatusCode.NotFound, (await internet.NewClient().Get("/box/presence")).StatusCode);
    }

    // P4-18 (found by P4-10): on a secure-context development origin the wizard holds the device
    // cookie too, and the apply's password change ends that session. In setup mode the live setup
    // session must still count.
    [Fact]
    public async Task A_dead_device_cookie_beside_a_live_setup_cookie_resolves_to_the_setup_session_in_setup_mode()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var wizard = await SetupSession(box);
        var setupCookie = wizard.Cookie!;
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("first iPad");
        var deviceCookie = admin.Cookie!;
        // Both cookies, the device session live: the device session wins (an admin).
        var both = box.NewClient();
        both.Cookie = deviceCookie + "; " + setupCookie;
        var me = await HubClient.Json(await both.Get("/auth/me"));
        Assert.Equal(Roles.Admin, Fields.String(me, "role"));
        // The password change (as the apply does it) ends the admin's sessions.
        box.Store.DeleteSessionsForRole(box.HomeAssociationId, Roles.Admin);
        me = await HubClient.Json(await both.Get("/auth/me"));
        Assert.True(me["authenticated"]!.GetValue<bool>());
        Assert.Null(me["role"]);
        Assert.Equal(HttpStatusCode.OK, (await both.Get("/box/status")).StatusCode);
        // Without the setup cookie the dead device cookie is what it was: session_required.
        var alone = box.NewClient();
        alone.Cookie = deviceCookie;
        var refused = await alone.Get("/box/status");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(ErrorCodes.SessionRequired, await HubClient.Code(refused));
        // In operational mode the setup cookie is never read (AppTests covers the lone cookie).
        using var operational = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var there = operational.NewClient();
        there.Cookie = deviceCookie + "; " + setupCookie;
        Assert.Equal(HttpStatusCode.Unauthorized, (await there.Get("/box/status")).StatusCode);
    }

    // P4-18: "renew now" — the flag the agent takes, the 202 with the cert block, and the refusals.
    [Fact]
    public async Task Renew_now_hands_a_flag_to_the_agent_and_answers_with_the_cert_block()
    {
        // The hub's own 30 s for the agent that answers; the one that never does has a box of its
        // own below (P4-22: no short window around an answer that must arrive).
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var files = box.Services.GetRequiredService<BoxFiles>();
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var staff = box.NewClient();
        await staff.EnrollWithCode(await admin.Invite());

        // Admin only; nothing saved yet is 404.
        var notAdmin = await staff.Post("/box/certificate/renew");
        Assert.Equal(HttpStatusCode.Forbidden, notAdmin.StatusCode);
        Assert.Equal(ErrorCodes.AdminRoleRequired, await HubClient.Code(notAdmin));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Post("/box/certificate/renew")).StatusCode);
        Assert.False(files.Exists(files.CertRenewFlag));
        files.WriteJson(files.Config, WizardConfig());

        // The agent takes the flag and names the request: 202 with the agent's cert block.
        File.Copy(AgentGolden, Path.Combine(box.DataDirectory, "status.json"), overwrite: true);
        var agent = Task.Run(async () =>
        {
            for (var i = 0; i < 3000; i++)
            {
                var request = files.ReadText(files.CertRenewFlag);
                if (request is not null)
                {
                    files.Delete(files.CertRenewFlag);
                    files.WriteJson(files.CertRenewResult, new JsonObject { ["requestId"] = request.Trim(), ["at"] = Timestamps.Wire(DateTimeOffset.UtcNow) });
                    return;
                }
                await Task.Delay(20);
            }
        });
        var started = await admin.Post("/box/certificate/renew");
        await agent;
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var cert = await HubClient.Json(started);
        Assert.Equal("gvf.box.bcentral.dk", Fields.String(cert, "name"));
        Assert.Equal(89, (int)Fields.Integer(cert, "daysLeft")!);
        Assert.Equal("ok", Fields.String(cert, "lastRenewalResult"));
        Assert.False(files.Exists(files.CertRenewFlag));

        // A flag the agent has not taken: 409.
        files.WriteText(files.CertRenewFlag, Ulids.New() + "\n");
        var running = await admin.Post("/box/certificate/renew");
        Assert.Equal(HttpStatusCode.Conflict, running.StatusCode);
        Assert.Equal(ErrorCodes.RenewalRunning, await HubClient.Code(running));
        files.Delete(files.CertRenewFlag);

        // Before the agent reports a cert block the answer names the box and nothing else.
        File.Delete(Path.Combine(box.DataDirectory, "status.json"));
        var bareAgent = Task.Run(async () =>
        {
            for (var i = 0; i < 3000; i++)
            {
                var request = files.ReadText(files.CertRenewFlag);
                if (request is not null)
                {
                    files.Delete(files.CertRenewFlag);
                    files.WriteJson(files.CertRenewResult, new JsonObject { ["requestId"] = request.Trim(), ["at"] = Timestamps.Wire(DateTimeOffset.UtcNow) });
                    return;
                }
                await Task.Delay(20);
            }
        });
        var bare = await HubClient.Json(await admin.Post("/box/certificate/renew"));
        await bareAgent;
        Assert.Equal(new JsonObject { ["name"] = "gvf.box.bcentral.dk", ["daysLeft"] = null }.ToJsonString(), bare.ToJsonString());

        // An agent that never answers: 504 and the flag gone.
        using var silentBox = new HubFixture(HubOptions.RoleBox, name: "gvf", extra: new Dictionary<string, string> { ["BCENTRAL_APPLY_TIMEOUT_SECONDS"] = "0.6" });
        var silentAdmin = silentBox.NewClient();
        await silentAdmin.EnrollWithAdminPassword();
        var silentFiles = silentBox.Services.GetRequiredService<BoxFiles>();
        silentFiles.WriteJson(silentFiles.Config, WizardConfig());
        var silent = await silentAdmin.Post("/box/certificate/renew");
        Assert.Equal(HttpStatusCode.GatewayTimeout, silent.StatusCode);
        Assert.Equal(ErrorCodes.AgentTimeout, await HubClient.Code(silent));
        Assert.False(silentFiles.Exists(silentFiles.CertRenewFlag));

        // Setup mode: 503 setup_mode (the wizard's apply issues the first certificate).
        using var setup = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var setupAdmin = setup.NewClient();
        await setupAdmin.EnrollWithAdminPassword();
        var tooEarly = await setupAdmin.Post("/box/certificate/renew");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, tooEarly.StatusCode);
        Assert.Equal(ErrorCodes.SetupMode, await HubClient.Code(tooEarly));
        // The internet hub: not a box.
        using var internet = new HubFixture();
        var internetAdmin = internet.NewClient();
        await internetAdmin.EnrollWithAdminPassword();
        Assert.Equal(ErrorCodes.NotABox, await HubClient.Code(await internetAdmin.Post("/box/certificate/renew")));
    }

    [Fact]
    public async Task Status_is_the_agents_file_with_the_hubs_facts_merged_and_the_agents_full_golden_is_a_BoxStatus()
    {
        using var box = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "gvf");
        var wizard = await SetupSession(box);

        // Before the agent wrote anything but presence: mode, at, presence, the hub's peers.
        var early = await HubClient.Json(await wizard.Get("/box/status"));
        Assert.Equal("setup", Fields.String(early, "mode"));
        Assert.True(early["presence"]!["open"]!.GetValue<bool>());
        Assert.Empty(early["peers"]!.AsArray());
        Assert.Null(early["radio"]);

        // The agent's golden status with every block (box/agent/golden, written by its tests): the
        // response check validates it against the contract's BoxStatus.
        File.Copy(AgentGolden, Path.Combine(box.DataDirectory, "status.json"), overwrite: true);
        var response = await wizard.Get("/box/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var status = await HubClient.Json(response);
        Assert.Equal("operational", Fields.String(status, "mode"));
        Assert.Equal("disconnected", Fields.String((JsonObject)status["radio"]!, "state"));
        Assert.True(status["radio"]!["devicePresent"]!.GetValue<bool>());
        Assert.Equal(4, status["interfaces"]!.AsArray().Count);
        Assert.Equal("mains", Fields.String((JsonObject)status["power"]!, "source"));
        Assert.Equal(89, (int)Fields.Integer((JsonObject)status["cert"]!, "daysLeft")!);
        Assert.NotNull(status["lastApply"]);
        var contract = box.Services.GetRequiredService<OpenApiContract>();
        Assert.Null(contract.Check("BoxStatus", status));

        // Without any file: the hub's mode and a closed window.
        File.Delete(Path.Combine(box.DataDirectory, "status.json"));
        var bare = await HubClient.Json(await wizard.Get("/box/status"));
        Assert.Equal(new JsonObject { ["open"] = false, ["until"] = null }.ToJsonString(), bare["presence"]!.ToJsonString());
        Assert.Equal("setup", Fields.String(bare, "mode"));
    }

    [Fact]
    public async Task A_changed_status_is_a_box_event_and_the_low_battery_warning_becomes_a_note_in_the_open_incident()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var incidentId = Ulids.New();
        await admin.Push(Fixtures.Envelope(admin.DeviceId!, [new JsonObject
        {
            ["id"] = incidentId,
            ["name"] = "Strømsvigt",
            ["createdAt"] = "2026-12-05T10:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = admin.DeviceId,
            ["updatedAt"] = "2026-12-05T10:00:00Z",
            ["createdBy"] = "Thomas",
        }], [], []));

        await using var events = await SseReader.Open(admin);
        var status = Fields.ParseObject(File.ReadAllText(AgentGolden));
        status["power"]!["shutdown"] = new JsonObject { ["at"] = "2026-12-05T21:00:00Z", ["percent"] = 9, ["reason"] = "battery at 9 %, below 10 %: clean power-off" };
        var files = box.Services.GetRequiredService<BoxFiles>();
        files.WriteJson(files.Status, status);

        var seen = new List<string>();
        JsonObject? note = null;
        JsonObject? boxEvent = null;
        while (note is null || !seen.Contains(EventNames.Box))
        {
            var message = await events.Next();
            Assert.NotNull(message);
            seen.Add(message!.Event);
            if (message.Event == EventNames.Box)
            {
                boxEvent = (JsonObject)message.Data;
            }
            if (message.Event == EventNames.Entry && Fields.String((JsonObject)message.Data, "type") == EntryTypes.Note)
            {
                note = (JsonObject)message.Data;
            }
        }
        Assert.Equal(incidentId, Fields.String(note!, "incidentId"));
        Assert.Equal(box.HubId, Fields.String(note, "deviceId"));
        Assert.Equal(Core.Radio.Compose.HubOperator, Fields.String(note, "operator"));
        Assert.Equal("The box's battery is at 9 %: the box agent is powering the box off cleanly.", Fields.String(note, "text"));

        // P5-04: the event carries the status without `power.history` (the reading is there, the
        // day of samples is not); GET /box/status carries the history, and the event is otherwise
        // the same status.
        var eventPower = (JsonObject)boxEvent!["power"]!;
        Assert.False(eventPower.ContainsKey("history"));
        Assert.Equal("mains", Fields.String(eventPower, "source"));
        Assert.NotNull(eventPower["shutdown"]);
        var fetched = await HubClient.Json(await admin.Get("/box/status"));
        var history = ((JsonObject)fetched["power"]!)["history"]!.AsArray();
        Assert.NotEmpty(history);
        Assert.Equal(
            fetched.Select(p => p.Key).Order(StringComparer.Ordinal),
            boxEvent.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Null(box.Services.GetRequiredService<OpenApiContract>().Check("BoxStatus", boxEvent));

        // The same warning again (the agent rewrites status.json every 10 s) is not a second note;
        // another block changing still is a box event.
        status["at"] = "2026-12-05T21:00:10Z";
        files.WriteJson(files.Status, status);
        var next = await events.Next();
        Assert.Equal(EventNames.Box, next!.Event);
        Assert.Single(box.Store.AllEntries(box.HomeAssociationId), e => Fields.String(e, "type") == EntryTypes.Note);
    }

    // P5-30 (P5-26's second follow-up): the shutdown notice's mark and its notes are one write. The
    // store refuses the notice's writes — told apart from the watcher's other writes by
    // NoticeShutdown on the stack of the turn (a Debug build, as the tests run, inlines nothing):
    // neither the mark nor a note is there, and a later poll writes both. Then the store takes the
    // notice's first write and refuses what follows it (the notes' events): with the mark written
    // first on its own, as before, that left the mark without the notes for good.
    [Fact]
    public async Task The_shutdown_notice_writes_its_mark_and_its_notes_together_or_neither()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var incidents = new[] { Ulids.New(), Ulids.New() };
        await admin.Push(Fixtures.Envelope(admin.DeviceId!, incidents.Select(id => (JsonObject)new JsonObject
        {
            ["id"] = id,
            ["name"] = "Strømsvigt",
            ["createdAt"] = "2026-12-05T10:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = admin.DeviceId,
            ["updatedAt"] = "2026-12-05T10:00:00Z",
            ["createdBy"] = "Thomas",
        }), [], []));
        const string Mark = "box.shutdownNoticedAt";
        const string At = "2026-12-05T21:00:00Z";
        int Notes() => box.Store.AllEntries(box.HomeAssociationId).Count(e => Fields.String(e, "type") == EntryTypes.Note);

        // 1: every write of the notice refused.
        var phase = 1;
        var refused = 0;
        var noticeTurns = 0;
        box.Store.Writers.Watch = _ =>
        {
            if (!new System.Diagnostics.StackTrace().GetFrames().Any(frame => frame.GetMethod()?.Name == "NoticeShutdown"))
            {
                return;
            }
            if (Volatile.Read(ref phase) == 1 || Interlocked.Increment(ref noticeTurns) > 1)
            {
                Interlocked.Increment(ref refused);
                throw new Core.Store.StoreBusyException("the notice's write refused by the test");
            }
        };
        try
        {
            var status = Fields.ParseObject(File.ReadAllText(AgentGolden));
            status["power"]!["shutdown"] = new JsonObject { ["at"] = At, ["percent"] = 9, ["reason"] = "battery at 9 %, below 10 %: clean power-off" };
            var files = box.Services.GetRequiredService<BoxFiles>();
            files.WriteJson(files.Status, status);

            await Wait.Until(() => Volatile.Read(ref refused) >= 2, "two polls' notices refused");
            Assert.Null(box.Store.GetMeta(Mark));
            Assert.Equal(0, Notes());
            Assert.Contains(box.Logs.Lines, line => line.Contains("box status not written", StringComparison.Ordinal));

            // 2: the notice's first write taken, everything after it refused.
            Volatile.Write(ref phase, 2);
            await Wait.Until(() => box.Store.GetMeta(Mark) == At && Notes() == 2, "the mark and both notes");
            await Wait.Until(() => box.Logs.Lines.Any(line => line.Contains("the shutdown note's `entry` event was not published", StringComparison.Ordinal)), "the line about the refused event");
        }
        finally
        {
            box.Store.Writers.Watch = null;
        }
        var notes = box.Store.AllEntries(box.HomeAssociationId).Where(e => Fields.String(e, "type") == EntryTypes.Note).ToList();
        Assert.Equal(incidents.Order(StringComparer.Ordinal), notes.Select(note => Fields.RequireString(note, "incidentId")).Order(StringComparer.Ordinal));
        Assert.All(notes, note => Assert.Equal("The box's battery is at 9 %: the box agent is powering the box off cleanly.", Fields.String(note, "text")));
    }

    // P4-15: the hub's own clockTrust is what the agent's time block says chrony has — ntp for an
    // NTP server or the GNSS reference clock, unknown for the RTC's orphan source, for no block,
    // and for a block the agent stopped refreshing.
    [Fact]
    public async Task The_hubs_clock_trust_follows_the_agents_time_block_and_stamps_what_the_hub_writes()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var hostClock = box.Services.GetRequiredService<HostClock>();
        var files = box.Services.GetRequiredService<BoxFiles>();
        Assert.Equal(ClockTrusts.Unknown, Fields.String(await HubClient.Json(await admin.Get("/auth/me")), "clockTrust"));

        JsonObject Status(string source, DateTimeOffset at)
        {
            return new JsonObject
            {
                ["mode"] = HubOptions.ModeOperational,
                ["at"] = Timestamps.Wire(at),
                ["presence"] = new JsonObject { ["open"] = false, ["until"] = null },
                ["time"] = new JsonObject { ["source"] = source, ["stratum"] = source == "gnss" ? 1 : source == "ntp" ? 3 : 10, ["offsetMs"] = 0.4, ["gnssFix"] = null, ["at"] = Timestamps.Wire(at) },
            };
        }

        files.WriteJson(files.Status, Status("ntp", box.Clock.Now));
        await Wait.Until(() => hostClock.ClockTrust == ClockTrusts.Ntp, "the host clock to read ntp");
        Assert.Equal(HostTimeSource.Ntp, hostClock.Current.Source);
        Assert.Equal(3, hostClock.Current.Stratum);
        Assert.Equal(0.4, hostClock.Current.OffsetMs);
        Assert.Equal(ClockTrusts.Ntp, Fields.String(await HubClient.Json(await admin.Get("/auth/me")), "clockTrust"));

        // What the hub writes carries it: the low-battery note.
        var incidentId = Ulids.New();
        await admin.Push(Fixtures.Envelope(admin.DeviceId!, [new JsonObject
        {
            ["id"] = incidentId,
            ["name"] = "Strømsvigt",
            ["createdAt"] = "2026-12-05T10:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = admin.DeviceId,
            ["updatedAt"] = "2026-12-05T10:00:00Z",
            ["createdBy"] = "Thomas",
        }], [], []));
        var warning = Status("gnss", box.Clock.Now);
        warning["power"] = new JsonObject { ["source"] = "battery", ["percent"] = 9, ["at"] = Timestamps.Wire(box.Clock.Now), ["shutdown"] = new JsonObject { ["at"] = Timestamps.Wire(box.Clock.Now), ["percent"] = 9, ["reason"] = "battery at 9 %" } };
        files.WriteJson(files.Status, warning);
        await Wait.Until(() => box.Store.AllEntries(box.HomeAssociationId).Any(e => Fields.String(e, "type") == EntryTypes.Note), "the note");
        var note = box.Store.AllEntries(box.HomeAssociationId).Single(e => Fields.String(e, "type") == EntryTypes.Note);
        Assert.Equal(ClockTrusts.Ntp, Fields.String(note, "clockTrust"));
        Assert.Equal(HostTimeSource.Gnss, hostClock.Current.Source);

        // The orphan RTC source is not a synchronised one.
        files.WriteJson(files.Status, Status("rtc", box.Clock.Now));
        await Wait.Until(() => hostClock.Current.Source == HostTimeSource.Rtc, "the rtc reading");
        Assert.Equal(ClockTrusts.Unknown, hostClock.ClockTrust);

        // A block the agent stopped refreshing is no reading: the hub does not claim ntp on the
        // strength of an old file.
        files.WriteJson(files.Status, Status("ntp", box.Clock.Now - HostClock.MaxAge - TimeSpan.FromSeconds(1)));
        await Wait.Until(() => hostClock.Current.Source == HostTimeSource.Unknown, "the stale block to be dropped");
        Assert.Equal(ClockTrusts.Unknown, hostClock.ClockTrust);
        files.WriteJson(files.Status, Status("ntp", box.Clock.Now));
        await Wait.Until(() => hostClock.ClockTrust == ClockTrusts.Ntp, "ntp again on a fresh block");
    }

    [Fact]
    public void The_time_block_is_read_as_the_agent_writes_it()
    {
        var status = Fields.ParseObject(File.ReadAllText(AgentGolden));
        var reading = BoxStatusWatcher.TimeReading(status)!;
        Assert.Equal(HostTimeSource.Ntp, reading.Source);
        Assert.Equal(3, reading.Stratum);
        Assert.Equal(-0.012, reading.OffsetMs);
        Assert.Equal(Timestamps.Parse("2025-12-06T05:46:40Z"), reading.At);
        Assert.Null(BoxStatusWatcher.TimeReading(new JsonObject { ["mode"] = "setup" }));
        // A block without its own `at` takes the file's.
        var bare = new JsonObject { ["at"] = "2026-12-06T12:00:00Z", ["time"] = new JsonObject { ["source"] = "none", ["stratum"] = null, ["offsetMs"] = null } };
        var none = BoxStatusWatcher.TimeReading(bare)!;
        Assert.Equal(HostTimeSource.None, none.Source);
        Assert.Null(none.Stratum);
        Assert.Null(none.OffsetMs);
        Assert.Equal(Timestamps.Parse("2026-12-06T12:00:00Z"), none.At);
    }
}
