namespace BCentral.Hub.Core.Radio.Protocol;

// RESP_CODE_SELF_INFO layout:
//   0      code
//   1      adv type
//   2      tx power (dBm)
//   3      max tx power
//   4..36  public key
//   36..40 int32 lat * 1e6
//   40..44 int32 lon * 1e6
//   44..47 three single-byte prefs (reserved / manual add contacts), not used here
//   47..51 uint32 frequency in kHz
//   51..55 uint32 bandwidth in Hz
//   55     spreading factor
//   56     coding rate
//   57..   node name, NUL-terminated or to the end of the frame
public sealed record SelfInfo(
    byte AdvType,
    byte TxPower,
    byte MaxTxPower,
    // 32 bytes as lowercase hex (contract: publicKey).
    string PublicKey,
    double Lat,
    double Lon,
    uint RadioFreqKhz,
    uint RadioBwHz,
    byte RadioSf,
    byte RadioCr,
    string Name)
{
    public const int MinLength = 57;

    public static SelfInfo Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Resp.SelfInfo], nameof(SelfInfo));
        Bytes.ExpectLength(frame, MinLength, nameof(SelfInfo));
        return new SelfInfo(
            frame[1],
            frame[2],
            frame[3],
            Hex.ToHex(frame.Slice(4, Wire.PubKeySize)),
            Bytes.I32(frame, 36) / 1e6,
            Bytes.I32(frame, 40) / 1e6,
            Bytes.U32(frame, 47),
            Bytes.U32(frame, 51),
            frame[55],
            frame[56],
            Bytes.CString(frame, 57, frame.Length));
    }
}
