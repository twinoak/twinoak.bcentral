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

// Which register entries the hub loads into the companion's contact table when the table is
// smaller than the register (P4-05, CompanionContacts):
//   assigned-first  entries assigned to open points first, then the most recently heard, then
//                   the rest in register order (the default)
//   sync-all        register order, the first ones that fit
public enum ContactPolicy
{
    AssignedFirst,
    SyncAll,
}

// The radio's settings. The hub reads them from the environment (HubHost wires FromEnvironment
// in); the tests set them directly.
public sealed class RadioOptions
{
    public const string RadioVariable = "BCENTRAL_RADIO";
    public const string BlindMinutesVariable = "BCENTRAL_RADIO_BLIND_MINUTES";
    public const string AttemptsVariable = "BCENTRAL_RADIO_ATTEMPTS";
    public const string GapSecondsVariable = "BCENTRAL_RADIO_GAP_SECONDS";
    public const string AckMinSecondsVariable = "BCENTRAL_RADIO_ACK_MIN_SECONDS";
    public const string AckMaxSecondsVariable = "BCENTRAL_RADIO_ACK_MAX_SECONDS";
    public const string ContactPolicyVariable = "BCENTRAL_RADIO_CONTACT_POLICY";

    public const string PolicyAssignedFirst = "assigned-first";
    public const string PolicySyncAll = "sync-all";

    public static readonly TimeSpan DefaultBlindAfter = TimeSpan.FromMinutes(15);

    // The wait before each reconnect attempt after a lost link; the last one repeats (P1-07).
    public static readonly IReadOnlyList<TimeSpan> DefaultReconnectDelays =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    // A companion clock further than this from the hub's is logged as a warning.
    public static readonly TimeSpan ClockDriftLimit = TimeSpan.FromSeconds(60);

    // How often the supervisor reads the companion's clock while connected (P4-15: the reading
    // feeds chrony on the box).
    public static readonly TimeSpan DefaultClockSamplePeriod = TimeSpan.FromSeconds(60);

    // How long the firmware must have reported a fix before the hub calls the companion's clock
    // GNSS time (P5-06). The firmware writes GNSS time into its clock only once the fix has been
    // valid for three of its one-second ticks (MicroNMEALocationProvider.h, updateTime:
    // `time_valid > 2`), so a fix seen for the first time may sit beside a clock that has not
    // been set yet; ten seconds is that with room, and with a reading a minute it means "the
    // fix was there at the reading before this one too".
    public static readonly TimeSpan DefaultGnssFixSettle = TimeSpan.FromSeconds(10);

    // The link check of a blind radio (P5-04, open-questions 3.4): how long CMD_GET_DEVICE_TIME may
    // go unanswered before the port is reopened.
    public static readonly TimeSpan DefaultLinkCheckTimeout = TimeSpan.FromSeconds(3);

    // The outbox's retry rule (P0-05): this many transmissions with the same timestamp, then
    // given_up. The app's setting defaulted to 3, 1–10.
    public const int DefaultMaxAttempts = 3;
    public const int MaxAttemptsLimit = 10;

    // The send queue's gap between two transmissions (text-protocol.md, "Send to all"); the
    // app's setting defaulted to 10 s.
    public static readonly TimeSpan DefaultGap = TimeSpan.FromSeconds(10);

    // The receipt window: the companion's own estimate plus the margin, clamped to the bounds
    // (P0-05: 5–20 s, a 2 s margin).
    public static readonly TimeSpan DefaultAckWindowMin = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultAckWindowMax = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan AckMargin = TimeSpan.FromSeconds(2);

    // null: no radio on this hub.
    public RadioEndpoint? Endpoint { get; init; }

    // Connected but nothing heard for longer than this is `blind`.
    public TimeSpan BlindAfter { get; init; } = DefaultBlindAfter;

    public IReadOnlyList<TimeSpan> ReconnectDelays { get; init; } = DefaultReconnectDelays;

