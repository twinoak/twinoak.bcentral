using System.Diagnostics;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BCentral.Hub.Core.Radio;

public sealed class CompanionLinkOptions
{
    // How long a command waits for its expected response.
    public TimeSpan DefaultTimeout { get; init; } = Wire.DefaultTimeout;

    // How many pushes the inbox keeps when nobody drains it; the oldest are dropped.
    public int InboxLimit { get; init; } = CompanionLink.DefaultInboxLimit;

    // The least time between the end of one command exchange and the start of the next. Zero
    // (the default) is the TypeScript class's behaviour; a board that drops a command sent on
    // the heels of its last answer gets a few milliseconds here.
    public TimeSpan QuietPeriod { get; init; } = TimeSpan.Zero;
}

// Who the companion is: the device query's answer (null when the firmware predates
// CMD_DEVICE_QUERY and answered ERR) and the self info from CMD_APP_START.
public sealed record CompanionIdentity(DeviceInfo? Device, SelfInfo Self);

// The companion's clock before, what we sent, and what it reads afterwards, epoch seconds. The
// companion's clock only moves forward: a set that would turn it back is ignored by the
// firmware, which is why After is reported rather than assumed.
public sealed record SetTimeResult(uint Before, uint Requested, uint After);

public enum NextMessageKind
{
    // A direct message from a contact.
    Contact,
    // A channel message (not parsed beyond its code; channels are out of BCentral's model).
    Channel,
    // Nothing left in the companion's queue.
    Empty,
}

// What one CMD_SYNC_NEXT_MESSAGE hands back.
public sealed record NextMessage(NextMessageKind Kind, ContactMessage? Message, byte[]? Frame)
{
    public static readonly NextMessage Empty = new(NextMessageKind.Empty, null, null);
}

// One command at a time over one transport (serial.ts: CompanionLink and the companion*
// operations). Start() runs the read loop: pushes go to the inbox (and PushReceived),
// responses to whoever is waiting in AwaitResponseAsync. A response that nobody waits for is
// logged and dropped, so a late answer never becomes the next command's.
public sealed class CompanionLink
{
    public const int DefaultInboxLimit = 100;

    private readonly IFrameTransport transport;
    private readonly CompanionLinkOptions options;
    private readonly ILogger logger;
    private readonly object gate = new();
    private readonly Queue<byte[]> responses = new();
    private readonly List<byte[]> inbox = [];
    private readonly List<TaskCompletionSource> waiters = [];
    private readonly SemaphoreSlim commandLock = new(1, 1);
    private Task? loop;
    private bool closed;
    private long lastExchangeEnded;

    public CompanionLink(IFrameTransport transport, CompanionLinkOptions? options = null, ILogger? logger = null)
    {
        this.transport = transport;
        this.options = options ?? new CompanionLinkOptions();
        this.logger = logger ?? NullLogger.Instance;
    }

    public IFrameTransport Transport => transport;

    public bool IsClosed
    {
        get
        {
            lock (gate)
            {
                return closed;
            }
        }
    }

    // The read loop's task; completed once the transport has closed and Closed has been raised.
    public Task Completion => loop ?? Task.CompletedTask;

    // The pushes nobody has taken yet, oldest first.
    public IReadOnlyList<byte[]> Inbox
    {
        get
        {
            lock (gate)
            {
                return [.. inbox];
            }
        }
    }

    // Every frame the companion sends, pushes and responses alike; the blind timer hangs on it.
    public event Action<byte[]>? FrameReceived;

    // Push frames only (code >= 0x80). They also land in the inbox.
    public event Action<byte[]>? PushReceived;

    // The transport has closed; no more frames will come. The exception is the read failure that
    // ended the loop, or null when the stream ended cleanly.
    public event Action<Exception?>? Closed;

    // Starts the read loop; returns at once.
    public void Start()
    {
        if (loop is not null)
        {
            return;
        }
        loop = RunAsync();
    }

    private async Task RunAsync()
    {
        Exception? failure = null;
        for (; ; )
        {
            byte[]? frame;
            try
            {
                frame = await transport.ReceiveFrameAsync(CancellationToken.None);
            }
            catch (Exception error)
            {
                // Whatever the transport threw, the link is over; Closed carries it.
                logger.LogWarning("receive failed: {Error}", error.Message);
                failure = error;
                frame = null;
            }
            if (frame is null)
            {
                break;
            }
            HandleFrame(frame);
        }
        lock (gate)
        {
            closed = true;
        }
        WakeAll();
        Closed?.Invoke(failure);
    }

    // Also the entry point for tests that feed frames without a transport loop.
    public void HandleFrame(byte[] frame)
    {
        if (frame.Length == 0)
        {
            return;
        }
        FrameReceived?.Invoke(frame);
        if (Frames.IsPush(frame[0]))
        {
            lock (gate)
            {
                inbox.Add(frame);
                while (inbox.Count > options.InboxLimit)
                {
                    inbox.RemoveAt(0);
                }
            }
            PushReceived?.Invoke(frame);
            WakeAll();
            return;
        }
        lock (gate)
        {
            responses.Enqueue(frame);
        }
        WakeAll();
    }

