namespace BCentral.Hub.Core.Radio.Protocol;

// RESP_CODE_CONTACT (and PUSH_CODE_NEW_ADVERT) layout:
//   0        code
//   1..33    public key
//   33       type
//   34       flags
//   35       int8 out path length (-1 = flood)
//   36..100  out path (64 bytes, only the first outPathLen used)
//   100..132 name, NUL-terminated
//   132..136 uint32 last advert timestamp
//   136..140 int32 lat * 1e6
//   140..144 int32 lon * 1e6
//   144..148 uint32 last modified
public sealed record Contact(
    // 32 bytes as lowercase hex (contract: publicKey).
    string PublicKey,
    byte Type,
    byte Flags,
    // -1 means "flood", otherwise the number of hops in OutPath.
    sbyte OutPathLen,
    // The used part of the stored path, as hex.
    string OutPath,
    string Name,
    // Epoch seconds of the last advert heard from this contact; 0 when never.
    uint LastAdvert,
    double Lat,
    double Lon,
    // Epoch seconds of the last change to this contact on the companion.
    uint LastMod)
{
    public const int FrameLength = 148;

    public static Contact Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Resp.Contact, Push.NewAdvert], nameof(Contact));
        Bytes.ExpectLength(frame, FrameLength, nameof(Contact));
        var outPathLen = (sbyte)frame[35];
        var usedPath = Math.Clamp(outPathLen, (sbyte)0, (sbyte)Wire.MaxPathSize);
        return new Contact(
            Hex.ToHex(frame.Slice(1, Wire.PubKeySize)),
            frame[33],
            frame[34],
            outPathLen,
            Hex.ToHex(frame.Slice(36, usedPath)),
            Bytes.CString(frame, 100, 100 + Wire.ContactNameSize),
            Bytes.U32(frame, 132),
            Bytes.I32(frame, 136) / 1e6,
            Bytes.I32(frame, 140) / 1e6,
            Bytes.U32(frame, 144));
    }
}

// RESP_CODE_CONTACTS_START: code, uint32 number of contacts to follow.
public static class ContactsStart
{
    public static uint Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Resp.ContactsStart], nameof(ContactsStart));
        return frame.Length >= 5 ? Bytes.U32(frame, 1) : 0;
    }
}
