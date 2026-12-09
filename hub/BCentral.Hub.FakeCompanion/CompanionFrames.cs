using System.Buffers.Binary;
using System.Text;
using BCentral.Hub.Core.Radio.Protocol;

namespace BCentral.Hub.FakeCompanion;

// Frames a MeshCore companion would send, built field by field from the layouts documented in
// BCentral.Hub.Core/Radio/Protocol (the port of app/src/test-support/companionFrames.ts). The
// fake companion answers with them; the tests compare the parsers against them.
public static class CompanionFrames
{
    public static readonly string StaffKey = string.Concat(Enumerable.Repeat("0123456789abcdef", 4));
    public static readonly string HansKey = string.Concat(Enumerable.Repeat("7a", 32));
    public static readonly string PeterKey = string.Concat(Enumerable.Repeat("b1", 32));

    // 2026-10-28T19:03:40Z
    public const uint Epoch = 1793214220;

    public const uint FirstAck = 0x1000;
    public const uint EstTimeoutMs = 1500;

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

    public static uint ReadU32(ReadOnlySpan<byte> frame, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(offset, 4));
    }

    // A NUL-padded string in a fixed-size field.
    public static byte[] Fixed(string text, int size)
    {
        var field = new byte[size];
        var encoded = Encoding.UTF8.GetBytes(text);
        encoded.AsSpan(0, Math.Min(encoded.Length, size)).CopyTo(field);
        return field;
    }

    public static byte[] Text(string value)
    {
        return Encoding.UTF8.GetBytes(value);
    }

    // Wraps a payload the way the companion's serial port does: '>', uint16 LE length, payload.
    public static byte[] FromRadio(byte[] payload)
    {
        return Frames.Wrap(payload, Wire.FrameFromRadio);
    }

    public static byte[] SelfInfoFrame(
        string name = "Stab 1",
        string? publicKey = null,
        byte txPower = 22,
        double lat = 55.7,
        double lon = 12.6,
        uint freqKhz = 869525,
        uint bwHz = 62500,
        byte sf = 8,
        byte cr = 5)
    {
        return
        [
            Resp.SelfInfo,
            AdvType.Chat,
            txPower,
            22, // max tx power
            .. Hex.FromHex(publicKey ?? StaffKey),
            .. I32((int)Math.Round(lat * 1e6)),
            .. I32((int)Math.Round(lon * 1e6)),
            0, 0, 0, // three single-byte prefs
            .. U32(freqKhz),
            .. U32(bwHz),
            sf,
            cr,
            .. Text(name),
        ];
    }

    public static byte[] DeviceInfoFrame(
        string firmwareVersion = "v1.7.1",
        byte protocolVersion = 7,
        byte maxContactsHalved = 100,
        byte maxGroupChannels = 8,
        uint blePin = 123456,
        string buildDate = "19 Feb 2025",
        string model = "Heltec V3")
    {
        return
        [
            Resp.DeviceInfo,
            protocolVersion,
            maxContactsHalved,
            maxGroupChannels,
            .. U32(blePin),
            .. Fixed(buildDate, 12),
            .. Fixed(model, 40),
            .. Text(firmwareVersion),
        ];
    }

    public static byte[] ContactFrame(
        string? publicKey = null,
        string name = "Hans",
        byte type = AdvType.Chat,
        byte flags = 0,
        sbyte outPathLen = -1,
        byte[]? outPath = null,
        uint lastAdvert = Epoch,
        double lat = 55.7,
        double lon = 12.6,
        uint lastMod = Epoch - 100,
        byte code = Resp.Contact)
    {
        var path = new byte[Wire.MaxPathSize];
        (outPath ?? []).AsSpan(0, Math.Min(outPath?.Length ?? 0, Wire.MaxPathSize)).CopyTo(path);
        return
        [
            code,
            .. Hex.FromHex(publicKey ?? HansKey),
            type,
            flags,
            (byte)outPathLen,
            .. path,
            .. Fixed(name, Wire.ContactNameSize),
            .. U32(lastAdvert),
            .. I32((int)Math.Round(lat * 1e6)),
            .. I32((int)Math.Round(lon * 1e6)),
            .. U32(lastMod),
        ];
    }

    public static byte[] ContactFrame(Contact contact, byte code = Resp.Contact)
    {
        return ContactFrame(contact.PublicKey, contact.Name, contact.Type, contact.Flags, contact.OutPathLen, Hex.FromHex(contact.OutPath), contact.LastAdvert, contact.Lat, contact.Lon, contact.LastMod, code);
    }

    public static byte[] ContactsStartFrame(uint count)
    {
        return [Resp.ContactsStart, .. U32(count)];
    }

    public static byte[] EndOfContactsFrame()
    {
        return [Resp.EndOfContacts, .. U32(Epoch)];
    }

    public static byte[] CurrTimeFrame(uint epochSeconds)
    {
        return [Resp.CurrTime, .. U32(epochSeconds)];
    }

    // RESP_CODE_CLI_REPLY: code, the CLI's reply line (layout in GnssFixReply).
    public static byte[] CliReplyFrame(string line)
    {
        return [Resp.CliReply, .. Encoding.ASCII.GetBytes(line)];
    }

    // The firmware's answers to the CLI line `gps fix`, written out from the snprintf formats of
    // src/helpers/CommonGpsPrefs.cpp:118-146 (MeshCore a2921870) — "%d sat", "%.6f, %.6f", ages
    // and acquisition times as formatDuration prints them ("45s", "12m", "3h"). No capture from a
    // radio: the manual acceptance records one. The position is Rådhuspladsen, nobody's home.
    public const string GnssFixNow = "> Fix (7 sat): 55.676098, 12.568337";
    public const string GnssFixEarlier = "> Fix 12m ago (6 sat): 55.676098, 12.568337";
    public const string GnssFixEarlierSearching = "> Fix 3h ago (5 sat), acq 45s: 55.676098, 12.568337";
    // The same two lines as the firmware's docs/companion_cli.md spells them ("> Last fix <age>
    // ago (n sat)[, acq <time>]: <lat>, <lon>"); the hub reads both spellings (P5-17).
    public const string GnssLastFix = "> Last fix 12m ago (6 sat): 55.676098, 12.568337";
    public const string GnssLastFixSearching = "> Last fix 3h ago (5 sat), acq 45s: 55.676098, 12.568337";
    public const string GnssNoFix = "> No fix";
    public const string GnssNoFixSearching = "> No fix, acq 12m";
    public const string GnssNoReceiver = "Error, gps provider not found";
    public const string CliUnknownCommand = "Unknown command";

    public static byte[] OkFrame()
    {
        return [Resp.Ok];
    }

    public static byte[] ErrFrame(byte? code = null)
    {
        return code is null ? [Resp.Err] : [Resp.Err, code.Value];
    }

    public static byte[] SentFrame(bool isFlood, uint expectedAck, uint estTimeoutMs)
    {
        return [Resp.Sent, isFlood ? (byte)1 : (byte)0, .. U32(expectedAck), .. U32(estTimeoutMs)];
    }

    public static byte[] AckFrame(uint ackCode, uint roundTripMs)
    {
        return [Push.SendConfirmed, .. U32(ackCode), .. U32(roundTripMs)];
    }

    public static byte[] ContactMessageV1Frame(string text, string? senderKey = null, byte pathLen = 0, byte txtType = 0, uint senderTimestamp = Epoch)
    {
        return
        [
            Resp.ContactMsgRecv,
            .. Hex.FromHex(senderKey ?? HansKey).AsSpan(0, Wire.PubKeyPrefixSize),
            pathLen,
            txtType,
            .. U32(senderTimestamp),
            .. Text(text),
        ];
    }

    // v3: SNR in dB, stored as int8 SNR * 4, then two reserved bytes.
    public static byte[] ContactMessageV3Frame(string text, string? senderKey = null, double snr = 0, byte pathLen = 0, byte txtType = 0, uint senderTimestamp = Epoch)
    {
        return
        [
            Resp.ContactMsgRecvV3,
            (byte)(sbyte)Math.Round(snr * 4),
            0, 0,
            .. Hex.FromHex(senderKey ?? HansKey).AsSpan(0, Wire.PubKeyPrefixSize),
            pathLen,
            txtType,
            .. U32(senderTimestamp),
            .. Text(text),
        ];
    }

    // RESP_CODE_CHANNEL_MSG_RECV (v1): code, channel index, path length, txt type, uint32 sender
    // timestamp, text. v3 puts SNR and two reserved bytes after the code, as the contact form
    // does. BCentral never parses either beyond the code.
    public static byte[] ChannelMessageV1Frame(string text, byte channelIndex = 0)
    {
        return [Resp.ChannelMsgRecv, channelIndex, 0, 0, .. U32(Epoch), .. Text(text)];
    }

    public static byte[] ChannelMessageV3Frame(string text, byte channelIndex = 0)
    {
        return [Resp.ChannelMsgRecvV3, 0, 0, 0, channelIndex, 0, 0, .. U32(Epoch), .. Text(text)];
    }

    public static byte[] NoMoreMessagesFrame()
    {
        return [Resp.NoMoreMessages];
    }

    public static byte[] MsgWaitingFrame()
    {
        return [Push.MsgWaiting];
    }
}
