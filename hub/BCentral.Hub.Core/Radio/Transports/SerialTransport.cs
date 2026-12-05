using System.IO.Ports;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio.Transports;

// A MeshCore companion on a USB serial port (/dev/ttyACM0 on the box): 115200 baud, DTR and RTS
// asserted (some boards reset when the port opens and want the lines high), then a boot wait
// before the first command so the firmware's start-up output is discarded and not parsed.
public sealed class SerialTransport : StreamFrameTransport
{
    public static readonly TimeSpan DefaultBootWait = TimeSpan.FromMilliseconds(1200);

    private readonly string path;
    private readonly TimeSpan bootWait;
    private SerialPort? port;

    public SerialTransport(string path, ILogger? logger = null, TimeSpan? bootWait = null)
        : base(logger)
    {
        this.path = path;
        this.bootWait = bootWait ?? DefaultBootWait;
    }

    public override TransportKind Kind => TransportKind.Serial;

    public override string Description => $"serial:{path}";

    protected override async Task<Stream> OpenAsync(CancellationToken cancellationToken)
    {
        var opened = new SerialPort(path, Wire.SerialBaudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            DtrEnable = true,
            RtsEnable = true,
            ReadTimeout = SerialPort.InfiniteTimeout,
            WriteTimeout = 5000,
        };
        opened.Open();
        try
        {
            await Task.Delay(bootWait, cancellationToken);
            opened.DiscardInBuffer();
        }
        catch (Exception)
        {
            opened.Dispose();
            throw;
        }
        port = opened;
        Logger.LogInformation("{Transport}: open at {Baud} baud, DTR/RTS asserted, {Wait} ms boot wait", Description, Wire.SerialBaudRate, bootWait.TotalMilliseconds);
        return opened.BaseStream;
    }

    protected override void CloseDevice()
    {
        var open = port;
        port = null;
        open?.Dispose();
    }
}
