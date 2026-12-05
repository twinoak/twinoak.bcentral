namespace BCentral.Hub.Core.Radio.Protocol;

// A frame that does not parse: wrong code or too short for its documented layout (the
// TypeScript parsers' RangeError). The caller logs and drops it; nothing is parsed "best effort"
// (tasks/CONVENTIONS.md, Hub).
public sealed class FrameException : Exception
{
    public FrameException(string message)
        : base(message)
    {
    }
}

// A payload builder refused its input: a text over the 160-byte limit, a key that is not 32
// bytes, a payload over the frame size.
public sealed class TextTooLongException : ArgumentException
{
    public TextTooLongException(int bytes, int max)
        : base($"text is {bytes} bytes of UTF-8, max {max}")
    {
        Bytes = bytes;
        Max = max;
    }

    public int Bytes { get; }
    public int Max { get; }
}
