namespace BCentral.Hub.Core.Radio;

public enum TransportKind
{
    Serial,
    Tcp,
}

// What CompanionLink needs from a transport: whole payloads in and out (serial.ts:
// FrameTransport). ReceiveFrameAsync hands out the next payload, or null once the transport is
// closed — by DisconnectAsync, or by the far end going away cleanly; it throws when the read
// failed (the device gone from under the port). It never times out by itself. A transport can
// be connected again after a disconnect: the supervisor reconnects on the same instance.
public interface IFrameTransport
{
    TransportKind Kind { get; }

    // For the logs and the radio state: "serial:/dev/ttyACM0", "tcp:localhost:5000".
    string Description { get; }

    Task ConnectAsync(CancellationToken cancellationToken);

    Task DisconnectAsync();

    Task SendFrameAsync(byte[] payload, CancellationToken cancellationToken);

    Task<byte[]?> ReceiveFrameAsync(CancellationToken cancellationToken);
}
