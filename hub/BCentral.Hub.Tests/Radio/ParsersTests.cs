using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Radio.Protocol;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Radio;

// serial.test.ts: parseSelfInfo, parseDeviceInfo, parseContact, parseContactsStart,
// parseContactMessage, parseSent, parseAck, parseCurrTime, parseErr — the same fixtures.
public sealed class ParsersTests
{
    [Fact]
    public void SelfInfo_reads_every_field_from_the_documented_layout()
    {
        var info = SelfInfo.Parse(SelfInfoFrame(name: "Stab 1", txPower: 20, lat: 55.7, lon: 12.6));
        Assert.Equal(new SelfInfo(1, 20, 22, StaffKey, 55.7, 12.6, 869525, 62500, 8, 5, "Stab 1"), info);
    }

    [Fact]
    public void SelfInfo_reads_a_Danish_name_and_a_negative_longitude()
    {
        var info = SelfInfo.Parse(SelfInfoFrame(name: "Stab Øst", lon: -0.5));
        Assert.Equal("Stab Øst", info.Name);
        Assert.Equal(-0.5, info.Lon);
    }

    [Fact]
    public void SelfInfo_rejects_the_wrong_code_and_a_short_frame()
    {
        Assert.Throws<FrameException>(() => SelfInfo.Parse(OkFrame()));
        Assert.Throws<FrameException>(() => SelfInfo.Parse(SelfInfoFrame()[..40]));
        Assert.Throws<FrameException>(() => SelfInfo.Parse([]));
    }

    [Fact]
    public void DeviceInfo_reads_version_limits_pin_build_date_board_and_version_string()
    {
        Assert.Equal(
            new DeviceInfo(7, 200, 8, 123456, "19 Feb 2025", "Heltec V3", "v1.7.1"),
            DeviceInfo.Parse(DeviceInfoFrame("v1.7.1")));
    }

    [Fact]
    public void DeviceInfo_tolerates_the_short_answer_of_an_old_firmware()
    {
        Assert.Equal(new DeviceInfo(1, 0, 0, 0, "", "", ""), DeviceInfo.Parse([Resp.DeviceInfo, 1]));
        Assert.Throws<FrameException>(() => DeviceInfo.Parse([Resp.DeviceInfo]));
    }

    [Fact]
    public void Contact_reads_a_flood_path_contact()
    {
        var contact = Contact.Parse(ContactFrame(name: "Hans", lastAdvert: Epoch, lastMod: Epoch - 100));
        Assert.Equal(new Contact(HansKey, 1, 0, -1, "", "Hans", Epoch, 55.7, 12.6, Epoch - 100), contact);
    }

    [Fact]
    public void Contact_reads_only_the_used_part_of_the_path_and_a_never_heard_contact()
    {
        var contact = Contact.Parse(ContactFrame(outPathLen: 2, outPath: [0xaa, 0xbb, 0xcc], lastAdvert: 0, type: 2));
        Assert.Equal(2, contact.OutPathLen);
        Assert.Equal("aabb", contact.OutPath);
        Assert.Equal(0u, contact.LastAdvert);
        Assert.Equal(2, contact.Type);
    }

    [Fact]
    public void Contact_accepts_the_same_layout_behind_PUSH_CODE_NEW_ADVERT()
    {
        var contact = Contact.Parse(ContactFrame(code: Push.NewAdvert, name: "Peter", publicKey: PeterKey));
        Assert.Equal("Peter", contact.Name);
        Assert.Equal(PeterKey, contact.PublicKey);
    }

    [Fact]
    public void Contact_rejects_a_short_frame()
    {
        Assert.Throws<FrameException>(() => Contact.Parse(ContactFrame()[..147]));
    }

    [Fact]
    public void ContactsStart_reads_the_count()
    {
        Assert.Equal(7u, ContactsStart.Parse(ContactsStartFrame(7)));
        Assert.Equal(0u, ContactsStart.Parse([Resp.ContactsStart]));
    }

    [Fact]
    public void ContactMessage_reads_a_v1_frame()
    {
        var message = ContactMessage.Parse(ContactMessageV1Frame("R1", pathLen: 3, senderTimestamp: Epoch));
        Assert.Equal(new ContactMessage(1, null, HansKey[..12], 3, 0, Epoch, "R1"), message);
    }

    [Fact]
    public void ContactMessage_reads_a_v3_frame_with_SNR_and_Danish_text()
    {
        var message = ContactMessage.Parse(ContactMessageV3Frame("vedr. #1 alle ok, kælder i nr 4 har vand", senderKey: PeterKey, snr: -5.5, senderTimestamp: Epoch + 92));
        Assert.Equal(new ContactMessage(3, -5.5, PeterKey[..12], 0, 0, Epoch + 92, "vedr. #1 alle ok, kælder i nr 4 har vand"), message);
    }

