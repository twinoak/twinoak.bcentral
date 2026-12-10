using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Box;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Derive;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Events;
using BCentral.Hub.FakeCompanion;
using BCentral.Hub.Http;
using BCentral.Hub.Tests.Radio;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Http;

// A box hub with its radio pointed at the fake companion over TCP, an admin device, an open
// incident and a register: Hans and Peter with radios the fake knows, Grethe without one.
internal sealed class RadioRig : IAsyncDisposable
{
    public const string GretheKeyless = "no radio";

    private RadioRig(FakeCompanionServer fake, HubFixture hub)
    {
        Fake = fake;
        Hub = hub;
    }

    public FakeCompanionServer Fake { get; }
    public CompanionScript Script => Fake.Script;
    public HubFixture Hub { get; }
    public HubClient Admin { get; private set; } = null!;
    public string IncidentId { get; } = Ulids.New();
    public string Hans { get; } = Ulids.New();
    public string Peter { get; } = Ulids.New();
    public string Grethe { get; } = Ulids.New();

    // For the test whose subject is the window running out; the fake sends no receipt there.
    public static readonly IReadOnlyDictionary<string, string> TightAckWindow = new Dictionary<string, string>
    {
        [RadioOptions.AckMinSecondsVariable] = "0.3",
        [RadioOptions.AckMaxSecondsVariable] = "0.5",
    };

    public RadioService Radio => Hub.Services.GetRequiredService<RadioService>();
    public RadioSupervisor Supervisor => Hub.Services.GetRequiredService<RadioSupervisor>();
    public string Tenant => Hub.HomeAssociationId;

    // `configure` shapes the fake before it listens; `settings` override the radio's settings
    // (ack window 60 s, gap 0.1 s, 3 attempts by default); `seed` writes into the store before the
    // hub starts (the restored-queue test). The window is as wide as a wait (P4-22): whether a
    // message is delivered is what the fake does, never how fast the runner is. Only a test of the
    // window's expiry passes TightAckWindow, and such a test never turns the receipts on.
    public static async Task<RadioRig> StartAsync(Action<CompanionScript>? configure = null, IReadOnlyDictionary<string, string>? settings = null, bool register = true, bool waitForConnect = true, Action<SqliteStore, string>? seed = null)
    {
        var script = new CompanionScript { Name = "Fake", AckDelay = TimeSpan.FromMilliseconds(50), Time = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        script.AddContact(HansKey, "Hans");
        script.AddContact(PeterKey, "Peter");
        configure?.Invoke(script);
        var fake = new FakeCompanionServer(script);
        fake.Start();
        var extra = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RadioOptions.RadioVariable] = $"tcp:127.0.0.1:{fake.Port}",
            [RadioOptions.AckMinSecondsVariable] = "60",
            [RadioOptions.AckMaxSecondsVariable] = "60",
            [RadioOptions.GapSecondsVariable] = "0.1",
        };
        foreach (var pair in settings ?? new Dictionary<string, string>())
        {
            extra[pair.Key] = pair.Value;
        }
        var hub = new HubFixture(HubOptions.RoleBox, extra: extra);
        var rig = new RadioRig(fake, hub);
        if (seed is not null)
        {
            // Before the host starts: the same file the hub opens, the home association minted
            // here and read by the hub on its first start.
            var store = SqliteStore.OpenInDirectory(hub.DataDirectory, Fixtures.Validator);
            seed(store, store.HomeAssociationId(null));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        rig.Admin = hub.NewClient();
        await rig.Admin.EnrollWithAdminPassword();
        if (register)
        {
            await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [rig.Incident()], [RegisterEntry(rig.Hans, "Hans", HansKey), RegisterEntry(rig.Peter, "Peter", PeterKey), RegisterEntry(rig.Grethe, "Grethe", null)], []));
        }
        if (waitForConnect)
        {
            await rig.WaitForConnectAsync();
        }
        return rig;
    }

    public async Task WaitForConnectAsync()
    {
        await Wait.Until(() => Supervisor.State.IsConnected, "the radio to connect", SeenRadio);
    }

    public JsonObject Incident(bool drill = false, string? id = null)
    {
        var incident = new JsonObject
        {
            ["id"] = id ?? IncidentId,
            ["name"] = "Strømsvigt",
            ["createdAt"] = "2026-12-05T10:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = Admin.DeviceId,
            ["updatedAt"] = "2026-12-05T10:00:00Z",
            ["createdBy"] = "Thomas",
        };
        if (drill)
        {
            incident["drill"] = true;
        }
        return incident;
    }

    public static JsonObject RegisterEntry(string id, string label, string? publicKey)
    {
        var entry = new JsonObject
        {
            ["id"] = id,
            ["label"] = label,
            ["createdAt"] = "2026-12-05T10:00:00Z",
            ["createdOnDevice"] = Fixtures.Device,
            ["updatedAt"] = "2026-12-05T10:00:00Z",
        };
        if (publicKey is not null)
        {
            entry["publicKey"] = publicKey;
            entry["origin"] = "issued";
        }
        return entry;
    }

    // A key for the n-th generated radio: one byte repeated 32 times.
    public static string Key(int n)
    {
        return string.Concat(Enumerable.Repeat(n.ToString("x2", CultureInfo.InvariantCulture), 32));
    }

    public Task<HttpResponseMessage> Send(string counterpartyId, string text, string operatorName = "Thomas", string? incidentId = null, string? refersTo = null)
    {
        var body = new JsonObject
        {
            ["incidentId"] = incidentId ?? IncidentId,
            ["counterpartyId"] = counterpartyId,
            ["text"] = text,
            ["operator"] = operatorName,
        };
        if (refersTo is not null)
        {
            body["refersTo"] = refersTo;
        }
        return Admin.Post("/radio/send", body);
    }

    public async Task<JsonObject> SendOrThrow(string counterpartyId, string text, string operatorName = "Thomas")
    {
        var response = await Send(counterpartyId, text, operatorName);
        var body = await HubClient.Json(response);
        if (response.StatusCode != HttpStatusCode.Created)
        {
            throw new InvalidOperationException($"send answered {(int)response.StatusCode}: {Fields.Serialize(body)}");
        }
        return body;
    }

    public Task<HttpResponseMessage> Action(string route, string messageId, string operatorName = "Thomas", string? text = null)
    {
        var body = new JsonObject { ["messageId"] = messageId, ["operator"] = operatorName };
        if (text is not null)
        {
            body["text"] = text;
        }
        return Admin.Post(route, body);
    }

    public async Task<JsonObject> State()
    {
        return await HubClient.Json(await Admin.Get("/radio/state"));
    }

    // The status changes referring to a message, oldest first.
    public IReadOnlyList<Entry> Chain(string messageId)
    {
        return StatusChain.SortedOldestFirst(Entry.From(Hub.Store.EntriesReferringTo(Tenant, messageId)).Where(e => e.Type == EntryTypes.StatusChange));
    }

    public string? Status(string messageId)
    {
        var message = Hub.Store.Entry(Tenant, messageId);
        return message is null ? null : StatusChain.StatusOf(Entry.From(Hub.Store.EntriesReferringTo(Tenant, messageId)), Entry.From(message));
    }

    // The message has reached `status` and the queue has let go of it: the status is written a
    // moment before the transmission returns, and a retry in between would be already_queued.
    public Task WaitForStatus(string messageId, string status)
    {
        return Wait.Until(() => Status(messageId) == status && !Radio.Queue.Holds(messageId), $"{messageId} to be {status}", () => Seen(messageId));
    }

    // The receipt of the message on the air, sent by the test: with AckDelay null and the wide
    // window a message stays on the air until this.
    public async Task Acknowledge(string messageId)
    {
        await Wait.Until(() => Status(messageId) == Statuses.Sent, $"{messageId} to be sent", () => Seen(messageId));
        Fake.PushFrame(AckFrame(FirstAck + (uint)(Script.Sends.Count - 1), Script.RoundTripMs));
        await WaitForStatus(messageId, Statuses.Delivered);
    }

    // The radio has the message's payload (sending, or waiting for the receipt); a wait that
    // times out says what the message, the queue and the hub's log looked like.
    public Task WaitForOnTheAir(string messageId)
    {
        return Wait.Until(() => Radio.Outbox.IsTransmitting(messageId), $"{messageId} to be on the air", () => Seen(messageId));
    }

    // Nothing waiting, nothing on the air.
    public Task WaitForIdle()
    {
        return Wait.Until(() => Radio.Queue.Snapshot.Phase == QueuePhase.Idle, "the queue to be idle", SeenRadio);
    }

    // What a failed wait reports: the message's status and chain, then the radio's.
    private string Seen(string messageId)
    {
        var chain = Chain(messageId).Select(c => c.Text is null ? c.NewStatus : $"{c.NewStatus} ({c.Text})");
        return $"status {Status(messageId) ?? "none"}, chain [{string.Join(", ", chain)}]; {SeenRadio()}";
    }

    private string SeenRadio()
    {
        var queue = Radio.Queue.Snapshot;
        var errors = string.Join(", ", queue.Errors.Select(e => $"{e.Key}: {e.Value}"));
        // The hub's own complaints too (P5-04): a wait that times out because a background service
        // died says so here, not only "idle with one waiting".
        var complaints = Hub.Logs.Lines
            .Where(line => line.StartsWith("Warning ", StringComparison.Ordinal) || line.StartsWith("Error ", StringComparison.Ordinal) || line.StartsWith("Critical ", StringComparison.Ordinal))
            .TakeLast(8)
            .Select(line => line.Length > 600 ? line[..600] + "…" : line);
        return $"radio {Supervisor.State.Connection}, queue {queue.Phase} with {queue.Waiting.Count} waiting, errors [{errors}], {Script.Sends.Count} send(s) at the fake; hub log (warnings and worse): [{string.Join(" | ", complaints)}]";
    }

    public IReadOnlyList<Entry> HubEntries()
    {
        return StatusChain.SortedOldestFirst(Entry.From(Hub.Store.AllEntries(Tenant)).Where(e => e.DeviceId == Hub.HubId));
    }

    public async ValueTask DisposeAsync()
    {
        Hub.Dispose();
        await Fake.StopAsync();
    }
}

