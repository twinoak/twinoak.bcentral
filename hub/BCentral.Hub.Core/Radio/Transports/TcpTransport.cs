using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio.Transports;

// A MeshCore companion over TCP (the firmware's WiFi companion, and the fake companion): the
// same '<' / '>' frames as the serial port, on a socket.
public sealed class TcpTransport : StreamFrameTransport
{
    private readonly string host;
    private readonly int port;
    private TcpClient? client;

    public TcpTransport(string host, int port, ILogger? logger = null)
        : base(logger)
    {
        this.host = host;
        this.port = port;
    }

    public override TransportKind Kind => TransportKind.Tcp;

    public override string Description => $"tcp:{host}:{port}";

    protected override async Task<Stream> OpenAsync(CancellationToken cancellationToken)
    {
        var opened = new TcpClient { NoDelay = true };
        try
        {
            await opened.ConnectAsync(host, port, cancellationToken);
        }
        catch (Exception)
        {
            opened.Dispose();
            throw;
        }
        client = opened;
        Logger.LogInformation("{Transport}: connected", Description);
        return opened.GetStream();
    }

    protected override void CloseDevice()
    {
        var open = client;
        client = null;
        open?.Dispose();
    }
}
