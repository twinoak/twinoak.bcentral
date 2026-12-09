using BCentral.Hub.Core.Journal;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio;

// idle     nothing waiting, nothing in flight
// paused   messages waiting, no radio connected
// gap      waiting for the configured gap since the last transmission ended
// sending  a message has been handed to the outbox and has not come back yet
public enum QueuePhase
{
    Idle,
    Paused,
    Gap,
    Sending,
}

// One message in the queue, with the operator whose request put it there (the operator on the
// status changes of its run; `hub` for a message restored on start).
public sealed record QueueItem(string MessageId, string IncidentId, string CounterpartyId, string Operator);

// The messages sharing one batchId (a single send is a batch of its own keyed by the message
// id), in transmission order.
public sealed record QueueBatch(string Id, DateTimeOffset CreatedAt, bool Restored, IReadOnlyList<string> MessageIds);

// What the queue looks like right now (the contract's QueueState without the outbox's part).
public sealed record QueueSnapshot(
    QueuePhase Phase,
    IReadOnlyList<string> Waiting,
    string? Sending,
    DateTimeOffset? NextTransmissionAt,
    // Newest first.
    IReadOnlyList<QueueBatch> Batches,
    IReadOnlyDictionary<string, string> Errors)
{
    public static string PhaseWord(QueuePhase phase)
    {
        return phase switch
        {
            QueuePhase.Idle => "idle",
            QueuePhase.Paused => "paused",
            QueuePhase.Gap => "gap",
            QueuePhase.Sending => "sending",
            _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null),
        };
    }
}

// The send-to-all queue (the port of app/src/radio/sendQueue.svelte.ts, P0-08 / P1-01 / P3-08):
// the messages of a batch, one message_out per recipient, handed to the outbox one by one with
// the configured gap between transmissions; paused while no radio is connected and resumed on
// connect; a waiting message can be taken out again (cancel). The queue stores nothing: a batch
// is the in-memory list of message ids sharing one batchId, every status is derived from the
// journal, and on start the pending messages are found in the store and queued again under
// their own batchId. The loop is one plain async method: take the head, wait out the gap, wait
// for a radio, hand the message over, await its end, repeat.
public sealed class SendQueue
{
    private readonly RadioOptions options;
    private readonly TimeProvider time;
    private readonly Func<bool> radioReady;
    // Transmits one item; returns what the outbox refused (nothing written), or null.
    private readonly Func<QueueItem, CancellationToken, Task<string?>> transmit;
    private readonly ILogger logger;
    private readonly object gate = new();
    private readonly List<QueueItem> waiting = [];
    private readonly List<QueueBatch> batches = [];
    private readonly Dictionary<string, string> errors = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim wake = new(0);
    private readonly CancellationTokenSource stopping = new();
    private Task? loop;
    private QueuePhase phase = QueuePhase.Idle;
    private string? sending;
    private DateTimeOffset? nextTransmissionAt;
    private DateTimeOffset? lastFinishedAt;

    public SendQueue(RadioOptions options, TimeProvider time, Func<bool> radioReady, Func<QueueItem, CancellationToken, Task<string?>> transmit, ILogger logger)
    {
        this.options = options;
        this.time = time;
        this.radioReady = radioReady;
        this.transmit = transmit;
        this.logger = logger;
    }

    // Membership or phase changed.
    public event Action? Changed;

    public QueueSnapshot Snapshot
    {
        get
        {
            lock (gate)
            {
                return new QueueSnapshot(
                    phase,
                    waiting.Select(item => item.MessageId).ToList(),
                    sending,
                    nextTransmissionAt,
                    [.. batches],
                    new Dictionary<string, string>(errors, StringComparer.Ordinal));
            }
        }
    }

    // Waiting its turn, or handed to the outbox and not back yet.
    public bool Holds(string messageId)
    {
        lock (gate)
        {
            return sending == messageId || waiting.Any(item => item.MessageId == messageId);
        }
    }

    public bool IsWaiting(string messageId)
    {
        lock (gate)
        {
            return waiting.Any(item => item.MessageId == messageId);
        }
    }

    // Starts the loop; the service calls it once on start.
    public void Start()
    {
        lock (gate)
        {
            loop ??= RunAsync();
        }
    }

    public async Task StopAsync()
    {
        Task? running;
        lock (gate)
        {
            running = loop;
        }
        if (!stopping.IsCancellationRequested)
        {
            stopping.Cancel();
        }
        wake.Release();
        if (running is not null)
        {
            await running;
        }
    }

    // A radio connected: the paused loop goes on.
    public void Resume()
    {
        wake.Release();
    }

