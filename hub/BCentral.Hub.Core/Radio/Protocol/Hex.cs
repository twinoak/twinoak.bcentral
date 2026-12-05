namespace BCentral.Hub.Core.Radio.Protocol;

// Byte helpers shared by the parsers, the builders and the logs (serial.ts: toHex, fromHex,
// hexCode, concatBytes).
public static class Hex
{
    // Lowercase hex, the contract's spelling of a public key.
    public static string ToHex(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(bytes);
    }

    public static byte[] FromHex(string hex)
    {
        if (hex.Length % 2 != 0 || !hex.All(char.IsAsciiHexDigit))
        {
            throw new FormatException($"not a hex string: {hex}");
        }
        return Convert.FromHexString(hex);
    }

    // A code for a log line: 0x05.
    public static string Code(byte? code)
    {
        return $"0x{code ?? 0:x2}";
    }

    public static byte[] Concat(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var out_ = new byte[a.Length + b.Length];
        a.CopyTo(out_);
        b.CopyTo(out_.AsSpan(a.Length));
        return out_;
    }
}
