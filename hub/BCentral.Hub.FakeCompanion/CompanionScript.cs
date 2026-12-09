using BCentral.Hub.Core.Radio.Protocol;

namespace BCentral.Hub.FakeCompanion;

// What one CMD_SEND_TXT_MSG payload carried, read back from its bytes (layout in Payloads).
public sealed record SentText(byte TextType, byte Attempt, uint Timestamp, string KeyPrefix, string Text)
{
    public static SentText Decode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 13 || payload[0] != Cmd.SendTxtMsg)
        {
            throw new ArgumentException($"not a CMD_SEND_TXT_MSG payload ({payload.Length} bytes)");
        }
        return new SentText(payload[1], payload[2], CompanionFrames.ReadU32(payload, 3), Hex.ToHex(payload.Slice(7, Wire.PubKeyPrefixSize)), System.Text.Encoding.UTF8.GetString(payload[13..]));
    }
}

// A frame to send after a delay: the ack push behind a SENT.
public sealed record Scheduled(TimeSpan Delay, byte[] Frame);

// The companion's answer to one command: frames to send now, frames to send later.
public sealed record Answer(IReadOnlyList<byte[]> Now, IReadOnlyList<Scheduled> Later)
{
    public static Answer Of(params byte[][] now)
    {
        return new Answer(now, []);
    }
}

// The behaviour of a companion, free of any transport (the port of scriptedCompanion in
// companionFrames.ts): a configurable self, a contact table with a capacity (contacts loaded and
// removed by command, and learned by itself from an advert), a clock that only
// moves forward, SENT with an ack id and the ack push after a delay (or never), a queue of
// incoming messages drained by CMD_SYNC_NEXT_MESSAGE. Thread-safe: the TCP server calls it
// from a connection's read loop, a test from its own thread.
public sealed class CompanionScript
{
    private readonly object gate = new();
    private readonly List<Contact> contacts = [];
    private readonly List<SentText> sends = [];
    private readonly List<byte> commands = [];
    private readonly List<string> removed = [];
    private readonly Queue<byte[]> messages = new();
    private readonly List<string> cliLines = [];
    private uint time;

    public CompanionScript()
    {
        time = CompanionFrames.Epoch;
    }

    public string Name { get; set; } = "Stab 1";
    public string PublicKey { get; set; } = CompanionFrames.StaffKey;
    public byte TxPower { get; set; } = 22;
    public double Lat { get; set; } = 55.7;
    public double Lon { get; set; } = 12.6;
    public string FirmwareVersion { get; set; } = "v1.7.1";
    public string FirmwareBuildDate { get; set; } = "19 Feb 2025";
    public string Model { get; set; } = "Fake companion";
    public byte ProtocolVersion { get; set; } = 7;

    // What the CLI answers to `gps fix` (CompanionFrames.Gnss*), from protocol 14 on
    // (CMD_RUN_CLI_COMMAND; an older firmware answers ERR 1 to the command itself). Null is a
    // CLI without the gps commands: "Unknown command".
    public string? GnssFixLine { get; set; }

    // The contact table's capacity (DeviceInfo.maxContacts); CMD_ADD_UPDATE_CONTACT beyond it
    // answers ERR 3 (table full). Even, as the firmware reports it halved.
    public int MaxContacts { get; set; } = 200;

    // How long after SENT the PUSH_CODE_SEND_CONFIRMED follows; zero is "in the same answer";
    // null is never (a message that will be given up).
    public TimeSpan? AckDelay { get; set; } = TimeSpan.Zero;
    public uint RoundTripMs { get; set; } = 800;

    // When true every command is answered with ERR (a device that is not a companion).
    public bool Broken { get; set; }

    // The companion's clock, epoch seconds; CMD_SET_DEVICE_TIME only moves it forward.
    public uint Time
    {
        get
        {
            lock (gate)
            {
                return time;
            }
        }
        set
        {
            lock (gate)
            {
                time = value;
            }
        }
    }

    public IReadOnlyList<Contact> Contacts
    {
        get
        {
            lock (gate)
            {
                return [.. contacts];
            }
        }
    }

    // Every text message handed in, in order.
    public IReadOnlyList<SentText> Sends
    {
        get
        {
            lock (gate)
            {
                return [.. sends];
            }
        }
    }

    // The command codes received, in order.
    public IReadOnlyList<byte> Commands
    {
        get
        {
            lock (gate)
            {
                return [.. commands];
            }
        }
    }

    // The keys taken out by CMD_REMOVE_CONTACT, in order.
    public IReadOnlyList<string> Removed
    {
        get
        {
            lock (gate)
            {
                return [.. removed];
            }
        }
    }