// The hub as the single writer of radio facts, against the fake companion: the task's tests and
// the contract's /radio/* answers.
public sealed class RadioTests
{
    [Fact]
    public async Task A_send_is_sent_then_delivered_and_every_fact_reaches_the_stream()
    {
        await using var rig = await RadioRig.StartAsync();
        await using var stream = await SseReader.Open(rig.Admin);

        var message = await rig.SendOrThrow(rig.Hans, "Meld status for Nørregade");
        Assert.Equal(EntryTypes.MessageOut, Fields.String(message, "type"));
        Assert.Equal(Transports.Mesh, Fields.String(message, "transport"));
        Assert.Equal("Meld status for Nørregade", Fields.String(message, "text"));
        Assert.Equal("Thomas", Fields.String(message, "operator"));
        Assert.Equal(rig.Hub.HubId, Fields.String(message, "deviceId"));
        Assert.Equal(rig.Hans, Fields.String(message, "counterpartyId"));
        Assert.Equal(ClockTrusts.Unknown, Fields.String(message, "clockTrust"));
        Assert.Null(message["batchId"]);
        var id = Fields.RequireString(message, "id");

        await rig.WaitForStatus(id, Statuses.Delivered);
        var chain = rig.Chain(id);
        Assert.Equal([Statuses.Sent, Statuses.Delivered], chain.Select(c => c.NewStatus));
        Assert.Null(chain[0].Text);
        Assert.Equal("round trip 800 ms", chain[1].Text);
        Assert.All(chain, c => Assert.Equal("Thomas", c.Operator));
        Assert.All(chain, c => Assert.Equal(rig.Hub.HubId, c.DeviceId));
        Assert.Equal([1L, 2L, 3L], rig.HubEntries().Select(e => e.DeviceSeq));

        // The fake got the text as typed to Hans's key prefix, attempt 0.
        var sent = Assert.Single(rig.Script.Sends);
        Assert.Equal("Meld status for Nørregade", sent.Text);
        Assert.Equal(HansKey[..12], sent.KeyPrefix);
        Assert.Equal(0, sent.Attempt);

        // The stream: the three entries in order, with radio events in between.
        var entries = new List<JsonObject>();
        while (entries.Count < 3)
        {
            var next = await stream.Next();
            Assert.NotNull(next);
            if (next!.Event == EventNames.Entry)
            {
                entries.Add((JsonObject)next.Data);
            }
            else
            {
                Assert.Equal(EventNames.Radio, next.Event);
                Assert.True(next.Data["connected"]!.GetValue<bool>());
            }
        }
        Assert.Equal([EntryTypes.MessageOut, EntryTypes.StatusChange, EntryTypes.StatusChange], entries.Select(e => Fields.String(e, "type")));
        Assert.Equal([null, Statuses.Sent, Statuses.Delivered], entries.Select(e => Fields.String(e, "newStatus")));

        // And /sync/since serves the hub's own run.
        var since = await HubClient.Json(await rig.Admin.Get($"/sync/since?device={rig.Hub.HubId}&seq=0"));
        Assert.Equal(3, since["entries"]!.AsArray().Count);
    }

    [Fact]
    public async Task No_receipt_three_times_is_given_up_with_one_timestamp_and_attempts_0_1_2()
    {
        // The window is what is under test here: tight, and no receipt ever comes.
        await using var rig = await RadioRig.StartAsync(script => script.AckDelay = null, RadioRig.TightAckWindow);
        var message = await rig.SendOrThrow(rig.Hans, "Meld status");
        var id = Fields.RequireString(message, "id");
        await rig.WaitForStatus(id, Statuses.GivenUp);
        await rig.WaitForIdle();

        var chain = rig.Chain(id);
        Assert.Equal([Statuses.Sent, Statuses.Sent, Statuses.Sent, Statuses.GivenUp], chain.Select(c => c.NewStatus));
        Assert.Equal([null, "attempt 2/3", "attempt 3/3", "no receipt after 3 attempts"], chain.Select(c => c.Text));
        var sends = rig.Script.Sends;
        Assert.Equal(3, sends.Count);
        Assert.Equal([0, 1, 2], sends.Select(s => (int)s.Attempt));
        Assert.Single(sends.Select(s => s.Timestamp).Distinct());
        Assert.Equal(rig.Radio.Outbox.LastTimestamp, sends[0].Timestamp);
        var state = await rig.State();
        Assert.Equal("idle", Fields.String((JsonObject)state["queue"]!, "phase"));
        Assert.Null(state["queue"]!["active"]);

        // Retry: the same message, a new run of three with a later timestamp.
        var retry = await rig.Action("/radio/retry", id);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        await Wait.Until(() => rig.Chain(id).Count == 8, "the second run to be given up");
        Assert.Equal([Statuses.Sent, Statuses.Sent, Statuses.Sent, Statuses.GivenUp], rig.Chain(id).Skip(4).Select(c => c.NewStatus));
        var again = rig.Script.Sends.Skip(3).ToList();
        Assert.Equal([0, 1, 2], again.Select(s => (int)s.Attempt));
        Assert.True(Assert.Single(again.Select(s => s.Timestamp).Distinct()) > sends[0].Timestamp);
    }

    // The companion goes away with the message on the air: given up by name; the retry on the new
    // link is delivered. (The retry's receipt needs the wide window, so it is not tested above.)
    [Fact]
    public async Task A_given_up_message_is_delivered_by_a_retry_with_a_later_timestamp()
    {
        await using var rig = await RadioRig.StartAsync(script => script.AckDelay = null);
        var id = Fields.RequireString(await rig.SendOrThrow(rig.Hans, "Meld status"), "id");
        await Wait.Until(() => rig.Status(id) == Statuses.Sent, "the message on the air");
        rig.Fake.DropConnections();
        await rig.WaitForStatus(id, Statuses.GivenUp);
        Assert.StartsWith("send failed: ", rig.Chain(id)[^1].Text, StringComparison.Ordinal);

        // A second connection accepted: the old link is gone from the supervisor's state too.
        await Wait.Until(() => rig.Fake.Accepted == 2, "the reconnect");
        await rig.WaitForConnectAsync();
        rig.Script.AckDelay = TimeSpan.FromMilliseconds(50);
        var retry = await rig.Action("/radio/retry", id);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        await rig.WaitForStatus(id, Statuses.Delivered);
        Assert.Equal([Statuses.Sent, Statuses.GivenUp, Statuses.Sent, Statuses.Delivered], rig.Chain(id).Select(c => c.NewStatus));
        var sends = rig.Script.Sends;
        Assert.Equal(2, sends.Count);
        Assert.Equal(0, sends[1].Attempt);
        Assert.True(sends[1].Timestamp > sends[0].Timestamp);
    }