    [Fact]
    public void ContactMessage_keeps_an_empty_text_and_rejects_a_truncated_header()
    {
        Assert.Equal("", ContactMessage.Parse(ContactMessageV1Frame("")).Text);
        Assert.Throws<FrameException>(() => ContactMessage.Parse(ContactMessageV3Frame("x")[..15]));
    }

    [Fact]
    public void Sent_reads_the_flood_flag_the_ack_and_the_estimate()
    {
        Assert.Equal(new Sent(false, 0xdeadbeef, 4500), Sent.Parse(SentFrame(false, 0xdeadbeef, 4500)));
        Assert.True(Sent.Parse(SentFrame(true, 1, 2)).IsFlood);
        Assert.Throws<FrameException>(() => Sent.Parse(SentFrame(false, 1, 2)[..9]));
    }

    [Fact]
    public void Ack_reads_SEND_CONFIRMED()
    {
        Assert.Equal(new Ack(0xdeadbeef, 1234), Ack.Parse(AckFrame(0xdeadbeef, 1234)));
        Assert.Throws<FrameException>(() => Ack.Parse(OkFrame()));
    }

    [Fact]
    public void CurrentTime_reads_CURR_TIME()
    {
        Assert.Equal(Epoch, CurrentTime.Parse(CurrTimeFrame(Epoch)));
        Assert.Equal(0xffffffff, CurrentTime.Parse(CurrTimeFrame(0xffffffff)));
        Assert.Throws<FrameException>(() => CurrentTime.Parse([Resp.CurrTime, 1, 2]));
    }

    [Fact]
    public void ErrorResponse_reads_ERR_with_and_without_a_code()
    {
        Assert.Equal((byte)6, ErrorResponse.Parse(ErrFrame(6)));
        Assert.Null(ErrorResponse.Parse(ErrFrame()));
        Assert.Throws<FrameException>(() => ErrorResponse.Parse(OkFrame()));
    }

    [Fact]
    public void Self_info_and_app_start_agree_on_the_protocol_version()
    {
        Assert.Equal(Payloads.AppStart("x")[1], Payloads.DeviceQuery()[1]);
        Assert.Equal(Resp.SelfInfo, SelfInfoFrame()[0]);
    }

    // P5-06: the firmware's answer to the CLI line `gps fix` (CMD_RUN_CLI_COMMAND 66 →
    // RESP_CODE_CLI_REPLY 29), every line CommonGpsPrefs.cpp:118-146 can print.
    [Fact]
    public void GnssFixReply_is_code_29_and_the_reply_line_byte_for_byte()
    {
        Assert.Equal(29, Resp.CliReply);
        Assert.Equal(
            [29, 0x3e, 0x20, 0x4e, 0x6f, 0x20, 0x66, 0x69, 0x78],
            CliReplyFrame(GnssNoFix));
        Assert.Equal(new GnssFixReply(GnssFixState.Never, null), GnssFixReply.Parse([29, 0x3e, 0x20, 0x4e, 0x6f, 0x20, 0x66, 0x69, 0x78]));
    }

    [Fact]
    public void GnssFixReply_reads_a_fix_now_an_earlier_fix_no_fix_and_no_receiver()
    {
        Assert.Equal(new GnssFixReply(GnssFixState.Current, 7), GnssFixReply.Parse(CliReplyFrame(GnssFixNow)));
        Assert.Equal(new GnssFixReply(GnssFixState.Current, 12), GnssFixReply.Parse(CliReplyFrame("> Fix (12 sat): -33.868800, -151.209300")));
        Assert.Equal(new GnssFixReply(GnssFixState.Earlier, 6), GnssFixReply.Parse(CliReplyFrame(GnssFixEarlier)));
        Assert.Equal(new GnssFixReply(GnssFixState.Earlier, 5, Searching: true), GnssFixReply.Parse(CliReplyFrame(GnssFixEarlierSearching)));
        Assert.Equal(new GnssFixReply(GnssFixState.Earlier, 4), GnssFixReply.Parse(CliReplyFrame("> Fix 45s ago (4 sat): 55.676098, 12.568337")));
        Assert.Equal(new GnssFixReply(GnssFixState.Never, null), GnssFixReply.Parse(CliReplyFrame(GnssNoFix)));
        Assert.Equal(new GnssFixReply(GnssFixState.Never, null, Searching: true), GnssFixReply.Parse(CliReplyFrame(GnssNoFixSearching)));
        Assert.Equal(new GnssFixReply(GnssFixState.NoReceiver, null), GnssFixReply.Parse(CliReplyFrame(GnssNoReceiver)));
        Assert.Equal(new GnssFixReply(GnssFixState.NotReported, null), GnssFixReply.Parse(CliReplyFrame(CliUnknownCommand)));
    }