    public int Syncs { get; private set; }

    // The CLI lines received through CMD_RUN_CLI_COMMAND, in order.
    public IReadOnlyList<string> CliLines
    {
        get
        {
            lock (gate)
            {
                return [.. cliLines];
            }
        }
    }

    // The GNSS receiver by a word (the console app's `gnss` command): fix | earlier | last |
    // searching | off | absent, each the firmware's reply line and protocol 14; `unknown` is a
    // firmware that reports nothing (protocol 7 again). False for any other word.
    public bool SetGnss(string word)
    {
        string? line;
        switch (word)
        {
            case "fix":
                line = CompanionFrames.GnssFixNow;
                break;
            case "earlier":
                line = CompanionFrames.GnssFixEarlier;
                break;
            case "last":
                line = CompanionFrames.GnssLastFixSearching;
                break;
            case "searching":
                line = CompanionFrames.GnssNoFixSearching;
                break;
            case "off":
                line = CompanionFrames.GnssNoFix;
                break;
            case "absent":
                line = CompanionFrames.GnssNoReceiver;
                break;
            case "unknown":
                line = null;
                break;
            default:
                return false;
        }
        lock (gate)
        {
            GnssFixLine = line;
            ProtocolVersion = line is null ? (byte)7 : Wire.CliProtocolVersion;
        }
        return true;
    }

    public void AddContact(Contact contact)
    {
        lock (gate)
        {
            contacts.RemoveAll(c => c.PublicKey == contact.PublicKey);
            contacts.Add(contact);
        }
    }

    public void AddContact(string publicKey, string name, byte type = AdvType.Chat)
    {
        AddContact(new Contact(publicKey, type, 0, -1, "", name, 0, 0, 0, Time));
    }

    public void ClearContacts()
    {
        lock (gate)
        {
            contacts.Clear();
        }
    }

    // A message from a contact landed on the companion: queued for CMD_SYNC_NEXT_MESSAGE. The
    // PUSH_CODE_MSG_WAITING the firmware sends is the transport's to push.
    public void QueueMessage(byte[] frame)
    {
        lock (gate)
        {
            messages.Enqueue(frame);
        }
    }

    public int QueuedMessages
    {
        get
        {
            lock (gate)
            {
                return messages.Count;
            }
        }
    }

    public byte[] SelfInfoFrame()
    {
        return CompanionFrames.SelfInfoFrame(Name, PublicKey, TxPower, Lat, Lon);
    }

    public byte[] DeviceInfoFrame()
    {
        return CompanionFrames.DeviceInfoFrame(FirmwareVersion, ProtocolVersion, (byte)(MaxContacts / 2), 8, 123456, FirmwareBuildDate, Model);
    }

    public Answer Reply(byte[] payload)
    {
        lock (gate)
        {
            if (payload.Length == 0)
            {
                return Answer.Of();
            }
            commands.Add(payload[0]);
            if (Broken)
            {
                return Answer.Of(CompanionFrames.ErrFrame(ErrCode.UnsupportedCmd));
            }
            switch (payload[0])
            {
                case Cmd.SendTxtMsg:
                    {
                        var sent = SentText.Decode(payload);
                        var index = sends.Count;
                        sends.Add(sent);
                        var ack = CompanionFrames.FirstAck + (uint)index;
                        var sentFrame = CompanionFrames.SentFrame(false, ack, CompanionFrames.EstTimeoutMs);
                        var ackFrame = CompanionFrames.AckFrame(ack, RoundTripMs);
                        if (AckDelay is null)
                        {
                            return Answer.Of(sentFrame);
                        }
                        if (AckDelay == TimeSpan.Zero)
                        {
                            return Answer.Of(sentFrame, ackFrame);
                        }
                        return new Answer([sentFrame], [new Scheduled(AckDelay.Value, ackFrame)]);
                    }
                case Cmd.SyncNextMessage:
                    Syncs++;
                    return Answer.Of(messages.TryDequeue(out var next) ? next : CompanionFrames.NoMoreMessagesFrame());
                case Cmd.DeviceQuery:
                    return Answer.Of(DeviceInfoFrame());
                case Cmd.AppStart:
                    return Answer.Of(SelfInfoFrame());
                case Cmd.GetDeviceTime:
                    return Answer.Of(CompanionFrames.CurrTimeFrame(time));
                case Cmd.SetDeviceTime:
                    {
                        var requested = CompanionFrames.ReadU32(payload, 1);
                        if (requested > time)
                        {
                            time = requested;
                        }
                        return Answer.Of(CompanionFrames.OkFrame());
                    }
                case Cmd.GetContacts:
                    {
                        var frames = new List<byte[]> { CompanionFrames.ContactsStartFrame((uint)contacts.Count) };
                        frames.AddRange(contacts.Select(contact => CompanionFrames.ContactFrame(contact)));
                        frames.Add(CompanionFrames.EndOfContactsFrame());
                        return new Answer(frames, []);
                    }
                case Cmd.AddUpdateContact:
                    return Answer.Of(AddOrUpdate(payload));
                case Cmd.RemoveContact:
                    return Answer.Of(Remove(payload));
                case Cmd.RunCliCommand when ProtocolVersion >= Wire.CliProtocolVersion && payload.Length >= 3:
                    {
                        // MyMesh.cpp:1107-1120: the text after the code is the command line; a line
                        // no handler takes is answered "Unknown command".
                        var line = System.Text.Encoding.ASCII.GetString(payload.AsSpan(1));
                        cliLines.Add(line);
                        var reply = line == GnssFixReply.Command && GnssFixLine is not null ? GnssFixLine : CompanionFrames.CliUnknownCommand;
                        return Answer.Of(CompanionFrames.CliReplyFrame(reply));
                    }
                default:
                    return Answer.Of(CompanionFrames.ErrFrame(ErrCode.UnsupportedCmd));
            }
        }
    }

