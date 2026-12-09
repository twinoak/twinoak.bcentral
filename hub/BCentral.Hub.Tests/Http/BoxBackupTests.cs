using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Box;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;
using BCentral.Hub.Peers;
using BCentral.Hub.Sync;
using BCentral.Hub.Tests.Radio;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// Backups to the USB stick and the takeover (P5-12), the hub's side. The routes run against a
// fake /data directory where the agent is a test that publishes backups.json and answers the
// flags, as box/agent/box_backup.py does. The CLI's `backup-set`, `backup-info` and `takeover`
// run on real stores; the takeover is then walked end to end with three hubs in process: the
// box that dies, the internet hub, and the spare started on the restored store.
public sealed class BoxBackupTests
{
    private const string InternetUrl = "https://hub.bcentral.dk";
    private const string Recipient = "age1qqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqq";
    // What a browser would post: base64 of an age file. The hub never reads it.
    private const string Ciphertext = "YWdlLWVuY3J5cHRpb24ub3JnL3YxCm5vdC1yZWFsLWNpcGhlcnRleHQ=";

    private static JsonObject Copy(string id, string reason)
    {
        return new JsonObject
        {
            ["id"] = id,
            ["at"] = "2026-12-09T18:15:00Z",
            ["reason"] = reason,
            ["boxName"] = "gvf",
            ["sizeBytes"] = 481280,
            ["entries"] = 412,
            ["incidents"] = 3,
            ["register"] = 27,
            ["hubVersion"] = "1.4.0",
            ["schemaVersion"] = 5,
        };
    }

    private static JsonObject StickBlock(string state, string? reason = null)
    {
        return new JsonObject
        {
            ["state"] = state,
            ["reason"] = reason,
            ["label"] = "BACKUP",
            ["filesystem"] = reason == "filesystem" ? "ext4" : "vfat",
            ["sizeBytes"] = 31914983424,
            ["freeBytes"] = state == "unusable" ? null : 31000000000,
            ["boxName"] = state is "adopted" or "foreign" ? "gvf" : null,
            ["adoptedAt"] = state == "adopted" ? "2026-12-01T10:00:00Z" : null,
        };
    }

