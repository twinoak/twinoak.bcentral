using System.Threading.Channels;
using BCentral.Hub.Core.Radio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace BCentral.Hub.Tests.Radio;

// An IFrameTransport for tests (the port of fakeTransport.ts): records what was sent, hands out
// the frames a test pushes, and can answer every sent payload through AutoReply.
// ReceiveFrameAsync blocks until a frame is pushed or the transport is closed, like the real ones.
public sealed class FakeTransport : IFrameTransport
{
    private Channel<byte[]> channel = Channel.CreateUnbounded<byte[]>();

    public TransportKind Kind { get; init; } = TransportKind.Tcp;

    public string Description => "fake";

    public List<byte[]> Sent { get; } = [];

    public int ConnectCalls { get; private set; }

    public int DisconnectCalls { get; private set; }

    // Throw from ConnectAsync this many more times (a companion that is still rebooting).
    public int ConnectFailures { get; set; }

    // Frames to deliver in answer to a payload, in order.
    public Func<byte[], IEnumerable<byte[]>>? AutoReply { get; set; }

    public bool IsClosed => channel.Reader.Completion.IsCompleted;

    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        ConnectCalls++;
        if (ConnectFailures > 0)
        {
            ConnectFailures--;
            throw new IOException($"cannot open ({ConnectFailures} more failures to come)");
        }
        channel = Channel.CreateUnbounded<byte[]>();
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        DisconnectCalls++;
        Close();
        return Task.CompletedTask;
    }

    // The device side going away: ReceiveFrameAsync returns null from now on.
    public void Close()
    {
        channel.Writer.TryComplete();
    }

    public Task SendFrameAsync(byte[] payload, CancellationToken cancellationToken)
    {
        Sent.Add(payload);
        if (AutoReply is not null)
        {
            foreach (var frame in AutoReply(payload))
            {
                Push(frame);
            }
        }
        return Task.CompletedTask;
    }

    // A frame from the "companion".
    public void Push(byte[] frame)
    {
        channel.Writer.TryWrite(frame);
    }

    public async Task<byte[]?> ReceiveFrameAsync(CancellationToken cancellationToken)
    {
        while (await channel.Reader.WaitToReadAsync(cancellationToken))
        {
            if (channel.Reader.TryRead(out var frame))
            {
                return frame;
            }
        }
        return null;
    }
}

// Every log line, for assertions.
public sealed class ListLogger : ILogger, ILoggerFactory
{
    private readonly object gate = new();
    private readonly List<string> lines = [];

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (gate)
            {
                return [.. lines];
            }
        }
    }

    public bool Any(string fragment)
    {
        return Lines.Any(line => line.Contains(fragment, StringComparison.Ordinal));
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        return null;
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return true;
    }

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (gate)
        {
            lines.Add($"{logLevel}: {formatter(state, exception)}");
        }
    }

    public ILogger CreateLogger(string categoryName)
    {
        return this;
    }

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }
}

// A clock the test moves by hand.
public sealed class ManualTime : TimeProvider
{
    private DateTimeOffset now;

    public ManualTime(DateTimeOffset start)
    {
        now = start;
    }

    public override DateTimeOffset GetUtcNow()
    {
        return now;
    }

    public void Advance(TimeSpan by)
    {
        now += by;
    }
}

public static class Wait
{
    // Polls a condition that, once true, stays true (connected, closed, a count reached).
    public static async Task Until(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"timed out waiting for: {what}");
            }
            await Task.Delay(10);
        }
    }
}