    // CMD_ADD_UPDATE_CONTACT as the firmware reads it (layout in Payloads.AddContact).
    private byte[] AddOrUpdate(byte[] payload)
    {
        if (payload.Length < Payloads.AddContactLength)
        {
            return CompanionFrames.ErrFrame(ErrCode.IllegalArg);
        }
        var span = payload.AsSpan();
        var key = Hex.ToHex(span.Slice(1, Wire.PubKeySize));
        var outPathLen = (sbyte)span[35];
        var used = Math.Clamp(outPathLen, (sbyte)0, (sbyte)Wire.MaxPathSize);
        var contact = new Contact(
            key,
            span[33],
            span[34],
            outPathLen,
            Hex.ToHex(span.Slice(36, used)),
            ReadName(span.Slice(100, Wire.ContactNameSize)),
            CompanionFrames.ReadU32(span, 132),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span.Slice(136, 4)) / 1e6,
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span.Slice(140, 4)) / 1e6,
            time);
        var existing = contacts.FindIndex(c => c.PublicKey == key);
        if (existing >= 0)
        {
            contacts[existing] = contact;
            return CompanionFrames.OkFrame();
        }
        if (contacts.Count >= MaxContacts)
        {
            return CompanionFrames.ErrFrame(ErrCode.TableFull);
        }
        contacts.Add(contact);
        return CompanionFrames.OkFrame();
    }

    // CMD_REMOVE_CONTACT as the firmware reads it (layout in Payloads.RemoveContact): OK when the
    // table held the key, ERR 2 (not found) when it did not.
    private byte[] Remove(byte[] payload)
    {
        if (payload.Length < Payloads.RemoveContactLength)
        {
            return CompanionFrames.ErrFrame(ErrCode.IllegalArg);
        }
        var key = Hex.ToHex(payload.AsSpan(1, Wire.PubKeySize));
        if (contacts.RemoveAll(c => c.PublicKey == key) == 0)
        {
            return CompanionFrames.ErrFrame(ErrCode.NotFound);
        }
        removed.Add(key);
        return CompanionFrames.OkFrame();
    }

    // The companion hears an advert: a node it did not know takes a slot of its table by itself
    // (while there is one), a node it knows has its advert time moved. The contact as the
    // companion now holds it — the PUSH_CODE_NEW_ADVERT frame is the transport's to push — or
    // null when the table is full and the node is not in it.
    public Contact? HearAdvert(string publicKey, string name, byte type = AdvType.Chat)
    {
        lock (gate)
        {
            var existing = contacts.FindIndex(c => c.PublicKey == publicKey);
            if (existing >= 0)
            {
                contacts[existing] = contacts[existing] with { LastAdvert = time, LastMod = time };
                return contacts[existing];
            }
            if (contacts.Count >= MaxContacts)
            {
                return null;
            }
            var contact = new Contact(publicKey, type, 0, -1, "", name, time, 0, 0, time);
            contacts.Add(contact);
            return contact;
        }
    }

    private static string ReadName(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return System.Text.Encoding.UTF8.GetString(end < 0 ? field : field[..end]);
    }
}
