using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Radio.Protocol;
using BCentral.Hub.Tests.Radio;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Http;

// P5-04, the radio's part: a transmission is never left at `sent` by a stop, the sender
// timestamp follows the supervisor's reading of the companion's clock, and the companion's
// contact table gives the slots of contacts it learned by itself to the register.
public sealed class RadioRobustnessTests
{
    [Fact]
    public async Task A_stop_with_a_message_on_the_air_gives_it_up_as_the_hub_before_the_radio_closes()
    {
        // No receipt ever comes and the window is a minute: the message is on the air at the stop.
        await using var rig = await RadioRig.StartAsync(script => script.AckDelay = null);
        var id = Fields.RequireString(await rig.SendOrThrow(rig.Hans, "Meld status"), "id");
        await Wait.Until(() => rig.Status(id) == Statuses.Sent && rig.Radio.Outbox.Active?.Phase == SendPhase.AwaitingAck, "the message to be on the air");

        await rig.Hub.Services.GetRequiredService<IHost>().StopAsync();

        var chain = rig.Chain(id);
        Assert.Equal([Statuses.Sent, Statuses.GivenUp], chain.Select(c => c.NewStatus));
        Assert.Equal("Thomas", chain[0].Operator);
        Assert.Equal(Compose.Texts.HubStopped, chain[1].Text);
        Assert.Equal(Compose.HubOperator, chain[1].Operator);
        Assert.Equal(rig.Hub.HubId, chain[1].DeviceId);
        Assert.Null(rig.Radio.Outbox.Active);
        // One transmission, no second one on the way out.
        Assert.Single(rig.Script.Sends);
        Assert.Contains(rig.Hub.Logs.Lines, line => line.Contains("was on the air when the hub stopped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_message_left_sent_by_a_power_loss_is_given_up_on_start_and_not_sent_again_by_itself()
    {
        var incidentId = Ulids.New();
        var hans = Ulids.New();
        var own = "";
        var foreign = Ulids.New();
        await using var rig = await RadioRig.StartAsync(register: false, seed: (store, tenant) =>
        {
            var incident = new JsonObject
            {
                ["id"] = incidentId,
                ["name"] = "Før strømsvigtet",
                ["createdAt"] = "2026-12-05T09:00:00Z",
                ["clockTrust"] = ClockTrusts.Manual,
                ["createdOnDevice"] = Fixtures.Device,
                ["updatedAt"] = "2026-12-05T09:00:00Z",
                ["createdBy"] = "Thomas",
            };
            // Another hub's message at `sent`: its radio may still hold it; not this hub's to close.
            var theirs = new JsonObject
            {
                ["id"] = foreign,
                ["incidentId"] = incidentId,
                ["deviceId"] = Fixtures.Device,
                ["deviceSeq"] = 1,
                ["timestamp"] = "2026-12-05T09:05:00Z",
                ["clockTrust"] = ClockTrusts.Manual,
                ["operator"] = "Anne",
                ["type"] = EntryTypes.MessageOut,
                ["transport"] = Transports.Mesh,
                ["counterpartyId"] = hans,
                ["text"] = "Fra den anden boks",
            };
            var theirsSent = new JsonObject
            {
                ["id"] = Ulids.New(),
                ["incidentId"] = incidentId,
                ["deviceId"] = Fixtures.Device,
                ["deviceSeq"] = 2,
                ["timestamp"] = "2026-12-05T09:05:01Z",
                ["clockTrust"] = ClockTrusts.Manual,
                ["operator"] = "Anne",
                ["type"] = EntryTypes.StatusChange,
                ["refersTo"] = foreign,
                ["newStatus"] = Statuses.Sent,
            };
            Union.Import(store, tenant, Fixtures.Envelope(Fixtures.Device, [incident], [RadioRig.RegisterEntry(hans, "Hans", HansKey)], [theirs, theirsSent]));
            // This hub's own message, accepted by the radio, and then the power went.
            var at = DateTimeOffset.Parse("2026-12-05T09:06:00Z", System.Globalization.CultureInfo.InvariantCulture);
            var message = Entry.From(store.AppendHubEntry(tenant, Compose.MessageOut(incidentId, at, ClockTrusts.Unknown, "Thomas", hans, "Meld status", null, null, null)));
            store.AppendHubEntry(tenant, Compose.StatusChange(message, at, ClockTrusts.Unknown, "Thomas", Statuses.Sent, null));
            own = message.Id;
        });

        await rig.WaitForStatus(own, Statuses.GivenUp);
        var chain = rig.Chain(own);
        Assert.Equal([Statuses.Sent, Statuses.GivenUp], chain.Select(c => c.NewStatus));
        Assert.Equal(Compose.Texts.HubStopped, chain[1].Text);
        Assert.Equal(Compose.HubOperator, chain[1].Operator);
        Assert.Equal(Statuses.Sent, rig.Status(foreign));
        await rig.WaitForIdle();
        Assert.Empty(rig.Script.Sends);
        // The line is written just after the status (a 2-CPU container sees the gap): wait for it.
        await Wait.Until(() => rig.Hub.Logs.Lines.Any(line => line.Contains("1 message(s) were on the air when the hub last stopped", StringComparison.Ordinal)), "the log line of the sweep");

        // It is visible with Retry, and a retry is what sends it again (given_up → sent).
        var retry = await rig.Action("/radio/retry", own);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        await rig.WaitForStatus(own, Statuses.Delivered);
        Assert.Equal([Statuses.Sent, Statuses.GivenUp, Statuses.Sent, Statuses.Delivered], rig.Chain(own).Select(c => c.NewStatus));
        Assert.Single(rig.Script.Sends);
    }

    // The service's first step on start reads the pending messages from the store and queues them.
    // The server takes requests while it runs, so a send accepted in the first moments is already
    // in the store and in the queue when the step reads: it was queued a second time, refused, and
    // the refusal ended the service before the queue had started (seen in one test run in fifteen).
    // Here the step runs again by hand, with one pending message the queue holds and one it does
    // not: the held one is left alone, the other is queued, and nothing is logged as an error.
    [Fact]
    public async Task Restoring_from_the_store_skips_what_the_queue_already_holds()
    {
        await using var rig = await RadioRig.StartAsync(waitForConnect: false, configure: script => script.Broken = true);
        await Wait.Until(() => rig.Fake.Accepted >= 1, "a connect attempt");
        var held = Fields.RequireString(await rig.SendOrThrow(rig.Hans, "A"), "id");
        var taken = Fields.RequireString(await rig.SendOrThrow(rig.Peter, "B"), "id");
        await Wait.Until(() => rig.Radio.Queue.Snapshot.Phase == QueuePhase.Paused, "the queue to pause");
        // B is taken out again: pending in the store, not in the queue.
        Assert.Equal(HttpStatusCode.OK, (await rig.Action("/radio/cancel", taken)).StatusCode);
        Assert.Equal([held], rig.Radio.Queue.Snapshot.Waiting);

        await rig.Radio.RestoreFromStoreAsync(CancellationToken.None);

        Assert.Equal([held, taken], rig.Radio.Queue.Snapshot.Waiting);
        Assert.DoesNotContain(rig.Hub.Logs.Lines, line => line.StartsWith("Error ", StringComparison.Ordinal) || line.StartsWith("Critical ", StringComparison.Ordinal));
        // A second time changes nothing: both are held now.
        await rig.Radio.RestoreFromStoreAsync(CancellationToken.None);
        Assert.Equal([held, taken], rig.Radio.Queue.Snapshot.Waiting);

        // The radio comes: each goes out once.
        rig.Script.Broken = false;
        await rig.WaitForConnectAsync();
        await rig.WaitForStatus(held, Statuses.Delivered);
        await rig.WaitForStatus(taken, Statuses.Delivered);
        await rig.WaitForIdle();
        Assert.Equal(["A", "B"], rig.Script.Sends.Select(s => s.Text));
        Assert.DoesNotContain(rig.Hub.Logs.Lines, line => line.StartsWith("Error ", StringComparison.Ordinal) || line.StartsWith("Critical ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_sender_timestamp_follows_the_supervisor_s_latest_reading_of_the_companion_s_clock()
    {
        await using var rig = await RadioRig.StartAsync();
        // The radio reads `connected` before the connect's own reading of the clock is in: wait
        // for that reading, or the count below is taken too early (a 2-CPU container sees it).
        await Wait.Until(() => rig.Supervisor.CompanionClock is not null, "the reading of the clock on connect");
        var readsAtConnect = rig.Script.Commands.Count(code => code == Cmd.GetDeviceTime);
        var first = Fields.RequireString(await rig.SendOrThrow(rig.Hans, "Første"), "id");
        await rig.WaitForStatus(first, Statuses.Delivered);
        // The outbox asked the companion nothing: the reading on connect served it.
        Assert.Equal(readsAtConnect, rig.Script.Commands.Count(code => code == Cmd.GetDeviceTime));
        Assert.InRange(rig.Script.Sends[0].Timestamp, rig.Script.Time, rig.Script.Time + 120);

        // The companion's clock steps ahead on the same link (a GNSS fix, a set from another
        // app); the supervisor's next periodic reading sees it.
        rig.Script.Time += 5000;
        rig.Hub.Clock.Offset += RadioOptions.DefaultClockSamplePeriod + TimeSpan.FromSeconds(1);
        await Wait.Until(() => rig.Supervisor.CompanionClock?.EpochSeconds == rig.Script.Time, "the periodic reading of the stepped clock");
        var reads = rig.Script.Commands.Count(code => code == Cmd.GetDeviceTime);

        var second = Fields.RequireString(await rig.SendOrThrow(rig.Hans, "Anden"), "id");
        await rig.WaitForStatus(second, Statuses.Delivered);
        // The timestamp is the companion's clock as it now stands, not the offset of the first send.
        Assert.InRange(rig.Script.Sends[1].Timestamp, rig.Script.Time, rig.Script.Time + 120);
        Assert.Equal(reads, rig.Script.Commands.Count(code => code == Cmd.GetDeviceTime));
        Assert.Equal(rig.Radio.Outbox.LastTimestamp, rig.Script.Sends[1].Timestamp);
    }

    [Fact]
    public async Task A_contact_the_companion_learned_by_itself_makes_way_when_the_table_is_full_and_the_register_s_own_never()
    {
        var strangerOld = RadioRig.Key(0x71);
        var strangerNew = RadioRig.Key(0x72);
        var radios = Enumerable.Range(1, 5).Select(n => (Id: Fixtures.Id(n), Key: RadioRig.Key(0x80 + n))).ToList();
        await using var rig = await RadioRig.StartAsync(script =>
        {
            script.ClearContacts();
            script.MaxContacts = 4;
            // Two nodes the companion heard by itself, and one contact whose key the register
            // holds — with the oldest advert of the three, so only the rule protects it.
            script.AddContact(new Contact(strangerNew, AdvType.Chat, 0, -1, "", "Vandrer ny", 200, 0, 0, 200));
            script.AddContact(new Contact(strangerOld, AdvType.Chat, 0, -1, "", "Vandrer gammel", 100, 0, 0, 100));
            script.AddContact(new Contact(radios[0].Key, AdvType.Chat, 0, -1, "", "R1", 0, 0, 0, 50));
        }, register: false);

        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [rig.Incident()], radios.Take(4).Select(r => RadioRig.RegisterEntry(r.Id, $"R{r.Key[..2]}", r.Key)), []));
        await Wait.Until(() => rig.Radio.Contacts.Loaded is { Known: 4, Registered: 4, Max: 4 }, "the register's four radios on the companion");

        // Radio 2 took the free slot; radios 3 and 4 each took a stranger's, the oldest advert first.
        Assert.Equal([strangerOld, strangerNew], rig.Script.Removed);
        Assert.Equal(radios.Take(4).Select(r => r.Key).Order(StringComparer.Ordinal), rig.Script.Contacts.Select(c => c.PublicKey).Order(StringComparer.Ordinal));
        Assert.Equal(2, rig.Radio.Contacts.Removed);
        Assert.Contains(rig.Hub.Logs.Lines, line => line.Contains("\"Vandrer gammel\"", StringComparison.Ordinal) && line.Contains("removed from the companion", StringComparison.Ordinal));
        // /radio/contacts shows the table as the companion now holds it.
        var list = await HubClient.JsonArray(await rig.Admin.Get("/radio/contacts"));
        Assert.Equal(4, list.Count);
        Assert.All(list, row => Assert.NotNull(Fields.String((JsonObject)row!, "registerEntryId")));

        // A fifth register radio: every slot is the register's own, so nothing is removed, the
        // radio is left out, and a send to it fails by name.
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [], [RadioRig.RegisterEntry(radios[4].Id, "R5", radios[4].Key)], []));
        await Wait.Until(() => rig.Radio.Contacts.Loaded is { Known: 4, Registered: 5, Max: 4 }, "the fifth radio counted and left out");
        var refused = await rig.Send(radios[4].Id, "Meld status");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(RadioErrorCodes.ContactNotLoadable, await HubClient.Code(refused));
        Assert.Equal(2, rig.Script.Removed.Count);
        Assert.DoesNotContain(radios[4].Key, rig.Script.Contacts.Select(c => c.PublicKey));
    }

    [Fact]
    public async Task A_send_takes_a_self_learned_contact_s_slot_for_its_recipient()
    {
        var stranger = RadioRig.Key(0x73);
        var radio = (Id: Fixtures.Id(1), Key: RadioRig.Key(0x91));
        await using var rig = await RadioRig.StartAsync(script =>
        {
            script.ClearContacts();
            script.MaxContacts = 2;
        }, register: false);
        // The register's one radio is loaded; then the companion fills its table by itself.
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [rig.Incident()], [RadioRig.RegisterEntry(radio.Id, "R1", radio.Key)], []));
        await Wait.Until(() => rig.Radio.Contacts.Loaded is { Known: 1, Registered: 1, Max: 2 }, "the first radio loaded");
        Assert.True(rig.Fake.Advert(stranger, "Vandrer"));
        await Wait.Until(() => rig.Supervisor.State.Contacts.Any(c => c.PublicKey == stranger), "the advert's contact in the list the hub holds");
        await Wait.Until(() => rig.Radio.Contacts.Holds(stranger), "the contact table read again after the advert");

        // A new register radio and a send to it at once: the sync on the register change or the
        // send's own check, whichever comes first, loads it — and the stranger makes way, once.
        var late = (Id: Fixtures.Id(2), Key: RadioRig.Key(0x92));
        await rig.Admin.Push(Fixtures.Envelope(rig.Admin.DeviceId!, [], [RadioRig.RegisterEntry(late.Id, "R2", late.Key)], []));
        var id = Fields.RequireString(await rig.SendOrThrow(late.Id, "Meld status"), "id");
        await rig.WaitForStatus(id, Statuses.Delivered);
        Assert.Equal([stranger], rig.Script.Removed);
        Assert.Equal(new[] { radio.Key, late.Key }.Order(StringComparer.Ordinal), rig.Script.Contacts.Select(c => c.PublicKey).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_advert_the_companion_hears_refreshes_the_contact_list()
    {
        await using var rig = await RadioRig.StartAsync();
        var stranger = RadioRig.Key(0x7c);
        // Connected is published before the connect's contact list is in (P5-17: the count was
        // asserted at once and read 0 in one run of twelve in the 2-CPU container).
        await Wait.Until(() => rig.Supervisor.State.Contacts.Count == 2 && rig.Radio.Contacts.Loaded is not null, "the connect's contact list");
        var readsBefore = rig.Script.Commands.Count(code => code == Cmd.GetContacts);
        Assert.Equal(2, (await HubClient.JsonArray(await rig.Admin.Get("/radio/contacts"))).Count);

        Assert.True(rig.Fake.Advert(stranger, "Vandrer"));
        await Wait.Until(() => rig.Supervisor.State.Contacts.Any(c => c.PublicKey == stranger), "the contact list read again");
        Assert.True(rig.Script.Commands.Count(code => code == Cmd.GetContacts) > readsBefore);
        var list = await HubClient.JsonArray(await rig.Admin.Get("/radio/contacts"));
        Assert.Equal(3, list.Count);
        var row = (JsonObject)list.Single(node => Fields.String((JsonObject)node!, "publicKey") == stranger)!;
        Assert.Equal("Vandrer", Fields.String(row, "name"));
        // Read, never trusted as the register: no register entry is made of an advert.
        Assert.Null(Fields.String(row, "registerEntryId"));
        Assert.Equal(3, rig.Hub.Store.AllRegisterEntries(rig.Tenant).Count);
        // The register's radios keep their slots and the counts stand.
        await Wait.Until(() => rig.Radio.Contacts.Holds(stranger), "the table read again after the advert");
        Assert.Equal(new ContactsLoaded(2, 2, 200), rig.Radio.Contacts.Loaded);
        Assert.Empty(rig.Script.Removed);
    }
}
