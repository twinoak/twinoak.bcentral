using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.FakeCompanion;

// The console app's command channel for scripts (P4-07's e2e harness): a TCP port that takes
// one command per connection — the same words as stdin — writes the command's output lines and
// `ok`, and closes. A container's stdin is one `docker attach` per run; this port can be asked
// as often as the test wants. Connections are handled one at a time, in order.
public sealed class ControlPort : IAsyncDisposable
{
    private readonly Func<string, TextWriter, Task> run;
    private readonly ILogger logger;
    private TcpListener? listener;
    private Task? accepting;
    private CancellationTokenSource? stopping;

    public ControlPort(Func<string, TextWriter, Task> run, ILogger logger)
    {
        this.run = run;
        this.logger = logger;
    }

    // The port it listens on (the one asked for, or the one the system gave for 0).
    public int Port => listener is { } open ? ((IPEndPoint)open.LocalEndpoint).Port : throw new InvalidOperationException("not started");

    public void Start(int port, IPAddress address)
    {
        if (listener is not null)
        {
            throw new InvalidOperationException("already started");
        }
        var opened = new TcpListener(address, port);
        opened.Start();
        listener = opened;
        stopping = new CancellationTokenSource();
        accepting = AcceptLoopAsync(opened, stopping.Token);
        logger.LogInformation("control port on {Address}:{Port}: one command per connection, answered with its output and \"ok\"", address, port);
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
        await accepting!;
        stopping.Dispose();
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
                return;
            }
            await HandleAsync(client, cancellationToken);
        }
    }

    // One line in, the command's output and `ok` out, the connection closed. An unreadable line
    // or a closed socket ends the connection with nothing said.
    private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true);
                await using var writer = new StringWriter();
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    return;
                }
                logger.LogInformation("control: {Command}", line);
                await run(line.Trim(), writer);
                writer.WriteLine("ok");
                var answer = Encoding.UTF8.GetBytes(writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal));
                await stream.WriteAsync(answer, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // The caller went away or the port is stopping.
            }
        }
    }
}
