using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Events;
using BCentral.Hub.Http;
using BCentral.Hub.Peers;
using BCentral.Hub.Tests.Radio;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// The peer sync scheduler (P4-12): a box and an internet hub in process, paired, with the agent's
// uplink flag written by the test. Entries created on each side meet on both within a round; the
// round runs at once when the uplink comes up, every 60 s after (the clocks move), on sync-now,
// and never while the uplink is down; a round interrupted after the pull and before the push is
// finished by the next; a box the internet hub has revoked is refused from that moment.
public sealed class PeerSyncTests
{
    private const string InternetUrl = "https://hub.bcentral.dk";

    // Two hubs of one association, the box's peer calls answered by the internet hub's TestServer.
    private sealed class Rig : IAsyncDisposable
    {
        public readonly string Association = Ulids.New();
        public HubFixture Internet { get; }
        public HubFixture Box { get; }
        public HubClient InternetAdmin { get; private set; } = null!;
        public HubClient BoxAdmin { get; private set; } = null!;
        public JsonObject Peer { get; private set; } = null!;
        public string PeerId => Fields.RequireString(Peer, "id");

        public Rig()
        {
            Internet = new HubFixture(HubOptions.RoleInternet, associationId: Association, name: "hub", extra: new Dictionary<string, string> { ["BCENTRAL_PUBLIC_URL"] = InternetUrl });
            Box = new HubFixture(HubOptions.RoleBox, associationId: Association, name: "gvf") { PeerTarget = Internet };
        }

        public async Task Start()
        {
            InternetAdmin = Internet.NewClient();
            await InternetAdmin.EnrollWithAdminPassword("laptop at home");
            BoxAdmin = Box.NewClient();
            await BoxAdmin.EnrollWithAdminPassword("laptop at the table");
        }

        public async Task Pair()
        {
            var (code, _) = Internet.Services.GetRequiredService<Invitations>().MintPairing(Association, "gvf");
            var paired = await BoxAdmin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
            Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
            Peer = await HubClient.Json(paired);
            // The pairing pushed the box's hashes (newer than the internet hub's bootstrap ones),
            // which logged every role out there (P4-11): the admin at home logs in again.
            await InternetAdmin.LoginOrThrow(HubFixture.AdminPassword);
        }

        public JsonObject PeerRow()
        {
            return Box.Store.Peer(Association, PeerId)!;
        }

        public JsonObject? LastAttempt()
        {
            return PeerRow()["lastAttempt"] as JsonObject;
        }

        public string LoginDeviceId => Box.Store.GetMeta(Peering.LoginDeviceKey(PeerId))!;

        public void MoveClocks(TimeSpan by)
        {
            Box.Clock.Offset += by;
            Internet.Clock.Offset += by;
        }

        // A round after the one recorded at `previousAt` is on the peer row and over: the row is
        // written a moment before the service lets go, and a sync-now in between is sync_running.
        private bool RoundEndedAfter(string previousAt)
        {
            return Fields.String(LastAttempt()!, "at") != previousAt && !Box.Services.GetRequiredService<PeerSyncService>().IsRunning(PeerId);
        }

        public Task RoundAfter(string previousAt, string what)
        {
            return Wait.Until(() => RoundEndedAfter(previousAt), what, () => "lastAttempt " + Fields.Serialize(LastAttempt()!));
        }

        // The next scheduled round: the clocks move 61 s. The service sets the next due time just
        // after a round has ended, off the same clock; a move that came before that is part of it
        // and brings no round, so the clocks move again after 5 s without one.
        public async Task ScheduledRoundAfter(string previousAt, string what)
        {
            MoveClocks(TimeSpan.FromSeconds(61));
            var moved = Stopwatch.GetTimestamp();
            await Wait.Until(() =>
            {
                if (RoundEndedAfter(previousAt))
                {
                    return true;
                }
                if (Stopwatch.GetElapsedTime(moved) > TimeSpan.FromSeconds(5))
                {
                    MoveClocks(TimeSpan.FromSeconds(61));
                    moved = Stopwatch.GetTimestamp();
                }
                return false;
            }, what, () => "lastAttempt " + Fields.Serialize(LastAttempt()!));
        }

        public ValueTask DisposeAsync()
        {
            Box.Dispose();
            Internet.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    // --- journal objects --------------------------------------------------------------------

    private static JsonObject Incident(string id, string name, string deviceId, string at)
    {
        return new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["createdAt"] = at,
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = deviceId,
            ["updatedAt"] = at,
            ["createdBy"] = "Thomas",
        };
    }

    private static JsonObject Contact(string id, string label, string deviceId, string at, string? publicKey = null)
    {
        var contact = new JsonObject
        {
            ["id"] = id,
            ["label"] = label,
            ["createdAt"] = at,
            ["createdOnDevice"] = deviceId,
            ["updatedAt"] = at,
        };
        if (publicKey is not null)
        {
            contact["publicKey"] = publicKey;
            contact["origin"] = "issued";
        }
        return contact;
    }

    private static JsonObject Note(string deviceId, long seq, string incidentId, string text, string at)
    {
        return new JsonObject
        {
            ["id"] = Ulids.New(),
            ["deviceId"] = deviceId,
            ["deviceSeq"] = seq,
            ["incidentId"] = incidentId,
            ["timestamp"] = at,
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Anne",
            ["type"] = EntryTypes.Note,
            ["text"] = text,
        };
    }

