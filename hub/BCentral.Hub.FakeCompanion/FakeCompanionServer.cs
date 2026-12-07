using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BCentral.Hub.FakeCompanion;

// A companion on a TCP port: MeshCore's framing ('<' frames in, '>' frames out), the
// CompanionScript's behaviour, any number of connections. It can go silent (frames read, nothing
// answered — the hub goes blind), drop its connections (the hub reconnects), and receive a
// message from a contact (PUSH_CODE_MSG_WAITING, then the CMD_SYNC_NEXT_MESSAGE drain).
public sealed class FakeCompanionServer : IAsyncDisposable
{
    private readonly ILogger logger;
    private readonly object gate = new();
    private readonly List<Connection> connections = [];
    private TcpListener? listener;
    private Task? accepting;
    private CancellationTokenSource? stopping;
    private int accepted;
    private int dropped;

    public FakeCompanionServer(CompanionScript? script = null, ILogger? logger = null)
    {
        Script = script ?? new CompanionScript();
        this.logger = logger ?? NullLogger.Instance;
    }

    public CompanionScript Script { get; }

    // The port in use; 0 until Start.
    public int Port { get; private set; }

    // True between Start and StopAsync; a stopped server can be started again on the same port.
    public bool Listening => listener is not null;

    // When true, frames are read and counted but never answered.
    public bool Silent { get; set; }

    // Connections accepted since Start.
    public int Accepted
    {
        get
        {
            lock (gate)
            {
                return accepted;
            }
        }
    }

    public int OpenConnections
    {
        get
        {
            lock (gate)
            {
                return connections.Count;
            }
        }
    }

    // Frames read while silent.
    public int Dropped
    {
        get
        {
            lock (gate)
            {
                return dropped;
            }
        }
    }

    // Listens on `port` (0: any free port, read back from Port) at `address` (loopback unless
    // the console app is told otherwise).
    public void Start(int port = 0, IPAddress? address = null)
    {
        if (listener is not null)
        {
            throw new InvalidOperationException("already started");
        }
        var opened = new TcpListener(address ?? IPAddress.Loopback, port);
        opened.Start();
        listener = opened;
        Port = ((IPEndPoint)opened.LocalEndpoint).Port;
        stopping = new CancellationTokenSource();
        accepting = AcceptLoopAsync(opened, stopping.Token);
        logger.LogInformation("fake companion \"{Name}\" listening on {Address}:{Port}", Script.Name, address ?? IPAddress.Loopback, Port);
    }

    public async Task StopAsync()
    {
        var open = listener;
        if (open is null)
        {
            return;
        }
        listener = null;
        stopping!.Cancel();
        open.Stop();
        DropConnections();
        await accepting!;
        stopping.Dispose();
    }

    // Closes every connection; the hub sees its link end and reconnects.
    public void DropConnections()
    {
        List<Connection> open;
        lock (gate)
        {
            open = [.. connections];
        }
        foreach (var connection in open)
        {
            connection.Close();
        }
    }

    // A message from a contact lands on the companion: queued for the drain, MSG_WAITING pushed
    // on every connection. With `snr` the frame is v3 (as current firmware sends), else v1.
    public void Receive(string senderKey, string text, uint? senderTimestamp = null, double? snr = null)
    {
        var timestamp = senderTimestamp ?? Script.Time;
        var frame = snr is null
            ? CompanionFrames.ContactMessageV1Frame(text, senderKey, 0, 0, timestamp)
            : CompanionFrames.ContactMessageV3Frame(text, senderKey, snr.Value, 0, 0, timestamp);
        Script.QueueMessage(frame);
        PushFrame(CompanionFrames.MsgWaitingFrame());
    }

    // The companion hears an advert (P5-04): the node enters its table by itself when there is
    // room, and PUSH_CODE_NEW_ADVERT goes to every connection with the contact as the companion
    // holds it. False when the table was full and the node not in it: nothing is pushed.
    public bool Advert(string publicKey, string name)
    {
        var contact = Script.HearAdvert(publicKey, name);
        if (contact is null)
        {
            return false;
        }
        PushFrame(CompanionFrames.ContactFrame(contact, Push.NewAdvert));
        return true;
    }

    // Any frame, to every connection, now.
    public void PushFrame(byte[] frame)
    {
        List<Connection> open;
        lock (gate)
        {
            open = [.. connections];
        }
        foreach (var connection in open)
        {
            connection.Enqueue(frame, TimeSpan.Zero);
        }
    }

    public ValueTask DisposeAsync()
    {
        return new ValueTask(StopAsync());
    }