    // What the agent publishes: the contract's BoxBackups.
    private static JsonObject Published(string? stickState = "adopted", string? recipient = Recipient, bool running = false)
    {
        return new JsonObject
        {
            ["recipient"] = recipient,
            ["known"] = stickState == "adopted",
            ["stick"] = stickState is null ? null : StickBlock(stickState),
            ["copies"] = new JsonArray { Copy("20261209T181500Z-activity", "activity"), Copy("20261203T030000Z-weekly", "weekly") },
            ["last"] = new JsonObject { ["at"] = "2026-12-09T18:15:20Z", ["result"] = "ok", ["reason"] = "activity", ["copy"] = "20261209T181500Z-activity", ["sizeBytes"] = 481280, ["message"] = "activity: the journal changed since the newest copy" },
            ["newestGoodAt"] = "2026-12-09T18:15:00Z",
            ["nextCheckAt"] = "2026-12-09T19:15:00Z",
            ["running"] = running,
            ["keep"] = new JsonObject { ["hours"] = 48, ["days"] = 30, ["weeks"] = 52, ["beforeUpdateDays"] = 90 },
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

    // The agent's half of a request: takes the flag at `flagPath`, answers at `resultPath` naming
    // the request, with `answer`'s fields. Returns what the flag held.
    private static Task<string?> FakeAgent(string flagPath, string resultPath, JsonObject answer, Action? before = null)
    {
        return Task.Run(async () =>
        {
            for (var i = 0; i < 3000; i++)
            {
                if (File.Exists(flagPath))
                {
                    string text;
                    try
                    {
                        text = File.ReadAllText(flagPath);
                        File.Delete(flagPath);
                    }
                    catch (IOException)
                    {
                        await Task.Delay(10);
                        continue;
                    }
                    var requestId = text.TrimStart().StartsWith('{') ? Fields.String(Fields.ParseObject(text), "requestId") : text.Trim();
                    before?.Invoke();
                    var body = Fields.Clone(answer);
                    body["requestId"] = requestId;
                    File.WriteAllText(resultPath + ".tmp", Fields.Serialize(body));
                    File.Move(resultPath + ".tmp", resultPath, overwrite: true);
                    return text;
                }
                await Task.Delay(20);
            }
            return (string?)null;
        });
    }

    // --- the routes -------------------------------------------------------------------------

    // P5-19: a stick at SuperSpeed is `refused: superspeed` in the list, and the old box's access
    // point as the agent's scan saw it is in the hub's takeover block.
    [Fact]
    public async Task A_refused_stick_is_in_the_list_and_the_agents_sighting_of_the_old_box_is_in_the_takeover_block()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var files = box.Services.GetRequiredService<BoxFiles>();
        var contract = box.Services.GetRequiredService<BCentral.Hub.Contract.OpenApiContract>();
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();

        var published = Published(stickState: null);
        published["stick"] = StickBlock("refused", "superspeed");
        files.WriteJson(files.Backups, published);
        var list = await HubClient.Json(await admin.Get("/box/backups"));
        Assert.Equal("refused", Fields.String((JsonObject)list["stick"]!, "state"));
        Assert.Equal("superspeed", Fields.String((JsonObject)list["stick"]!, "reason"));
        Assert.Null(contract.Check("BoxBackups", list));

        // A box that took over, as the store says after `bcentral takeover`.
        var golden = Path.Combine(Path.GetDirectoryName(Fixtures.ContractDirectory)!, "box", "agent", "golden", "status-full.json");
        box.Store.PutMeta(Takeover.MetaPreviousHubId, Ulids.New());
        box.Store.PutMeta(Takeover.MetaBackupAt, "2026-12-09T18:15:00Z");
        box.Store.PutMeta(Takeover.MetaAt, "2026-12-10T08:00:00Z");
        async Task<JsonObject> Block(string? seen, string? bssid)
        {
            var status = Fields.ParseObject(File.ReadAllText(golden));
            var backup = (JsonObject)status["backup"]!;
            ((JsonObject)backup["stick"]!)["refused"] = "superspeed";
            backup["takeover"] = new JsonObject { ["state"] = "done", ["copy"] = "20261209T181500Z-activity", ["message"] = "taken over", ["oldBoxSeenAt"] = seen, ["oldBoxBssid"] = bssid };
            files.WriteJson(files.Status, status);
            var merged = await HubClient.Json(await admin.Get("/box/status"));
            Assert.True(contract.Check("BoxStatus", merged) is null, contract.Check("BoxStatus", merged) + ": " + Fields.Serialize(merged));
            Assert.Equal(Fields.String(merged["takeover"]!.AsObject(), "oldBoxBssid"), Fields.String(merged["backup"]!["takeover"]!.AsObject(), "oldBoxBssid"));
            return (JsonObject)merged["takeover"]!;
        }

        var quiet = await Block(null, null);
        Assert.Null(quiet["oldBoxSeenAt"]);
        Assert.Null(quiet["oldBoxBssid"]);
        var sighted = await Block("2026-12-10T09:05:00Z", "00:c0:ca:11:22:33");
        Assert.Equal("2026-12-10T09:05:00Z", Fields.String(sighted, "oldBoxSeenAt"));
        Assert.Equal("00:c0:ca:11:22:33", Fields.String(sighted, "oldBoxBssid"));
        // An address that is not one is not carried; the sighting is.
        var odd = await Block("2026-12-10T09:05:00Z", "<script>");
        Assert.Equal("2026-12-10T09:05:00Z", Fields.String(odd, "oldBoxSeenAt"));
        Assert.Null(odd["oldBoxBssid"]);
        // A time that is not one is no sighting at all.
        var never = await Block("yesterday", "00:c0:ca:11:22:33");
        Assert.Null(never["oldBoxSeenAt"]);
        Assert.Null(never["oldBoxBssid"]);
        // An entry of the old box reached the hub first: its time stays, the address is added.
        box.Store.PutMeta(Takeover.MetaOldBoxSeenAt, "2026-12-10T08:30:00Z");
        var both = await Block("2026-12-10T09:05:00Z", "00:c0:ca:11:22:33");
        Assert.Equal("2026-12-10T08:30:00Z", Fields.String(both, "oldBoxSeenAt"));
        Assert.Equal("00:c0:ca:11:22:33", Fields.String(both, "oldBoxBssid"));

        // P5-24: whether the agent has an address to know the old box by — the copy's manifest
        // carried one or it did not — is the agent's yes or no, carried as it is; an agent that
        // does not say, or says something else, leaves the hub's block without the field.
        Assert.False(both.ContainsKey("oldBoxWatched"));
        foreach (var (said, carried) in new (JsonNode?, bool?)[] { (true, true), (false, false), ("yes", null), (1, null) })
        {
            var status = Fields.ParseObject(File.ReadAllText(golden));
            ((JsonObject)status["backup"]!)["takeover"] = new JsonObject { ["state"] = "done", ["copy"] = "20261209T181500Z-activity", ["message"] = "taken over", ["oldBoxSeenAt"] = null, ["oldBoxBssid"] = null, ["oldBoxWatched"] = said };
            files.WriteJson(files.Status, status);
            var merged = await HubClient.Json(await admin.Get("/box/status"));
            Assert.True(contract.Check("BoxStatus", merged) is null, contract.Check("BoxStatus", merged) + ": " + Fields.Serialize(merged));
            Assert.Equal(carried, Fields.Boolean((JsonObject)merged["takeover"]!, "oldBoxWatched"));
            Assert.Equal(carried, Fields.Boolean((JsonObject)merged["backup"]!["takeover"]!, "oldBoxWatched"));
        }

        // P5-25: the box the copy is of, from its manifest, as the agent names it — a box name is
        // carried into the hub's block, anything else is null in both; an agent that does not
        // say leaves the field out.
        Assert.False(both.ContainsKey("previousBoxName"));
        foreach (var (said, carried) in new (JsonNode?, string?)[] { ("gvf", "gvf"), (null, null), ("GVF", null), ("<script>", null), (7, null) })
        {
            var status = Fields.ParseObject(File.ReadAllText(golden));
            ((JsonObject)status["backup"]!)["takeover"] = new JsonObject { ["state"] = "done", ["copy"] = "20261209T181500Z-activity", ["message"] = "taken over", ["oldBoxSeenAt"] = null, ["oldBoxBssid"] = null, ["previousBoxName"] = said };
            files.WriteJson(files.Status, status);
            var merged = await HubClient.Json(await admin.Get("/box/status"));
            Assert.True(contract.Check("BoxStatus", merged) is null, contract.Check("BoxStatus", merged) + ": " + Fields.Serialize(merged));
            Assert.Equal(carried, Fields.String((JsonObject)merged["takeover"]!, "previousBoxName"));
            Assert.Equal(carried, Fields.String((JsonObject)merged["backup"]!["takeover"]!, "previousBoxName"));
        }
    }

    [Fact]
    public async Task The_backup_list_is_the_agents_file_for_an_admin_of_a_box()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var files = box.Services.GetRequiredService<BoxFiles>();

        // Nothing published yet.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Get("/box/backups")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Post("/box/backups/now")).StatusCode);

        // Every stick state passes the contract (BCENTRAL_CHECK_RESPONSES is on in the fixture).
        foreach (var state in new string?[] { "adopted", "new", "foreign", "unusable", null })
        {
            var published = Published(state);
            if (state == "unusable")
            {
                published["stick"] = StickBlock("unusable", "filesystem");
            }
            files.WriteJson(files.Backups, published);
            var answer = await admin.Get("/box/backups");
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            var list = await HubClient.Json(answer);
            Assert.Equal(2, list["copies"]!.AsArray().Count);
            Assert.Equal(state, list["stick"] is JsonObject stick ? Fields.String(stick, "state") : null);
        }

        // Staff may not; nobody without a session; an internet hub has no stick.
        var staff = box.NewClient();
        await staff.EnrollWithCode(await admin.Invite());
        var forbidden = await staff.Get("/box/backups");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(ErrorCodes.AdminRoleRequired, await HubClient.Code(forbidden));
        Assert.Equal(HttpStatusCode.Unauthorized, (await box.NewClient().Get("/box/backups")).StatusCode);

        using var internet = new HubFixture(HubOptions.RoleInternet);
        var home = internet.NewClient();
        await home.EnrollWithAdminPassword();
        foreach (var answer in new[] { await home.Get("/box/backups"), await home.Post("/box/backups/now"), await home.Post("/box/backups/stick", new JsonObject { ["action"] = "use" }) })
        {
            Assert.Equal(HttpStatusCode.NotImplemented, answer.StatusCode);
            Assert.Equal(ErrorCodes.NotABox, await HubClient.Code(answer));
        }
    }