    private static int Entries(HubFixture hub, string association, string type = EntryTypes.Note)
    {
        return hub.Store.AllEntries(association).Count(e => Fields.String(e, "type") == type);
    }

    [Fact]
    public async Task Entries_created_on_each_side_meet_on_both_as_soon_as_the_uplink_is_up_and_never_while_it_is_down()
    {
        await using var rig = new Rig();
        await rig.Start();

        // At home: an incident, two contacts (one with a radio) and two notes on the internet hub.
        var homeIncident = Ulids.New();
        var hans = Ulids.New();
        await rig.InternetAdmin.Push(Fixtures.Envelope(rig.InternetAdmin.DeviceId!,
            [Incident(homeIncident, "Fra hjemmet", rig.InternetAdmin.DeviceId!, "2026-12-06T09:00:00Z")],
            [Contact(hans, "Hans", rig.InternetAdmin.DeviceId!, "2026-12-06T09:01:00Z", new string('a', 64)), Contact(Ulids.New(), "Anne", rig.InternetAdmin.DeviceId!, "2026-12-06T09:02:00Z")],
            [Note(rig.InternetAdmin.DeviceId!, 1, homeIncident, "hjemme 1", "2026-12-06T09:03:00Z"), Note(rig.InternetAdmin.DeviceId!, 2, homeIncident, "hjemme 2", "2026-12-06T09:04:00Z")]));
        // At the table: an incident and three notes on the box.
        var tableIncident = Ulids.New();
        await rig.BoxAdmin.Push(Fixtures.Envelope(rig.BoxAdmin.DeviceId!,
            [Incident(tableIncident, "Ved bordet", rig.BoxAdmin.DeviceId!, "2026-12-06T10:00:00Z")],
            [],
            [Note(rig.BoxAdmin.DeviceId!, 1, tableIncident, "bord 1", "2026-12-06T10:01:00Z"), Note(rig.BoxAdmin.DeviceId!, 2, tableIncident, "bord 2", "2026-12-06T10:02:00Z"), Note(rig.BoxAdmin.DeviceId!, 3, tableIncident, "bord 3", "2026-12-06T10:03:00Z")]));

        await rig.Pair();
        var pairingAttempt = Fields.RequireString(rig.LastAttempt()!, "at");
        await using var events = await SseReader.Open(rig.BoxAdmin);

        // No status file, then the uplink reported down: not one call leaves the box.
        rig.Box.ResetPeerRequests();
        await Task.Delay(2500);
        Assert.Equal(0, rig.Box.PeerRequests);
        rig.Box.SetUplink(false);
        await Task.Delay(1500);
        Assert.Equal(0, rig.Box.PeerRequests);
        Assert.Null(rig.Box.Store.Incident(rig.Association, homeIncident));
        Assert.Null(rig.Internet.Store.Incident(rig.Association, tableIncident));
        var downNow = await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now");
        Assert.Equal(HttpStatusCode.Conflict, downNow.StatusCode);
        Assert.Equal(ErrorCodes.UplinkDown, await HubClient.Code(downNow));

        // The uplink comes up: a round at once, both ways.
        rig.Box.SetUplink(true);
        await rig.RoundAfter(pairingAttempt, "the first round");
        var first = rig.LastAttempt()!;
        Assert.True(first["ok"]!.GetValue<bool>(), Fields.Serialize(first));
        Assert.NotNull(rig.PeerRow()["lastSuccessAt"]);
        Assert.False(rig.PeerRow()["syncing"]!.GetValue<bool>());

        // The box holds the home incident, the register and the notes; the register came first,
        // so the radio's contact is known before the first entry.
        Assert.NotNull(rig.Box.Store.Incident(rig.Association, homeIncident));
        Assert.Equal(2, rig.Box.Store.AllRegisterEntries(rig.Association).Count);
        Assert.Equal("Hans", Fields.String(rig.Box.Store.RegisterEntry(rig.Association, hans)!, "label"));
        Assert.Equal(5, Entries(rig.Box, rig.Association));
        Assert.NotNull(rig.Box.Store.Device(rig.Association, rig.InternetAdmin.DeviceId!));
        // The internet hub holds the table's incident and notes, and knows the box's devices —
        // the admin laptop and the box's own hub device, so its radio facts would pass.
        Assert.NotNull(rig.Internet.Store.Incident(rig.Association, tableIncident));
        Assert.Equal(5, Entries(rig.Internet, rig.Association));
        Assert.NotNull(rig.Internet.Store.Device(rig.Association, rig.BoxAdmin.DeviceId!));
        Assert.Equal(Roles.Hub, Devices.Role(rig.Internet.Store.Device(rig.Association, rig.Box.HubId)!.Device));
        // The counts: 2 register + 3 devices (the internet hub itself, its admin, and the box's
        // own row as the pairing made it there — the same id, P5-02) + 1 incident + 2 notes
        // pulled; 1 device (the table's laptop; the box's own row is the one the internet hub
        // already holds) + 1 incident + 3 notes pushed.
        Assert.Equal(8, first["pulled"]!.GetValue<int>());
        Assert.Equal(5, first["pushed"]!.GetValue<int>());
        Assert.Null(first["error"]);

        // The round was visible: `peer` events with syncing true and then the outcome.
        var seen = new List<JsonObject>();
        while (!seen.Any(p => !p["syncing"]!.GetValue<bool>() && p["lastAttempt"] is JsonObject a && Fields.String(a, "at") != pairingAttempt))
        {
            var message = await events.Next();
            Assert.NotNull(message);
            if (message!.Event == EventNames.Peer)
            {
                seen.Add((JsonObject)message.Data);
            }
        }
        Assert.Contains(seen, p => p["syncing"]!.GetValue<bool>());
        var listed = await HubClient.JsonArray(await rig.BoxAdmin.Get("/peers"));
        Assert.Equal(Fields.Serialize(rig.PeerRow()), Fields.Serialize(listed.Single()!));

        // Every 60 s and not before: nothing for 1.5 s, then a round once the clocks have moved.
        var firstAt = Fields.RequireString(first, "at");
        await Task.Delay(1500);
        Assert.Equal(firstAt, Fields.RequireString(rig.LastAttempt()!, "at"));
        await rig.ScheduledRoundAfter(firstAt, "the scheduled round");
        var second = rig.LastAttempt()!;
        Assert.True(second["ok"]!.GetValue<bool>(), Fields.Serialize(second));
        Assert.Equal(0, second["pulled"]!.GetValue<int>());
        Assert.Equal(0, second["pushed"]!.GetValue<int>());

        // Sync now: a note written at home reaches the table without waiting for the minute.
        await rig.InternetAdmin.Push(Fixtures.Envelope(rig.InternetAdmin.DeviceId!, [], [], [Note(rig.InternetAdmin.DeviceId!, 3, homeIncident, "hjemme 3", "2026-12-06T09:05:00Z")]));
        var secondAt = Fields.RequireString(second, "at");
        var now = await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now");
        Assert.Equal(HttpStatusCode.Accepted, now.StatusCode);
        Assert.True((await HubClient.Json(now))["syncing"]!.GetValue<bool>());
        await rig.RoundAfter(secondAt, "the requested round");
        Assert.Equal(1, rig.LastAttempt()!["pulled"]!.GetValue<int>());
        Assert.Equal(6, Entries(rig.Box, rig.Association));
        Assert.False(rig.PeerRow()["syncing"]!.GetValue<bool>());

        // While a round is under way a second sync-now is 409 sync_running.
        var gate = new TaskCompletionSource();
        rig.Box.PeerHook = request => request.RequestUri!.AbsolutePath == "/sync/summary" ? gate.Task : Task.CompletedTask;
        var held = await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now");
        Assert.Equal(HttpStatusCode.Accepted, held.StatusCode);
        await Wait.Until(() => rig.Box.Services.GetRequiredService<PeerSyncService>().IsRunning(rig.PeerId), "the round to start");
        var running = await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now");
        Assert.Equal(HttpStatusCode.Conflict, running.StatusCode);
        Assert.Equal(ErrorCodes.SyncRunning, await HubClient.Code(running));
        // P5-24: `syncing` on the row is set and cleared under the lock that decides that 409.
        // With the round held open both say so, at one moment and over HTTP …
        var scheduler = rig.Box.Services.GetRequiredService<PeerSyncService>();
        Assert.Equal((true, true), scheduler.State(rig.PeerId));
        var listedWhileHeld = (await HubClient.JsonArray(await rig.BoxAdmin.Get("/peers"))).Single()!;
        Assert.True(listedWhileHeld["syncing"]!.GetValue<bool>());
        var heldAt = Fields.RequireString(rig.LastAttempt()!, "at");
        // … and from the moment the row says "not syncing" a round is not refused as running:
        // the row is watched from another thread while the round ends, and the first sync-now
        // after it reads false is accepted (it was 409 for a moment before: the row was written
        // first and the round let go of afterwards).
        var never = true;
        using var stop = new CancellationTokenSource();
        var watcher = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var (isRunning, syncing) = scheduler.State(rig.PeerId);
                never &= !(isRunning && !syncing);
            }
        });
        gate.SetResult();
        rig.Box.PeerHook = null;
        await Wait.Until(() => !rig.PeerRow()["syncing"]!.GetValue<bool>(), "the held round to finish");
        var afterIdle = await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now");
        Assert.Equal(HttpStatusCode.Accepted, afterIdle.StatusCode);
        await rig.RoundAfter(heldAt, "the held round and the one asked for after it");
        await Wait.Until(() => scheduler.State(rig.PeerId) == (false, false), "both to say the rounds are over");
        stop.Cancel();
        await watcher;
        Assert.True(never, "a round was running while the row said not syncing");

        // The uplink goes: no call leaves the box, and sync-now says why.
        rig.Box.SetUplink(false);
        await Task.Delay(1200);
        rig.Box.ResetPeerRequests();
        rig.MoveClocks(TimeSpan.FromSeconds(61));
        await Task.Delay(1500);
        Assert.Equal(0, rig.Box.PeerRequests);
        var refused = await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ErrorCodes.UplinkDown, await HubClient.Code(refused));

        // No secret in either hub's log: the hub-role cookie, the hashes.
        foreach (var line in rig.Box.Logs.Lines.Concat(rig.Internet.Logs.Lines))
        {
            Assert.DoesNotContain("__Host-bcentral=", line, StringComparison.Ordinal);
            Assert.DoesNotContain("pbkdf2-sha256$", line, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_round_interrupted_after_the_pull_and_before_the_push_is_finished_by_the_next()
    {
        await using var rig = new Rig();
        await rig.Start();
        var homeIncident = Ulids.New();
        await rig.InternetAdmin.Push(Fixtures.Envelope(rig.InternetAdmin.DeviceId!,
            [Incident(homeIncident, "Fra hjemmet", rig.InternetAdmin.DeviceId!, "2026-12-06T09:00:00Z")],
            [Contact(Ulids.New(), "Hans", rig.InternetAdmin.DeviceId!, "2026-12-06T09:01:00Z", new string('b', 64))],
            [Note(rig.InternetAdmin.DeviceId!, 1, homeIncident, "hjemme 1", "2026-12-06T09:03:00Z")]));
        var tableIncident = Ulids.New();
        await rig.BoxAdmin.Push(Fixtures.Envelope(rig.BoxAdmin.DeviceId!,
            [Incident(tableIncident, "Ved bordet", rig.BoxAdmin.DeviceId!, "2026-12-06T10:00:00Z")],
            [],
            [Note(rig.BoxAdmin.DeviceId!, 1, tableIncident, "bord 1", "2026-12-06T10:01:00Z"), Note(rig.BoxAdmin.DeviceId!, 2, tableIncident, "bord 2", "2026-12-06T10:02:00Z")]));
        await rig.Pair();
        var pairingAttempt = Fields.RequireString(rig.LastAttempt()!, "at");
        var pairingSuccess = Fields.RequireString(rig.PeerRow(), "lastSuccessAt");

        // The line dies at the push of the entries.
        rig.Box.PeerFault = request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/sync/entries" ? new HttpRequestException("the uplink went") : null;
        rig.Box.SetUplink(true);
        await rig.RoundAfter(pairingAttempt, "the interrupted round");
        var cut = rig.LastAttempt()!;
        Assert.False(cut["ok"]!.GetValue<bool>());
        Assert.Equal(ErrorCodes.PeerUnreachable, Fields.String(cut, "error"));
        // No new success: lastSuccessAt is still the pairing's password push.
        Assert.Equal(pairingSuccess, Fields.String(rig.PeerRow(), "lastSuccessAt"));
        // The pull stood: the box holds the home journal; the internet hub lacks the table's.
        Assert.NotNull(rig.Box.Store.Incident(rig.Association, homeIncident));
        Assert.Equal(3, Entries(rig.Box, rig.Association));
        Assert.Null(rig.Internet.Store.Incident(rig.Association, tableIncident));
        Assert.Equal(1, Entries(rig.Internet, rig.Association));
        // The devices went through before the cut.
        Assert.NotNull(rig.Internet.Store.Device(rig.Association, rig.BoxAdmin.DeviceId!));
        Assert.Contains(rig.Box.Store.AuditPage(rig.Association, null, 50), row => Fields.String(row, "event") == AuditEvents.PeerSyncFailed && Fields.String(row, "detail") == "round " + ErrorCodes.PeerUnreachable);

        // The line is back: the next round pushes what is missing and pulls nothing again.
        rig.Box.PeerFault = null;
        var cutAt = Fields.RequireString(cut, "at");
        Assert.Equal(HttpStatusCode.Accepted, (await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now")).StatusCode);
        await rig.RoundAfter(cutAt, "the finishing round");
        var finished = rig.LastAttempt()!;
        Assert.True(finished["ok"]!.GetValue<bool>(), Fields.Serialize(finished));
        Assert.Equal(0, finished["pulled"]!.GetValue<int>());
        // 1 incident + 2 notes; the devices are not pushed twice.
        Assert.Equal(3, finished["pushed"]!.GetValue<int>());
        Assert.NotNull(rig.Internet.Store.Incident(rig.Association, tableIncident));
        Assert.Equal(3, Entries(rig.Internet, rig.Association));
        Assert.NotEqual(pairingSuccess, Fields.String(rig.PeerRow(), "lastSuccessAt"));

        // A third round, with nothing new on either side, moves nothing: both stores are the same.
        var finishedAt = Fields.RequireString(finished, "at");
        Assert.Equal(HttpStatusCode.Accepted, (await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now")).StatusCode);
        await rig.RoundAfter(finishedAt, "the idle round");
        Assert.Equal(0, rig.LastAttempt()!["pulled"]!.GetValue<int>());
        Assert.Equal(0, rig.LastAttempt()!["pushed"]!.GetValue<int>());
        var boxIds = rig.Box.Store.AllEntries(rig.Association).Select(e => Fields.RequireString(e, "id")).OrderBy(id => id, StringComparer.Ordinal);
        var internetIds = rig.Internet.Store.AllEntries(rig.Association).Select(e => Fields.RequireString(e, "id")).OrderBy(id => id, StringComparer.Ordinal);
        Assert.Equal(boxIds, internetIds);
    }

    [Fact]
    public async Task A_box_the_internet_hub_has_revoked_is_refused_from_that_moment_whatever_its_timestamps()
    {
        await using var rig = new Rig();
        await rig.Start();
        var tableIncident = Ulids.New();
        await rig.BoxAdmin.Push(Fixtures.Envelope(rig.BoxAdmin.DeviceId!,
            [Incident(tableIncident, "Ved bordet", rig.BoxAdmin.DeviceId!, "2026-12-06T10:00:00Z")],
            [],
            [Note(rig.BoxAdmin.DeviceId!, 1, tableIncident, "bord 1", "2026-12-06T10:01:00Z")]));
        await rig.Pair();
        var pairingAttempt = Fields.RequireString(rig.LastAttempt()!, "at");
        rig.Box.SetUplink(true);
        await rig.RoundAfter(pairingAttempt, "the first round");
        Assert.True(rig.LastAttempt()!["ok"]!.GetValue<bool>(), Fields.Serialize(rig.LastAttempt()!));
        Assert.Equal(1, Entries(rig.Internet, rig.Association));

        // The box is lost: the internet hub revokes its hub device (DELETE /admin/devices/{id}).
        var revoked = await rig.InternetAdmin.Delete("/admin/devices/" + rig.LoginDeviceId);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        // Whoever has the box keeps writing, with timestamps from before the revocation even.
        await rig.BoxAdmin.Push(Fixtures.Envelope(rig.BoxAdmin.DeviceId!, [], [], [Note(rig.BoxAdmin.DeviceId!, 2, tableIncident, "bord 2, efter tabet", "2026-12-06T10:00:30Z")]));
        var goodAt = Fields.RequireString(rig.LastAttempt()!, "at");
        Assert.Equal(HttpStatusCode.Accepted, (await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now")).StatusCode);
        await rig.RoundAfter(goodAt, "the refused round");
        var refused = rig.LastAttempt()!;
        Assert.False(refused["ok"]!.GetValue<bool>());
        // The session answers 401 device_revoked, the one new login is refused the same way.
        Assert.Equal(ErrorCodes.DeviceRevoked, Fields.String(refused, "error"));
        Assert.Equal(1, Entries(rig.Internet, rig.Association));

        // And it stays so on the next round: the unsynced tail of a lost box is lost by design.
        var refusedAt = Fields.RequireString(refused, "at");
        await rig.ScheduledRoundAfter(refusedAt, "the next refused round");
        Assert.Equal(ErrorCodes.DeviceRevoked, Fields.String(rig.LastAttempt()!, "error"));
        Assert.Equal(1, Entries(rig.Internet, rig.Association));
        Assert.Equal(2, Entries(rig.Box, rig.Association));
    }

    // P5-02 (P4-12's two rows for one key): pairing enrols the box under its own hubId, so the
    // device the box logs in as, the device its entries carry and the device `bcentral box list`
    // shows are one row on both hubs — and revoking it refuses what the box signs, not only its
    // logins.
    [Fact]
    public async Task The_box_is_one_device_row_on_both_hubs_and_box_revoke_refuses_what_it_signs()
    {
        await using var rig = new Rig();
        await rig.Start();
        var tableIncident = Ulids.New();
        await rig.BoxAdmin.Push(Fixtures.Envelope(rig.BoxAdmin.DeviceId!,
            [Incident(tableIncident, "Ved bordet", rig.BoxAdmin.DeviceId!, "2026-12-06T10:00:00Z")],
            [],
            [Note(rig.BoxAdmin.DeviceId!, 1, tableIncident, "bord 1", "2026-12-06T10:01:00Z")]));
        await rig.Pair();
        var pairingAttempt = Fields.RequireString(rig.LastAttempt()!, "at");
        rig.Box.SetUplink(true);
        await rig.RoundAfter(pairingAttempt, "the first round");
        Assert.True(rig.LastAttempt()!["ok"]!.GetValue<bool>(), Fields.Serialize(rig.LastAttempt()!));

        // One key, one row, one id — on the internet hub and on the box, and the same version.
        var boxKey = DeviceKeys.Thumbprint(rig.Box.Store.PublicKey);
        var rows = new List<JsonObject>();
        foreach (var hub in new[] { rig.Internet, rig.Box })
        {
            var row = Assert.Single(hub.Store.AllDevices(rig.Association), d => DeviceKeys.Thumbprint(Devices.PublicKey(d.Device)) == boxKey);
            Assert.Equal(rig.Box.HubId, Fields.String(row.Device, "deviceId"));
            Assert.Equal(Roles.Hub, Devices.Role(row.Device));
            // Two hubs, two hub devices: the internet hub's own and the box's.
            Assert.Equal(2, hub.Store.AllDevices(rig.Association).Count(d => Devices.Role(d.Device) == Roles.Hub));
            rows.Add(row.Device);
        }
        Assert.Equal(Fields.Serialize(rows[0]), Fields.Serialize(rows[1]));
        Assert.Equal(rig.Box.HubId, rig.LoginDeviceId);
        Assert.Equal(rig.Box.HubId, Fields.String(Assert.Single(rig.Internet.Store.Peers(rig.Association)), "hubId"));

        // What the box itself writes (the radio facts) carries that id and passes on the internet hub.
        JsonObject OwnNote(string text)
        {
            return rig.Box.Store.AppendHubEntry(rig.Association, new JsonObject
            {
                ["incidentId"] = tableIncident,
                ["timestamp"] = Timestamps.Wire(rig.Box.Clock.Now),
                ["clockTrust"] = ClockTrusts.Unknown,
                ["operator"] = "hub",
                ["type"] = EntryTypes.Note,
                ["text"] = text,
            });
        }

        var before = OwnNote("boksens egen, før tabet");
        Assert.Equal(rig.Box.HubId, Fields.String(before, "deviceId"));
        var firstAt = Fields.RequireString(rig.LastAttempt()!, "at");
        Assert.Equal(HttpStatusCode.Accepted, (await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now")).StatusCode);
        await rig.RoundAfter(firstAt, "the round with the box's own entry");
        Assert.True(rig.LastAttempt()!["ok"]!.GetValue<bool>(), Fields.Serialize(rig.LastAttempt()!));
        Assert.NotNull(rig.Internet.Store.Entry(rig.Association, Fields.RequireString(before, "id")));

        // `bcentral box list` shows that row, and `bcentral box revoke` revokes it.
        var listed = new StringWriter();
        Assert.Equal(0, Cli.Run(["box", "list", "--data", rig.Internet.DataDirectory, "--contract", Fixtures.ContractDirectory], listed, new StringWriter(), new StringReader("")));
        Assert.Contains($"box      gvf              {rig.Box.HubId}", listed.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, Cli.Run(["box", "revoke", "gvf", "--data", rig.Internet.DataDirectory, "--contract", Fixtures.ContractDirectory], new StringWriter(), new StringWriter(), new StringReader("")));
        Assert.True(Devices.IsRevoked(rig.Internet.Store.Device(rig.Association, rig.Box.HubId)!.Device));

        // The lost box keeps writing; its round is refused from that moment.
        var after = OwnNote("boksens egen, efter tabet");
        var goodAt = Fields.RequireString(rig.LastAttempt()!, "at");
        Assert.Equal(HttpStatusCode.Accepted, (await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now")).StatusCode);
        await rig.RoundAfter(goodAt, "the refused round");
        Assert.Equal(ErrorCodes.DeviceRevoked, Fields.String(rig.LastAttempt()!, "error"));
        Assert.Null(rig.Internet.Store.Entry(rig.Association, Fields.RequireString(after, "id")));

        // And by any other road: another paired hub that relays the lost box's entry — signed
        // with the box's own key, a signature that verifies — is told device_revoked for it.
        // (With P4-12's two rows the revoked one was the login device, and this entry, carried
        // by the other row, went in.)
        var relayCode = rig.Internet.Services.GetRequiredService<Invitations>().MintPairing(rig.Association, "second").Code;
        var relay = rig.Internet.NewClient();
        await relay.EnrollWithCode(relayCode, "second");
        await relay.LoginOrThrow();
        var relayed = await relay.Push(Fixtures.Envelope(relay.DeviceId!, [], [], [Fields.Clone(after)]));
        var rejected = (JsonObject)Assert.Single(relayed["rejected"]!.AsArray())!;
        Assert.Equal(RejectReasons.DeviceRevoked, Fields.String(rejected, "reason"));
        Assert.Equal(0, relayed["accepted"]!.GetValue<long>());
        Assert.Null(rig.Internet.Store.Entry(rig.Association, Fields.RequireString(after, "id")));
    }

    // P5-02: the association data goes both ways in a round. A password changed at home reaches
    // the table (P4-12 pushed the box's hashes and never took the internet hub's), and the
    // signature rule cannot be off on one hub of the association and on on the other.
    [Fact]
    public async Task A_password_changed_on_the_internet_hub_and_the_signature_rule_reach_the_box_in_a_round()
    {
        await using var rig = new Rig();
        await rig.Start();
        await rig.Pair();
        var pairingAttempt = Fields.RequireString(rig.LastAttempt()!, "at");
        rig.Box.SetUplink(true);
        await rig.RoundAfter(pairingAttempt, "the first round");
        Assert.True(rig.LastAttempt()!["ok"]!.GetValue<bool>(), Fields.Serialize(rig.LastAttempt()!));
        var staff = rig.Box.NewClient();
        await staff.EnrollWithCode(await rig.BoxAdmin.Invite(), "a laptop at the table");
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/sync/summary")).StatusCode);

        // At home the admin changes the staff password; the clocks have moved on since pairing.
        rig.MoveClocks(TimeSpan.FromSeconds(2));
        var changed = await rig.InternetAdmin.Post("/admin/password", new JsonObject { ["role"] = Roles.Staff, ["newPassword"] = "hjemme-kaffe-lygte-9" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        var atHome = rig.Internet.Store.Association(rig.Association)!;
        Assert.NotEqual(atHome.StaffPasswordHash, rig.Box.Store.Association(rig.Association)!.StaffPasswordHash);

        var firstAt = Fields.RequireString(rig.LastAttempt()!, "at");
        Assert.Equal(HttpStatusCode.Accepted, (await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now")).StatusCode);
        await rig.RoundAfter(firstAt, "the round after the change at home");
        Assert.True(rig.LastAttempt()!["ok"]!.GetValue<bool>(), Fields.Serialize(rig.LastAttempt()!));
        var atTable = rig.Box.Store.Association(rig.Association)!;
        Assert.Equal(atHome.StaffPasswordHash, atTable.StaffPasswordHash);
        Assert.Equal(atHome.AdminPasswordHash, atTable.AdminPasswordHash);
        Assert.Equal(atHome.UpdatedAt, atTable.UpdatedAt);
        // The staff role is logged out at the table, the admin is not, and the new password logs in.
        Assert.Equal(HttpStatusCode.Unauthorized, (await staff.Get("/sync/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rig.BoxAdmin.Get("/sync/summary")).StatusCode);
        Assert.Equal(ErrorCodes.BadPassword, await HubClient.Code(await staff.Login(HubFixture.StaffPassword)));
        Assert.Equal(HttpStatusCode.OK, (await staff.Login("hjemme-kaffe-lygte-9")).StatusCode);
        Assert.Contains(rig.Box.Store.AuditPage(rig.Association, null, 50), row => Fields.String(row, "event") == AuditEvents.PasswordChanged && Fields.String(row, "role") == Roles.Staff && Fields.String(row, "detail") == "synced from peer " + rig.Internet.HubId);

        // The signature rule turned off on the box by its operator is the association's newest
        // version: the next round carries it to the internet hub.
        rig.MoveClocks(TimeSpan.FromSeconds(2));
        rig.Box.Store.SetRequireSignatures(rig.Association, false, rig.Box.Clock.Now);
        var secondAt = Fields.RequireString(rig.LastAttempt()!, "at");
        Assert.Equal(HttpStatusCode.Accepted, (await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now")).StatusCode);
        await rig.RoundAfter(secondAt, "the round with the rule off");
        Assert.False(rig.Internet.Store.Association(rig.Association)!.RequireSignatures);
        // Turned on again at home: back to the box with the round after.
        rig.MoveClocks(TimeSpan.FromSeconds(2));
        rig.Internet.Store.SetRequireSignatures(rig.Association, true, rig.Internet.Clock.Now);
        var thirdAt = Fields.RequireString(rig.LastAttempt()!, "at");
        Assert.Equal(HttpStatusCode.Accepted, (await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now")).StatusCode);
        await rig.RoundAfter(thirdAt, "the round with the rule on again");
        Assert.True(rig.Box.Store.Association(rig.Association)!.RequireSignatures);
        // No hash in either hub's log.
        foreach (var line in rig.Box.Logs.Lines.Concat(rig.Internet.Logs.Lines))
        {
            Assert.DoesNotContain("pbkdf2-sha256$", line, StringComparison.Ordinal);
        }
    }

    // P5-04: a tail the peer refuses for good (a device it has revoked) was offered again every
    // minute, for ever. The box now keeps a "refused up to" mark per (peer, device): the tail is
    // offered once, not again while the peer's device table stands, once more when that table
    // changes — and removing the peer sweeps every mark and watermark it left in `meta`.
    [Fact]
    public async Task A_tail_the_peer_refuses_for_good_is_offered_once_and_removing_the_peer_sweeps_its_marks()
    {
        await using var rig = new Rig();
        await rig.Start();
        var tableIncident = Ulids.New();
        await rig.BoxAdmin.Push(Fixtures.Envelope(rig.BoxAdmin.DeviceId!,
            [Incident(tableIncident, "Ved bordet", rig.BoxAdmin.DeviceId!, "2026-12-06T10:00:00Z")],
            [],
            [Note(rig.BoxAdmin.DeviceId!, 1, tableIncident, "bord 1", "2026-12-06T10:01:00Z")]));
        var tablet = rig.Box.NewClient();
        await tablet.EnrollWithCode(await rig.BoxAdmin.Invite(), "a tablet at the table");
        await tablet.Push(Fixtures.Envelope(tablet.DeviceId!, [], [], [Note(tablet.DeviceId!, 1, tableIncident, "tablet 1", "2026-12-06T10:02:00Z")]));
        await rig.Pair();
        var offers = 0;
        rig.Box.PeerHook = request =>
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/sync/entries")
            {
                Interlocked.Increment(ref offers);
            }
            return Task.CompletedTask;
        };

        async Task<JsonObject> Round(string what)
        {
            var previous = Fields.RequireString(rig.LastAttempt()!, "at");
            Volatile.Write(ref offers, 0);
            Assert.Equal(HttpStatusCode.Accepted, (await rig.BoxAdmin.Post($"/peers/{rig.PeerId}/sync-now")).StatusCode);
            await rig.RoundAfter(previous, what);
            var attempt = rig.LastAttempt()!;
            Assert.True(attempt["ok"]!.GetValue<bool>(), Fields.Serialize(attempt));
            return attempt;
        }

        var pairingAttempt = Fields.RequireString(rig.LastAttempt()!, "at");
        rig.Box.SetUplink(true);
        await rig.RoundAfter(pairingAttempt, "the first round");
        Assert.True(rig.LastAttempt()!["ok"]!.GetValue<bool>(), Fields.Serialize(rig.LastAttempt()!));
        Assert.Equal(2, Entries(rig.Internet, rig.Association));

        // At home the tablet is revoked; at the table it writes two more notes before the box
        // has heard.
        rig.MoveClocks(TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.OK, (await rig.InternetAdmin.Delete("/admin/devices/" + tablet.DeviceId)).StatusCode);
        await tablet.Push(Fixtures.Envelope(tablet.DeviceId!, [], [], [Note(tablet.DeviceId!, 2, tableIncident, "tablet 2", "2026-12-06T10:03:00Z"), Note(tablet.DeviceId!, 3, tableIncident, "tablet 3", "2026-12-06T10:04:00Z")]));
        Assert.Equal(4, Entries(rig.Box, rig.Association));

        // The round offers the tail, the internet hub refuses it, and the box marks it.
        var refusedKey = PeerRound.MetaKey(rig.PeerId, "refused." + tablet.DeviceId);
        Assert.Null(rig.Box.Store.GetMeta(refusedKey));
        var refused = await Round("the round with the refused tail");
        Assert.Equal(1, Volatile.Read(ref offers));
        Assert.Equal(0, refused["pushed"]!.GetValue<int>());
        Assert.Equal(2, Entries(rig.Internet, rig.Association));
        var mark = rig.Box.Store.GetMeta(refusedKey);
        Assert.NotNull(mark);
        Assert.StartsWith("3|", mark, StringComparison.Ordinal);
        Assert.Contains(rig.Box.Logs.Lines, line => line.Contains($"its refusals of device {tablet.DeviceId} stand up to deviceSeq 3", StringComparison.Ordinal));
        Assert.Equal(2, rig.Box.Logs.Lines.Count(line => line.Contains("refused entry", StringComparison.Ordinal) && line.Contains(RejectReasons.DeviceRevoked, StringComparison.Ordinal)));

        // The next rounds offer nothing: not one envelope leaves the box, not one line is logged.
        await Round("the first quiet round");
        Assert.Equal(0, Volatile.Read(ref offers));
        await Round("the second quiet round");
        Assert.Equal(0, Volatile.Read(ref offers));
        Assert.Equal(mark, rig.Box.Store.GetMeta(refusedKey));
        Assert.Equal(2, rig.Box.Logs.Lines.Count(line => line.Contains("refused entry", StringComparison.Ordinal) && line.Contains(RejectReasons.DeviceRevoked, StringComparison.Ordinal)));

        // What the box's other devices write still goes through, past the marked tail.
        await rig.BoxAdmin.Push(Fixtures.Envelope(rig.BoxAdmin.DeviceId!, [], [], [Note(rig.BoxAdmin.DeviceId!, 2, tableIncident, "bord 2", "2026-12-06T10:05:00Z")]));
        var passing = await Round("the round with a passing note");
        Assert.Equal(1, Volatile.Read(ref offers));
        Assert.Equal(1, passing["pushed"]!.GetValue<int>());
        Assert.Equal(3, Entries(rig.Internet, rig.Association));

        // The internet hub's device table changes (a device enrols at home): its word may have
        // changed with it, so the tail is offered once more — refused again, marked again — and
        // then left alone.
        rig.MoveClocks(TimeSpan.FromSeconds(2));
        var atHome = rig.Internet.NewClient();
        await atHome.EnrollWithCode(await rig.InternetAdmin.Invite(), "a phone at home");
        await Round("the round after the device table changed");
        Assert.Equal(1, Volatile.Read(ref offers));
        var again = rig.Box.Store.GetMeta(refusedKey);
        Assert.NotNull(again);
        Assert.StartsWith("3|", again, StringComparison.Ordinal);
        Assert.NotEqual(mark, again);
        await Round("the quiet round after");
        Assert.Equal(0, Volatile.Read(ref offers));
        Assert.Equal(3, Entries(rig.Internet, rig.Association));
        Assert.Equal(5, Entries(rig.Box, rig.Association));

        // DELETE /peers/{id}: the row goes, and with it everything the peer left in `meta` — the
        // login device, the watermarks, the marks.
        var peerId = rig.PeerId;
        Assert.NotNull(rig.Box.Store.GetMeta(Peering.LoginDeviceKey(peerId)));
        Assert.NotNull(rig.Box.Store.GetMeta(PeerRound.MetaKey(peerId, "seq." + rig.BoxAdmin.DeviceId)));
        Assert.NotNull(rig.Box.Store.GetMeta(PeerRound.MetaKey(peerId, "since.devices")));
        Assert.Equal(HttpStatusCode.NoContent, (await rig.BoxAdmin.Delete("/peers/" + peerId)).StatusCode);
        Assert.Null(rig.Box.Store.Peer(rig.Association, peerId));
        Assert.Null(rig.Box.Store.GetMeta(Peering.LoginDeviceKey(peerId)));
        Assert.Null(rig.Box.Store.GetMeta(refusedKey));
        Assert.Null(rig.Box.Store.GetMeta(PeerRound.MetaKey(peerId, "since.devices")));
        // Nothing under the peer's prefix is left to delete.
        Assert.Equal(0, rig.Box.Store.DeleteMetaUnder(PeerRound.MetaPrefix(peerId)));
        rig.Box.ResetPeerRequests();
        rig.MoveClocks(TimeSpan.FromSeconds(61));
        await Task.Delay(1500);
        Assert.Equal(0, rig.Box.PeerRequests);
    }

    [Fact]
    public async Task The_internet_hub_initiates_no_round_and_says_so_on_sync_now()
    {
        await using var rig = new Rig();
        await rig.Start();
        await rig.Pair();
        var peers = await HubClient.JsonArray(await rig.InternetAdmin.Get("/peers"));
        var box = (JsonObject)Assert.Single(peers)!;
        var answer = await rig.InternetAdmin.Post($"/peers/{Fields.RequireString(box, "id")}/sync-now");
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Equal(ErrorCodes.NotInitiator, await HubClient.Code(answer));
        // Only an admin may ask, here as on a box.
        var staff = rig.Internet.NewClient();
        await staff.EnrollWithCode(await rig.InternetAdmin.Invite());
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.Post($"/peers/{Fields.RequireString(box, "id")}/sync-now")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.InternetAdmin.Post($"/peers/{Ulids.New()}/sync-now")).StatusCode);
        Assert.Contains(rig.Internet.Logs.Lines, line => line.Contains("initiates no round", StringComparison.Ordinal));
    }
}
