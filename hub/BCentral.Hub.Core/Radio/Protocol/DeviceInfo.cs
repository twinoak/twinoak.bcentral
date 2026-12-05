namespace BCentral.Hub.Core.Radio.Protocol;

// RESP_CODE_DEVICE_INFO layout:
//   0      code
//   1      firmware protocol version
//   2      max contacts / 2
//   3      max group channels
//   4..8   uint32 BLE pin
//   8..20  firmware build date, e.g. "19 Feb 2025"
//   20..60 manufacturer / board model
//   60..   firmware version string, e.g. "v1.7.1"
// Firmware older than protocol 3 answers with fewer bytes; missing fields read as 0 / "".
public sealed record DeviceInfo(
    byte FirmwareVer,
    int MaxContacts,
    byte MaxGroupChannels,
    uint BlePin,
    string FirmwareBuildDate,
    string ManufacturerModel,
    string FirmwareVersion)
{
    public static DeviceInfo Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Resp.DeviceInfo], nameof(DeviceInfo));
        Bytes.ExpectLength(frame, 2, nameof(DeviceInfo));
        return new DeviceInfo(
            frame[1],
            (frame.Length > 2 ? frame[2] : 0) * 2,
            frame.Length > 3 ? frame[3] : (byte)0,
            frame.Length >= 8 ? Bytes.U32(frame, 4) : 0,
            frame.Length > 8 ? Bytes.CString(frame, 8, Math.Min(20, frame.Length)) : "",
            frame.Length > 20 ? Bytes.CString(frame, 20, Math.Min(60, frame.Length)) : "",
            frame.Length > 60 ? Bytes.CString(frame, 60, frame.Length) : "");
    }
}