    [Fact]
    public async Task Back_up_now_hands_the_agent_a_flag_and_refuses_without_a_stick_a_key_or_while_one_runs()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var files = box.Services.GetRequiredService<BoxFiles>();

        foreach (var (published, code) in new[]
        {
            (Published(stickState: null), ErrorCodes.NoStick),
            (Published(stickState: "new"), ErrorCodes.NoStick),
            (Published(stickState: "foreign"), ErrorCodes.NoStick),
            (Published(recipient: null), ErrorCodes.NoBackupKey),
            (Published(running: true), ErrorCodes.BackupRunning),
        })
        {
            files.WriteJson(files.Backups, published);
            var refused = await admin.Post("/box/backups/now");
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(code, await HubClient.Code(refused));
            Assert.False(files.Exists(files.BackupNowFlag));
        }

        files.WriteJson(files.Backups, Published());
        Assert.Equal(HttpStatusCode.Accepted, (await admin.Post("/box/backups/now")).StatusCode);
        Assert.True(Ulids.IsValid(files.ReadText(files.BackupNowFlag)!.Trim()));
        // The flag is still with the agent: a second press waits.
        var again = await admin.Post("/box/backups/now");
        Assert.Equal(ErrorCodes.BackupRunning, await HubClient.Code(again));
    }

    [Fact]
    public async Task Use_and_forget_a_stick_are_the_agents_to_answer()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var files = box.Services.GetRequiredService<BoxFiles>();
        files.WriteJson(files.Backups, Published(stickState: "new"));

        // Use: the agent adopts the stick and publishes the list again before it answers.
        var agent = FakeAgent(files.BackupStickFlag, files.BackupStickResult, new JsonObject { ["accepted"] = true, ["code"] = null, ["reason"] = null }, () => files.WriteJson(files.Backups, Published(stickState: "adopted")));
        var used = await admin.Post("/box/backups/stick", new JsonObject { ["action"] = "use" });
        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        Assert.Equal("adopted", Fields.String((JsonObject)(await HubClient.Json(used))["stick"]!, "state"));
        Assert.Equal("use", Fields.String(Fields.ParseObject((await agent)!), "action"));

        // The agent's refusal is the route's, in its words.
        agent = FakeAgent(files.BackupStickFlag, files.BackupStickResult, new JsonObject { ["accepted"] = false, ["code"] = "stick_refused", ["reason"] = "the stick belongs to box 'nord' of another association; it is shown, never written" });
        var refused = await admin.Post("/box/backups/stick", new JsonObject { ["action"] = "use" });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var body = await HubClient.Json(refused);
        Assert.Equal(ErrorCodes.StickRefused, Fields.String(body, "code"));
        Assert.Contains("box 'nord'", Fields.String(body, "message"), StringComparison.Ordinal);
        await agent;

        agent = FakeAgent(files.BackupStickFlag, files.BackupStickResult, new JsonObject { ["accepted"] = false, ["code"] = "no_stick", ["reason"] = "no stick is plugged in" });
        Assert.Equal(ErrorCodes.NoStick, await HubClient.Code(await admin.Post("/box/backups/stick", new JsonObject { ["action"] = "forget" })));
        await agent;

        // Anything but use or forget is the body's fault.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post("/box/backups/stick", new JsonObject { ["action"] = "format" })).StatusCode);

        // An agent that does not answer: 504, and the flag is withdrawn so nothing happens later.
        using var silent = new HubFixture(HubOptions.RoleBox, name: "gvf", extra: new Dictionary<string, string> { ["BCENTRAL_APPLY_TIMEOUT_SECONDS"] = "0.6" });
        var silentAdmin = silent.NewClient();
        await silentAdmin.EnrollWithAdminPassword();
        var silentFiles = silent.Services.GetRequiredService<BoxFiles>();
        var timeout = await silentAdmin.Post("/box/backups/stick", new JsonObject { ["action"] = "use" });
        Assert.Equal(HttpStatusCode.GatewayTimeout, timeout.StatusCode);
        Assert.Equal(ErrorCodes.AgentTimeout, await HubClient.Code(timeout));
        Assert.False(silentFiles.Exists(silentFiles.BackupStickFlag));
    }

    [Fact]
    public async Task A_takeover_is_offered_only_in_setup_mode_with_the_button_and_the_key_passes_the_hub_unread()
    {
        // An operational box and the internet hub: nothing there, whoever asks.
        using var operational = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = operational.NewClient();
        await admin.EnrollWithAdminPassword();
        var request = new JsonObject { ["copy"] = "20261209T181500Z-activity", ["boxName"] = "gvf", ["encryptedKey"] = Ciphertext };
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Get("/box/backups/takeover")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Post("/box/backups/takeover", Fields.Clone(request))).StatusCode);
        using var internet = new HubFixture(HubOptions.RoleInternet);
        Assert.Equal(HttpStatusCode.NotFound, (await internet.NewClient().Get("/box/backups/takeover")).StatusCode);

        // A spare box in setup mode: no session exists and none is asked for — the button is.
        using var spare = new HubFixture(HubOptions.RoleBox, HubOptions.ModeSetup, name: "box");
        var nobody = spare.NewClient();
        var files = spare.Services.GetRequiredService<BoxFiles>();
        WritePresence(spare, open: false);
        foreach (var closed in new[] { await nobody.Get("/box/backups/takeover"), await nobody.Post("/box/backups/takeover", Fields.Clone(request)) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, closed.StatusCode);
            Assert.Equal(ErrorCodes.PresenceRequired, await HubClient.Code(closed));
        }
        Assert.False(files.Exists(files.TakeoverFlag));

        WritePresence(spare, open: true);
        var offerAgent = FakeAgent(files.TakeoverOfferFlag, files.TakeoverOffer, new JsonObject
        {
            ["recipient"] = Recipient,
            ["stick"] = StickBlock("foreign"),
            ["copies"] = new JsonArray { Copy("20261209T181500Z-activity", "activity") },
        });
        var offered = await nobody.Get("/box/backups/takeover");
        Assert.Equal(HttpStatusCode.OK, offered.StatusCode);
        var offer = await HubClient.Json(offered);
        Assert.Equal(Recipient, Fields.String(offer, "recipient"));
        Assert.Null(offer["requestId"]);
        Assert.Single(offer["copies"]!.AsArray());
        await offerAgent;

        // The agent refuses a copy that does not check out, naming the file; nothing was written.
        var refusing = FakeAgent(files.TakeoverFlag, files.TakeoverResult, new JsonObject { ["accepted"] = false, ["code"] = "takeover_refused", ["reason"] = "store.sqlite.age: the SHA-256 is not the manifest's; nothing was written" });
        var refused = await nobody.Post("/box/backups/takeover", Fields.Clone(request));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var refusal = await HubClient.Json(refused);
        Assert.Equal(ErrorCodes.TakeoverRefused, Fields.String(refusal, "code"));
        Assert.StartsWith("store.sqlite.age:", Fields.String(refusal, "message"), StringComparison.Ordinal);
        await refusing;

        // Accepted: 202, and what the agent got is the ciphertext as it was posted.
        var accepting = FakeAgent(files.TakeoverFlag, files.TakeoverResult, new JsonObject { ["accepted"] = true, ["code"] = null, ["reason"] = null });
        Assert.Equal(HttpStatusCode.Accepted, (await nobody.Post("/box/backups/takeover", Fields.Clone(request))).StatusCode);
        var flag = Fields.ParseObject((await accepting)!);
        Assert.Equal(Ciphertext, Fields.String(flag, "encryptedKey"));
        Assert.Equal("20261209T181500Z-activity", Fields.String(flag, "copy"));
        Assert.Equal("gvf", Fields.String(flag, "boxName"));

        // Not one log line carries it, and the hub's store holds nothing of it.
        Assert.DoesNotContain(spare.Logs.Lines, line => line.Contains(Ciphertext, StringComparison.Ordinal));
        SqliteConnection.ClearAllPools();
        Assert.DoesNotContain(Ciphertext, System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(spare.Store.Path)), StringComparison.Ordinal);

        // The body's rules: a copy id that is no copy id, a key that is no base64.
        foreach (var bad in new[]
        {
            new JsonObject { ["copy"] = "../../etc", ["boxName"] = "gvf", ["encryptedKey"] = Ciphertext },
            new JsonObject { ["copy"] = "20261209T181500Z-activity", ["boxName"] = "gvf", ["encryptedKey"] = "AGE-SECRET-KEY-1 not base64" },
            new JsonObject { ["copy"] = "20261209T181500Z-activity", ["boxName"] = "Not A Name", ["encryptedKey"] = Ciphertext },
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await nobody.Post("/box/backups/takeover", bad)).StatusCode);
        }
        Assert.False(files.Exists(files.TakeoverFlag));
    }

    // --- the CLI ----------------------------------------------------------------------------

    private static JsonObject Incident(string id, string deviceId)
    {
        return new JsonObject
        {
            ["id"] = id,
            ["name"] = "Strømafbrydelse",
            ["createdAt"] = "2026-12-06T10:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = deviceId,
            ["updatedAt"] = "2026-12-06T10:00:00Z",
            ["createdBy"] = "Thomas",
        };
    }

    private static JsonObject Note(string deviceId, long seq, string incidentId, string text)
    {
        return new JsonObject
        {
            ["id"] = Ulids.New(),
            ["deviceId"] = deviceId,
            ["deviceSeq"] = seq,
            ["incidentId"] = incidentId,
            ["timestamp"] = "2026-12-06T10:0" + seq.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Anne",
            ["type"] = EntryTypes.Note,
            ["text"] = text,
        };
    }

    private static JsonObject HubNote(string incidentId, string text, string? timestamp = null)
    {
        return new JsonObject
        {
            ["incidentId"] = incidentId,
            ["timestamp"] = timestamp ?? "2026-12-06T11:00:00Z",
            ["clockTrust"] = ClockTrusts.Ntp,
            ["operator"] = "hub",
            ["type"] = EntryTypes.Note,
            ["text"] = text,
        };
    }

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run([.. args, "--contract", Fixtures.ContractDirectory], stdout, stderr, new StringReader(""));
        return (code, stdout.ToString(), stderr.ToString());
    }

    // P5-17: the copy is one file. A store in WAL mode gets a `-wal` and a `-shm` from whoever
    // opens it, and a copy that carried the WAL header got them from the integrity check — two
    // files beside `store.sqlite` that the agent then had to know not to put on the stick. And
    // the copy is taken from a hub that is being written to: an entry committed just before the
    // command is in it, whatever another connection writes meanwhile.
    [Fact]
    public async Task Backup_set_leaves_no_wal_or_shm_beside_its_copy_and_holds_the_entry_written_just_before_while_a_writer_writes()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var association = box.HomeAssociationId;
        var incident = Ulids.New();
        await admin.Push(Fixtures.Envelope(admin.DeviceId!, [Incident(incident, admin.DeviceId!)], [], [Note(admin.DeviceId!, 1, incident, "første")]));
        // The live store is in WAL mode: the copy must not inherit that.
        using (var live = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(box.DataDirectory, "bcentral.sqlite"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            live.Open();
            using var liveMode = live.CreateCommand();
            liveMode.CommandText = "PRAGMA journal_mode";
            Assert.Equal("wal", (string?)liveMode.ExecuteScalar());
        }

        // Another connection keeps writing, before, during and after the command.
        var stop = false;
        var writes = 0;
        Exception? writerFailed = null;
        var writer = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref stop))
                {
                    box.Store.AppendHubEntry(association, HubNote(incident, "skriver " + writes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    Interlocked.Increment(ref writes);
                }
            }
            catch (Exception error)
            {
                writerFailed = error;
            }
        });
        writer.Start();
        try
        {
            await Wait.Until(() => Volatile.Read(ref writes) >= 5, "the writer to be writing");
            // The entry written just before the command.
            var last = Note(admin.DeviceId!, 2, incident, "lige før kopien");
            await admin.Push(Fixtures.Envelope(admin.DeviceId!, [], [], [last]));
            var lastId = Fields.RequireString(last, "id");
            var writesBefore = Volatile.Read(ref writes);

            var set = Path.Combine(box.DataDirectory, "backup-staging", "while-writing");
            var written = Run("backup-set", set, "--data", box.DataDirectory);
            Assert.True(written.Code == 0, written.Out + written.Err);
            // The writer was not held up for the whole of it, and goes on afterwards.
            await Wait.Until(() => Volatile.Read(ref writes) > writesBefore + 5, "the writer to go on after the copy");

            // The three files of a set and nothing else: no -wal, no -shm, no -journal.
            var copy = Path.Combine(set, StickBackup.StoreFile);
            Assert.Equal(
                new[] { StickBackup.ExportFile, StickBackup.InfoFile, StickBackup.StoreFile }.OrderBy(name => name, StringComparer.Ordinal),
                Directory.GetFiles(set).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));
            foreach (var suffix in SqliteStore.BesideAStore)
            {
                Assert.False(File.Exists(copy + suffix), copy + suffix);
            }

            // The copy holds the entry, and reading it — as the agent, a restore or a person with
            // sqlite3 would — leaves nothing beside it either.
            Assert.Equal(SqliteStore.IntegrityOk, SqliteStore.IntegrityCheck(copy));
            long held;
            long entries;
            string? journalMode;
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            {
                connection.Open();
                using var find = connection.CreateCommand();
                find.CommandText = "SELECT COUNT(*) FROM entries WHERE association_id = @association_id AND id = @id";
                find.Parameters.AddWithValue("@association_id", association);
                find.Parameters.AddWithValue("@id", lastId);
                held = (long)find.ExecuteScalar()!;
                using var count = connection.CreateCommand();
                count.CommandText = "SELECT COUNT(*) FROM entries WHERE association_id = @association_id";
                count.Parameters.AddWithValue("@association_id", association);
                entries = (long)count.ExecuteScalar()!;
                using var mode = connection.CreateCommand();
                mode.CommandText = "PRAGMA journal_mode";
                journalMode = (string?)mode.ExecuteScalar();
            }
            Assert.Equal(1, held);
            Assert.Equal("delete", journalMode);
            foreach (var suffix in SqliteStore.BesideAStore)
            {
                Assert.False(File.Exists(copy + suffix), copy + suffix);
            }

            // The export beside it is taken after the copy and holds the entry too; the copy is
            // one moment of the store: at least everything before the command, never more than
            // the export read a moment later.
            var envelope = Fields.ParseObject(File.ReadAllText(Path.Combine(set, StickBackup.ExportFile)));
            Assert.Contains(envelope["entries"]!.AsArray(), entry => Fields.String((JsonObject)entry!, "id") == lastId);
            Assert.InRange(entries, 2 + writesBefore, envelope["entries"]!.AsArray().Count);
        }
        finally
        {
            Volatile.Write(ref stop, true);
            writer.Join();
        }
        Assert.Null(writerFailed);
    }

    [Fact]
    public async Task Backup_set_writes_a_checked_store_an_export_that_verifies_and_the_facts_and_the_marker_follows_the_journal()
    {
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var association = box.HomeAssociationId;
        var incident = Ulids.New();
        await admin.Push(Fixtures.Envelope(admin.DeviceId!, [Incident(incident, admin.DeviceId!)], [], [Note(admin.DeviceId!, 1, incident, "første"), Note(admin.DeviceId!, 2, incident, "anden")]));
        box.Store.AppendHubEntry(association, HubNote(incident, "fra boksen"));

        // The marker is the journal's: the same while nothing is written, whatever else happens.
        var before = Fields.ParseObject(Run("backup-info", "--data", box.DataDirectory).Out);
        await admin.LoginOrThrow(HubFixture.AdminPassword);
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/admin/devices")).StatusCode);
        var idle = Fields.ParseObject(Run("backup-info", "--data", box.DataDirectory).Out);
        Assert.Equal(Fields.String(before, "marker"), Fields.String(idle, "marker"));
        Assert.Equal(3, Fields.Integer(before, "entries"));
        Assert.Equal(1, Fields.Integer(before, "incidents"));
        Assert.Equal(box.HubId, Fields.String(before, "hubId"));
        Assert.Equal(Migrator.SchemaVersion(), Fields.Integer(before, "schemaVersion"));

        // The copy, taken while the hub runs.
        var set = Path.Combine(box.DataDirectory, "backup-staging", "one");
        var written = Run("backup-set", set, "--data", box.DataDirectory);
        Assert.Equal(0, written.Code);
        Assert.Equal(Fields.String(before, "marker"), Fields.String(Fields.ParseObject(written.Out), "marker"));
        Assert.Equal(SqliteStore.IntegrityOk, SqliteStore.IntegrityCheck(Path.Combine(set, StickBackup.StoreFile)));
        Assert.Equal(Fields.String(before, "marker"), Fields.String(Fields.ParseObject(File.ReadAllText(Path.Combine(set, StickBackup.InfoFile))), "marker"));

        // The export is the contract's envelope with every entry signed and the devices' keys:
        // `bcentral verify` passes on it, on any laptop, with no store at hand.
        var export = Path.Combine(set, StickBackup.ExportFile);
        var envelope = Fields.ParseObject(File.ReadAllText(export));
        Assert.Equal(3, envelope["entries"]!.AsArray().Count);
        Assert.All(envelope["entries"]!.AsArray(), entry => Assert.NotNull(Fields.String((JsonObject)entry!, "signature")));
        var verified = Run("verify", export);
        Assert.True(verified.Code == 0, verified.Out + verified.Err);

        // BCENTRAL_KEEP_BACKUP_SET names a directory that gets this set, so that the box agent's
        // loop-mount test can put a real hub's files on its stick and docs/restore.md can be
        // followed by hand on a copy the tests made (the task's acceptance).
        if (Environment.GetEnvironmentVariable("BCENTRAL_KEEP_BACKUP_SET") is { Length: > 0 } keep)
        {
            Directory.CreateDirectory(keep);
            foreach (var file in Directory.GetFiles(set))
            {
                File.Copy(file, Path.Combine(keep, Path.GetFileName(file)), overwrite: true);
            }
        }

        // A second set into the same directory is refused; nothing is overwritten.
        Assert.Equal(1, Run("backup-set", set, "--data", box.DataDirectory).Code);
        Assert.Equal(2, Run("backup-set").Code);

        // An entry, an incident change and a register entry each move the marker.
        await admin.Push(Fixtures.Envelope(admin.DeviceId!, [], [], [Note(admin.DeviceId!, 3, incident, "tredje")]));
        var afterEntry = Fields.String(Fields.ParseObject(Run("backup-info", "--data", box.DataDirectory).Out), "marker");
        Assert.NotEqual(Fields.String(before, "marker"), afterEntry);
        var contact = new JsonObject { ["id"] = Ulids.New(), ["label"] = "Hans", ["createdAt"] = "2026-12-06T12:00:00Z", ["createdOnDevice"] = admin.DeviceId, ["updatedAt"] = "2026-12-06T12:00:00Z" };
        await admin.Push(Fixtures.Envelope(admin.DeviceId!, [], [contact], []));
        var afterRegister = Fields.String(Fields.ParseObject(Run("backup-info", "--data", box.DataDirectory).Out), "marker");
        Assert.NotEqual(afterEntry, afterRegister);

        // A file that is no store does not pass for one.
        var junk = Path.Combine(box.DataDirectory, "junk.sqlite");
        File.WriteAllText(junk, "this is not a database, it only has the name");
        Assert.NotEqual(SqliteStore.IntegrityOk, SqliteStore.IntegrityCheck(junk));
    }

    [Fact]
    public void A_takeover_of_a_store_a_newer_hub_wrote_is_refused_and_not_one_byte_changes()
    {
        using var temp = new TempStore();
        var path = temp.Store.Path;
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var record = connection.CreateCommand();
            record.CommandText = "INSERT INTO schema_migrations (version, name, applied_at) VALUES (@version, '0099_from_the_future', '2027-01-01T00:00:00Z')";
            record.Parameters.AddWithValue("@version", Migrator.SchemaVersion() + 1);
            record.ExecuteNonQuery();
            using var checkpoint = connection.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            checkpoint.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        var before = File.ReadAllBytes(path);

        foreach (var command in new[] { new[] { "takeover", "--backup-at", "2026-12-09T18:15:00Z", "--data", temp.Directory }, ["backup-info", "--data", temp.Directory] })
        {
            var refused = Run(command);
            Assert.Equal(1, refused.Code);
            Assert.Equal("", refused.Out);
            Assert.Contains("written by a newer version of BCentral", refused.Err, StringComparison.Ordinal);
        }
        SqliteConnection.ClearAllPools();
        Assert.Equal(before, File.ReadAllBytes(path));

        // And the usage: a time is required and must be one.
        Assert.Equal(2, Run("takeover", "--data", temp.Directory).Code);
        Assert.Equal(2, Run("takeover", "--backup-at", "yesterday", "--data", temp.Directory).Code);
    }

    // --- the ownership rule -----------------------------------------------------------------

    [Fact]
    public void A_taken_over_hubs_entries_travel_in_a_hubs_round_and_from_nobody_else()
    {
        using var temp = new TempStore();
        var store = temp.Store;
        var now = DateTimeOffset.Parse("2026-12-09T19:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var oldHub = store.Identity.DeviceId;
        var oldDevice = Devices.New(oldHub, Fixtures.Tenant, "gvf", Roles.Hub, store.PublicKey, now.AddDays(-30), Devices.EnrolledBy.Setup, null, oldHub);
        var entry = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["deviceId"] = oldHub,
            ["deviceSeq"] = 7,
            ["incidentId"] = Fixtures.Incident,
            ["timestamp"] = "2026-12-09T18:00:00Z",
            ["clockTrust"] = ClockTrusts.Ntp,
            ["operator"] = "hub",
            ["type"] = EntryTypes.Note,
            ["text"] = "skrevet af den gamle boks",
        };
        entry["signature"] = store.SignOwnEntry(entry);
        using var successorKey = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var successorId = Ulids.New();
        var successor = Devices.New(successorId, Fixtures.Tenant, "gvf", Roles.Hub, DeviceKeys.ToJwk(successorKey), now, Devices.EnrolledBy.Takeover, oldHub, successorId);
        var revoked = Devices.Revoked(oldDevice, now);
        var hubSession = new Session(Fixtures.Tenant, successorId, Roles.Hub, "gvf", "", now);
        var staffSession = new Session(Fixtures.Tenant, Ulids.New(), Roles.Staff, "Anne", "", now);

        string? Judge(Session session, params JsonObject[] devices)
        {
            using var rule = new Ownership(session, devices.Select(d => new DeviceRow(Fixtures.Tenant, d, null)).ToList(), true, now);
            return rule.Judge(entry);
        }

        // Revoked and succeeded: a hub's round carries what it signed.
        Assert.Null(Judge(hubSession, revoked, successor));
        // Revoked without a successor (a lost box): refused, as ever.
        Assert.Equal(RejectReasons.DeviceRevoked, Judge(hubSession, revoked));
        // A successor that was itself revoked vouches for nothing.
        Assert.Equal(RejectReasons.DeviceRevoked, Judge(hubSession, revoked, Devices.Revoked(successor, now)));
        // Never from a client.
        Assert.Equal(RejectReasons.NotYourDevice, Judge(staffSession, revoked, successor));
        // And the signature still has to be the old hub's.
        entry["text"] = "ændret undervejs";
        Assert.Equal(RejectReasons.BadSignature, Judge(hubSession, revoked, successor));
    }

    // --- the takeover, end to end -----------------------------------------------------------

    [Fact]
    public async Task A_spare_box_takes_over_from_a_copy_with_a_new_identity_and_the_internet_hub_accepts_the_successor_and_refuses_the_old_box()
    {
        var association = Ulids.New();
        using var internet = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "hub", extra: new Dictionary<string, string> { ["BCENTRAL_PUBLIC_URL"] = InternetUrl });
        var dead = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        var spareData = Path.Combine(Path.GetTempPath(), "bcentral-spare-" + Guid.NewGuid().ToString("N"));
        var staging = Path.Combine(Path.GetTempPath(), "bcentral-set-" + Guid.NewGuid().ToString("N"));
        HubFixture? spare = null;
        try
        {
            var internetAdmin = internet.NewClient();
            await internetAdmin.EnrollWithAdminPassword("laptop at home");
            var laptop = dead.NewClient();
            await laptop.EnrollWithAdminPassword("laptop at the table");
            var ipad = dead.NewClient();
            await ipad.EnrollWithCode(await laptop.Invite(), "Annes iPad");

            // The journal on the box: two devices' notes and two radio-side lines of the hub's own.
            var incident = Ulids.New();
            await laptop.Push(Fixtures.Envelope(laptop.DeviceId!, [Incident(incident, laptop.DeviceId!)], [], [Note(laptop.DeviceId!, 1, incident, "bord 1"), Note(laptop.DeviceId!, 2, incident, "bord 2")]));
            await ipad.Push(Fixtures.Envelope(ipad.DeviceId!, [], [], [Note(ipad.DeviceId!, 1, incident, "ipad 1")]));
            dead.Store.AppendHubEntry(association, HubNote(incident, "boks 1"));
            dead.Store.AppendHubEntry(association, HubNote(incident, "boks 2"));
            var oldHubId = dead.HubId;
            var oldKey = dead.Store.HubKey().Pkcs8PrivateKey;

            // Paired, and one round: the internet hub holds all of it.
            var (code, _) = internet.Services.GetRequiredService<Invitations>().MintPairing(association, "gvf");
            var paired = await laptop.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
            Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
            var peerId = Fields.RequireString(await HubClient.Json(paired), "id");
            dead.SetUplink(true);
            await Wait.Until(() => internet.Store.Summary(association).Devices.Any(d => d.DeviceId == oldHubId && d.MaxSeq == 2), "the first round to reach the internet hub");

            // The copy on the stick is taken here (the hub's share of it: the store and the facts).
            var set = Run("backup-set", staging, "--data", dead.DataDirectory);
            Assert.True(set.Code == 0, set.Err);
            var info = Fields.ParseObject(set.Out);
            // The wire spelling: the hub writes times with milliseconds, whatever it was handed.
            const string backupAt = "2026-12-09T18:15:00.000Z";

            // After the copy the box lives a little longer: a third line, written "tomorrow" and
            // synced; then the uplink goes and a fourth is written that nobody will ever get.
            var afterCopy = Timestamps.Wire(DateTimeOffset.UtcNow.AddDays(1));
            dead.Store.AppendHubEntry(association, HubNote(incident, "boks 3, efter kopien", afterCopy));
            // The scheduler may start a round of its own between the look and the request, and
            // the row says "not syncing" a moment before the scheduler has let go of the round
            // (PeerSyncService.RunRound: Record, then `running.Remove`): both are 409
            // sync_running, the contract's answer while a round runs, and the request is made
            // again a moment later (P5-17: the test asserted 202 at once and lost this race in
            // two of some twenty full runs).
            var asked = HttpStatusCode.Conflict;
            for (var attempt = 0; attempt < 200 && asked == HttpStatusCode.Conflict; attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50));
                }
                await Wait.Until(() => dead.Store.Peer(association, peerId) is { } row && Fields.Boolean(row, "syncing") != true, "the running round to end");
                var answer = await laptop.Post($"/peers/{peerId}/sync-now");
                asked = answer.StatusCode;
                if (asked == HttpStatusCode.Conflict)
                {
                    Assert.Equal(ErrorCodes.SyncRunning, await HubClient.Code(answer));
                }
            }
            Assert.Equal(HttpStatusCode.Accepted, asked);
            await Wait.Until(() => internet.Store.Summary(association).Devices.Any(d => d.DeviceId == oldHubId && d.MaxSeq == 3), "the line written after the copy to reach the internet hub", () => Fields.Serialize(dead.Store.Peer(association, peerId)!));
            dead.SetUplink(false);
            dead.Store.AppendHubEntry(association, HubNote(incident, "boks 4, aldrig synkroniseret", afterCopy));
            var laptopCookie = laptop.Cookie;
            // The box is dead.
            dead.Dispose();

            // The agent's steps on the spare: /data put back, then the identity rotated.
            Directory.CreateDirectory(spareData);
            File.Copy(Path.Combine(staging, StickBackup.StoreFile), Path.Combine(spareData, "bcentral.sqlite"));
            var rotated = Run("takeover", "--backup-at", backupAt, "--name", "gvf", "--data", spareData);
            Assert.True(rotated.Code == 0, rotated.Err);
            var newHubId = Fields.RequireString(Fields.ParseObject(rotated.Out), "hubId");
            Assert.Equal(oldHubId, Fields.String(Fields.ParseObject(rotated.Out), "previousHubId"));
            Assert.NotEqual(oldHubId, newHubId);
            // Run again for the same copy (the agent was interrupted): nothing changes.
            Assert.Equal(newHubId, Fields.String(Fields.ParseObject(Run("takeover", "--backup-at", backupAt, "--name", "gvf", "--data", spareData).Out), "hubId"));
            SqliteConnection.ClearAllPools();

            spare = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf", dataDirectory: spareData) { PeerTarget = internet };
            var onSpare = spare.NewClient();
            Assert.Equal(newHubId, spare.HubId);

            // The same journal: every device's highest number as the copy said.
            var held = spare.Store.Summary(association).Devices.ToDictionary(d => d.DeviceId, d => d.MaxSeq);
            foreach (var node in info["devices"]!.AsArray())
            {
                var device = (JsonObject)node!;
                Assert.Equal(Fields.RequireInteger(device, "maxSeq"), held[Fields.RequireString(device, "deviceId")]);
            }
            Assert.Equal(2, held[oldHubId]);

            // Every client device is recognised at once: the session it held, and its key.
            onSpare.Cookie = laptopCookie;
            var me = await onSpare.Get("/auth/me");
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            Assert.Equal(laptop.DeviceId, Fields.String(await HubClient.Json(me), "deviceId"));
            var ipadAgain = spare.NewClient();
            Assert.Equal(HttpStatusCode.OK, (await ipadAgain.Login(HubFixture.StaffPassword, signWith: ipad.Key, deviceId: ipad.DeviceId)).StatusCode);

            // The hub's identity is new, numbered from 1; the old one is a known device, revoked.
            var first = spare.Store.AppendHubEntry(association, HubNote(incident, "reserven 1"));
            Assert.Equal(newHubId, Fields.String(first, "deviceId"));
            Assert.Equal(1, Fields.Integer(first, "deviceSeq"));
            Assert.True(Devices.IsRevoked(spare.Store.Device(association, oldHubId)!.Device));
            var successorRow = spare.Store.Device(association, newHubId)!.Device;
            Assert.Equal(Devices.EnrolledBy.Takeover, Fields.String((JsonObject)successorRow["enrolledBy"]!, "kind"));
            Assert.Equal(oldHubId, Fields.String((JsonObject)successorRow["enrolledBy"]!, "deviceId"));
            var localAudit = spare.Store.AuditPage(association, null, 50).Single(row => Fields.String(row, "event") == AuditEvents.HubTakenOver);
            Assert.Equal($"taken over by {newHubId} from backup {backupAt}", Fields.String(localAudit, "detail"));

            // The status says it, and that the internet hub does not know yet.
            spare.SetUplink(false);
            var status = await HubClient.Json(await onSpare.Get("/box/status"));
            var block = (JsonObject)status["takeover"]!;
            Assert.Equal(oldHubId, Fields.String(block, "previousHubId"));
            Assert.Equal(backupAt, Fields.String(block, "backupAt"));
            Assert.False(Fields.Boolean(block, "announced"));
            Assert.Null(block["oldBoxSeenAt"]);

            // An uplink: the first round announces the successor with the old box's key, then
            // syncs as the successor.
            spare.SetUplink(true);
            await Wait.Until(() => Takeover.Status(spare.Store, association) is { } now && Fields.Boolean(now, "announced") == true
                && internet.Store.Summary(association).Devices.Any(d => d.DeviceId == newHubId && d.MaxSeq == 1),
                "the succession and the first round of the spare", () => string.Join(" | ", spare.Logs.Lines.Where(line => line.Contains("peer", StringComparison.Ordinal)).TakeLast(6)));

            // On the internet hub: the successor is a hub device, the box's peer row is its, the
            // old device is revoked, and the audit row says who took over from which copy.
            var there = internet.Store.Device(association, newHubId)!.Device;
            Assert.Equal(Roles.Hub, Devices.Role(there));
            Assert.Equal(oldHubId, Fields.String((JsonObject)there["enrolledBy"]!, "deviceId"));
            Assert.True(Devices.IsRevoked(internet.Store.Device(association, oldHubId)!.Device));
            Assert.NotNull(internet.Store.PeerByHubId(association, newHubId));
            Assert.Null(internet.Store.PeerByHubId(association, oldHubId));
            var audit = internet.Store.AuditPage(association, null, 100).Single(row => Fields.String(row, "event") == AuditEvents.HubTakenOver);
            Assert.Equal(oldHubId, Fields.String(audit, "deviceId"));
            Assert.Equal($"taken over by {newHubId} from backup {backupAt}", Fields.String(audit, "detail"));

            // The old box's key is refused there from now on, and its private half is gone from
            // the spare: it has done the one thing it was kept for.
            using (var key = DeviceKeys.FromPkcs8(oldKey))
            using (var http = internet.CreateClient())
            {
                var (cookie, error) = await PeerClient.Login(http, InternetUrl, oldHubId, key, internet.Clock, CancellationToken.None);
                Assert.Null(cookie);
                Assert.Equal(ErrorCodes.DeviceRevoked, error);
            }
            Assert.Null(spare.Store.GetMeta(Takeover.MetaPreviousKey));

            // What the dead box managed to sync after the copy came back from the internet hub —
            // a revoked hub's entry, accepted in the round — and what it never synced is missing:
            // that is what the staff re-enter.
            await Wait.Until(() => spare.Store.Summary(association).Devices.Any(d => d.DeviceId == oldHubId && d.MaxSeq == 3), "the old box's synced line to arrive on the spare");
            Assert.DoesNotContain(spare.Store.AllEntries(association), entry => Fields.String(entry, "text") == "boks 4, aldrig synkroniseret");

            // That line was written after the takeover: the old box was running. The portal warns.
            await Wait.Until(() => spare.Store.GetMeta(Takeover.MetaOldBoxSeenAt) is { Length: > 0 }, "the old box to be noticed");
            var after = (JsonObject)(await HubClient.Json(await onSpare.Get("/box/status")))["takeover"]!;
            Assert.True(Fields.Boolean(after, "announced"));
            Assert.NotNull(Fields.String(after, "oldBoxSeenAt"));

            // Both journals verify: the old hub's lines against its revoked row, the new hub's own.
            foreach (var hub in new[] { spare, internet })
            {
                var report = JournalVerifier.Verify(hub.Store.AllEntries(association), hub.Store.AllDevices(association).Select(row => row.Device));
                Assert.True(report.Ok, string.Join("\n", report.Lines(false)));
            }
        }
        finally
        {
            spare?.Dispose();
            SqliteConnection.ClearAllPools();
            foreach (var directory in new[] { staging, spareData })
            {
                try
                {
                    if (Directory.Exists(directory))
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                }
                catch (IOException)
                {
                    // A pooled handle may still be closing on Windows.
                }
            }
        }
    }
}
