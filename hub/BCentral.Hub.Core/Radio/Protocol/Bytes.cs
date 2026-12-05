using System.Buffers.Binary;
using System.Text;

namespace BCentral.Hub.Core.Radio.Protocol;

// Reading fields off a frame by the documented offsets; what every parser is built from.
internal static class Bytes
{
    public static uint U32(ReadOnlySpan<byte> frame, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(offset, 4));
    }

    public static int I32(ReadOnlySpan<byte> frame, int offset)
    {
        return BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(offset, 4));
    }

    public static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    public static byte[] I32(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }

    // A NUL-terminated string in a fixed or open-ended field.
    public static string CString(ReadOnlySpan<byte> frame, int start, int end)
    {
        var stop = start;
        while (stop < end && frame[stop] != 0)
        {
            stop++;
        }
        return Encoding.UTF8.GetString(frame[start..stop]);
    }

    public static string Utf8(ReadOnlySpan<byte> bytes)
    {
        return Encoding.UTF8.GetString(bytes);
    }

    // A string in a fixed-size NUL-padded field, cut at a character boundary when it is too long
    // for the field (the firmware forces the last byte to NUL).
    public static byte[] Fixed(string text, int size)
    {
        var field = new byte[size];
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var length = rune.Utf8SequenceLength;
            if (used + length > size - 1)
            {
                break;
            }
            rune.EncodeToUtf8(field.AsSpan(used));
            used += length;
        }
        return field;
    }

    public static void ExpectCode(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> codes, string parser)
    {
        if (frame.Length == 0 || codes.IndexOf(frame[0]) < 0)
        {
            throw new FrameException($"{parser}: unexpected code {Hex.Code(frame.Length == 0 ? null : frame[0])}");
        }
    }

    public static void ExpectLength(ReadOnlySpan<byte> frame, int min, string parser)
    {
        if (frame.Length < min)
        {
            throw new FrameException($"{parser}: frame is {frame.Length} bytes, need {min}");
        }
    }
}