    private async Task AcceptLoopAsync(TcpListener open, CancellationToken cancellationToken)
    {
        for (; ; )
        {
            TcpClient client;
            try
            {
                client = await open.AcceptTcpClientAsync(cancellationToken);
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                break;
            }
            var connection = new Connection(this, client, logger);
            lock (gate)
            {
                connections.Add(connection);
                accepted++;
            }
            logger.LogInformation("connection {Number} from {Remote}", Accepted, client.Client.RemoteEndPoint);
            connection.Start(cancellationToken);
        }
        List<Connection> left;
        lock (gate)
        {
            left = [.. connections];
        }
        foreach (var connection in left)
        {
            await connection.Completion;
        }
    }

    private void Handle(byte[] payload, Connection connection)
    {
        if (payload.Length == 0)
        {
            return;
        }
        if (Silent)
        {
            lock (gate)
            {
                dropped++;
            }
            logger.LogInformation("← {Code} ({Bytes} bytes) dropped: silent", Hex.Code(payload[0]), payload.Length);
            return;
        }
        var answer = Script.Reply(payload);
        logger.LogInformation("← {Code} ({Bytes} bytes) → {Answers}", Hex.Code(payload[0]), payload.Length, string.Join(" ", answer.Now.Select(frame => Hex.Code(frame[0]))));
        foreach (var frame in answer.Now)
        {
            connection.Enqueue(frame, TimeSpan.Zero);
        }
        foreach (var later in answer.Later)
        {
            connection.Enqueue(later.Frame, later.Delay);
        }
    }

    private void Remove(Connection connection)
    {
        lock (gate)
        {
            connections.Remove(connection);
        }
    }

    // One client: a read loop that hands '<' frames to the script, a write loop that sends '>'
    // frames when they are due.
    private sealed class Connection
    {
        private readonly FakeCompanionServer server;
        private readonly TcpClient client;
        private readonly NetworkStream stream;
        private readonly ILogger logger;
        private readonly object gate = new();
        private readonly List<(long Due, byte[] Frame)> outgoing = [];
        private readonly SemaphoreSlim signal = new(0);
        private readonly CancellationTokenSource closing = new();

        public Connection(FakeCompanionServer server, TcpClient client, ILogger logger)
        {
            this.server = server;
            this.client = client;
            this.logger = logger;
            client.NoDelay = true;
            stream = client.GetStream();
        }

        public Task Completion { get; private set; } = Task.CompletedTask;

        public void Start(CancellationToken cancellationToken)
        {
            Completion = RunAsync(cancellationToken);
        }

        public void Enqueue(byte[] frame, TimeSpan delay)
        {
            lock (gate)
            {
                outgoing.Add((Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency), frame));
            }
            signal.Release();
        }

        public void Close()
        {
            closing.Cancel();
            client.Close();
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, closing.Token);
            var writing = WriteLoopAsync(linked.Token);
            await ReadLoopAsync(linked.Token);
            linked.Cancel();
            await writing;
            client.Dispose();
            server.Remove(this);
            logger.LogInformation("connection closed");
        }

        private async Task ReadLoopAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[1024];
            byte[] rest = [];
            for (; ; )
            {
                int read;
                try
                {
                    read = await stream.ReadAsync(buffer, cancellationToken);
                }
                catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
                {
                    return;
                }
                if (read == 0)
                {
                    return;
                }
                var extracted = Frames.Extract(Hex.Concat(rest, buffer.AsSpan(0, read)), Wire.FrameToRadio);
                rest = extracted.Rest;
                foreach (var frame in extracted.Frames)
                {
                    server.Handle(frame, this);
                }
            }
        }

        private async Task WriteLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                for (; ; )
                {
                    var (frame, wait) = NextDue();
                    if (frame is not null)
                    {
                        await stream.WriteAsync(Frames.Wrap(frame, Wire.FrameFromRadio), cancellationToken);
                        await stream.FlushAsync(cancellationToken);
                        logger.LogInformation("→ {Code} ({Bytes} bytes)", Hex.Code(frame[0]), frame.Length);
                        continue;
                    }
                    if (wait is null)
                    {
                        await signal.WaitAsync(cancellationToken);
                    }
                    else
                    {
                        await signal.WaitAsync(wait.Value, cancellationToken);
                    }
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // The connection is closing.
            }
        }

        // The frame that is due, or how long until the next one (null: nothing scheduled).
        private (byte[]? Frame, TimeSpan? Wait) NextDue()
        {
            lock (gate)
            {
                if (outgoing.Count == 0)
                {
                    return (null, null);
                }
                var next = 0;
                for (var i = 1; i < outgoing.Count; i++)
                {
                    if (outgoing[i].Due < outgoing[next].Due)
                    {
                        next = i;
                    }
                }
                var now = Stopwatch.GetTimestamp();
                if (outgoing[next].Due <= now)
                {
                    var frame = outgoing[next].Frame;
                    outgoing.RemoveAt(next);
                    return (frame, null);
                }
                return (null, TimeSpan.FromSeconds((outgoing[next].Due - now) / (double)Stopwatch.Frequency));
            }
        }
    }
}
