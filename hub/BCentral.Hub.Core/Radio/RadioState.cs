using BCentral.Hub.Core.Radio.Protocol;

namespace BCentral.Hub.Core.Radio;

// The contract's RadioConnection (sync-api.openapi.yaml):
//   disconnected  no link
//   connecting    transport opening, or identity not yet read
//   connected     identity read, and a frame has arrived within the blind time
//   blind         connected, but nothing heard for longer than the blind time
public enum RadioConnection
{
    Disconnected,
    Connecting,
    Connected,
    Blind,
}

// Why the link is down, when it was not the hub's doing (the contract's RadioState.reason):
//   unplugged  the serial port's read failed (the cable, or the companion rebooting)
//   lost       the stream ended on its own (the socket closed, the port read nothing more)
//   silent     the companion did not answer the identity query after the transport opened
//   gaveUp     not used by the hub: it retries for as long as it runs
public enum DisconnectReason
{
    Unplugged,
    Lost,
    Silent,
    GaveUp,
}

// The reconnect loop's position: the attempt about to be made (while waiting, with the time
// it starts) or being made (NextAttemptAt null).
public sealed record ReconnectStatus(int Attempt, DateTimeOffset? NextAttemptAt);

// One reading of the supervisor, handed to Changed subscribers and read by P4-05 for
// /radio/state; the contract's RadioState without the queue, which the outbox adds.
public sealed record RadioState(
    RadioConnection Connection,
    DisconnectReason? Reason,
    DateTimeOffset? LastHeardAt,
    TimeSpan BlindAfter,
    SelfInfo? SelfInfo,
    DeviceInfo? DeviceInfo,
    // The latest reading of the companion's clock (on connect, then every ClockSamplePeriod);
    // null before one and after a disconnect.
    CompanionClockSample? CompanionClock,
    IReadOnlyList<Contact> Contacts,
    ReconnectStatus? Reconnecting,
    // "serial:/dev/ttyACM0", "tcp:localhost:5000" or "none".
    string Transport,
    DateTimeOffset At)
{
    public bool IsConnected => Connection is RadioConnection.Connected or RadioConnection.Blind;

    // Companion clock minus hub clock at the last reading, whole seconds; null before one.
    public int? ClockDriftSeconds => CompanionClock?.DriftSeconds;
}

// The contract's words for the two enums, spelled once.
public static class RadioWords
{
    public static string Of(RadioConnection connection)
    {
        return connection switch
        {
            RadioConnection.Disconnected => "disconnected",
            RadioConnection.Connecting => "connecting",
            RadioConnection.Connected => "connected",
            RadioConnection.Blind => "blind",
            _ => throw new ArgumentOutOfRangeException(nameof(connection), connection, null),
        };
    }

    public static string Of(DisconnectReason reason)
    {
        return reason switch
        {
            DisconnectReason.Unplugged => "unplugged",
            DisconnectReason.Lost => "lost",
            DisconnectReason.Silent => "silent",
            DisconnectReason.GaveUp => "gaveUp",
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
        };
    }
}
