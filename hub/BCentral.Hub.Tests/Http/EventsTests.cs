using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Events;
using BCentral.Hub.Http;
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

        await using var stream = await SseReader.Open(watcher);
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
        await using var resumed = await SseReader.Open(admin, configure: r => r.Headers.Add("Last-Event-ID", before.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var replayed = new List<SseReader.Message>();
        for (var i = 0; i < 11; i++)
        {
            replayed.Add((await resumed.Next())!);
        }
        Assert.Equal(before + 1, replayed[0].Id);
        Assert.Equal(EventNames.Incident, replayed[0].Event);
        Assert.Equal(before + 11, replayed[^1].Id);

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
