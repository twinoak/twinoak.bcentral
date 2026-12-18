using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Tests.Radio;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Http;

// The store's writer gate held by the test on a thread of its own, with a short wait for
// everybody else: every write of the hub meanwhile is refused with StoreBusyException after
// 300 ms, as a write behind ten seconds of other writers is on a box. Reads go on. Dispose lets
// go and puts the store's own wait back.
internal sealed class StoreHold : IDisposable
{
    private readonly HubFixture hub;
    private readonly ManualResetEventSlim inside = new();
    private readonly ManualResetEventSlim mayGo = new();
    private readonly Thread holder;
    private Exception? failed;

    private StoreHold(HubFixture hub)
    {
        this.hub = hub;
        holder = new Thread(() =>
        {
            try
            {
                hub.Store.Transact(_ =>
                {
                    inside.Set();
                    Assert.True(mayGo.Wait(Wait.Limit));
                });
            }
            catch (Exception error)
            {
                failed = error;
                inside.Set();
            }
        });
    }

    public static StoreHold Start(HubFixture hub)
    {
        var hold = new StoreHold(hub);
        hold.holder.Start();
        Assert.True(hold.inside.Wait(Wait.Limit));
        Assert.Null(hold.failed);
        hub.Store.Writers.Wait = TimeSpan.FromMilliseconds(300);
        return hold;
    }

    public void Dispose()
    {
        mayGo.Set();
        Assert.True(holder.Join(Wait.Limit));
        hub.Store.Writers.Wait = TimeSpan.FromSeconds(SqliteStore.BusyTimeoutSeconds);
        inside.Dispose();
        mayGo.Dispose();
        Assert.Null(failed);
    }
}

