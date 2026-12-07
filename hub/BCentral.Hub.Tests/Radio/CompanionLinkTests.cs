using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Radio.Protocol;
using BCentral.Hub.FakeCompanion;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Radio;

// serial.test.ts: companionCommand and the companion operations over the in-memory fake
// transport — the exact behaviour of the TypeScript class.
public sealed class CompanionLinkTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(30);

    private sealed class Open
    {
        public Open(int? inboxLimit = null, TimeSpan? quietPeriod = null)
        {
            Transport = new FakeTransport();
            Logger = new ListLogger();
            Link = new CompanionLink(
                Transport,
                new CompanionLinkOptions { InboxLimit = inboxLimit ?? CompanionLink.DefaultInboxLimit, QuietPeriod = quietPeriod ?? TimeSpan.Zero },
                Logger);
            Link.FrameReceived += frame => Frames.Add(frame);
            Link.PushReceived += frame => Pushes.Add(frame);
            Link.Start();
        }

        public FakeTransport Transport { get; }
        public ListLogger Logger { get; }
        public CompanionLink Link { get; }
        public List<byte[]> Frames { get; } = [];
        public List<byte[]> Pushes { get; } = [];
    }

    [Fact]
    public async Task Command_sends_the_payload_and_returns_the_first_expected_response()
    {
        var open = new Open();
        open.Transport.AutoReply = _ => [CurrTimeFrame(Epoch)];
        var frame = await open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]);
        Assert.Equal(Epoch, CurrentTime.Parse(frame));
        Assert.Equal([Payloads.GetTime()], open.Transport.Sent);
    }

    [Fact]
    public async Task Command_never_takes_a_push_as_the_answer_pushes_land_in_the_inbox_and_PushReceived()
    {
        var open = new Open();
        open.Transport.AutoReply = _ => [MsgWaitingFrame(), AckFrame(1, 2), CurrTimeFrame(Epoch)];
        var frame = await open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]);
        Assert.Equal(Resp.CurrTime, frame[0]);
        Assert.Equal([MsgWaitingFrame(), AckFrame(1, 2)], open.Link.Inbox);
        Assert.Equal(open.Link.Inbox, open.Pushes);
        Assert.Equal(3, open.Frames.Count);
    }

    [Fact]
    public async Task The_inbox_is_capped_dropping_the_oldest_push()
    {
        var open = new Open(inboxLimit: 2);
        open.Transport.AutoReply = _ => [[0x80, 1], [0x80, 2], [0x80, 3], OkFrame()];
        await open.Link.CommandAsync(Payloads.GetTime(), [Resp.Ok]);
        Assert.Equal([[0x80, 2], [0x80, 3]], open.Link.Inbox);
    }

    [Fact]
    public async Task ERR_throws_CompanionErrorException_with_the_code()
    {
        var open = new Open();
        open.Transport.AutoReply = _ => [ErrFrame(6)];
        var failure = await Assert.ThrowsAsync<CompanionErrorException>(() => open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]));
        Assert.Equal((byte)6, failure.ErrorCode);
    }

    [Fact]
    public async Task A_command_times_out_when_nothing_expected_arrives()
    {
        var open = new Open();
        open.Transport.AutoReply = _ => [[Push.Advert]];
        await Assert.ThrowsAsync<CompanionTimeoutException>(() => open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime], Short));
        Assert.Single(open.Link.Inbox);
    }

    [Fact]
    public async Task An_unexpected_response_is_dropped_and_logged_while_the_wait_goes_on()
    {
        var open = new Open();
        open.Transport.AutoReply = _ => [OkFrame(), CurrTimeFrame(Epoch)];
        var frame = await open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]);
        Assert.Equal(Resp.CurrTime, frame[0]);
        Assert.True(open.Logger.Any("dropped unexpected response 0x00"));
    }

    [Fact]
    public async Task A_late_answer_to_a_timed_out_command_does_not_answer_the_next_one()
    {
        var open = new Open();
        await Assert.ThrowsAsync<CompanionTimeoutException>(() => open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime], Short));
        open.Transport.Push(CurrTimeFrame(1)); // the late answer
        await Wait.Until(() => open.Frames.Count == 1, "the late answer to arrive");
        open.Transport.AutoReply = _ => [CurrTimeFrame(2)];
        var frame = await open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]);
        Assert.Equal(2u, CurrentTime.Parse(frame));
    }

    [Fact]
    public async Task Commands_run_one_at_a_time_in_call_order()
    {
        var open = new Open();
        open.Transport.AutoReply = payload => payload[0] == Cmd.GetDeviceTime ? [CurrTimeFrame(Epoch)] : [DeviceInfoFrame()];
        var first = open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]);
        var second = open.Link.CommandAsync(Payloads.DeviceQuery(), [Resp.DeviceInfo]);
        Assert.Equal(Resp.CurrTime, (await first)[0]);
        Assert.Equal(Resp.DeviceInfo, (await second)[0]);
        Assert.Equal([Cmd.GetDeviceTime, Cmd.DeviceQuery], open.Transport.Sent.Select(payload => payload[0]));
    }

    [Fact]
    public async Task Closing_the_transport_mid_wait_and_afterwards_gives_CompanionClosedException()
    {
        var open = new Open();
        var pending = open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]);
        open.Transport.Close();
        await Assert.ThrowsAsync<CompanionClosedException>(() => pending);
        Assert.True(open.Link.IsClosed);
        await Assert.ThrowsAsync<CompanionClosedException>(() => open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]));
    }

    [Fact]
    public async Task Closed_is_raised_once_when_the_read_loop_ends()
    {
        var transport = new FakeTransport();
        var link = new CompanionLink(transport);
        var closedCalls = 0;
        Exception? failure = new InvalidOperationException("not yet");
        link.Closed += error =>
        {
            closedCalls++;
            failure = error;
        };
        link.Start();
        transport.Close();
        await link.Completion;
        Assert.Equal(1, closedCalls);
        Assert.Null(failure);
    }

    [Fact]
    public async Task WaitForPush_takes_the_push_out_of_the_inbox_or_waits_for_it()
    {
        var open = new Open();
        open.Transport.Push(MsgWaitingFrame());
        open.Transport.Push(AckFrame(7, 100));
        var ack = await open.Link.WaitForPushAsync(Push.SendConfirmed, TimeSpan.FromSeconds(2));
        Assert.Equal(new Ack(7, 100), Ack.Parse(ack));
        Assert.Equal([MsgWaitingFrame()], open.Link.Inbox);

        var waiting = open.Link.WaitForPushAsync(Push.SendConfirmed, TimeSpan.FromSeconds(2));
        open.Transport.Push(AckFrame(8, 200));
        Assert.Equal(8u, Ack.Parse(await waiting).AckCode);
        await Assert.ThrowsAsync<CompanionTimeoutException>(() => open.Link.WaitForPushAsync(Push.SendConfirmed, Short));
        Assert.Equal([MsgWaitingFrame()], open.Link.TakePushes());
        Assert.Empty(open.Link.Inbox);
    }

    [Fact]
    public async Task The_quiet_period_spaces_two_commands()
    {
        var open = new Open(quietPeriod: TimeSpan.FromMilliseconds(150));
        open.Transport.AutoReply = _ => [CurrTimeFrame(Epoch)];
        var started = System.Diagnostics.Stopwatch.StartNew();
        await open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]);
        await open.Link.CommandAsync(Payloads.GetTime(), [Resp.CurrTime]);
        Assert.True(started.ElapsedMilliseconds >= 140, $"second command after {started.ElapsedMilliseconds} ms");
        Assert.Equal(2, open.Transport.Sent.Count);
    }

    // --- companion operations ---------------------------------------------------------------

    [Fact]
    public async Task Query_asks_the_device_first_then_starts_the_app()
    {
        var open = new Open();
        var script = new CompanionScript();
        open.Transport.AutoReply = payload => script.Reply(payload).Now;
        var identity = await open.Link.QueryAsync("BCentral");
        Assert.Equal("v1.7.1", identity.Device?.FirmwareVersion);
        Assert.Equal("Stab 1", identity.Self.Name);
        Assert.Equal([Cmd.DeviceQuery, Cmd.AppStart], open.Transport.Sent.Select(payload => payload[0]));
        Assert.Equal(Payloads.AppStart("BCentral"), open.Transport.Sent[1]);
    }

    [Fact]
    public async Task Query_survives_a_firmware_that_answers_ERR_to_the_device_query()
    {
        var open = new Open();
        open.Transport.AutoReply = payload => payload[0] == Cmd.DeviceQuery ? [ErrFrame(1)] : [SelfInfoFrame(name: "Old")];
        var identity = await open.Link.QueryAsync("BCentral");
        Assert.Null(identity.Device);
        Assert.Equal("Old", identity.Self.Name);
    }

    [Fact]
    public async Task SetTime_reads_before_sets_reads_after()
    {
        var open = new Open();
        var script = new CompanionScript { Time = 100 };
        open.Transport.AutoReply = payload => script.Reply(payload).Now;
        Assert.Equal(new SetTimeResult(100, 500, 500), await open.Link.SetTimeAsync(500));
        // The companion's clock only moves forward: a lower time is ignored and reported as such.
        Assert.Equal(new SetTimeResult(500, 200, 500), await open.Link.SetTimeAsync(200));
        Assert.Equal(
            [Cmd.GetDeviceTime, Cmd.SetDeviceTime, Cmd.GetDeviceTime, Cmd.GetDeviceTime, Cmd.SetDeviceTime, Cmd.GetDeviceTime],
            open.Transport.Sent.Select(payload => payload[0]));
    }

    [Fact]
    public async Task GetContacts_collects_the_stream_between_START_and_END_ignoring_pushes()
    {
        var open = new Open();
        open.Transport.AutoReply = _ =>
        [
            ContactsStartFrame(2),
            ContactFrame(name: "Hans"),
            [Push.Advert, .. Hex.FromHex(PeterKey)],
            ContactFrame(name: "Peter", publicKey: PeterKey),
            EndOfContactsFrame(),
        ];
        var contacts = await open.Link.GetContactsAsync();
        Assert.Equal(["Hans", "Peter"], contacts.Select(contact => contact.Name));
        Assert.Single(open.Link.Inbox);
        Assert.Equal([Payloads.GetContacts()], open.Transport.Sent);
    }

    [Fact]
    public async Task GetContacts_returns_an_empty_list_and_releases_the_link()
    {
        var open = new Open();
        open.Transport.AutoReply = payload => payload[0] == Cmd.GetContacts ? [ContactsStartFrame(0), EndOfContactsFrame()] : [CurrTimeFrame(Epoch)];
        Assert.Empty(await open.Link.GetContactsAsync());
        Assert.Equal(Epoch, await open.Link.GetTimeAsync());
    }

    [Fact]
    public async Task NextMessage_sends_CMD_SYNC_NEXT_MESSAGE_and_sorts_the_answer_by_kind()
    {
        var open = new Open();
        var answers = new Queue<byte[]>(
        [
            ContactMessageV1Frame("R1"),
            ContactMessageV3Frame("hej", senderKey: PeterKey, snr: 2),
            ChannelMessageV1Frame("chatter"),
            ChannelMessageV3Frame("chatter"),
            NoMoreMessagesFrame(),
        ]);
        open.Transport.AutoReply = _ => [answers.TryDequeue(out var next) ? next : NoMoreMessagesFrame()];

        var first = await open.Link.NextMessageAsync();
        var second = await open.Link.NextMessageAsync();
        Assert.Equal(NextMessageKind.Contact, first.Kind);
        Assert.Equal(NextMessageKind.Contact, second.Kind);
        Assert.Equal((1, "R1", HansKey[..12]), (first.Message!.Version, first.Message.Text, first.Message.PubKeyPrefix));
        Assert.Equal((3, "hej", 2.0), (second.Message!.Version, second.Message.Text, second.Message.Snr));
        Assert.Equal(NextMessageKind.Channel, (await open.Link.NextMessageAsync()).Kind);
        Assert.Equal(NextMessageKind.Channel, (await open.Link.NextMessageAsync()).Kind);
        Assert.Equal(NextMessage.Empty, await open.Link.NextMessageAsync());
        Assert.True(open.Transport.Sent.All(payload => payload.Length == 1 && payload[0] == Cmd.SyncNextMessage));
        Assert.Equal(5, open.Transport.Sent.Count);
    }

    [Fact]
    public async Task NextMessage_passes_a_companion_ERR_through_and_never_takes_a_push()
    {
        var open = new Open();
        open.Transport.AutoReply = _ => [MsgWaitingFrame(), ErrFrame(4)];
        await Assert.ThrowsAsync<CompanionErrorException>(() => open.Link.NextMessageAsync());
        Assert.Equal([MsgWaitingFrame()], open.Link.Inbox);
    }

    [Fact]
    public async Task SendText_returns_SENT_and_the_ack_follows_as_a_push()
    {
        var open = new Open();
        var script = new CompanionScript();
        open.Transport.AutoReply = payload => script.Reply(payload).Now;
        var sent = await open.Link.SendTextAsync(HansKey, "Meld status", Epoch);
        Assert.Equal(new Sent(false, FirstAck, EstTimeoutMs), sent);
        var ack = Ack.Parse(await open.Link.WaitForPushAsync(Push.SendConfirmed));
        Assert.Equal(sent.ExpectedAck, ack.AckCode);
        Assert.Equal(new SentText(TxtType.Plain, 0, Epoch, HansKey[..12], "Meld status"), script.Sends.Single());
    }

    [Fact]
    public async Task AddContact_loads_the_companions_table_until_it_is_full()
    {
        var open = new Open();
        var script = new CompanionScript { MaxContacts = 2 };
        script.ClearContacts();
        open.Transport.AutoReply = payload => script.Reply(payload).Now;
        await open.Link.AddContactAsync(HansKey, "Hans");
        await open.Link.AddContactAsync(PeterKey, "Peter");
        await open.Link.AddContactAsync(HansKey, "Hans Jensen"); // an update takes no room
        var full = await Assert.ThrowsAsync<CompanionErrorException>(() => open.Link.AddContactAsync(StaffKey, "Stab"));
        Assert.Equal(ErrCode.TableFull, full.ErrorCode);
        Assert.Equal(["Hans Jensen", "Peter"], (await open.Link.GetContactsAsync()).Select(contact => contact.Name));
    }

    // CMD_REMOVE_CONTACT against the fake (P5-04): OK frees the slot, an unknown key is ERR 2, a
    // short payload ERR 6.
    [Fact]
    public async Task RemoveContact_frees_a_slot_and_an_unknown_key_is_not_found()
    {
        var open = new Open();
        var script = new CompanionScript { MaxContacts = 2 };
        script.ClearContacts();
        open.Transport.AutoReply = payload => script.Reply(payload).Now;
        await open.Link.AddContactAsync(HansKey, "Hans");
        await open.Link.AddContactAsync(PeterKey, "Peter");

        await open.Link.RemoveContactAsync(HansKey);
        Assert.Equal([HansKey], script.Removed);
        Assert.Equal(["Peter"], (await open.Link.GetContactsAsync()).Select(contact => contact.Name));
        Assert.Equal(Cmd.RemoveContact, open.Transport.Sent[2][0]);
        // The slot is free again.
        await open.Link.AddContactAsync(StaffKey, "Stab");

        var gone = await Assert.ThrowsAsync<CompanionErrorException>(() => open.Link.RemoveContactAsync(HansKey));
        Assert.Equal(ErrCode.NotFound, gone.ErrorCode);
        Assert.Equal([HansKey], script.Removed);
        var answer = script.Reply([Cmd.RemoveContact, 0x7a, 0x7a]);
        Assert.Equal(ErrFrame(ErrCode.IllegalArg), Assert.Single(answer.Now));
    }

    // The fake hears an advert: a node it does not know takes a slot by itself while there is
    // one, a node it knows keeps its name and has its advert time moved.
    [Fact]
    public void The_fake_learns_a_node_from_an_advert_while_its_table_has_room()
    {
        var script = new CompanionScript { MaxContacts = 2, Time = Epoch };
        script.ClearContacts();
        script.AddContact(HansKey, "Hans");
        var learned = script.HearAdvert(PeterKey, "Peter P");
        Assert.NotNull(learned);
        Assert.Equal(new Contact(PeterKey, AdvType.Chat, 0, -1, "", "Peter P", Epoch, 0, 0, Epoch), learned);
        Assert.Equal(["Hans", "Peter P"], script.Contacts.Select(contact => contact.Name));

        script.Time = Epoch + 60;
        var again = script.HearAdvert(HansKey, "another name");
        Assert.Equal("Hans", again!.Name);
        Assert.Equal(Epoch + 60, again.LastAdvert);
        // Full: a third node is not taken, and nothing changes.
        Assert.Null(script.HearAdvert(StaffKey, "Stab"));
        Assert.Equal(2, script.Contacts.Count);
    }
}
