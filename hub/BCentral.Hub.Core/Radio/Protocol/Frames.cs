namespace BCentral.Hub.Core.Radio.Protocol;

// The framing of the serial and TCP transports (serial.ts: serialFrame, extractFrames).
public static class Frames
{
    // Wraps a payload for the wire: the marker ('<' towards the radio), uint16 LE length,
    // payload. The fake companion wraps with '>'.
    public static byte[] Wrap(ReadOnlySpan<byte> payload, byte marker = Wire.FrameToRadio)
    {
        if (payload.Length > Wire.MaxFrameLength)
        {
            throw new ArgumentException($"payload is {payload.Length} bytes, max {Wire.MaxFrameLength}");
        }
        var frame = new byte[3 + payload.Length];
        frame[0] = marker;
        frame[1] = (byte)(payload.Length & 0xff);
        frame[2] = (byte)(payload.Length >> 8);
        payload.CopyTo(frame.AsSpan(3));
        return frame;
    }

    public sealed record Extracted(IReadOnlyList<byte[]> Frames, byte[] Rest);

    // Pulls every complete frame behind `marker` ('>' from the radio) out of a byte stream.
    // Bytes before a marker are skipped (boot noise, CLI output); a length above MaxFrameLength
    // is treated as a false marker and scanning resumes at the next byte. `Rest` is what does
    // not yet form a whole frame; prepend it to the next chunk. Every frame is a copy.
    public static Extracted Extract(ReadOnlySpan<byte> bytes, byte marker = Wire.FrameFromRadio)
    {
        var frames = new List<byte[]>();
        var pos = 0;
        for (; ; )
        {
            while (pos < bytes.Length && bytes[pos] != marker)
            {
                pos++;
            }
            if (pos + 3 > bytes.Length)
            {
                break;
            }
            var length = bytes[pos + 1] | (bytes[pos + 2] << 8);
            if (length > Wire.MaxFrameLength)
            {
                pos++;
                continue;
            }
            if (pos + 3 + length > bytes.Length)
            {
                break;
            }
            frames.Add(bytes.Slice(pos + 3, length).ToArray());
            pos += 3 + length;
        }
        return new Extracted(frames, bytes[pos..].ToArray());
    }

    // Codes >= 0x80 are pushes; everything below answers the last command.
    public static bool IsPush(byte code)
    {
        return code >= Push.First;
    }
}