    // Takes every push out of the inbox, oldest first.
    public IReadOnlyList<byte[]> TakePushes()
    {
        lock (gate)
        {
            var taken = inbox.ToArray();
            inbox.Clear();
            return taken;
        }
    }

    private void WakeAll()
    {
        List<TaskCompletionSource> waking;
        lock (gate)
        {
            waking = [.. waiters];
            waiters.Clear();
        }
        foreach (var waiter in waking)
        {
            waiter.TrySetResult();
        }
    }

    // Registers for the next frame before the queues are read, so a frame that arrives in
    // between wakes the caller instead of being missed.
    private TaskCompletionSource Register()
    {
        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            waiters.Add(waiter);
        }
        return waiter;
    }

    private void Unregister(TaskCompletionSource waiter)
    {
        lock (gate)
        {
            waiters.Remove(waiter);
        }
    }

    private static async Task WaitForWakeAsync(TaskCompletionSource waiter, TimeSpan remaining, CancellationToken cancellationToken)
    {
        try
        {
            await waiter.Task.WaitAsync(remaining, cancellationToken);
        }
        catch (TimeoutException)
        {
            // The caller re-checks its deadline.
        }
    }

    // Serialises command exchanges: the holder may send and await several frames (the contact
    // list is one command and many responses). Dispose the result to release.
    public async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken = default)
    {
        await commandLock.WaitAsync(cancellationToken);
        if (options.QuietPeriod > TimeSpan.Zero && lastExchangeEnded != 0)
        {
            var since = Stopwatch.GetElapsedTime(lastExchangeEnded);
            if (since < options.QuietPeriod)
            {
                try
                {
                    await Task.Delay(options.QuietPeriod - since, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    commandLock.Release();
                    throw;
                }
            }
        }
        return new Releaser(this);
    }

    private void Release()
    {
        lastExchangeEnded = Stopwatch.GetTimestamp();
        commandLock.Release();
    }

    // Sends one payload. Responses still queued from an earlier exchange are dropped first.
    public async Task SendFrameAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (closed)
            {
                throw new CompanionClosedException();
            }
            responses.Clear();
        }
        await transport.SendFrameAsync(payload, cancellationToken);
    }

    // Waits for the next response whose code is in `expected`. RESP_CODE_ERR throws
    // CompanionErrorException; other responses are logged and skipped; pushes never count (the
    // read loop routes them to the inbox before they get here).
    public async Task<byte[]> AwaitResponseAsync(byte[] expected, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var limit = timeout ?? options.DefaultTimeout;
        var started = Stopwatch.GetTimestamp();
        for (; ; )
        {
            var waiter = Register();
            try
            {
                while (TryDequeueResponse(out var frame))
                {
                    var code = frame[0];
                    if (Array.IndexOf(expected, code) >= 0)
                    {
                        return frame;
                    }
                    if (code == Resp.Err)
                    {
                        throw new CompanionErrorException(ErrorResponse.Parse(frame));
                    }
                    logger.LogDebug("dropped unexpected response {Code} ({Bytes} bytes)", Hex.Code(code), frame.Length);
                }
                if (IsClosed)
                {
                    throw new CompanionClosedException();
                }
                var remaining = limit - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                {
                    throw new CompanionTimeoutException(expected, limit);
                }
                await WaitForWakeAsync(waiter, remaining, cancellationToken);
            }
            finally
            {
                Unregister(waiter);
            }
        }
    }

    private bool TryDequeueResponse(out byte[] frame)
    {
        lock (gate)
        {
            return responses.TryDequeue(out frame!);
        }
    }

    // One command, one response: send, then wait for one of the expected codes.
    public async Task<byte[]> CommandAsync(byte[] payload, byte[] expected, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        using (await AcquireAsync(cancellationToken))
        {
            await SendFrameAsync(payload, cancellationToken);
            return await AwaitResponseAsync(expected, timeout, cancellationToken);
        }
    }

    // The oldest push with that code: out of the inbox if one is there, else the next one to
    // arrive within the timeout. The push is taken out of the inbox.
    public async Task<byte[]> WaitForPushAsync(byte code, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var limit = timeout ?? options.DefaultTimeout;
        var started = Stopwatch.GetTimestamp();
        for (; ; )
        {
            var waiter = Register();
            try
            {
                lock (gate)
                {
                    var index = inbox.FindIndex(frame => frame[0] == code);
                    if (index >= 0)
                    {
                        var found = inbox[index];
                        inbox.RemoveAt(index);
                        return found;
                    }
                    if (closed)
                    {
                        throw new CompanionClosedException();
                    }
                }
                var remaining = limit - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                {
                    throw new CompanionTimeoutException([code], limit);
                }
                await WaitForWakeAsync(waiter, remaining, cancellationToken);
            }
            finally
            {
                Unregister(waiter);
            }
        }
    }

    public Task CloseAsync()
    {
        return transport.DisconnectAsync();
    }

    // --- companion operations ---------------------------------------------------------------

    // Who the companion is: device query first (so the firmware knows the protocol version we
    // speak), then app start for the self info.
    public async Task<CompanionIdentity> QueryAsync(string appName, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        DeviceInfo? device = null;
        try
        {
            var frame = await CommandAsync(Payloads.DeviceQuery(), [Resp.DeviceInfo], timeout, cancellationToken);
            device = DeviceInfo.Parse(frame);
        }
        catch (CompanionErrorException)
        {
            // Firmware that predates CMD_DEVICE_QUERY answers ERR; the self info still comes.
        }
        var self = await CommandAsync(Payloads.AppStart(appName), [Resp.SelfInfo], timeout, cancellationToken);
        return new CompanionIdentity(device, SelfInfo.Parse(self));
    }

    public async Task<uint> GetTimeAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var frame = await CommandAsync(Payloads.GetTime(), [Resp.CurrTime], timeout, cancellationToken);
        return CurrentTime.Parse(frame);
    }

    // What the firmware says about its GNSS fix (P5-06): the CLI line `gps fix` through
    // CMD_RUN_CLI_COMMAND. A firmware older than Wire.CliProtocolVersion answers ERR
    // (CompanionErrorException); the caller does not ask one.
    public async Task<GnssFixReply> GetGnssFixAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var frame = await CommandAsync(Payloads.CliCommand(GnssFixReply.Command), [Resp.CliReply], timeout, cancellationToken);
        return GnssFixReply.Parse(frame);
    }

    // Sets the companion's clock and reads it back; the caller logs the result.
    public async Task<SetTimeResult> SetTimeAsync(uint epochSeconds, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var before = await GetTimeAsync(timeout, cancellationToken);
        await CommandAsync(Payloads.SetTime(epochSeconds), [Resp.Ok], timeout, cancellationToken);
        var after = await GetTimeAsync(timeout, cancellationToken);
        return new SetTimeResult(before, epochSeconds, after);
    }

    // The companion's whole contact list: CONTACTS_START, then one CONTACT per entry, then
    // END_OF_CONTACTS. Holds the link for the whole stream.
    public async Task<IReadOnlyList<Contact>> GetContactsAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var contacts = new List<Contact>();
        using (await AcquireAsync(cancellationToken))
        {
            await SendFrameAsync(Payloads.GetContacts(), cancellationToken);
            await AwaitResponseAsync([Resp.ContactsStart], timeout, cancellationToken);
            for (; ; )
            {
                var frame = await AwaitResponseAsync([Resp.Contact, Resp.EndOfContacts], timeout, cancellationToken);
                if (frame[0] == Resp.EndOfContacts)
                {
                    break;
                }
                contacts.Add(Contact.Parse(frame));
            }
        }
        return contacts;
    }

    // Pulls the next received message out of the companion's queue. The companion keeps a
    // message until it has been synced, so the caller loops until Empty.
    public async Task<NextMessage> NextMessageAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var frame = await CommandAsync(
            Payloads.SyncNextMessage(),
            [Resp.ContactMsgRecv, Resp.ContactMsgRecvV3, Resp.ChannelMsgRecv, Resp.ChannelMsgRecvV3, Resp.NoMoreMessages],
            timeout,
            cancellationToken);
        return frame[0] switch
        {
            Resp.ContactMsgRecv or Resp.ContactMsgRecvV3 => new NextMessage(NextMessageKind.Contact, ContactMessage.Parse(frame), frame),
            Resp.ChannelMsgRecv or Resp.ChannelMsgRecvV3 => new NextMessage(NextMessageKind.Channel, null, frame),
            _ => NextMessage.Empty,
        };
    }

    // Hands a text to the companion; SENT says it went on the air, the ack comes later as a
    // PUSH_CODE_SEND_CONFIRMED with Sent.ExpectedAck (WaitForPushAsync).
    public async Task<Sent> SendTextAsync(string publicKey, string text, uint timestamp, byte attempt = 0, byte txtType = TxtType.Plain, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var frame = await CommandAsync(Payloads.TextMessage(publicKey, text, timestamp, attempt, txtType), [Resp.Sent], timeout, cancellationToken);
        return Sent.Parse(frame);
    }

    // Loads or updates a contact in the companion's table (P4-05 keeps it equal to the register's
    // keyed entries). ERR 3 (ErrCode.TableFull) is the companion's table being full.
    public async Task AddContactAsync(string publicKey, string name, byte type = AdvType.Chat, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        await CommandAsync(Payloads.AddContact(publicKey, name, type), [Resp.Ok], timeout, cancellationToken);
    }

    // Takes a contact out of the companion's table (P5-04: a contact the companion learned by
    // itself gives its slot to the register). ERR 2 (ErrCode.NotFound) is "no such key".
    public async Task RemoveContactAsync(string publicKey, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        await CommandAsync(Payloads.RemoveContact(publicKey), [Resp.Ok], timeout, cancellationToken);
    }

    private sealed class Releaser : IDisposable
    {
        private CompanionLink? link;

        public Releaser(CompanionLink link)
        {
            this.link = link;
        }

        public void Dispose()
        {
            var held = link;
            link = null;
            held?.Release();
        }
    }
}