    // Queues stored mesh message_out entries in the given order. Messages sharing a batchId form
    // one batch (a batch the queue already knows is extended); one without a batchId is a batch
    // of its own. Refuses a message that is not a mesh message_out or is already held.
    public IReadOnlyList<QueueBatch> Enqueue(IReadOnlyList<(Entry Message, string Operator)> messages, bool restored = false)
    {
        if (messages.Count == 0)
        {
            throw new RadioRefusedException(400, RadioErrorCodes.NoRecipients, "No recipients.");
        }
        var touched = new List<QueueBatch>();
        lock (gate)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (message, _) in messages)
            {
                if (message.Type != EntryTypes.MessageOut || message.Transport != Journal.Transports.Mesh || message.CounterpartyId is null)
                {
                    throw new RadioRefusedException(409, RadioErrorCodes.WrongStatus, "Only a mesh message_out can be queued.");
                }
                if (sending == message.Id || waiting.Any(item => item.MessageId == message.Id) || !seen.Add(message.Id))
                {
                    throw new RadioRefusedException(409, RadioErrorCodes.AlreadyQueued, "The queue already holds this message.");
                }
            }
            var now = time.GetUtcNow();
            foreach (var (message, operatorName) in messages)
            {
                var batchId = message.BatchId ?? message.Id;
                var index = batches.FindIndex(batch => batch.Id == batchId);
                QueueBatch batch;
                if (index >= 0)
                {
                    var existing = batches[index];
                    batch = existing.MessageIds.Contains(message.Id) ? existing : existing with { MessageIds = [.. existing.MessageIds, message.Id] };
                    batches[index] = batch;
                }
                else
                {
                    batch = new QueueBatch(batchId, now, restored, [message.Id]);
                    batches.Insert(0, batch);
                }
                touched.RemoveAll(b => b.Id == batch.Id);
                touched.Add(batch);
                errors.Remove(message.Id);
                waiting.Add(new QueueItem(message.Id, message.IncidentId, message.CounterpartyId!, operatorName));
            }
        }
        foreach (var batch in touched)
        {
            logger.LogInformation("batch {Batch}: {Count} message(s) queued{Restored}", batch.Id, batch.MessageIds.Count, batch.Restored ? " (restored)" : "");
        }
        Notify();
        wake.Release();
        return touched;
    }

    // Takes a waiting message out (P3-08). False when the queue does not hold it waiting; a
    // message handed to the outbox is the outbox's to let go of.
    public bool Cancel(string messageId)
    {
        lock (gate)
        {
            var removed = waiting.RemoveAll(item => item.MessageId == messageId);
            if (removed == 0)
            {
                return false;
            }
        }
        logger.LogInformation("{Message} cancelled while waiting", messageId);
        Notify();
        wake.Release();
        return true;
    }

    // Tells the listeners. A handler that throws — they write the `radio` event to the store —
    // must not end the loop: every later message would wait for ever behind a radio that reads
    // `connected` (P5-17; the same guard as RadioService's background work, P5-04). It is logged
    // and the queue goes on; the next change tells the listeners again.
    private void Notify()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception error)
        {
            logger.LogError(error, "a listener of the send queue failed; the queue goes on");
        }
    }

    private QueueItem? Head()
    {
        lock (gate)
        {
            return waiting.Count == 0 ? null : waiting[0];
        }
    }

    private void SetPhase(QueuePhase value, DateTimeOffset? next = null)
    {
        bool changed;
        lock (gate)
        {
            changed = phase != value || nextTransmissionAt != next;
            phase = value;
            nextTransmissionAt = next;
        }
        if (changed)
        {
            Notify();
        }
    }

    private async Task RunAsync()
    {
        var token = stopping.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var head = Head();
                if (head is null)
                {
                    SetPhase(QueuePhase.Idle);
                    await wake.WaitAsync(token);
                    continue;
                }
                if (lastFinishedAt is not null)
                {
                    var until = lastFinishedAt.Value + options.Gap;
                    if (time.GetUtcNow() < until)
                    {
                        SetPhase(QueuePhase.Gap, until);
                        await SleepUntilAsync(until, token);
                    }
                }
                if (token.IsCancellationRequested)
                {
                    break;
                }
                // The only way out of paused is a connect (Resume) or a cancel that empties the
                // queue; a connect that fails leaves the radio disconnected and the queue waiting.
                while (!radioReady() && Head() is not null && !token.IsCancellationRequested)
                {
                    SetPhase(QueuePhase.Paused);
                    await wake.WaitAsync(token);
                }
                if (token.IsCancellationRequested)
                {
                    break;
                }
                // The head may have been cancelled during a wait: start over on the current head.
                QueueItem? taken;
                lock (gate)
                {
                    taken = waiting.Count > 0 && waiting[0].MessageId == head.MessageId ? waiting[0] : null;
                    if (taken is not null)
                    {
                        waiting.RemoveAt(0);
                        sending = taken.MessageId;
                    }
                }
                if (taken is null)
                {
                    continue;
                }
                SetPhase(QueuePhase.Sending);
                string? refused = null;
                try
                {
                    refused = await transmit(taken, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    refused = error.Message;
                }
                lock (gate)
                {
                    sending = null;
                    lastFinishedAt = time.GetUtcNow();
                    if (refused is not null)
                    {
                        errors[taken.MessageId] = refused;
                    }
                }
                if (refused is not null)
                {
                    logger.LogWarning("{Message} refused by the outbox: {Reason}", taken.MessageId, refused);
                }
                Notify();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopping.
        }
        finally
        {
            lock (gate)
            {
                sending = null;
                nextTransmissionAt = null;
                phase = QueuePhase.Idle;
            }
            Notify();
        }
    }

    // Returns when the clock has reached `until` or the queue was woken (a cancel re-reads the
    // head) or stopped. A wake that comes early goes round once more, so the gap holds.
    private async Task SleepUntilAsync(DateTimeOffset until, CancellationToken token)
    {
        for (; ; )
        {
            var remaining = until - time.GetUtcNow();
            if (remaining <= TimeSpan.Zero || token.IsCancellationRequested)
            {
                return;
            }
            if (await wake.WaitAsync(remaining, token))
            {
                // Woken: a cancel may have changed the head; the loop re-reads it after the gap.
                if (Head() is null)
                {
                    return;
                }
            }
        }
    }
}