    [Fact]
    public async Task An_incoming_text_is_one_message_in_and_nothing_else_changes()
    {
        await using var rig = await RadioRig.StartAsync();
        await using var stream = await SseReader.Open(rig.Admin);
        var before = rig.Hub.Store.AllEntries(rig.Tenant).Count;
        var timestamp = rig.Script.Time + 5;
        rig.Fake.Receive(HansKey, "Nr 4 tørt nu", timestamp, snr: 3.5);

        await Wait.Until(() => rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count == 1, "the message_in");
        var incoming = Entry.From(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Single());
        Assert.Equal("Nr 4 tørt nu", incoming.Text);
        Assert.Equal(rig.Hans, incoming.CounterpartyId);
        Assert.Equal(Transports.Mesh, incoming.Transport);
        Assert.Equal(Compose.HubOperator, incoming.Operator);
        Assert.Equal(rig.IncidentId, incoming.IncidentId);
        Assert.Equal(rig.Hub.HubId, incoming.DeviceId);
        Assert.Equal(Compose.DedupeKey(HansKey, timestamp, "Nr 4 tørt nu"), incoming.DedupeKey);
        Assert.Null(incoming.RefersTo);
        // Nothing else: one entry more, no status change, the register as it was.
        await Wait.Until(() => rig.Script.QueuedMessages == 0 && rig.Script.Syncs >= 2, "the drain to finish");
        Assert.Equal(before + 1, rig.Hub.Store.AllEntries(rig.Tenant).Count);
        Assert.Empty(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.StatusChange));
        Assert.Equal(3, rig.Hub.Store.AllRegisterEntries(rig.Tenant).Count);

