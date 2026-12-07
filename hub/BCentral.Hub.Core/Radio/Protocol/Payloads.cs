using System.Text;

namespace BCentral.Hub.Core.Radio.Protocol;

// Payload builders, app → companion (serial.ts: *Payload). Pure; every layout in a comment.
public static class Payloads
{
    // CMD_APP_START: code, app version, 6 reserved bytes, app name.
    public static byte[] AppStart(string appName, byte appVersion = Wire.AppTargetVersion)
    {
        var name = Encoding.UTF8.GetBytes(appName);
        var payload = new byte[8 + name.Length];
        payload[0] = Cmd.AppStart;
        payload[1] = appVersion;
        name.CopyTo(payload, 8);
        return payload;
    }

    // CMD_DEVICE_QUERY: code, the protocol version the app wants.
    public static byte[] DeviceQuery(byte appVersion = Wire.AppTargetVersion)
    {
        return [Cmd.DeviceQuery, appVersion];
    }

    // CMD_GET_CONTACTS: code, optionally uint32 "only contacts modified since" (epoch seconds).
    public static byte[] GetContacts(uint? since = null)
    {
        return since is null ? [Cmd.GetContacts] : [Cmd.GetContacts, .. Bytes.U32(since.Value)];
    }

    public static byte[] GetTime()
    {
        return [Cmd.GetDeviceTime];
    }

    // CMD_SET_DEVICE_TIME: code, uint32 epoch seconds.
    public static byte[] SetTime(uint epochSeconds)
    {
        return [Cmd.SetDeviceTime, .. Bytes.U32(epochSeconds)];
    }

    // CMD_RUN_CLI_COMMAND (MyMesh.cpp, protocol 14+): code, the command line as text — no
    // terminator, the firmware adds the NUL itself and wants at least two characters of text
    // (`len >= 3`). The answer is RESP_CODE_CLI_REPLY with the CLI's reply line.
    public static byte[] CliCommand(string command)
    {
        var text = Encoding.ASCII.GetBytes(command);
        if (text.Length < 2 || text.Length > Wire.MaxTextLength)
        {
            throw new ArgumentException($"a CLI command is 2 to {Wire.MaxTextLength} bytes, not {text.Length}");
        }
        return [Cmd.RunCliCommand, .. text];
    }

    public static byte[] SyncNextMessage()
    {
        return [Cmd.SyncNextMessage];
    }

    // CMD_SEND_TXT_MSG: code, txt type, attempt (0 for the first try; a resend carries attempt + 1
    // and the same timestamp), uint32 sender timestamp (epoch seconds; part of the message's
    // identity on the mesh), 6-byte public key prefix, text. Refuses a text over MaxTextLength
    // bytes of UTF-8 (the hub counts bytes, not characters; contract/text-protocol.md).
    public static byte[] TextMessage(string publicKey, string text, uint timestamp, byte attempt = 0, byte txtType = TxtType.Plain)
    {
        var key = Hex.FromHex(publicKey);
        if (key.Length != Wire.PubKeySize)
        {
            throw new ArgumentException($"public key is {key.Length} bytes, need {Wire.PubKeySize}");
        }
        var body = Encoding.UTF8.GetBytes(text);
        if (body.Length > Wire.MaxTextLength)
        {
            throw new TextTooLongException(body.Length, Wire.MaxTextLength);
        }
        var payload = new byte[3 + 4 + Wire.PubKeyPrefixSize + body.Length];
        payload[0] = Cmd.SendTxtMsg;
        payload[1] = txtType;
        payload[2] = attempt;
        Bytes.U32(timestamp).CopyTo(payload, 3);
        key.AsSpan(0, Wire.PubKeyPrefixSize).CopyTo(payload.AsSpan(7));
        body.CopyTo(payload, 13);
        return payload;
    }

    // CMD_ADD_UPDATE_CONTACT layout (MyMesh.cpp; the contact frame without its last-modified
    // field — not in serial.ts, which never loaded a contact into the companion):
    //   0        code
    //   1..33    public key
    //   33       type
    //   34       flags
    //   35       int8 out path length (-1 = flood)
    //   36..100  out path (64 bytes)
    //   100..132 name, NUL-terminated (the firmware forces byte 131 to NUL)
    //   132..136 uint32 last advert timestamp
    //   136..140 int32 lat * 1e6
    //   140..144 int32 lon * 1e6
    public const int AddContactLength = 144;

    public static byte[] AddContact(
        string publicKey,
        string name,
        byte type = AdvType.Chat,
        byte flags = 0,
        sbyte outPathLen = -1,
        ReadOnlySpan<byte> outPath = default,
        uint lastAdvert = 0,
        double lat = 0,
        double lon = 0)
    {
        var key = Hex.FromHex(publicKey);
        if (key.Length != Wire.PubKeySize)
        {
            throw new ArgumentException($"public key is {key.Length} bytes, need {Wire.PubKeySize}");
        }
        if (outPath.Length > Wire.MaxPathSize)
        {
            throw new ArgumentException($"out path is {outPath.Length} bytes, max {Wire.MaxPathSize}");
        }
        var payload = new byte[AddContactLength];
        payload[0] = Cmd.AddUpdateContact;
        key.CopyTo(payload, 1);
        payload[33] = type;
        payload[34] = flags;
        payload[35] = (byte)outPathLen;
        outPath.CopyTo(payload.AsSpan(36));
        Bytes.Fixed(name, Wire.ContactNameSize).CopyTo(payload, 100);
        Bytes.U32(lastAdvert).CopyTo(payload, 132);
        Bytes.I32((int)Math.Round(lat * 1e6)).CopyTo(payload, 136);
        Bytes.I32((int)Math.Round(lon * 1e6)).CopyTo(payload, 140);
        return payload;
    }

    // CMD_REMOVE_CONTACT (MyMesh.cpp): code, the contact's 32-byte public key. The companion
    // answers OK, or ERR 2 (not found) when its table holds no such key.
    public const int RemoveContactLength = 1 + Wire.PubKeySize;

    public static byte[] RemoveContact(string publicKey)
    {
        var key = Hex.FromHex(publicKey);
        if (key.Length != Wire.PubKeySize)
        {
            throw new ArgumentException($"public key is {key.Length} bytes, need {Wire.PubKeySize}");
        }
        return [Cmd.RemoveContact, .. key];
    }

    public static byte[] AddContact(Contact contact)
    {
        return AddContact(contact.PublicKey, contact.Name, contact.Type, contact.Flags, contact.OutPathLen, Hex.FromHex(contact.OutPath), contact.LastAdvert, contact.Lat, contact.Lon);
    }
}