// P5-30: nothing the radio heard is dropped for a store that refuses a write. A message the
// companion gave up is held in memory, in the order heard and with its receive time, until the
// journal has it: written first at the next message, tried again every Inbox.RetryInterval on the
// hub's clock without one, once more at a stop. The radio state counts what is held. No test
// waits for a time to pass in place of an order: each waits for the state it needs.
public sealed class RadioHeldTests
{
    [Fact]
    public async Task Messages_the_store_refuses_are_held_in_order_counted_and_written_by_the_retry_with_no_new_message()
    {
        await using var rig = await RadioRig.StartAsync();
        await DrainedAfterConnect(rig);
        var contract = rig.Hub.Services.GetRequiredService<OpenApiContract>();
        var state = await rig.State();
        Assert.Equal(0, state["heldMessages"]!.GetValue<int>());
        Assert.Null(contract.Check("RadioState", state));

        var heardFrom = Millisecond(rig.Hub.Clock.Now);
        using (StoreHold.Start(rig.Hub))
        {
            rig.Fake.Receive(HansKey, "Første melding", rig.Script.Time + 1);
            await Wait.Until(() => rig.Radio.Inbox.Held == 1, "the first message held", () => Seen(rig));
            rig.Fake.Receive(PeterKey, "Anden melding", rig.Script.Time + 2);
            await Wait.Until(() => rig.Radio.Inbox.Held == 2, "the second message held behind it", () => Seen(rig));
            Assert.Empty(MessagesIn(rig));
            // The count rises, and the state says it while the store still refuses: a read.
            state = await rig.State();
            Assert.Equal(2, state["heldMessages"]!.GetValue<int>());
            Assert.Null(contract.Check("RadioState", state));
        }
        var heardBy = rig.Hub.Clock.Now;
        Assert.Contains(rig.Hub.Logs.Lines, line => line.Contains("held in memory (1 held)", StringComparison.Ordinal) && line.Contains("Første melding", StringComparison.Ordinal));

        // No new message: the retry is due once the hub's clock has moved past the interval.
        Assert.Equal(2, rig.Radio.Inbox.Held);
        rig.Hub.Clock.Offset += Inbox.RetryInterval + TimeSpan.FromSeconds(1);
        await Wait.Until(() => MessagesIn(rig).Count == 2 && rig.Radio.Inbox.Held == 0, "the retry to write both", () => Seen(rig));

        var written = MessagesIn(rig).OrderBy(entry => entry.DeviceSeq).ToList();
        Assert.Equal(["Første melding", "Anden melding"], written.Select(entry => entry.Text));
        Assert.Equal([rig.Hans, rig.Peter], written.Select(entry => entry.CounterpartyId));
        // Their own receive times: before the store let go, not the moment of the retry.
        Assert.All(written, entry => Assert.InRange(entry.Timestamp, heardFrom, heardBy));
        Assert.True(written[0].Timestamp <= written[1].Timestamp);
        Assert.All(written, entry => Assert.Equal(rig.IncidentId, entry.IncidentId));
        // Once each: the dedupe keys are the radio's, and nothing is left to write.
        Assert.Equal(2, written.Select(entry => entry.DedupeKey).Distinct().Count());
        // The count falls.
        state = await rig.State();
        Assert.Equal(0, state["heldMessages"]!.GetValue<int>());
        Assert.Contains(rig.Hub.Logs.Lines, line => line.Contains("2 held message(s) written to the journal; 0 still held", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_message_that_arrives_after_the_store_is_free_again_is_written_after_the_held_one()
    {
        await using var rig = await RadioRig.StartAsync();
        await DrainedAfterConnect(rig);
        using (StoreHold.Start(rig.Hub))
        {
            rig.Fake.Receive(HansKey, "Holdt", rig.Script.Time + 1);
            await Wait.Until(() => rig.Radio.Inbox.Held == 1, "the message held", () => Seen(rig));
        }
        // The hub's clock does not move: the next message, not the retry, writes the held one.
        rig.Fake.Receive(PeterKey, "Senere", rig.Script.Time + 2);
        await Wait.Until(() => MessagesIn(rig).Count == 2, "both in the journal", () => Seen(rig));

        var written = MessagesIn(rig).OrderBy(entry => entry.DeviceSeq).ToList();
        Assert.Equal(["Holdt", "Senere"], written.Select(entry => entry.Text));
        Assert.True(written[0].Timestamp <= written[1].Timestamp);
        Assert.Equal(0, rig.Radio.Inbox.Held);
    }

    // P5-26's refusal of an `entry` event after the write — here as an exception out of a subscriber
    // of the announcement: the message is in the journal, so it is not held and not written again.
    [Fact]
    public async Task A_message_whose_event_is_refused_after_the_write_is_not_held_and_not_written_twice()
    {
        await using var rig = await RadioRig.StartAsync();
        await DrainedAfterConnect(rig);
        var refusals = 0;
        rig.Radio.EntryWritten += entry =>
        {
            if (Fields.String(entry, "type") == EntryTypes.MessageIn && Interlocked.Increment(ref refusals) == 1)
            {
                throw new StoreBusyException("the event's write refused by the test");
            }
        };
        rig.Fake.Receive(HansKey, "Kun én gang", rig.Script.Time + 1);
        await Wait.Until(() => MessagesIn(rig).Count == 1 && rig.Script.QueuedMessages == 0, "the message_in", () => Seen(rig));
        await Wait.Until(() => rig.Hub.Logs.Lines.Any(line => line.Contains("is in the journal; announcing it failed", StringComparison.Ordinal)), "the line about the event", () => Seen(rig));
        Assert.Equal(1, refusals);
        Assert.Equal(0, rig.Radio.Inbox.Held);
        Assert.DoesNotContain(rig.Hub.Logs.Lines, line => line.Contains("held in memory", StringComparison.Ordinal));

        // The next message goes through the same inbox: the first is still there once.
        rig.Fake.Receive(PeterKey, "Næste", rig.Script.Time + 2);
        await Wait.Until(() => MessagesIn(rig).Count == 2, "the next message_in", () => Seen(rig));
        Assert.Single(MessagesIn(rig), entry => entry.Text == "Kun én gang");
    }

    [Fact]
    public async Task At_a_stop_the_inbox_tries_once_more_and_writes_what_it_holds()
    {
        await using var rig = await RadioRig.StartAsync();
        await DrainedAfterConnect(rig);
        using (StoreHold.Start(rig.Hub))
        {
            rig.Fake.Receive(HansKey, "Før stop", rig.Script.Time + 1);
            await Wait.Until(() => rig.Radio.Inbox.Held == 1, "the message held", () => Seen(rig));
        }

        await rig.Hub.Services.GetRequiredService<IHost>().StopAsync();

        Assert.Equal(["Før stop"], MessagesIn(rig).Select(entry => entry.Text));
        Assert.Equal(0, rig.Radio.Inbox.Held);
        Assert.DoesNotContain(rig.Hub.Logs.Lines, line => line.Contains("are lost", StringComparison.Ordinal));
    }

    [Fact]
    public async Task At_a_stop_what_the_store_still_refuses_is_logged_with_its_texts_and_how_many()
    {
        await using var rig = await RadioRig.StartAsync();
        await DrainedAfterConnect(rig);
        using (StoreHold.Start(rig.Hub))
        {
            rig.Fake.Receive(HansKey, "Tabt et", rig.Script.Time + 1);
            rig.Fake.Receive(PeterKey, "Tabt to", rig.Script.Time + 2);
            await Wait.Until(() => rig.Radio.Inbox.Held == 2, "both held", () => Seen(rig));

            await rig.Hub.Services.GetRequiredService<IHost>().StopAsync();
        }

        var line = Assert.Single(rig.Hub.Logs.Lines, line => line.Contains("not written to the journal before the stop", StringComparison.Ordinal));
        Assert.Contains("2 message(s) the radio heard", line, StringComparison.Ordinal);
        Assert.Contains("Tabt et", line, StringComparison.Ordinal);
        Assert.Contains("Tabt to", line, StringComparison.Ordinal);
        Assert.True(line.IndexOf("Tabt et", StringComparison.Ordinal) < line.IndexOf("Tabt to", StringComparison.Ordinal));
        Assert.Empty(MessagesIn(rig));
    }

    // The connect's contact sync is over and the fake holds no message, so a held message comes
    // from the test's messages and nothing else. (The connect's drain may have found no open
    // operation yet — the rig pushes it while the radio connects — and synced nothing.)
    private static Task DrainedAfterConnect(RadioRig rig)
    {
        return Wait.Until(() => rig.Script.QueuedMessages == 0 && rig.Radio.Contacts.Loaded is not null, "the contacts after connect", () => Seen(rig));
    }

    private static IReadOnlyList<Entry> MessagesIn(RadioRig rig)
    {
        return Entry.From(rig.Hub.Store.EntriesByType(rig.Tenant, EntryTypes.MessageIn));
    }

    // The journal keeps milliseconds: the lower bound of a receive time is cut to one.
    private static DateTimeOffset Millisecond(DateTimeOffset at)
    {
        return Timestamps.Parse(Timestamps.Wire(at));
    }

    private static string Seen(RadioRig rig)
    {
        var complaints = rig.Hub.Logs.Lines
            .Where(line => line.StartsWith("Warning ", StringComparison.Ordinal) || line.StartsWith("Error ", StringComparison.Ordinal))
            .TakeLast(8);
        return $"held {rig.Radio.Inbox.Held}, {MessagesIn(rig).Count} message_in, {rig.Script.QueuedMessages} queued at the fake; hub log: [{string.Join(" | ", complaints)}]";
    }
}