        SseReader.Message? entryEvent = null;
        while (entryEvent is null)
        {
            var next = await stream.Next();
            Assert.NotNull(next);
            if (next!.Event == EventNames.Entry)
            {
                entryEvent = next;
            }
        }
        Assert.Equal(incoming.Id, Fields.String((JsonObject)entryEvent.Data, "id"));
    }

    // P5-27: a second open operation arrives from a device that was apart — taken as it is,
    // nothing refused. The radio's incoming records stay with the one that has been open the
    // longest (not the newest, as before); once that one is closed they go to the other.
    [Fact]
    public async Task With_two_operations_open_an_incoming_text_is_filed_under_the_one_open_the_longest()
    {
        await using var rig = await RadioRig.StartAsync();
        var second = rig.Incident(id: Ulids.New());
        second["createdAt"] = "2026-12-05T10:30:00Z";
        second["updatedAt"] = "2026-12-05T10:30:00Z";
        var secondId = Fields.RequireString(second, "id");
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [second], [], []));
        Assert.Equal([rig.IncidentId, secondId], rig.Radio.Journal.OpenOperations().Select(open => open.Id));

        rig.Fake.Receive(HansKey, "Nr 4 tørt nu", rig.Script.Time + 5);
        await Wait.Until(() => rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count == 1, "the first message_in");
        Assert.Equal(rig.IncidentId, Entry.From(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Single()).IncidentId);

        var close = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["incidentId"] = rig.IncidentId,
            ["deviceId"] = rig.Admin.DeviceId,
            ["deviceSeq"] = 1,
            ["timestamp"] = "2026-12-05T11:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.StatusChange,
            ["refersTo"] = rig.IncidentId,
            ["newStatus"] = Statuses.Closed,
        };
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [], [], [close]));
        Assert.Equal([secondId], rig.Radio.Journal.OpenOperations().Select(open => open.Id));

        rig.Fake.Receive(PeterKey, "Pumpen kører", rig.Script.Time + 9);
        await Wait.Until(() => rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count == 2, "the second message_in");
        var later = Entry.From(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn)).Single(entry => entry.Text == "Pumpen kører");
        Assert.Equal(secondId, later.IncidentId);
    }

    // P4-14: with two points open and Hans assigned to one, a message from Hans is tagged with
    // that point; released, the next one is untagged; a send while standing in the other point
    // carries that one.
    [Fact]
    public async Task An_incoming_from_an_assigned_radio_is_tagged_with_its_point_and_untagged_after_release()
    {
        await using var rig = await RadioRig.StartAsync();
        var seq = 0;
        JsonObject Own(string type, string at, Action<JsonObject> shape)
        {
            var entry = new JsonObject
            {
                ["id"] = Ulids.New(),
                ["incidentId"] = rig.IncidentId,
                ["deviceId"] = rig.Admin.DeviceId,
                ["deviceSeq"] = ++seq,
                ["timestamp"] = at,
                ["clockTrust"] = ClockTrusts.Manual,
                ["operator"] = "Thomas",
                ["type"] = type,
            };
            shape(entry);
            return entry;
        }
        var noteA = Own(EntryTypes.Note, "2026-12-05T10:01:00Z", e => e["text"] = "Vand i kælderen nr 4");
        var pointA = Own(EntryTypes.Point, "2026-12-05T10:02:00Z", e =>
        {
            e["refersTo"] = noteA["id"]!.GetValue<string>();
            e["text"] = "Vand i kælderen nr 4";
        });
        var noteB = Own(EntryTypes.Note, "2026-12-05T10:03:00Z", e => e["text"] = "Træ over Søndergade");
        var pointB = Own(EntryTypes.Point, "2026-12-05T10:04:00Z", e =>
        {
            e["refersTo"] = noteB["id"]!.GetValue<string>();
            e["text"] = "Træ over Søndergade";
        });
        var assigned = Own(EntryTypes.Assignment, "2026-12-05T10:05:00Z", e =>
        {
            e["refersTo"] = pointA["id"]!.GetValue<string>();
            e["counterpartyId"] = rig.Hans;
            e["assigned"] = true;
        });
        var pushed = await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [], [], [noteA, pointA, noteB, pointB, assigned]));
        Assert.Equal(5, pushed["accepted"]!.GetValue<long>());
        var pointAId = pointA["id"]!.GetValue<string>();
        var pointBId = pointB["id"]!.GetValue<string>();
        Assert.Equal([pointAId], rig.Radio.Journal.AssignmentsOf(rig.Hans, DateTimeOffset.UtcNow));
        Assert.Empty(rig.Radio.Journal.AssignmentsOf(rig.Peter, DateTimeOffset.UtcNow));

        // Hans speaks: tagged with point A, by the hub, at arrival.
        rig.Fake.Receive(HansKey, "Pumpen kører", rig.Script.Time + 10);
        await Wait.Until(() => rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count == 1, "the first message_in");
        var first = Entry.From(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Single());
        Assert.Equal([pointAId], first.PointIds);
        Assert.Equal(rig.Hub.HubId, first.DeviceId);

        // Peter, assigned to nothing, is untagged.
        rig.Fake.Receive(PeterKey, "Alt vel", rig.Script.Time + 11);
        await Wait.Until(() => rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count == 2, "Peter's message_in");
        var peters = Entry.From(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn)).Single(e => e.CounterpartyId == rig.Peter);
        Assert.Empty(peters.PointIds);
        Assert.Null(peters.Json["pointIds"]);

        // A send while standing in point B carries it (the client's choice, the hub's write).
        var sent = await rig.Admin.Post("/radio/send", new JsonObject
        {
            ["incidentId"] = rig.IncidentId,
            ["counterpartyId"] = rig.Peter,
            ["text"] = "Meld status for Søndergade",
            ["operator"] = "Thomas",
            ["pointIds"] = new JsonArray(pointBId),
        });
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        Assert.Equal([pointBId], Entry.From(await HubClient.Json(sent)).PointIds);

        // Released: the next message from Hans is untagged.
        var released = Own(EntryTypes.Assignment, "2026-12-05T10:06:00Z", e =>
        {
            e["refersTo"] = pointAId;
            e["counterpartyId"] = rig.Hans;
            e["assigned"] = false;
        });
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [], [], [released]));
        Assert.Empty(rig.Radio.Journal.AssignmentsOf(rig.Hans, DateTimeOffset.UtcNow));
        rig.Fake.Receive(HansKey, "Er på vej hjem", rig.Script.Time + 12);
        await Wait.Until(() => rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count == 3, "the third message_in");
        var after = Entry.From(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn)).Single(e => e.Text == "Er på vej hjem");
        Assert.Empty(after.PointIds);
        Assert.Null(after.Json["pointIds"]);
        // The first one keeps its tag: a tag is set at creation and never changed.
        Assert.Equal([pointAId], Entry.From(rig.Hub.Store.Entry(rig.Tenant, first.Id)!).PointIds);
    }

    [Fact]
    public async Task The_same_incoming_delivered_twice_is_one_entry()
    {
        await using var rig = await RadioRig.StartAsync();
        var timestamp = rig.Script.Time + 7;
        rig.Fake.Receive(HansKey, "Alle ok", timestamp);
        rig.Fake.Receive(HansKey, "Alle ok", timestamp);
        await Wait.Until(() => rig.Script.QueuedMessages == 0 && rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count >= 1, "the drain");
        await Wait.Until(() => rig.Script.Syncs >= 3, "the companion's queue to be empty");
        Assert.Single(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn));

        // A redelivery later is a duplicate too; a different text is a message of its own.
        rig.Fake.Receive(HansKey, "Alle ok", timestamp);
        rig.Fake.Receive(HansKey, "Alle ok igen", timestamp);
        await Wait.Until(() => rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count == 2, "the second text");
        await Wait.Until(() => rig.Script.QueuedMessages == 0, "the drain");
        Assert.Equal(2, rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count);
        Assert.True(rig.Hub.Store.HubDeviceSeq() == 2);
    }

    // P5-02: nobody typed an incoming text into a form, and the journal's pattern refuses
    // control characters — the hub stores U+FFFD in their place (text-protocol.md), keeps the
    // line ends, and the dedupeKey is over the text as received, so a redelivery is still one.
    [Fact]
    public async Task An_incoming_text_with_control_characters_is_stored_without_them_and_still_deduplicated()
    {
        await using var rig = await RadioRig.StartAsync();
        var timestamp = rig.Script.Time + 9;
        const string Received = "Vand\u0007 i\u001b[31m kælder\nnr 4\u007f";
        rig.Fake.Receive(HansKey, Received, timestamp);
        rig.Fake.Receive(HansKey, Received, timestamp);
        await Wait.Until(() => rig.Script.QueuedMessages == 0 && rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count >= 1, "the drain");
        await Wait.Until(() => rig.Script.Syncs >= 3, "the companion's queue to be empty");
        var stored = Assert.Single(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn));
        var incoming = Entry.From(stored);
        Assert.Equal("Vand� i�[31m kælder\nnr 4�", incoming.Text);
        Assert.Equal(Compose.DedupeKey(HansKey, timestamp, Received), incoming.DedupeKey);
        // What is stored is what the journal's schema takes: it syncs to every client.
        Assert.Null(rig.Hub.Services.GetRequiredService<OpenApiContract>().Check("journal:journalEntry", stored));
    }

    // P5-02: a send's pointIds name points of the message's own incident, or the send is
    // refused with the pointer — on /radio/send and /radio/send-all alike, nothing created.
    [Fact]
    public async Task A_send_tagged_with_something_that_is_not_a_point_of_its_incident_is_invalid_body()
    {
        await using var rig = await RadioRig.StartAsync();
        var otherIncident = Ulids.New();
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [rig.Incident(id: otherIncident)], [], []));
        var seq = 0;
        JsonObject Own(string incidentId, string type, string? refersTo)
        {
            var entry = new JsonObject
            {
                ["id"] = Ulids.New(),
                ["incidentId"] = incidentId,
                ["deviceId"] = rig.Admin.DeviceId,
                ["deviceSeq"] = ++seq,
                ["timestamp"] = "2026-12-05T10:01:00Z",
                ["clockTrust"] = ClockTrusts.Manual,
                ["operator"] = "Thomas",
                ["type"] = type,
                ["text"] = "Vand i kælderen nr 4",
            };
            if (refersTo is not null)
            {
                entry["refersTo"] = refersTo;
            }
            return entry;
        }

        var note = Own(rig.IncidentId, EntryTypes.Note, null);
        var point = Own(rig.IncidentId, EntryTypes.Point, Fields.RequireString(note, "id"));
        var otherNote = Own(otherIncident, EntryTypes.Note, null);
        var otherPoint = Own(otherIncident, EntryTypes.Point, Fields.RequireString(otherNote, "id"));
        var pushed = await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [], [], [note, point, otherNote, otherPoint]));
        Assert.Equal(4, pushed["accepted"]!.GetValue<long>());
        var pointId = Fields.RequireString(point, "id");
        var before = rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageOut).Count;

        var wrong = new (string What, JsonArray PointIds)[]
        {
            ("a note", new JsonArray(Fields.RequireString(note, "id"))),
            ("another incident's point", new JsonArray(Fields.RequireString(otherPoint, "id"))),
            ("an id nobody holds", new JsonArray(Ulids.New())),
            ("a point and a stranger", new JsonArray(pointId, Ulids.New())),
        };
        foreach (var (what, pointIds) in wrong)
        {
            var one = await rig.Admin.Post("/radio/send", new JsonObject { ["incidentId"] = rig.IncidentId, ["counterpartyId"] = rig.Hans, ["text"] = "Meld status", ["operator"] = "Thomas", ["pointIds"] = pointIds.DeepClone() });
            Assert.True(one.StatusCode == HttpStatusCode.BadRequest, what);
            var error = await HubClient.Json(one);
            Assert.Equal(ErrorCodes.InvalidBody, Fields.String(error, "code"));
            Assert.Equal("/pointIds", Fields.String((JsonObject)error["details"]!, "pointer"));
            var all = await rig.Admin.Post("/radio/send-all", new JsonObject { ["incidentId"] = rig.IncidentId, ["counterpartyIds"] = new JsonArray(rig.Hans, rig.Peter), ["text"] = "Meld status", ["operator"] = "Thomas", ["pointIds"] = pointIds.DeepClone() });
            Assert.True(all.StatusCode == HttpStatusCode.BadRequest, what);
            Assert.Equal("/pointIds", Fields.String((JsonObject)(await HubClient.Json(all))["details"]!, "pointer"));
        }
        Assert.Equal(before, rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageOut).Count);

        // The incident's own point passes on both routes.
        var tagged = await rig.Admin.Post("/radio/send", new JsonObject { ["incidentId"] = rig.IncidentId, ["counterpartyId"] = rig.Hans, ["text"] = "Meld status", ["operator"] = "Thomas", ["pointIds"] = new JsonArray(pointId) });
        Assert.Equal(HttpStatusCode.Created, tagged.StatusCode);
        var toAll = await rig.Admin.Post("/radio/send-all", new JsonObject { ["incidentId"] = rig.IncidentId, ["counterpartyIds"] = new JsonArray(rig.Hans, rig.Peter), ["text"] = "Meld status", ["operator"] = "Thomas", ["pointIds"] = new JsonArray(pointId) });
        Assert.Equal(HttpStatusCode.Created, toAll.StatusCode);
        Assert.Equal(before + 3, rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageOut).Count);
        await rig.WaitForIdle();
    }

    [Fact]
    public async Task An_unknown_sender_gets_a_register_entry_and_a_register_event()
    {
        await using var rig = await RadioRig.StartAsync();
        rig.Script.AddContact(StaffKey, "Stab 2");
        await using var stream = await SseReader.Open(rig.Admin);
        rig.Fake.Receive(StaffKey, "Hvem er I?", rig.Script.Time + 1);
        await Wait.Until(() => rig.Hub.Store.RegisterEntriesByPublicKey(rig.Tenant, StaffKey).Count == 1, "the register entry");
        var created = rig.Hub.Store.RegisterEntriesByPublicKey(rig.Tenant, StaffKey).Single();
        Assert.Equal("unknown 0123456789ab", Fields.String(created, "label"));
        Assert.Equal("private", Fields.String(created, "origin"));
        Assert.Equal(rig.Hub.HubId, Fields.String(created, "createdOnDevice"));
        await Wait.Until(() => rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count == 1, "the message_in");
        Assert.Equal(Fields.String(created, "id"), Entry.From(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Single()).CounterpartyId);

        var events = new List<string>();
        while (!events.Contains(EventNames.Register) || !events.Contains(EventNames.Entry))
        {
            var next = await stream.Next();
            Assert.NotNull(next);
            events.Add(next!.Event);
        }
        Assert.True(events.IndexOf(EventNames.Register) < events.IndexOf(EventNames.Entry));

        // A second message from the same radio uses the entry; no second one is made.
        rig.Fake.Receive(StaffKey, "Stab 2 her", rig.Script.Time + 2);
        await Wait.Until(() => rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn).Count == 2, "the second message_in");
        Assert.Single(rig.Hub.Store.RegisterEntriesByPublicKey(rig.Tenant, StaffKey));
    }

    [Fact]
    public async Task Two_concurrent_sends_to_one_recipient_are_two_messages_in_acceptance_order()
    {
        await using var rig = await RadioRig.StartAsync();
        var first = rig.Send(rig.Hans, "Første", "Anne");
        var second = rig.Send(rig.Hans, "Anden", "Peter");
        var a = await HubClient.Json(await first);
        var b = await HubClient.Json(await second);
        Assert.NotEqual(Fields.String(a, "id"), Fields.String(b, "id"));
        var seqA = Fields.RequireInteger(a, "deviceSeq");
        var seqB = Fields.RequireInteger(b, "deviceSeq");
        // One writer: two distinct deviceSeq values in the order the hub took the requests (the
        // first run's `sent` may sit between them when the second request arrived after it).
        Assert.NotEqual(seqA, seqB);
        var earlier = seqA < seqB ? a : b;
        var later = seqA < seqB ? b : a;

        await rig.WaitForStatus(Fields.RequireString(later, "id"), Statuses.Delivered);
        await rig.WaitForStatus(Fields.RequireString(earlier, "id"), Statuses.Delivered);
        // Hans received both, the lower deviceSeq first, each once.
        Assert.Equal([Fields.String(earlier, "text"), Fields.String(later, "text")], rig.Script.Sends.Select(s => s.Text));
        Assert.Equal(2, rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageOut).Count);
        // The operator of each run is the one who asked.
        Assert.All(rig.Chain(Fields.RequireString(a, "id")), c => Assert.Equal("Anne", c.Operator));
        Assert.All(rig.Chain(Fields.RequireString(b, "id")), c => Assert.Equal("Peter", c.Operator));
    }

    [Fact]
    public async Task Send_all_of_25_is_25_messages_with_one_batchId_spaced_by_the_gap()
    {
        await using var rig = await RadioRig.StartAsync(register: false);
        var radios = Enumerable.Range(1, 25).Select(n => (Id: Ulids.New(), Key: RadioRig.Key(0x40 + n))).ToList();
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [rig.Incident()], radios.Select(r => RadioRig.RegisterEntry(r.Id, $"Radio {r.Key[..2]}", r.Key)), []));
        await Wait.Until(() => rig.Radio.Contacts.Loaded is { Known: 25 }, "the 25 radios on the companion");

        var response = await rig.Admin.Post("/radio/send-all", new JsonObject
        {
            ["incidentId"] = rig.IncidentId,
            ["counterpartyIds"] = new JsonArray(radios.Select(r => (JsonNode)r.Id).ToArray()),
            ["text"] = "Meld status",
            ["operator"] = "Thomas",
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await HubClient.Json(response);
        var batchId = Fields.RequireString(body, "batchId");
        var messages = body["messages"]!.AsArray().Select(m => (JsonObject)m!).ToList();
        Assert.Equal(25, messages.Count);
        Assert.All(messages, m => Assert.Equal(batchId, Fields.String(m, "batchId")));
        Assert.Equal(radios.Select(r => r.Id), messages.Select(m => Fields.String(m, "counterpartyId")));
        Assert.Equal(Enumerable.Range(1, 25).Select(n => (long)n), messages.Select(m => Fields.RequireInteger(m, "deviceSeq")));

        var state = await rig.State();
        var queue = (JsonObject)state["queue"]!;
        var batch = (JsonObject)Assert.Single(queue["batches"]!.AsArray())!;
        Assert.Equal(batchId, Fields.String(batch, "id"));
        Assert.Equal(25, batch["messageIds"]!.AsArray().Count);
        Assert.False(batch["restored"]!.GetValue<bool>());

        var last = Fields.RequireString(messages[^1], "id");
        await rig.WaitForStatus(last, Statuses.Delivered);
        Assert.All(messages, m => Assert.Equal(Statuses.Delivered, rig.Status(Fields.RequireString(m, "id"))));
        Assert.Equal(25, rig.Script.Sends.Count);
        Assert.Equal(radios.Select(r => r.Key[..12]), rig.Script.Sends.Select(s => s.KeyPrefix));

        // Spaced: each transmission's `sent` at least the gap after the previous one ended
        // (the previous `delivered`).
        var sentAt = messages.Select(m => rig.Chain(Fields.RequireString(m, "id")).First(c => c.NewStatus == Statuses.Sent).Timestamp).ToList();
        var deliveredAt = messages.Select(m => rig.Chain(Fields.RequireString(m, "id")).First(c => c.NewStatus == Statuses.Delivered).Timestamp).ToList();
        for (var i = 1; i < 25; i++)
        {
            Assert.True(sentAt[i] - deliveredAt[i - 1] >= TimeSpan.FromMilliseconds(90), $"message {i} went out {(sentAt[i] - deliveredAt[i - 1]).TotalMilliseconds} ms after the previous one");
        }
        await rig.WaitForIdle();
        Assert.Equal("idle", Fields.String((JsonObject)(await rig.State())["queue"]!, "phase"));
    }

    [Fact]
    public async Task Disconnect_mid_queue_pauses_and_reconnect_resumes()
    {
        // The gap outlasts any runner; it ends when the test moves the hub's clock.
        await using var rig = await RadioRig.StartAsync(settings: new Dictionary<string, string> { [RadioOptions.GapSecondsVariable] = "300" });
        var response = await rig.Admin.Post("/radio/send-all", new JsonObject
        {
            ["incidentId"] = rig.IncidentId,
            ["counterpartyIds"] = new JsonArray(rig.Hans, rig.Peter),
            ["text"] = "Meld status",
            ["operator"] = "Thomas",
        });
        var messages = (await HubClient.Json(response))["messages"]!.AsArray().Select(m => Fields.RequireString((JsonObject)m!, "id")).ToList();
        await rig.WaitForStatus(messages[0], Statuses.Delivered);
        // In the gap before the second: the companion goes away, and is no companion until the
        // test says so (the supervisor keeps trying).
        await Wait.Until(() => rig.Radio.Queue.Snapshot.Phase == QueuePhase.Gap, "the gap");
        Assert.Equal("gap", Fields.String((JsonObject)(await rig.State())["queue"]!, "phase"));
        rig.Script.Broken = true;
        rig.Fake.DropConnections();
        await Wait.Until(() => !rig.Supervisor.State.IsConnected, "the link to be lost");
        // The gap runs out: the clock moves, and the sleeping loop is woken to read it.
        rig.Hub.Clock.Offset += TimeSpan.FromSeconds(301);
        rig.Radio.Queue.Resume();
        await Wait.Until(() => rig.Radio.Queue.Snapshot.Phase == QueuePhase.Paused, "the queue to pause");
        var paused = await rig.State();
        Assert.False(paused["connected"]!.GetValue<bool>());
        Assert.Equal("paused", Fields.String((JsonObject)paused["queue"]!, "phase"));
        Assert.Equal([messages[1]], paused["queue"]!["waiting"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(Statuses.Pending, rig.Status(messages[1]));
        Assert.Single(rig.Script.Sends);

        // The supervisor reconnects (2 s backoff, 5 s after a refused attempt); the queue goes on.
        rig.Script.Broken = false;
        await rig.WaitForConnectAsync();
        await rig.WaitForStatus(messages[1], Statuses.Delivered);
        Assert.Equal(2, rig.Script.Sends.Count);
        Assert.True(rig.Fake.Accepted >= 2);
    }

    [Fact]
    public async Task A_send_while_disconnected_waits_in_the_paused_queue_and_goes_out_on_connect()
    {
        await using var rig = await RadioRig.StartAsync(waitForConnect: false, configure: script => script.Broken = true);
        // The fake is not a companion yet: the supervisor keeps trying, nothing is connected.
        await Wait.Until(() => rig.Fake.Accepted >= 1, "a connect attempt");
        var message = await rig.SendOrThrow(rig.Hans, "Meld status");
        var id = Fields.RequireString(message, "id");
        await Wait.Until(() => rig.Radio.Queue.Snapshot.Phase == QueuePhase.Paused, "the queue to pause");
        Assert.Equal(Statuses.Pending, rig.Status(id));
        Assert.Empty(rig.Script.Sends);

        rig.Script.Broken = false;
        await rig.WaitForConnectAsync();
        await rig.WaitForStatus(id, Statuses.Delivered);
        Assert.Single(rig.Script.Sends);
    }

    [Fact]
    public async Task Cancel_works_while_waiting_and_is_refused_while_transmitting()
    {
        // No receipt by itself and the wide window: A is on the air until the test acknowledges it.
        await using var rig = await RadioRig.StartAsync(script => script.AckDelay = null);
        var a = Fields.RequireString(await rig.SendOrThrow(rig.Hans, "A"), "id");
        var b = Fields.RequireString(await rig.SendOrThrow(rig.Peter, "B"), "id");
        await rig.WaitForOnTheAir(a);

        var cancelB = await rig.Action("/radio/cancel", b);
        Assert.Equal(HttpStatusCode.OK, cancelB.StatusCode);
        var queue = await HubClient.Json(cancelB);
        Assert.Empty(queue["waiting"]!.AsArray());
        Assert.Equal(a, Fields.String(queue, "sending"));
        Assert.Equal("sending", Fields.String(queue, "phase"));
        Assert.Equal(a, Fields.String((JsonObject)queue["active"]!, "messageId"));

        var cancelA = await rig.Action("/radio/cancel", a);
        Assert.Equal(HttpStatusCode.Conflict, cancelA.StatusCode);
        Assert.Equal(RadioErrorCodes.Transmitting, await HubClient.Code(cancelA));

        var again = await rig.Action("/radio/cancel", b);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(RadioErrorCodes.NotQueued, await HubClient.Code(again));

        await rig.Acknowledge(a);
        await rig.WaitForIdle();
        // B was never transmitted and nothing was written about it.
        Assert.Equal(Statuses.Pending, rig.Status(b));
        Assert.Empty(rig.Chain(b));
        Assert.All(rig.Script.Sends, s => Assert.Equal("A", s.Text));

        // A retry of B queues it again; a second retry while it is held is already_queued. C is
        // put on the air first and stays there until the test acknowledges it, so B is held behind
        // it for as long as the two calls take (P5-04: with an idle queue the gap of 0.1 s was all
        // that kept B waiting, and a second retry that came later found it `sent`: wrong_status).
        var c = Fields.RequireString(await rig.SendOrThrow(rig.Hans, "C"), "id");
        await rig.WaitForOnTheAir(c);
        var retry = await rig.Action("/radio/retry", b);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var twice = await rig.Action("/radio/retry", b);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Equal(RadioErrorCodes.AlreadyQueued, await HubClient.Code(twice));
        await rig.Acknowledge(c);
        await rig.Acknowledge(b);
    }

    [Fact]
    public async Task Give_up_by_hand_takes_the_message_out_of_the_queue_and_writes_the_reason()
    {
        // No receipt by itself and the wide window: A is on the air until the test acknowledges it.
        await using var rig = await RadioRig.StartAsync(script => script.AckDelay = null);
        var a = Fields.RequireString(await rig.SendOrThrow(rig.Hans, "A"), "id");
        var b = Fields.RequireString(await rig.SendOrThrow(rig.Peter, "B"), "id");
        await rig.WaitForOnTheAir(a);

        // Transmitting: refused, nothing written.
        var onAir = await rig.Action("/radio/give-up", a, "Anne", "Sent by courier");
        Assert.Equal(HttpStatusCode.Conflict, onAir.StatusCode);
        Assert.Equal(RadioErrorCodes.Transmitting, await HubClient.Code(onAir));

        // Waiting: out of the queue, given up with the operator's reason, by the hub.
        var gaveUp = await rig.Action("/radio/give-up", b, "Anne", "Sent by courier");
        Assert.Equal(HttpStatusCode.Created, gaveUp.StatusCode);
        var written = await HubClient.Json(gaveUp);
        Assert.Equal(EntryTypes.StatusChange, Fields.String(written, "type"));
        Assert.Equal(Statuses.GivenUp, Fields.String(written, "newStatus"));
        Assert.Equal(b, Fields.String(written, "refersTo"));
        Assert.Equal("Sent by courier", Fields.String(written, "text"));
        Assert.Equal("Anne", Fields.String(written, "operator"));
        Assert.Equal(rig.Hub.HubId, Fields.String(written, "deviceId"));
        Assert.False(rig.Radio.Queue.Holds(b));

        await rig.Acknowledge(a);
        await rig.WaitForIdle();
        Assert.All(rig.Script.Sends, s => Assert.Equal("A", s.Text));
        Assert.Equal(Statuses.GivenUp, rig.Status(b));

        // A reason is required; delivered is final; a record by hand has no chain.
        var noReason = await rig.Admin.Post("/radio/give-up", new JsonObject { ["messageId"] = b, ["operator"] = "Anne", ["text"] = "  " });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        rig.Script.AckDelay = TimeSpan.FromMilliseconds(50);
        var c = Fields.RequireString(await rig.SendOrThrow(rig.Hans, "C"), "id");
        await rig.WaitForStatus(c, Statuses.Delivered);
        var final = await rig.Action("/radio/give-up", c, "Anne", "too late");
        Assert.Equal(HttpStatusCode.Conflict, final.StatusCode);
        Assert.Equal(RadioErrorCodes.DeliveredIsFinal, await HubClient.Code(final));
        var courier = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["incidentId"] = rig.IncidentId,
            ["deviceId"] = rig.Admin.DeviceId,
            ["deviceSeq"] = 1,
            ["timestamp"] = "2026-12-05T10:30:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.MessageOut,
            ["transport"] = Transports.Courier,
            ["counterpartyId"] = rig.Grethe,
            ["text"] = "Pumpe på vej",
        };
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [], [], [courier]));
        var record = await rig.Action("/radio/give-up", Fields.RequireString(courier, "id"), "Anne", "no");
        Assert.Equal(HttpStatusCode.Conflict, record.StatusCode);
        Assert.Equal(RadioErrorCodes.WrongStatus, await HubClient.Code(record));
        var unknown = await rig.Action("/radio/give-up", Ulids.New(), "Anne", "no");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task The_companion_s_table_follows_the_register_up_to_its_capacity()
    {
        await using var rig = await RadioRig.StartAsync(script =>
        {
            script.ClearContacts();
            script.MaxContacts = 100;
        }, register: false);
        var radios = Enumerable.Range(1, 120).Select(n => (Id: Fixtures.Id(n), Key: RadioRig.Key(n))).ToList();
        await using var stream = await SseReader.Open(rig.Admin);
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [rig.Incident()], radios.Select(r => RadioRig.RegisterEntry(r.Id, $"Radio {r.Key[..2]}", r.Key)), []));

        await Wait.Until(() => rig.Radio.Contacts.Loaded is { Known: 100, Registered: 120, Max: 100 }, "the table to be filled by the policy");
        var state = await rig.State();
        var contacts = (JsonObject)state["contacts"]!;
        Assert.Equal(100, contacts["known"]!.GetValue<int>());
        Assert.Equal(120, contacts["registered"]!.GetValue<int>());
        Assert.Equal(100, contacts["max"]!.GetValue<int>());
        Assert.Equal(100, rig.Script.Contacts.Count);
        // assigned-first with nothing assigned or heard: register order, the first 100.
        Assert.Equal(radios.Take(100).Select(r => r.Key), rig.Script.Contacts.Select(c => c.PublicKey));
        Assert.Equal(radios.Take(100).Select(r => $"Radio {r.Key[..2]}"), rig.Script.Contacts.Select(c => c.Name));

        // /radio/contacts reads the companion's table with the register entry bound to each.
        var list = await HubClient.JsonArray(await rig.Admin.Get("/radio/contacts"));
        Assert.Equal(100, list.Count);
        Assert.Equal(radios[0].Id, Fields.String((JsonObject)list[0]!, "registerEntryId"));

        // A send to a loaded radio goes; a send to one that could not be loaded fails by name.
        var ok = await rig.Send(radios[0].Id, "Meld status");
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        var refused = await rig.Send(radios[119].Id, "Meld status");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var error = await HubClient.Json(refused);
        Assert.Equal(RadioErrorCodes.ContactNotLoadable, Fields.String(error, "code"));
        Assert.Equal(radios[119].Id, Fields.String((JsonObject)error["details"]!, "counterpartyId"));
        Assert.Single(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageOut));

        // The `radio` event said so too.
        JsonObject? seen = null;
        while (seen is null)
        {
            var next = await stream.Next();
            Assert.NotNull(next);
            if (next!.Event == EventNames.Radio && next.Data["contacts"] is JsonObject c && c["known"]!.GetValue<int>() == 100)
            {
                seen = (JsonObject)next.Data;
            }
        }
        Assert.Equal(120, seen["contacts"]!["registered"]!.GetValue<int>());
    }

    [Fact]
    public async Task Assigned_radios_are_loaded_first_when_the_table_is_small()
    {
        await using var rig = await RadioRig.StartAsync(script =>
        {
            script.ClearContacts();
            script.MaxContacts = 2;
        }, register: false);
        var radios = Enumerable.Range(1, 4).Select(n => (Id: Fixtures.Id(n), Key: RadioRig.Key(0x60 + n))).ToList();
        var note = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["incidentId"] = rig.IncidentId,
            ["deviceId"] = rig.Admin.DeviceId,
            ["deviceSeq"] = 1,
            ["timestamp"] = "2026-12-05T10:01:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.Note,
            ["text"] = "Pumpe til nr 4",
        };
        var point = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["incidentId"] = rig.IncidentId,
            ["deviceId"] = rig.Admin.DeviceId,
            ["deviceSeq"] = 2,
            ["timestamp"] = "2026-12-05T10:02:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.Point,
            ["refersTo"] = note["id"]!.GetValue<string>(),
            ["text"] = "Pumpe til nr 4",
        };
        var assignment = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["incidentId"] = rig.IncidentId,
            ["deviceId"] = rig.Admin.DeviceId,
            ["deviceSeq"] = 3,
            ["timestamp"] = "2026-12-05T10:03:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.Assignment,
            ["refersTo"] = point["id"]!.GetValue<string>(),
            ["counterpartyId"] = radios[3].Id,
            ["assigned"] = true,
        };
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [rig.Incident()], radios.Select(r => RadioRig.RegisterEntry(r.Id, $"R{r.Key[..2]}", r.Key)), [note, point, assignment]));
        await Wait.Until(() => rig.Radio.Contacts.Loaded is { Known: 2, Registered: 4, Max: 2 }, "two of four loaded");
        // The assigned radio 4 first, then radio 1 (register order).
        Assert.Equal([radios[3].Key, radios[0].Key], rig.Script.Contacts.Select(c => c.PublicKey));
    }

    [Fact]
    public async Task Pending_messages_are_queued_again_on_start_as_a_restored_batch()
    {
        var incidentId = Ulids.New();
        var hans = Ulids.New();
        var pendingId = Ulids.New();
        var batchId = Ulids.New();
        await using var rig = await RadioRig.StartAsync(register: false, seed: (store, tenant) =>
        {
            var incident = new JsonObject
            {
                ["id"] = incidentId,
                ["name"] = "Før genstart",
                ["createdAt"] = "2026-12-05T09:00:00Z",
                ["clockTrust"] = ClockTrusts.Manual,
                ["createdOnDevice"] = Fixtures.Device,
                ["updatedAt"] = "2026-12-05T09:00:00Z",
                ["createdBy"] = "Thomas",
            };
            var pending = new JsonObject
            {
                ["id"] = pendingId,
                ["incidentId"] = incidentId,
                ["deviceId"] = Fixtures.Device,
                ["deviceSeq"] = 1,
                ["timestamp"] = "2026-12-05T09:05:00Z",
                ["clockTrust"] = ClockTrusts.Manual,
                ["operator"] = "Thomas",
                ["type"] = EntryTypes.MessageOut,
                ["transport"] = Transports.Mesh,
                ["counterpartyId"] = hans,
                ["batchId"] = batchId,
                ["text"] = "Fra før genstarten",
            };
            Union.Import(store, tenant, Fixtures.Envelope(Fixtures.Device, [incident], [RadioRig.RegisterEntry(hans, "Hans", HansKey)], [pending]));
        });
        await rig.WaitForStatus(pendingId, Statuses.Delivered);
        var chain = rig.Chain(pendingId);
        Assert.All(chain, c => Assert.Equal(Compose.HubOperator, c.Operator));
        var state = await rig.State();
        var batch = (JsonObject)Assert.Single(state["queue"]!["batches"]!.AsArray())!;
        Assert.Equal(batchId, Fields.String(batch, "id"));
        Assert.True(batch["restored"]!.GetValue<bool>());
        Assert.Equal("Fra før genstarten", rig.Script.Sends.Single().Text);
    }

    [Fact]
    public async Task The_routes_refuse_what_the_contract_says()
    {
        await using var rig = await RadioRig.StartAsync();

        // 160 bytes pass the contract's rule; 161 are text_too_long with the count; a drill
        // prefixes ØVELSE. (A 160-byte text is a 173-byte frame, one over the 172-byte frame
        // limit of the companion protocol as ported: the outbox gives it up by name — see the
        // report's open question; 159 bytes go through.)
        var limit = await rig.Send(rig.Hans, new string('x', 160));
        Assert.Equal(HttpStatusCode.Created, limit.StatusCode);
        var limitId = Fields.RequireString(await HubClient.Json(limit), "id");
        await rig.WaitForStatus(limitId, Statuses.GivenUp);
        Assert.StartsWith("send failed: payload is 173 bytes", rig.Chain(limitId).Single().Text, StringComparison.Ordinal);
        var exact = await rig.Send(rig.Hans, new string('x', 159));
        Assert.Equal(HttpStatusCode.Created, exact.StatusCode);
        var tooLong = await rig.Send(rig.Hans, new string('x', 161));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var error = await HubClient.Json(tooLong);
        Assert.Equal(RadioErrorCodes.TextTooLong, Fields.String(error, "code"));
        Assert.Equal(161, error["details"]!["bytes"]!.GetValue<int>());
        Assert.Equal(160, error["details"]!["max"]!.GetValue<int>());
        var drillId = Ulids.New();
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [rig.Incident(drill: true, id: drillId)], [], []));
        var drill = await HubClient.Json(await rig.Send(rig.Hans, "Meld status", incidentId: drillId));
        Assert.Equal("ØVELSE Meld status", Fields.String(drill, "text"));
        var drillTooLong = await rig.Send(rig.Hans, new string('x', 153), incidentId: drillId);
        Assert.Equal(161, (await HubClient.Json(drillTooLong))["details"]!["bytes"]!.GetValue<int>());

        // Unknown incident or recipient: 404; a contact without a radio: 409.
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send(rig.Hans, "x", incidentId: Ulids.New())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Send(Ulids.New(), "x")).StatusCode);
        var noRadio = await rig.Send(rig.Grethe, "x");
        Assert.Equal(HttpStatusCode.Conflict, noRadio.StatusCode);
        Assert.Equal(RadioErrorCodes.RecipientHasNoRadio, await HubClient.Code(noRadio));

        // A closed incident: 409.
        var close = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["incidentId"] = rig.IncidentId,
            ["deviceId"] = rig.Admin.DeviceId,
            ["deviceSeq"] = 1,
            ["timestamp"] = "2026-12-05T11:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.StatusChange,
            ["refersTo"] = rig.IncidentId,
            ["newStatus"] = Statuses.Closed,
        };
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [], [], [close]));
        var closed = await rig.Send(rig.Hans, "x");
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        Assert.Equal(RadioErrorCodes.IncidentClosed, await HubClient.Code(closed));

        // A reply links the incoming message; a reply to something else is refused.
        var exactId = Fields.RequireString(await HubClient.Json(exact), "id");
        var badReply = await rig.Send(rig.Hans, "x", incidentId: drillId, refersTo: exactId);
        Assert.Equal(HttpStatusCode.BadRequest, badReply.StatusCode);
        Assert.Equal("/refersTo", Fields.String((JsonObject)(await HubClient.Json(badReply))["details"]!, "pointer"));

        // Retry of a delivered message: wrong_status; cancel of nothing: not_queued.
        await rig.WaitForStatus(exactId, Statuses.Delivered);
        var retry = await rig.Action("/radio/retry", exactId);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal(RadioErrorCodes.WrongStatus, await HubClient.Code(retry));
        var cancel = await rig.Action("/radio/cancel", exactId);
        Assert.Equal(RadioErrorCodes.NotQueued, await HubClient.Code(cancel));

        // Send-all: an empty list and a keyless recipient are refused whole; nothing is created.
        var before = rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageOut).Count;
        var empty = await rig.Admin.Post("/radio/send-all", new JsonObject { ["incidentId"] = drillId, ["counterpartyIds"] = new JsonArray(), ["text"] = "x", ["operator"] = "Thomas" });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        var keyless = await rig.Admin.Post("/radio/send-all", new JsonObject { ["incidentId"] = drillId, ["counterpartyIds"] = new JsonArray(rig.Hans, rig.Grethe), ["text"] = "x", ["operator"] = "Thomas" });
        Assert.Equal(HttpStatusCode.Conflict, keyless.StatusCode);
        var keylessError = await HubClient.Json(keyless);
        Assert.Equal(RadioErrorCodes.RecipientHasNoRadio, Fields.String(keylessError, "code"));
        Assert.Equal(rig.Grethe, Fields.String((JsonObject)keylessError["details"]!, "counterpartyId"));
        Assert.Equal(before, rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageOut).Count);

        // A session is required; a hub session may not use the radio.
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Hub.NewClient().Get("/radio/state")).StatusCode);
        var me = await HubClient.Json(await rig.Admin.Get("/auth/me"));
        Assert.True(me["hasRadio"]!.GetValue<bool>());
        Assert.Equal(HubOptions.RoleBox, Fields.String(me, "hubRole"));
        // No agent has written a time block: the hub's own clock trust is unknown (P4-15).
        Assert.Equal(ClockTrusts.Unknown, Fields.String(me, "clockTrust"));
    }

    // P5-06: what the firmware says about its fix reaches /radio/state and the agent's file as a
    // boolean — "no fix", so false in both, in the contract's shape — and (P5-17) with the reason:
    // the receiver searching, the receiver not running, no receiver at all. The box status
    // carries the same reason in its time block, put there by the hub.
    [Theory]
    [InlineData("searching", GnssFixReasons.Searching)]
    [InlineData("off", GnssFixReasons.ReceiverOff)]
    [InlineData("absent", GnssFixReasons.NoReceiver)]
    public async Task The_firmware_s_word_on_the_GNSS_fix_is_in_the_state_and_in_the_agent_s_file(string gnss, string reason)
    {
        await using var rig = await RadioRig.StartAsync(script => script.SetGnss(gnss));
        await Wait.Until(() => rig.Supervisor.State.CompanionClock is not null, "the clock to be read");
        var companionClock = (JsonObject)(await rig.State())["companionClock"]!;
        Assert.False(companionClock["gnssFix"]!.GetValue<bool>());
        Assert.Equal(reason, Fields.String(companionClock, "gnssFixReason"));
        var contract = rig.Hub.Services.GetRequiredService<OpenApiContract>();
        Assert.Null(contract.Check("CompanionClock", companionClock));
        var files = rig.Hub.Services.GetRequiredService<BoxFiles>();
        await Wait.Until(() => files.Exists(files.CompanionClock), "the companion clock file for the agent");
        Assert.False(files.ReadJson(files.CompanionClock)!["gnssFix"]!.GetValue<bool>());
        Assert.Equal(reason, Fields.String(files.ReadJson(files.CompanionClock)!, "gnssFixReason"));
        // The hub asks and changes nothing: no `gps on`, no other CLI line (4.11).
        Assert.All(rig.Script.CliLines, line => Assert.Equal("gps fix", line));
        Assert.NotEmpty(rig.Script.CliLines);

        // The agent's status with a time block (the agent copies gnssFix; the reason is the hub's).
        files.WriteJson(files.Status, new JsonObject
        {
            ["mode"] = "operational",
            ["at"] = Timestamps.Wire(rig.Hub.Clock.Now),
            ["presence"] = new JsonObject { ["open"] = false, ["until"] = null },
            ["time"] = new JsonObject { ["source"] = "rtc", ["gnssFix"] = false },
        });
        var status = await HubClient.Json(await rig.Admin.Get("/box/status"));
        Assert.Equal(reason, Fields.String((JsonObject)status["time"]!, "gnssFixReason"));
        Assert.Null(contract.Check("BoxStatus", status));
    }

    [Fact]
    public async Task The_state_reads_as_the_contract_s_RadioState()
    {
        await using var rig = await RadioRig.StartAsync();
        // Connected is published first; the clock reading and the contact sync follow.
        await Wait.Until(() => rig.Supervisor.State.CompanionClock is not null && rig.Radio.Contacts.Loaded is { Known: 2, Registered: 2, Max: 200 }, "the clock and the contacts to be read");
        var state = await rig.State();
        Assert.True(state["connected"]!.GetValue<bool>());
        Assert.Equal("connected", Fields.String(state, "state"));
        Assert.Null(state["reason"]);
        Assert.NotNull(state["lastHeardAt"]);
        Assert.Equal(900, state["blindAfterSeconds"]!.GetValue<int>());
        var self = (JsonObject)state["selfInfo"]!;
        Assert.Equal("Fake", Fields.String(self, "name"));
        Assert.Equal(StaffKey, Fields.String(self, "publicKey"));
        Assert.Equal("v1.7.1", Fields.String(self, "firmwareVersion"));
        Assert.Equal(200, self["maxContacts"]!.GetValue<int>());
        Assert.NotNull(state["clockDriftSeconds"]);
        // The companion's clock as the hub last read it (P4-15), and the same reading in the file
        // the box agent feeds to chrony.
        var companionClock = (JsonObject)state["companionClock"]!;
        Assert.Equal(rig.Script.Time, companionClock["epochSeconds"]!.GetValue<uint>());
        // One shape for the fix (P5-02): true, false, or null when the companion did not say.
        Assert.True(companionClock.ContainsKey("gnssFix"));
        Assert.Null(companionClock["gnssFix"]);
        Assert.Equal(GnssFixReasons.NotReported, Fields.String(companionClock, "gnssFixReason"));
        // The offset is the companion's second at its middle against the moment of the reading,
        // however long the hub took to start (sampledAt is cut to the millisecond).
        Assert.True(Timestamps.TryParse(Fields.RequireString(companionClock, "sampledAt"), out var sampledAt));
        var offset = (DateTimeOffset.FromUnixTimeSeconds(rig.Script.Time) - sampledAt).TotalMilliseconds + 500;
        Assert.InRange(companionClock["offsetMs"]!.GetValue<double>(), offset - 2, offset + 2);
        var files = rig.Hub.Services.GetRequiredService<BoxFiles>();
        await Wait.Until(() => files.Exists(files.CompanionClock), "the companion clock file for the agent");
        // The agent's file is the same reading, the same object: `"gnssFix": null` for "did not
        // say" (P5-17; the word that stood there is gone from the hub).
        var forAgent = files.ReadJson(files.CompanionClock)!;
        Assert.True(forAgent.ContainsKey("gnssFix"));
        Assert.Null(forAgent["gnssFix"]);
        Assert.Equal(GnssFixReasons.NotReported, Fields.String(forAgent, "gnssFixReason"));
        Assert.Equal(companionClock.ToJsonString(), forAgent.ToJsonString());
        Assert.DoesNotContain("unknown", File.ReadAllText(files.CompanionClock), StringComparison.Ordinal);
        Assert.Null(rig.Hub.Services.GetRequiredService<OpenApiContract>().Check("CompanionClock", companionClock));
        Assert.Equal(new[] { 2, 2, 200 }, new[] { state["contacts"]!["known"]!.GetValue<int>(), state["contacts"]!["registered"]!.GetValue<int>(), state["contacts"]!["max"]!.GetValue<int>() });
        var queue = (JsonObject)state["queue"]!;
        Assert.Equal("idle", Fields.String(queue, "phase"));
        Assert.Empty(queue["waiting"]!.AsArray());
        Assert.Null(queue["sending"]);
        Assert.Null(queue["active"]);
        Assert.Null(queue["nextTransmissionAt"]);
        // A number, not an integer (P5-02): the rig's gap is a fraction of a second and reads so.
        Assert.Equal(rig.Hub.Services.GetRequiredService<RadioOptions>().Gap.TotalSeconds, queue["gapSeconds"]!.GetValue<double>());
        Assert.Null(rig.Hub.Services.GetRequiredService<OpenApiContract>().Check("RadioState", state));
        Assert.Empty(queue["batches"]!.AsArray());
        Assert.Empty((JsonObject)queue["errors"]!);

        var contacts = await HubClient.JsonArray(await rig.Admin.Get("/radio/contacts"));
        Assert.Equal(2, contacts.Count);
        var hans = (JsonObject)contacts.Single(c => Fields.String((JsonObject)c!, "name") == "Hans")!;
        Assert.Equal(HansKey, Fields.String(hans, "publicKey"));
        Assert.Equal(rig.Hans, Fields.String(hans, "registerEntryId"));
        Assert.Equal(-1, hans["outPathLen"]!.GetValue<int>());
    }
}
