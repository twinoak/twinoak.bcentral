using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Events;
using BCentral.Hub.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// GET /events: delivery after subscribe, resume, the three-streams rule, revocation.
public sealed class EventsTests : IClassFixture<HubFixture>
{
    private readonly HubFixture hub;

    public EventsTests(HubFixture hub)
    {
        this.hub = hub;
    }

    [Fact]
    public async Task An_entry_pushed_after_subscribe_arrives_on_the_stream_in_order()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var watcher = hub.NewClient();
        await watcher.EnrollWithCode(await admin.Invite(), "watcher");

        await using var stream = await SseReader.Open(watcher, heartbeats: true);
        // P5-29: the first message is a heartbeat, the hub's time and its current sequence.
        var opening = await stream.Next();
        Assert.Equal(EventNames.Heartbeat, opening!.Event);
        Assert.Equal(hub.Store.EventSeq(), opening.Id);
        Assert.True(DateTimeOffset.TryParse(Fields.String((JsonObject)opening.Data, "at"), System.Globalization.CultureInfo.InvariantCulture, out _));
        var pushed = await admin.Push(admin.OwnWalkthrough());
        Assert.Equal(11, pushed["accepted"]!.GetValue<long>());

        var messages = new List<SseReader.Message>();
        for (var i = 0; i < 11; i++)
        {
            messages.Add((await stream.Next())!);
        }
        Assert.Equal(EventNames.Incident, messages[0].Event);
        Assert.Equal(admin.Id(Fixtures.Incident), Fields.String((JsonObject)messages[0].Data, "id"));
        Assert.Equal(EventNames.Register, messages[1].Event);
        Assert.Equal(admin.Id(Fixtures.Hans), Fields.String((JsonObject)messages[1].Data, "id"));
        Assert.All(messages.Skip(2), m => Assert.Equal(EventNames.Entry, m.Event));
        Assert.Equal(new[] { 1L, 2, 6, 7, 8, 9, 10, 11, 12 }, messages.Skip(2).Select(m => Fields.RequireInteger((JsonObject)m.Data, "deviceSeq")));
        // Ids are the hub-wide sequence, strictly increasing, and the last one is the summary's.
        Assert.Equal(messages.Select(m => m.Id).OrderBy(id => id), messages.Select(m => m.Id));
        var summary = await HubClient.Json(await admin.Get("/sync/summary"));
        Assert.Equal(messages[^1].Id, summary["eventSeq"]!.GetValue<long>());
    }

    [Fact]
    public async Task Resume_with_Last_Event_ID_replays_what_was_missed_and_then_goes_live()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var before = (await HubClient.Json(await admin.Get("/sync/summary")))["eventSeq"]!.GetValue<long>();
        await admin.Push(admin.OwnWalkthrough());

        // Header form.
        await using var resumed = await SseReader.Open(admin, configure: r => r.Headers.Add("Last-Event-ID", before.ToString(System.Globalization.CultureInfo.InvariantCulture)), heartbeats: true);
        var replayed = new List<SseReader.Message>();
        for (var i = 0; i < 11; i++)
        {
            replayed.Add((await resumed.Next())!);
        }
        Assert.Equal(before + 1, replayed[0].Id);
        Assert.Equal(EventNames.Incident, replayed[0].Event);
        Assert.Equal(before + 11, replayed[^1].Id);
        // P5-29: the opening heartbeat comes after the replay, with the replay's last id.
        var opening = await resumed.Next();
        Assert.Equal(EventNames.Heartbeat, opening!.Event);
        Assert.Equal(before + 11, opening.Id);

        // Then live: a new device enrols (a device event), and its push arrives after the replay.
        var other = hub.NewClient();
        await other.EnrollWithCode(await admin.Invite(), "other");
        var enrolled = await resumed.Next();
        Assert.Equal(EventNames.Device, enrolled!.Event);
        Assert.Equal(other.DeviceId, Fields.String((JsonObject)enrolled.Data, "deviceId"));
        var note = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["incidentId"] = admin.Id(Fixtures.Incident),
            ["deviceId"] = other.DeviceId,
            ["deviceSeq"] = 1,
            ["timestamp"] = "2026-10-28T19:50:00Z",
            ["clockTrust"] = "manual",
            ["operator"] = "Anne",
            ["type"] = "note",
            ["text"] = "live",
        };
        await other.Push(Fixtures.Envelope(other.DeviceId!, [], [], [note]));
        var live = await resumed.Next();
        Assert.NotNull(live);
        Assert.Equal(EventNames.Entry, live!.Event);
        Assert.Equal("live", Fields.String((JsonObject)live.Data, "text"));

        // Query form, from the enrolment's id: only the live note.
        await using var byQuery = await SseReader.Open(admin, $"/events?lastEventId={enrolled.Id}");
        var onlyNote = await byQuery.Next();
        Assert.Equal(live.Id, onlyNote!.Id);
        Assert.Equal("live", Fields.String((JsonObject)onlyNote.Data, "text"));

        // A bad id is 400.
        var bad = await admin.Get("/events?lastEventId=abc");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hub.NewClient().Get("/events")).StatusCode);
    }

    // P5-04: `reset` was in the contract and in the route and in no test — the ring holds 10 000
    // events. BCENTRAL_EVENT_RING shortens it (the default is unchanged), so a stream that asks
    // for an event the ring has dropped is seen to get `reset` first, with the oldest sequence the
    // ring still holds, and then what the ring has.
    [Fact]
    public async Task A_stream_that_resumes_from_before_the_ring_gets_reset_first_and_then_what_the_ring_holds()
    {
        const int ring = 5;
        using var small = new HubFixture(HubOptions.RoleInternet, name: "ring", extra: new Dictionary<string, string> { ["BCENTRAL_EVENT_RING"] = "5" });
        Assert.Equal(ring, small.Services.GetRequiredService<HubOptions>().EventRing);
        var admin = small.NewClient();
        await admin.EnrollWithAdminPassword();
        var before = (await HubClient.Json(await admin.Get("/sync/summary")))["eventSeq"]!.GetValue<long>();
        await admin.Push(admin.OwnWalkthrough());
        var current = (await HubClient.Json(await admin.Get("/sync/summary")))["eventSeq"]!.GetValue<long>();
        Assert.Equal(before + 11, current);
        var oldest = current - ring + 1;
        Assert.Equal(oldest, small.Store.OldestEventSeq(small.HomeAssociationId));

        static Action<HttpRequestMessage> From(long id)
        {
            return request => request.Headers.Add("Last-Event-ID", id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // From before the ring: reset (its id the hub's current sequence), then the ring.
        await using (var late = await SseReader.Open(admin, configure: From(before), heartbeats: true))
        {
            var reset = await late.Next();
            Assert.Equal(EventNames.Reset, reset!.Event);
            Assert.Equal(current, reset.Id);
            Assert.Equal(new JsonObject { ["oldestEventSeq"] = oldest }.ToJsonString(), reset.Data.ToJsonString());
            for (var seq = oldest; seq <= current; seq++)
            {
                var replayed = await late.Next();
                Assert.Equal(seq, replayed!.Id);
                Assert.Equal(EventNames.Entry, replayed.Event);
            }
            // P5-29: then the opening heartbeat.
            var opening = await late.Next();
            Assert.Equal(EventNames.Heartbeat, opening!.Event);
            Assert.Equal(current, opening.Id);
            // Then live.
            var newcomer = small.NewClient();
            await newcomer.EnrollWithCode(await admin.Invite(), "newcomer");
            var live = await late.Next();
            Assert.Equal(EventNames.Device, live!.Event);
            Assert.Equal(current + 1, live.Id);
        }

        // The ring moved by one with the enrolment. From the event just before the oldest held:
        // nothing was missed, so no reset — the ring, whole. From the newest: nothing but live.
        current++;
        oldest++;
        await using (var justInTime = await SseReader.Open(admin, configure: From(oldest - 1)))
        {
            for (var seq = oldest; seq <= current; seq++)
            {
                var replayed = await justInTime.Next();
                Assert.NotEqual(EventNames.Reset, replayed!.Event);
                Assert.Equal(seq, replayed.Id);
            }
        }
        await using (var upToDate = await SseReader.Open(admin, configure: From(current)))
        {
            var another = small.NewClient();
            await another.EnrollWithCode(await admin.Invite(), "another");
            var live = await upToDate.Next();
            Assert.Equal(EventNames.Device, live!.Event);
            Assert.Equal(current + 1, live.Id);
        }
        // One event dropped is enough: from two before the oldest, reset.
        current++;
        oldest++;
        await using (var oneMissed = await SseReader.Open(admin, path: $"/events?lastEventId={oldest - 2}"))
        {
            var reset = await oneMissed.Next();
            Assert.Equal(EventNames.Reset, reset!.Event);
            Assert.Equal(oldest, reset.Data["oldestEventSeq"]!.GetValue<long>());
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("10001")]
    [InlineData("many")]
    [InlineData("")]
    public void The_ring_can_be_shortened_and_never_lengthened(string value)
    {
        IConfiguration With(string? ringSize)
        {
            var settings = new Dictionary<string, string?> { ["BCENTRAL_ROLE"] = HubOptions.RoleInternet };
            if (ringSize is not null)
            {
                settings["BCENTRAL_EVENT_RING"] = ringSize;
            }
            return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        }

        Assert.Equal(Limits.EventRing, HubOptions.From(With(null)).EventRing);
        Assert.Equal(10_000, Limits.EventRing);
        Assert.Equal(1, HubOptions.From(With("1")).EventRing);
        Assert.Equal(10_000, HubOptions.From(With("10000")).EventRing);
        var error = Assert.Throws<ArgumentException>(() => HubOptions.From(With(value)));
        Assert.Contains("BCENTRAL_EVENT_RING", error.Message, StringComparison.Ordinal);
    }

    // P5-29: the heartbeat was written only after 15 s in which nothing else was, so a stream with
    // an event every second had none, and the board kept "this PC's clock". Now: one when the
    // stream opens, then every 15 s whatever else is written. Takes 15 s of real time — the beat
    // is measured on the machine's clock, not on the hub's TimeProvider.
    [Fact]
    public async Task A_stream_with_an_event_every_second_still_gets_its_heartbeats()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var writer = hub.NewClient();
        await writer.EnrollWithCode(await admin.Invite(), "writer");
        var incident = Fixtures.Walkthrough()["incidents"]![0]!.AsObject();
        incident["id"] = Ulids.New();
        await writer.Push(Fixtures.Envelope(writer.DeviceId!, [incident], [], []));

        await using var stream = await SseReader.Open(admin, heartbeats: true);
        var opening = await stream.Next();
        Assert.Equal(EventNames.Heartbeat, opening!.Event);
        var opened = Stopwatch.StartNew();
        var notes = 0;
        TimeSpan? beatAt = null;
        while (beatAt is null && opened.Elapsed < Limits.Heartbeat + TimeSpan.FromSeconds(10))
        {
            notes++;
            var note = new JsonObject
            {
                ["id"] = Ulids.New(),
                ["incidentId"] = Fields.String(incident, "id"),
                ["deviceId"] = writer.DeviceId,
                ["deviceSeq"] = notes,
                ["timestamp"] = "2026-10-28T19:50:00Z",
                ["clockTrust"] = "manual",
                ["operator"] = "Anne",
                ["type"] = "note",
                ["text"] = "busy " + notes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            await writer.Push(Fixtures.Envelope(writer.DeviceId!, [], [], [note]));
            // Read up to this note; a heartbeat on the way is the one this test waits for.
            while (true)
            {
                var message = await stream.Next();
                Assert.NotNull(message);
                if (message!.Event == EventNames.Heartbeat)
                {
                    beatAt ??= opened.Elapsed;
                    continue;
                }
                Assert.Equal(EventNames.Entry, message.Event);
                if (Fields.String((JsonObject)message.Data, "text") == (string)note["text"]!)
                {
                    break;
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
        Assert.NotNull(beatAt);
        // Not before its time, and while the stream was never silent for a second.
        Assert.True(beatAt >= Limits.Heartbeat - TimeSpan.FromSeconds(1), $"the heartbeat came after {beatAt}");
        Assert.True(notes >= 10, $"only {notes} notes went over the stream before the heartbeat");
    }

    [Fact]
    public async Task A_fourth_stream_closes_the_first()
    {
        var device = hub.NewClient();
        await device.EnrollWithAdminPassword();
        var other = hub.NewClient();
        await other.EnrollWithCode(await device.Invite(), "o");
        var bus = hub.Services.GetRequiredService<EventBus>();
        await using var first = await SseReader.Open(device);
        await using var second = await SseReader.Open(device);
        await using var third = await SseReader.Open(device);
        Assert.Equal(Limits.StreamsPerDevice, bus.OpenStreams(hub.HomeAssociationId, device.DeviceId!));
        await using var fourth = await SseReader.Open(device);
        Assert.Equal(Limits.StreamsPerDevice, bus.OpenStreams(hub.HomeAssociationId, device.DeviceId!));
        // The first stream has ended.
        Assert.Null(await first.Next(TimeSpan.FromSeconds(5)));
        // The fourth is live.
        var incident = Fixtures.Walkthrough()["incidents"]![0]!.AsObject();
        incident["id"] = Ulids.New();
        await other.Push(Fixtures.Envelope(other.DeviceId!, [incident], [], []));
        var message = await fourth.Next();
        Assert.Equal(EventNames.Incident, message!.Event);
        Assert.Equal(Fields.String(incident, "id"), Fields.String((JsonObject)message.Data, "id"));
    }

    [Fact]
    public async Task A_revoked_device_s_stream_is_closed_at_once()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var victim = hub.NewClient();
        await victim.EnrollWithCode(await admin.Invite(), "victim");
        await using var stream = await SseReader.Open(victim);
        var revoke = await admin.Delete("/admin/devices/" + victim.DeviceId);
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.Null(await stream.Next(TimeSpan.FromSeconds(5)));
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(await victim.Get("/events")));
    }

    [Fact]
    public async Task Device_and_peer_changes_are_events_too()
    {
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        await using var stream = await SseReader.Open(admin);
        var newcomer = hub.NewClient();
        await newcomer.EnrollWithCode(await admin.Invite(), "newcomer");
        var enrolled = await stream.Next();
        Assert.Equal(EventNames.Device, enrolled!.Event);
        Assert.Equal(newcomer.DeviceId, Fields.String((JsonObject)enrolled.Data, "deviceId"));
        await admin.Delete("/admin/devices/" + newcomer.DeviceId);
        var revoked = await stream.Next();
        Assert.Equal(EventNames.Device, revoked!.Event);
        Assert.True(revoked.Data["revoked"]!.GetValue<bool>());
    }
}
