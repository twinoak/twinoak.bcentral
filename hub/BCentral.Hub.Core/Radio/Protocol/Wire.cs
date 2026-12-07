namespace BCentral.Hub.Core.Radio.Protocol;

// MeshCore companion protocol: every constant of app/src/radio/serial.ts, which this namespace
// is a port of (tasks/phase-4/P4-04). The byte layouts are the firmware's companion protocol
// (MyMesh.cpp / SerialInterface.cpp); they are written out field by field above each parser.
//
// Wire format over serial and over MeshCore's TCP companion: one frame is a direction byte ('<'
// app → radio, '>' radio → app), a little-endian uint16 length, then that many payload bytes.
// The first payload byte is the command, response or push code; codes >= 0x80 are pushes
// (unsolicited), everything below answers the last command.
public static class Wire
{
    // A MeshCore text message is at most 160 bytes of UTF-8 (BaseChatMesh.h).
    public const int MaxTextLength = 160;

    // Largest frame the firmware's serial interface accepts or emits (SerialInterface.h).
    public const int MaxFrameLength = 172;

    public const int SerialBaudRate = 115200;
    public const byte FrameToRadio = 0x3c; // '<'
    public const byte FrameFromRadio = 0x3e; // '>'

    // The companion-protocol version the hub speaks; the firmware answers with v3 message frames
    // (RESP_CODE_*_V3) once it has seen this in CMD_DEVICE_QUERY / CMD_APP_START.
    public const byte AppTargetVersion = 3;

    // The firmware protocol version (DeviceInfo.FirmwareVer, FIRMWARE_VER_CODE in MyMesh.h) from
    // which the companion runs its CLI over the companion protocol (CMD_RUN_CLI_COMMAND, "V14+" in
    // MyMesh.cpp). The hub asks an older firmware nothing it cannot answer.
    public const byte CliProtocolVersion = 14;

    public const int PubKeySize = 32;
    public const int PubKeyPrefixSize = 6;
    public const int MaxPathSize = 64;
    public const int ContactNameSize = 32;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);
}

// Commands, app → companion.
public static class Cmd
{
    public const byte AppStart = 1;
    public const byte SendTxtMsg = 2;
    public const byte SendChannelTxtMsg = 3;
    public const byte GetContacts = 4;
    public const byte GetDeviceTime = 5;
    public const byte SetDeviceTime = 6;
    public const byte SendSelfAdvert = 7;
    public const byte SetAdvertName = 8;
    public const byte AddUpdateContact = 9;
    public const byte SyncNextMessage = 10;
    public const byte SetRadioParams = 11;
    public const byte SetRadioTxPower = 12;
    public const byte ResetPath = 13;
    public const byte SetAdvertLatLon = 14;
    public const byte RemoveContact = 15;
    public const byte ShareContact = 16;
    public const byte ExportContact = 17;
    public const byte ImportContact = 18;
    public const byte Reboot = 19;
    public const byte GetBattAndStorage = 20;
    public const byte SetTuningParams = 21;
    public const byte DeviceQuery = 22;
    public const byte RunCliCommand = 66;
}

// Responses, companion → app, to the last command.
public static class Resp
{
    public const byte Ok = 0;
    public const byte Err = 1;
    public const byte ContactsStart = 2;
    public const byte Contact = 3;
    public const byte EndOfContacts = 4;
    public const byte SelfInfo = 5;
    public const byte Sent = 6;
    public const byte ContactMsgRecv = 7;
    public const byte ChannelMsgRecv = 8;
    public const byte CurrTime = 9;
    public const byte NoMoreMessages = 10;
    public const byte ExportContact = 11;
    public const byte BattAndStorage = 12;
    public const byte DeviceInfo = 13;
    public const byte PrivateKey = 14;
    public const byte Disabled = 15;
    public const byte ContactMsgRecvV3 = 16;
    public const byte ChannelMsgRecvV3 = 17;
    public const byte CliReply = 29;
}

// Pushes, companion → app, unsolicited. Everything >= 0x80.
public static class Push
{
    public const byte Advert = 0x80;
    public const byte PathUpdated = 0x81;
    public const byte SendConfirmed = 0x82;
    public const byte MsgWaiting = 0x83;
    public const byte RawData = 0x84;
    public const byte LoginSuccess = 0x85;
    public const byte LoginFail = 0x86;
    public const byte StatusResponse = 0x87;
    public const byte LogRxData = 0x88;
    public const byte TraceData = 0x89;
    public const byte NewAdvert = 0x8a;
    public const byte First = 0x80;
}

// Error codes in the second byte of RESP_CODE_ERR (optional; older firmware sends none).
public static class ErrCode
{
    public const byte UnsupportedCmd = 1;
    public const byte NotFound = 2;
    public const byte TableFull = 3;
    public const byte BadState = 4;
    public const byte FileIoError = 5;
    public const byte IllegalArg = 6;
}

// Text types in CMD_SEND_TXT_MSG and the message frames.
public static class TxtType
{
    public const byte Plain = 0;
    public const byte CliData = 1;
    public const byte SignedPlain = 2;
}

// Contact / advert types.
public static class AdvType
{
    public const byte None = 0;
    public const byte Chat = 1;
    public const byte Repeater = 2;
    public const byte Room = 3;
    public const byte Sensor = 4;
}