    // P5-17: the earlier fix has two spellings — the code's "> Fix <age> ago" and the firmware
    // documentation's "> Last fix <age> ago" — and each is read by its exact prefix, a fixture
    // for each. `acq` in the line is the receiver running: searching.
    [Fact]
    public void GnssFixReply_reads_both_spellings_of_an_earlier_fix_by_their_exact_prefix()
    {
        Assert.Equal("> Fix 12m ago (6 sat): 55.676098, 12.568337", GnssFixEarlier);
        Assert.Equal("> Last fix 12m ago (6 sat): 55.676098, 12.568337", GnssLastFix);
        Assert.Equal(new GnssFixReply(GnssFixState.Earlier, 6), GnssFixReply.Parse(CliReplyFrame(GnssFixEarlier)));
        Assert.Equal(new GnssFixReply(GnssFixState.Earlier, 6), GnssFixReply.Parse(CliReplyFrame(GnssLastFix)));
        Assert.Equal(new GnssFixReply(GnssFixState.Earlier, 5, Searching: true), GnssFixReply.Parse(CliReplyFrame(GnssFixEarlierSearching)));
        Assert.Equal(new GnssFixReply(GnssFixState.Earlier, 5, Searching: true), GnssFixReply.Parse(CliReplyFrame(GnssLastFixSearching)));
        foreach (var line in new[]
        {
            "> last fix 12m ago (6 sat): 55.676098, 12.568337",
            "> Last Fix 12m ago (6 sat): 55.676098, 12.568337",
            "> Lastfix 12m ago (6 sat): 55.676098, 12.568337",
            "> Last fix (6 sat): 55.676098, 12.568337",
            "> Last fix 12m ago (6 sat), acq: 55.676098, 12.568337",
            "> The last fix 12m ago (6 sat): 55.676098, 12.568337",
            ">  Last fix 12m ago (6 sat): 55.676098, 12.568337",
        })
        {
            Assert.Throws<FrameException>(() => GnssFixReply.Parse(CliReplyFrame(line)));
        }
    }

    [Fact]
    public void The_reason_behind_a_fix_is_one_of_five_words_from_the_firmware_s_answer()
    {
        Assert.Equal(["fix", "searching", "receiver_off", "no_receiver", "not_reported"], GnssFixReasons.All);
        string Reason(string line)
        {
            return CompanionClockRules.ReasonOf(GnssFixReply.Parse(CliReplyFrame(line)));
        }

        Assert.Equal(GnssFixReasons.Fix, Reason(GnssFixNow));
        Assert.Equal(GnssFixReasons.ReceiverOff, Reason(GnssFixEarlier));
        Assert.Equal(GnssFixReasons.ReceiverOff, Reason(GnssLastFix));
        Assert.Equal(GnssFixReasons.Searching, Reason(GnssFixEarlierSearching));
        Assert.Equal(GnssFixReasons.Searching, Reason(GnssLastFixSearching));
        Assert.Equal(GnssFixReasons.ReceiverOff, Reason(GnssNoFix));
        Assert.Equal(GnssFixReasons.Searching, Reason(GnssNoFixSearching));
        Assert.Equal(GnssFixReasons.NoReceiver, Reason(GnssNoReceiver));
        Assert.Equal(GnssFixReasons.NotReported, Reason(CliUnknownCommand));
        // A firmware that was not asked, or whose answer was dropped.
        Assert.Equal(GnssFixReasons.NotReported, CompanionClockRules.ReasonOf(null));
    }

    [Theory]
    [InlineData("> Fix")]
    [InlineData("> Fix (7 sat)")]
    [InlineData("> Fix (7 sat): 55.676098")]
    [InlineData("> Fix (seven sat): 55.676098, 12.568337")]
    [InlineData("> Fix (7 sat): 55.676098, 12.568337 ")]
    [InlineData("> fix (7 sat): 55.676098, 12.568337")]
    [InlineData("> Fix 12 ago (6 sat): 55.676098, 12.568337")]
    [InlineData("> Fix (99999999999 sat): 55.676098, 12.568337")]
    [InlineData("> No fix yet")]
    [InlineData("> No fix\n")]
    [InlineData("> on, active, 7 sats 2s ago, continuous")]
    [InlineData("OK")]
    [InlineData("xx|> No fix")]
    public void GnssFixReply_rejects_any_other_line(string line)
    {
        Assert.Throws<FrameException>(() => GnssFixReply.Parse(CliReplyFrame(line)));
    }

    [Fact]
    public void GnssFixReply_rejects_the_wrong_code_and_an_empty_reply()
    {
        Assert.Throws<FrameException>(() => GnssFixReply.Parse(OkFrame()));
        Assert.Throws<FrameException>(() => GnssFixReply.Parse([Resp.CliReply]));
        Assert.Throws<FrameException>(() => GnssFixReply.Parse([]));
    }
}
