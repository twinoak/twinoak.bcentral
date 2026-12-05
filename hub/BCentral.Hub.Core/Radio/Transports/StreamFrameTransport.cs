using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BCentral.Hub.Core.Radio.Transports;

// A frame transport over a byte stream: the serial port's and the TCP socket's streams both
// carry the '<' / '>' framing of Frames. Chunks are read as they come, frames extracted, the
// remainder kept for the next chunk (serial.ts: MeshCoreSerial.receiveFrame).
public abstract class StreamFrameTransport : IFrameTransport
{
    private readonly byte[] buffer = new byte[1024];
    private readonly Queue<byte[]> frames = new();
    private readonly SemaphoreSlim sendLock = new(1, 1);
    private volatile Stream? stream;
    private byte[] rest = [];

    protected StreamFrameTransport(ILogger? logger)
    {
        Logger = logger ?? NullLogger.Instance;
    }

    protected ILogger Logger { get; }

    public abstract TransportKind Kind { get; }

    public abstract string Description { get; }

    public bool IsOpen => stream is not null;

    // Opens the device and returns its stream.
    protected abstract Task<Stream> OpenAsync(CancellationToken cancellationToken);

    // Closes the device behind the stream.
    protected abstract void CloseDevice();

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (stream is not null)
        {
            throw new InvalidOperationException($"{Description}: already connected");
        }
        rest = [];
        frames.Clear();
        stream = await OpenAsync(cancellationToken);
    }

    // Closes the stream; a pending read ends with null. The next ConnectAsync opens anew.
    public Task DisconnectAsync()
    {
        var open = stream;
        stream = null;
        if (open is not null)
        {
            open.Dispose();
            CloseDevice();
            Logger.LogInformation("{Transport}: closed", Description);
        }
        return Task.CompletedTask;
    }

    public async Task SendFrameAsync(byte[] payload, CancellationToken cancellationToken)
    {
        var open = stream ?? throw new CompanionClosedException();
        var frame = Frames.Wrap(payload);
        await sendLock.WaitAsync(cancellationToken);
        try
        {
            await open.WriteAsync(frame, cancellationToken);
            await open.FlushAsync(cancellationToken);
        }
        finally
        {
            sendLock.Release();
        }
    }

    public async Task<byte[]?> ReceiveFrameAsync(CancellationToken cancellationToken)
    {
        while (frames.Count == 0)
        {
            var open = stream;
            if (open is null)
            {
                return null;
            }
            int read;
            try
            {
                read = await open.ReadAsync(buffer, cancellationToken);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (stream is null)
                {
                    // Closed by DisconnectAsync while the read was pending: an orderly end.
                    return null;
                }
                // The device went away from under the port (unplugged, reset) or the socket broke.
                throw new IOException($"{Description}: read failed: {error.Message}", error);
            }
            if (read == 0)
            {
                return null;
            }
            var extracted = Frames.Extract(Hex.Concat(rest, buffer.AsSpan(0, read)));
            rest = extracted.Rest;
            foreach (var frame in extracted.Frames)
            {
                frames.Enqueue(frame);
            }
        }
        return frames.Dequeue();
    }
}
