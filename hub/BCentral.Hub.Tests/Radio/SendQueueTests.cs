using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio;
using Xunit;

namespace BCentral.Hub.Tests.Radio;

// The send queue on its own (P5-17; P5-04's note): a listener of Changed that throws — in the
// hub the listeners write the `radio` event to the store — must not end the loop. Before the
// guard the first exception inside the loop ended it silently, and every later message waited
// for ever behind a radio that read `connected`.
public sealed class SendQueueTests
{
    private static Entry Message(int n)
    {
        return Entry.From(new JsonObject
        {
            ["id"] = Fixtures.Id(n),
            ["incidentId"] = Fixtures.Incident,
            ["deviceId"] = Fixtures.Device,
            ["deviceSeq"] = n,
            ["timestamp"] = "2026-10-28T19:00:00Z",
            ["clockTrust"] = ClockTrusts.Ntp,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.MessageOut,
            ["transport"] = Transports.Mesh,
            ["counterpartyId"] = Fixtures.Hans,
            ["text"] = "Meld status",
        });
    }

    [Fact]
    public async Task A_listener_that_throws_does_not_end_the_loop_and_the_next_message_still_goes()
    {
        var logger = new ListLogger();
        var transmitted = new ConcurrentQueue<string>();
        var queue = new SendQueue(
            new RadioOptions { Gap = TimeSpan.Zero },
            TimeProvider.System,
            () => true,
            (item, _) =>
            {
                transmitted.Enqueue(item.MessageId);
                return Task.FromResult<string?>(null);
            },
            logger);
        var calls = 0;
        var failing = true;
        queue.Changed += () =>
        {
            Interlocked.Increment(ref calls);
            if (Volatile.Read(ref failing))
            {
                throw new InvalidOperationException("the store is locked");
            }
        };
        queue.Start();
        try
        {
            // The enqueue itself tells the listeners, on the caller's thread: it must not throw,
            // and it must still wake the loop.
            var first = Message(1);
            queue.Enqueue([(first, "Thomas")]);
            await Wait.Until(() => transmitted.Contains(first.Id), "the first message handed to the outbox");
            await Wait.Until(() => queue.Snapshot.Phase == QueuePhase.Idle, "the queue idle again after the first message");

            // The loop is alive: the next message goes.
            var second = Message(2);
            queue.Enqueue([(second, "Thomas")]);
            await Wait.Until(() => transmitted.Contains(second.Id), "the second message handed to the outbox", () => string.Join(", ", transmitted));

            Assert.Equal([first.Id, second.Id], transmitted);
            Assert.True(Volatile.Read(ref calls) >= 4, "the listener was told of every change");
            Assert.True(logger.Any("a listener of the send queue failed; the queue goes on"));

            // A listener that has mended is told again, as before.
            Volatile.Write(ref failing, false);
            var before = Volatile.Read(ref calls);
            var fourth = Message(4);
            queue.Enqueue([(fourth, "Thomas")]);
            await Wait.Until(() => transmitted.Contains(fourth.Id), "the fourth message handed to the outbox");
            Assert.True(Volatile.Read(ref calls) > before);
        }
        finally
        {
            await queue.StopAsync();
        }
        Assert.Equal(QueuePhase.Idle, queue.Snapshot.Phase);
    }
}
