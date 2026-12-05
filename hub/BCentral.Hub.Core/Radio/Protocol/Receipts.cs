namespace BCentral.Hub.Core.Radio.Protocol;

// RESP_CODE_SENT layout: code, flood flag, uint32 expected ack, uint32 estimated timeout.
public sealed record Sent(
    // True when the companion had no path and flooded the message.
    bool IsFlood,
    // The ack code a PUSH_CODE_SEND_CONFIRMED will carry for this message.
    uint ExpectedAck,
    // The companion's estimate of how long the ack may take.
    uint EstTimeoutMs)
{
    public static Sent Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Resp.Sent], nameof(Sent));
        Bytes.ExpectLength(frame, 10, nameof(Sent));
        return new Sent(frame[1] != 0, Bytes.U32(frame, 2), Bytes.U32(frame, 6));
    }
}

// PUSH_CODE_SEND_CONFIRMED layout: code, uint32 ack code, uint32 round trip in ms.
public sealed record Ack(uint AckCode, uint RoundTripMs)
{
    public static Ack Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Push.SendConfirmed], nameof(Ack));
        Bytes.ExpectLength(frame, 9, nameof(Ack));
        return new Ack(Bytes.U32(frame, 1), Bytes.U32(frame, 5));
    }
}

// RESP_CODE_CURR_TIME layout: code, uint32 epoch seconds.
public static class CurrentTime
{
    public static uint Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Resp.CurrTime], nameof(CurrentTime));
        Bytes.ExpectLength(frame, 5, nameof(CurrentTime));
        return Bytes.U32(frame, 1);
    }
}

// RESP_CODE_ERR layout: code, optional error code (ErrCode); older firmware sends none.
public static class ErrorResponse
{
    public static byte? Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Resp.Err], nameof(ErrorResponse));
        return frame.Length >= 2 ? frame[1] : null;
    }
}