    // How often the supervisor re-reads the clock while connected, so the blind flip happens
    // without a frame.
    public TimeSpan Tick { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan CommandTimeout { get; init; } = Wire.DefaultTimeout;

    public TimeSpan ClockSamplePeriod { get; init; } = DefaultClockSamplePeriod;

    public TimeSpan LinkCheckTimeout { get; init; } = DefaultLinkCheckTimeout;

    public TimeSpan GnssFixSettle { get; init; } = DefaultGnssFixSettle;

    // What CMD_APP_START announces.
    public string AppName { get; init; } = "BCentral";

    public int MaxAttempts { get; init; } = DefaultMaxAttempts;

    public TimeSpan Gap { get; init; } = DefaultGap;

    public TimeSpan AckWindowMin { get; init; } = DefaultAckWindowMin;

    public TimeSpan AckWindowMax { get; init; } = DefaultAckWindowMax;

    public ContactPolicy ContactPolicy { get; init; } = ContactPolicy.AssignedFirst;

    public bool HasRadio => Endpoint is not null;

    // The receipt window for one transmission: the companion's estimate plus the margin, within
    // the bounds.
    public TimeSpan AckWindow(uint estimatedTimeoutMs)
    {
        var window = TimeSpan.FromMilliseconds(estimatedTimeoutMs) + AckMargin;
        if (window < AckWindowMin)
        {
            return AckWindowMin;
        }
        return window > AckWindowMax ? AckWindowMax : window;
    }

    public static string PolicyWord(ContactPolicy policy)
    {
        return policy == ContactPolicy.SyncAll ? PolicySyncAll : PolicyAssignedFirst;
    }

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
        var attempts = DefaultMaxAttempts;
        var attemptsText = get(AttemptsVariable);
        if (!string.IsNullOrWhiteSpace(attemptsText))
        {
            if (!int.TryParse(attemptsText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out attempts) || attempts < 1 || attempts > MaxAttemptsLimit)
            {
                throw new ArgumentException($"{AttemptsVariable} must be a whole number from 1 to {MaxAttemptsLimit}");
            }
        }
        var gap = Seconds(get(GapSecondsVariable), GapSecondsVariable, DefaultGap, TimeSpan.Zero);
        var ackMin = Seconds(get(AckMinSecondsVariable), AckMinSecondsVariable, DefaultAckWindowMin, TimeSpan.FromMilliseconds(1));
        var ackMax = Seconds(get(AckMaxSecondsVariable), AckMaxSecondsVariable, DefaultAckWindowMax, TimeSpan.FromMilliseconds(1));
        if (ackMax < ackMin)
        {
            throw new ArgumentException($"{AckMaxSecondsVariable} must not be below {AckMinSecondsVariable}");
        }
        var policyText = get(ContactPolicyVariable)?.Trim();
        var policy = policyText switch
        {
            null or "" or PolicyAssignedFirst => ContactPolicy.AssignedFirst,
            PolicySyncAll => ContactPolicy.SyncAll,
            _ => throw new ArgumentException($"{ContactPolicyVariable} must be {PolicyAssignedFirst} or {PolicySyncAll}, not '{policyText}'"),
        };
        return new RadioOptions
        {
            Endpoint = endpoint,
            BlindAfter = blindAfter,
            MaxAttempts = attempts,
            Gap = gap,
            AckWindowMin = ackMin,
            AckWindowMax = ackMax,
            ContactPolicy = policy,
        };
    }

    // Seconds, decimals allowed ("0.5"), at least `least`.
    private static TimeSpan Seconds(string? text, string variable, TimeSpan fallback, TimeSpan least)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }
        if (!double.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) || double.IsNaN(seconds) || seconds < 0)
        {
            throw new ArgumentException($"{variable} must be a number of seconds, at least {least.TotalSeconds.ToString(CultureInfo.InvariantCulture)}");
        }
        var value = TimeSpan.FromSeconds(seconds);
        if (value < least)
        {
            throw new ArgumentException($"{variable} must be a number of seconds, at least {least.TotalSeconds.ToString(CultureInfo.InvariantCulture)}");
        }
        return value;
    }
}
