namespace BCentral.Hub.Core.Radio.Protocol;

// RESP_CODE_CONTACT_MSG_RECV (v1) layout:
//   0      code
//   1..7   sender public key prefix
//   7      path length
//   8      txt type
//   9..13  uint32 sender timestamp
//   13..   text
// RESP_CODE_CONTACT_MSG_RECV_V3 layout:
//   0      code
//   1      int8 SNR * 4
//   2..4   reserved
//   4..10  sender public key prefix
//   10     path length
//   11     txt type
//   12..16 uint32 sender timestamp
//   16..   text
public sealed record ContactMessage(
    int Version,
    // Signal-to-noise ratio in dB; only in v3 frames.
    double? Snr,
    // First 6 bytes of the sender's public key, as hex.
    string PubKeyPrefix,
    byte PathLen,
    byte TextType,
    // The sender's timestamp, epoch seconds (part of the dedupe key, contract).
    uint SenderTimestamp,
    // The text as received. For TXT_TYPE_SIGNED_PLAIN the first 4 bytes are a signature
    // prefix; nothing in BCentral sends that type.
    string Text)
{
    public static ContactMessage Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Resp.ContactMsgRecv, Resp.ContactMsgRecvV3], nameof(ContactMessage));
        if (frame[0] == Resp.ContactMsgRecvV3)
        {
            Bytes.ExpectLength(frame, 16, nameof(ContactMessage));
            return new ContactMessage(
                3,
                (sbyte)frame[1] / 4.0,
                Hex.ToHex(frame.Slice(4, Wire.PubKeyPrefixSize)),
                frame[10],
                frame[11],
                Bytes.U32(frame, 12),
                Bytes.Utf8(frame[16..]));
        }
        Bytes.ExpectLength(frame, 13, nameof(ContactMessage));
        return new ContactMessage(
            1,
            null,
            Hex.ToHex(frame.Slice(1, Wire.PubKeyPrefixSize)),
            frame[7],
            frame[8],
            Bytes.U32(frame, 9),
            Bytes.Utf8(frame[13..]));
    }
}
