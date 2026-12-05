using System.Globalization;
using BCentral.Hub.Core.Radio.Protocol;
using BCentral.Hub.Core.Radio.Transports;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio;

// Where the companion is: BCENTRAL_RADIO=serial:/dev/ttyACM0 | tcp:host:port | none.
public sealed record RadioEndpoint(TransportKind Kind, string Address, int Port)
{
    public override string ToString()
    {
        return Kind == TransportKind.Serial ? $"serial:{Address}" : $"tcp:{Address}:{Port}";
    }

    public IFrameTransport CreateTransport(ILogger? logger = null)
    {
        return Kind == TransportKind.Serial
            ? new SerialTransport(Address, logger)
            : new TcpTransport(Address, Port, logger);
    }

    // null for "none" (and for nothing configured); anything else must be one of the two forms.
    public static RadioEndpoint? Parse(string? text)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || value == "none")
        {
            return null;
        }
        if (value.StartsWith("serial:", StringComparison.Ordinal))
        {
            var path = value["serial:".Length..];
            if (path.Length == 0)
            {
                throw new ArgumentException($"{RadioOptions.RadioVariable}: serial: needs a device path, e.g. serial:/dev/ttyACM0");
            }
            return new RadioEndpoint(TransportKind.Serial, path, 0);
        }
        if (value.StartsWith("tcp:", StringComparison.Ordinal))
        {
            var rest = value["tcp:".Length..];
            var colon = rest.LastIndexOf(':');
            if (colon <= 0
                || !int.TryParse(rest[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
                || port is < 1 or > 65535)
            {
                throw new ArgumentException($"{RadioOptions.RadioVariable}: tcp: needs host:port, e.g. tcp:localhost:5000");
            }
            return new RadioEndpoint(TransportKind.Tcp, rest[..colon], port);
        }
        throw new ArgumentException($"{RadioOptions.RadioVariable} must be none, serial:<device> or tcp:<host>:<port>, not '{value}'");
    }
}

// The radio supervisor's settings. The hub reads them from the environment (P4-05 wires
// FromEnvironment into HubOptions); the tests set them directly.
public sealed class RadioOptions
{
    public const string RadioVariable = "BCENTRAL_RADIO";
    public const string BlindMinutesVariable = "BCENTRAL_RADIO_BLIND_MINUTES";

    public static readonly TimeSpan DefaultBlindAfter = TimeSpan.FromMinutes(15);

    // The wait before each reconnect attempt after a lost link; the last one repeats (P1-07).
    public static readonly IReadOnlyList<TimeSpan> DefaultReconnectDelays =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    // A companion clock further than this from the hub's is logged as a warning.
    public static readonly TimeSpan ClockDriftLimit = TimeSpan.FromSeconds(60);

    // null: no radio on this hub.
    public RadioEndpoint? Endpoint { get; init; }

    // Connected but nothing heard for longer than this is `blind`.
    public TimeSpan BlindAfter { get; init; } = DefaultBlindAfter;

    public IReadOnlyList<TimeSpan> ReconnectDelays { get; init; } = DefaultReconnectDelays;

    // How often the supervisor re-reads the clock while connected, so the blind flip happens
    // without a frame.
    public TimeSpan Tick { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan CommandTimeout { get; init; } = Wire.DefaultTimeout;

    // What CMD_APP_START announces.
    public string AppName { get; init; } = "BCentral";

    public bool HasRadio => Endpoint is not null;

    public static RadioOptions FromEnvironment(Func<string, string?> get)
    {
        var endpoint = RadioEndpoint.Parse(get(RadioVariable));
        var blindAfter = DefaultBlindAfter;
        var minutes = get(BlindMinutesVariable);
        if (!string.IsNullOrWhiteSpace(minutes))
        {
            if (!int.TryParse(minutes.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1)
            {
                throw new ArgumentException($"{BlindMinutesVariable} must be a whole number of minutes, at least 1");
            }
            blindAfter = TimeSpan.FromMinutes(count);
        }
        return new RadioOptions { Endpoint = endpoint, BlindAfter = blindAfter };
    }
}
