using System.Diagnostics;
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

// A clock the test moves by hand; its monotonic timestamp moves with it (ticks since the start).
public sealed class ManualTime : TimeProvider
{
    private readonly DateTimeOffset start;
    private DateTimeOffset now;

    public ManualTime(DateTimeOffset start)
    {
        this.start = start;
        now = start;
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow()
    {
        return now;
    }

    public override long GetTimestamp()
    {
        return (now - start).Ticks;
    }

    public void Advance(TimeSpan by)
    {
        now += by;
    }
}

public static class Wait
{
    // How long a wait lasts before it fails the test: generous, because a wait that is right ends
    // as soon as its condition holds and only a wait that fails takes this long (P4-22).
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    // Polls a condition that, once true, stays true (connected, closed, a count reached). `seen`
    // describes what there was instead, for the message of a wait that failed.
    public static async Task Until(Func<bool> condition, string what, Func<string>? seen = null)
    {
        var started = Stopwatch.GetTimestamp();
        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(started) > Limit)
            {
                Assert.Fail($"timed out after {Limit.TotalSeconds} s waiting for: {what}{(seen is null ? "" : $"; saw {seen()}")}");
            }
            await Task.Delay(10);
        }
    }
}
