using BCentral.Hub.Core.Radio.Protocol;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Radio;

// serial.test.ts: payload builders and textMessagePayload, byte for byte; plus AddContact, which
// the TypeScript never built.
public sealed class PayloadsTests
{
    [Fact]
    public void AppStart_carries_the_protocol_version_and_the_app_name_after_6_reserved_bytes()
    {
        Assert.Equal([Cmd.AppStart, 3, 0, 0, 0, 0, 0, 0, .. Text("BCentral")], Payloads.AppStart("BCentral"));
    }

    [Fact]
    public void The_one_byte_and_uint32_commands()
    {
        Assert.Equal([Cmd.DeviceQuery, 3], Payloads.DeviceQuery());
        Assert.Equal([Cmd.GetDeviceTime], Payloads.GetTime());
        Assert.Equal([Cmd.GetContacts], Payloads.GetContacts());
        Assert.Equal([Cmd.GetContacts, .. U32(Epoch)], Payloads.GetContacts(Epoch));
        Assert.Equal([Cmd.SetDeviceTime, .. U32(Epoch)], Payloads.SetTime(Epoch));
        Assert.Equal([Cmd.SyncNextMessage], Payloads.SyncNextMessage());
    }

    // P5-06: CMD_RUN_CLI_COMMAND is the code and the command line, nothing after it.
    [Fact]
    public void CliCommand_is_code_66_and_the_line_as_ASCII()
    {
        Assert.Equal(66, Cmd.RunCliCommand);
        Assert.Equal("gps fix", GnssFixReply.Command);
        Assert.Equal([66, 0x67, 0x70, 0x73, 0x20, 0x66, 0x69, 0x78], Payloads.CliCommand(GnssFixReply.Command));
        // The firmware takes the command only with two characters of text or more (len >= 3).
        Assert.Throws<ArgumentException>(() => Payloads.CliCommand("x"));
        Assert.Throws<ArgumentException>(() => Payloads.CliCommand(new string('a', 161)));
    }

    [Fact]
    public void TextMessage_lays_out_type_attempt_timestamp_key_prefix_and_text()
    {
        var payload = Payloads.TextMessage(HansKey, "Meld status", Epoch, attempt: 2);
        Assert.Equal(
            [Cmd.SendTxtMsg, TxtType.Plain, 2, .. U32(Epoch), .. Hex.FromHex(HansKey)[..6], .. Text("Meld status")],
            payload);
    }

    [Fact]
    public void TextMessage_defaults_to_plain_text_and_attempt_0()
    {
        var payload = Payloads.TextMessage(HansKey, "R1", Epoch);
        Assert.Equal(TxtType.Plain, payload[1]);
        Assert.Equal(0, payload[2]);
    }

    [Fact]
    public void TextMessage_counts_UTF8_bytes_against_the_160_byte_limit()
    {
        Assert.Equal(160, Wire.MaxTextLength);
        Assert.Equal(173, Payloads.TextMessage(HansKey, new string('a', 160), Epoch).Length);
        var tooLong = Assert.Throws<TextTooLongException>(() => Payloads.TextMessage(HansKey, new string('a', 161), Epoch));
        Assert.Equal(161, tooLong.Bytes);
        Assert.Equal(160, tooLong.Max);
        // Danish letters cost two bytes each.
        Assert.Equal(173, Payloads.TextMessage(HansKey, new string('ø', 80), Epoch).Length);
        Assert.Throws<TextTooLongException>(() => Payloads.TextMessage(HansKey, new string('ø', 80) + "a", Epoch));
    }

    [Fact]
    public void TextMessage_refuses_a_key_that_is_not_32_bytes()
    {
        Assert.Throws<ArgumentException>(() => Payloads.TextMessage("7a7a", "x", Epoch));
    }

    [Fact]
    public void AddContact_is_the_contact_frame_without_its_last_modified_field()
    {
        var payload = Payloads.AddContact(HansKey, "Hans", lastAdvert: Epoch, lat: 55.7, lon: 12.6);
        Assert.Equal(Payloads.AddContactLength, payload.Length);
        Assert.Equal(Cmd.AddUpdateContact, payload[0]);
        Assert.Equal(Hex.FromHex(HansKey), payload[1..33]);
        Assert.Equal(AdvType.Chat, payload[33]);
        Assert.Equal(0, payload[34]);
        Assert.Equal(0xff, payload[35]);
        Assert.Equal(new byte[64], payload[36..100]);
        Assert.Equal([.. Text("Hans"), .. new byte[28]], payload[100..132]);
        Assert.Equal(U32(Epoch), payload[132..136]);
        Assert.Equal(I32(55700000), payload[136..140]);
        Assert.Equal(I32(12600000), payload[140..144]);

        // The companion parses it as the contact it will report back (the last-modified is its own).
        byte[] asReported = [Resp.Contact, .. payload[1..], .. U32(Epoch + 5)];
        var contact = Contact.Parse(asReported);
        Assert.Equal(new Contact(HansKey, AdvType.Chat, 0, -1, "", "Hans", Epoch, 55.7, 12.6, Epoch + 5), contact);
        Assert.Equal(payload, Payloads.AddContact(contact));
    }

    [Fact]
    public void AddContact_cuts_a_long_name_at_a_character_boundary_and_keeps_the_terminator()
    {
        var payload = Payloads.AddContact(PeterKey, new string('Ø', 20));
        var name = payload[100..132];
        Assert.Equal(Text(new string('Ø', 15)), name[..30]);
        Assert.Equal(0, name[30]);
        Assert.Equal(0, name[31]);
        Assert.Equal(new string('Ø', 15), Contact.Parse([Resp.Contact, .. payload[1..], .. U32(0)]).Name);
    }

    [Fact]
    public void AddContact_refuses_a_bad_key_or_path()
    {
        Assert.Throws<ArgumentException>(() => Payloads.AddContact("7a7a", "x"));
        Assert.Throws<ArgumentException>(() => Payloads.AddContact(HansKey, "x", outPathLen: 65, outPath: new byte[65]));
    }

    [Fact]
    public void RemoveContact_is_the_code_and_the_whole_key()
    {
        var payload = Payloads.RemoveContact(HansKey);
        Assert.Equal(Payloads.RemoveContactLength, payload.Length);
        Assert.Equal(33, payload.Length);
        Assert.Equal(15, payload[0]);
        Assert.Equal(Cmd.RemoveContact, payload[0]);
        Assert.Equal(HansKey, Hex.ToHex(payload.AsSpan(1)));
        Assert.Throws<ArgumentException>(() => Payloads.RemoveContact("7a7a"));
    }
}
