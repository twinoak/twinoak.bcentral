using BCentral.Hub.Core.Radio.Protocol;

namespace BCentral.Hub.Core.Radio;

// What a command on the link can fail with (serial.ts: CompanionError, CompanionTimeoutError,
// CompanionClosedError).
public abstract class CompanionException : Exception
{
    protected CompanionException(string message)
        : base(message)
    {
    }
}

// The companion answered RESP_CODE_ERR; the code is ErrCode, or null from older firmware.
public sealed class CompanionErrorException : CompanionException
{
    public CompanionErrorException(byte? errorCode)
        : base(errorCode is null ? "companion answered ERR" : $"companion answered ERR {errorCode}")
    {
        ErrorCode = errorCode;
    }

    public byte? ErrorCode { get; }
}

public sealed class CompanionTimeoutException : CompanionException
{
    public CompanionTimeoutException(IEnumerable<byte> expected, TimeSpan timeout)
        : base($"no {string.Join("/", expected.Select(code => Hex.Code(code)))} within {timeout.TotalMilliseconds:0} ms")
    {
    }
}

public sealed class CompanionClosedException : CompanionException
{
    public CompanionClosedException()
        : base("the companion link is closed")
    {
    }
}
