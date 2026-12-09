using System.Net;
using System.Net.Sockets;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Radio.Protocol;
using BCentral.Hub.Core.Radio.Transports;
using BCentral.Hub.FakeCompanion;
using Microsoft.Extensions.Logging;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Radio;

// The supervisor against the fake companion over TCP: connect, the blind rule on a clock the test
// moves, reconnect after the fake drops the connection, reconnect with backoff while the fake is
// not there, and the configuration.
public sealed class RadioSupervisorTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(Epoch);
    private static readonly TimeSpan BlindAfter = TimeSpan.FromMinutes(2);

    private readonly ListLogger logger = new();
    private readonly ManualTime time = new(Start);
    private readonly HostClock hostClock = new();
    private readonly List<RadioState> states = [];
    private readonly object gate = new();
    private FakeCompanionServer server = null!;
    private RadioSupervisor supervisor = null!;
    private int connectedEvents;
    // Long by default, so only the test of the link check sees one run out.
    private TimeSpan linkCheckTimeout = TimeSpan.FromSeconds(60);
    private TimeSpan clockSamplePeriod = RadioOptions.DefaultClockSamplePeriod;

    public Task InitializeAsync()
    {
        // The companion's clock is an hour behind the hub's: the sync moves it forward.
        var script = new CompanionScript { Name = "Fake", Time = Epoch - 3600 };
        script.AddContact(HansKey, "Hans");
        script.AddContact(PeterKey, "Peter");
        server = new FakeCompanionServer(script, logger);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (supervisor is not null)
        {
            await supervisor.StopAsync(CancellationToken.None);
            supervisor.Dispose();
        }
        await server.StopAsync();
    }

    private RadioSupervisor Build(int port)
    {
        var options = new RadioOptions
        {
            Endpoint = new RadioEndpoint(TransportKind.Tcp, "127.0.0.1", port),
            BlindAfter = BlindAfter,
            ReconnectDelays = [TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)],
            Tick = TimeSpan.FromMilliseconds(25),
            CommandTimeout = TimeSpan.FromSeconds(5),
            LinkCheckTimeout = linkCheckTimeout,
            ClockSamplePeriod = clockSamplePeriod,
        };
        var built = new RadioSupervisor(options, new Logger<RadioSupervisor>(logger), time, hostClock: hostClock);
        built.Changed += state =>
        {
            lock (gate)
            {
                states.Add(state);
            }
        };
        built.Connected += () => Interlocked.Increment(ref connectedEvents);
        return built;
    }

    private IReadOnlyList<RadioState> States
    {
        get
        {
            lock (gate)
            {
                return [.. states];
            }
        }
    }

    private async Task StartConnectedAsync()
    {
        server.Start();
        supervisor = Build(server.Port);
        await supervisor.StartAsync(CancellationToken.None);
        await Wait.Until(() => connectedEvents == 1, "the first connect");
    }

    private void HostTimeIs(HostTimeSource source)
    {
        hostClock.Update(new HostTimeReading(source, source == HostTimeSource.Ntp ? 3 : null, 0.1, time.GetUtcNow()), time.GetUtcNow());
    }

    [Fact]
    public async Task Connects_reads_the_identity_and_the_clock_sets_the_clock_when_the_host_has_NTP_and_lists_the_contacts()
    {
        HostTimeIs(HostTimeSource.Ntp);
        await StartConnectedAsync();
        var state = supervisor.State;
        Assert.Equal(RadioConnection.Connected, state.Connection);
        Assert.True(state.IsConnected);
        Assert.Null(state.Reason);
        Assert.Null(state.Reconnecting);
        Assert.Equal("Fake", state.SelfInfo?.Name);
        Assert.Equal("v1.7.1", state.DeviceInfo?.FirmwareVersion);
        Assert.Equal(["Hans", "Peter"], state.Contacts.Select(contact => contact.Name));
        // The latest reading is the one after the set: the companion is at the hub's time.
        Assert.Equal(0, state.ClockDriftSeconds);
        Assert.Equal(Epoch, state.CompanionClock!.EpochSeconds);
        Assert.Equal(Start, state.CompanionClock.SampledAt);
        Assert.Equal(500, state.CompanionClock.OffsetMs);
        Assert.Null(state.CompanionClock.GnssFix);
        Assert.Equal(Start, state.LastHeardAt);
        Assert.Equal($"tcp:127.0.0.1:{server.Port}", state.Transport);
        Assert.NotNull(supervisor.Link);
        Assert.Equal(
            [Cmd.DeviceQuery, Cmd.AppStart, Cmd.GetDeviceTime, Cmd.SetDeviceTime, Cmd.GetDeviceTime, Cmd.GetContacts],
            server.Script.Commands);
        Assert.Equal(Epoch, server.Script.Time);
        Assert.True(logger.Any("clock drift: companion was 3600 s behind the hub"));
        Assert.True(logger.Any("moved forward 3600 s; host time source ntp"));
        Assert.True(logger.Any("connected (tcp:127.0.0.1"));
        // The reading before the set was published too (drift -3600), then the one after.
        Assert.Contains(States, s => s.ClockDriftSeconds == -3600);
        Assert.Equal(RadioConnection.Connected, States[^1].Connection);
    }

    [Fact]
    public async Task Without_NTP_on_the_host_the_companion_s_clock_is_read_but_not_set()
    {
        // The host clock is unknown (no agent reading): a clock that is not synchronised is never
        // pushed into the companion, whose firmware only moves forward.
        await StartConnectedAsync();
        var state = supervisor.State;
        Assert.Equal(-3600, state.ClockDriftSeconds);
        Assert.Equal(Epoch - 3600, state.CompanionClock!.EpochSeconds);
        Assert.Equal(-3600_000 + 500, state.CompanionClock.OffsetMs);
        Assert.Equal([Cmd.DeviceQuery, Cmd.AppStart, Cmd.GetDeviceTime, Cmd.GetContacts], server.Script.Commands);
        Assert.Equal(Epoch - 3600, server.Script.Time);
        Assert.True(logger.Any("not set from the hub (companion GNSS fix not known, host time source unknown)"));
        Assert.False(logger.Any("moved forward"));

        // The same with the RTC-backed orphan source: not synchronised, not set.
        // Set before the drop: the reconnect that reads it is 100 ms away.
        HostTimeIs(HostTimeSource.Rtc);
        server.DropConnections();
        await Wait.Until(() => connectedEvents == 2, "the second connect");
        Assert.DoesNotContain(Cmd.SetDeviceTime, server.Script.Commands);
        Assert.True(logger.Any("host time source rtc)"));
    }

    [Fact]
    public async Task The_companion_s_clock_is_read_again_every_sample_period_and_the_reading_follows_the_companion()
    {
        HostTimeIs(HostTimeSource.Ntp);
        await StartConnectedAsync();
        var reads = server.Script.Commands.Count(code => code == Cmd.GetDeviceTime);
        Assert.Equal(2, reads);

        // Short of the period nothing is asked; at the period one reading, with the companion's
        // clock as it stands then (the fake's clock does not run by itself: the test moves it).
        time.Advance(TimeSpan.FromSeconds(59));
        await Task.Delay(100);
        Assert.Equal(reads, server.Script.Commands.Count(code => code == Cmd.GetDeviceTime));
        server.Script.Time = Epoch + 62;
        time.Advance(TimeSpan.FromSeconds(1));
        await Wait.Until(() => server.Script.Commands.Count(code => code == Cmd.GetDeviceTime) == reads + 1, "the reading at the period");
        await Wait.Until(() => States[^1].CompanionClock?.EpochSeconds == Epoch + 62, "the reading to be published");
        var sample = supervisor.State.CompanionClock!;
        Assert.Equal(Start + TimeSpan.FromSeconds(60), sample.SampledAt);
        Assert.Equal(2, sample.DriftSeconds);
        Assert.Equal(2500, sample.OffsetMs);
        Assert.Equal(sample, States[^1].CompanionClock);

        // A second period, a second reading; nothing in between.
        time.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(100);
        Assert.Equal(reads + 1, server.Script.Commands.Count(code => code == Cmd.GetDeviceTime));
        time.Advance(TimeSpan.FromSeconds(30));
        await Wait.Until(() => server.Script.Commands.Count(code => code == Cmd.GetDeviceTime) == reads + 2, "the second periodic reading");

        // The reading is gone with the link, and back with the next connect.
        server.DropConnections();
        await Wait.Until(() => States.Any(s => s.Connection == RadioConnection.Disconnected), "the disconnect");
        Assert.Null(States.First(s => s.Connection == RadioConnection.Disconnected).CompanionClock);
        await Wait.Until(() => connectedEvents == 2, "the second connect");
        Assert.NotNull(supervisor.State.CompanionClock);
    }

    [Fact]
    public void The_hub_sets_the_companion_s_clock_only_without_a_GNSS_fix_and_with_NTP_on_the_host()
    {
        var ntp = new HostTimeReading(HostTimeSource.Ntp, 3, 0.1, Start);
        Assert.True(CompanionClockRules.ShouldSetCompanionClock(null, ntp));
        Assert.True(CompanionClockRules.ShouldSetCompanionClock(false, ntp));
        Assert.False(CompanionClockRules.ShouldSetCompanionClock(true, ntp));
        foreach (var source in new[] { HostTimeSource.Unknown, HostTimeSource.None, HostTimeSource.Rtc, HostTimeSource.Gnss })
        {
            var host = new HostTimeReading(source, null, null, Start);
            Assert.False(CompanionClockRules.ShouldSetCompanionClock(null, host));
            Assert.False(CompanionClockRules.ShouldSetCompanionClock(false, host));
            Assert.False(CompanionClockRules.ShouldSetCompanionClock(true, host));
        }
    }

    // --- the GNSS fix, read from the firmware (P5-06) -----------------------------------------

    private int FixQueries => server.Script.CliLines.Count(line => line == GnssFixReply.Command);

    // One sample period on, and the reading taken at it.
    private async Task<CompanionClockSample> NextReadingAsync()
    {
        time.Advance(clockSamplePeriod);
        var at = time.GetUtcNow();
        await Wait.Until(() => supervisor.State.CompanionClock?.SampledAt == at, "the reading at the next period");
        return supervisor.State.CompanionClock!;
    }

    [Fact]
    public async Task A_fix_is_asked_for_before_the_clock_leaves_the_clock_alone_and_counts_once_it_has_lasted()
    {
        server.Script.SetGnss("fix");
        HostTimeIs(HostTimeSource.Ntp);
        await StartConnectedAsync();

        // The firmware says "fix" at the connect: the clock is not set from the hub although the
        // host has NTP, and the fix is not yet called one — the firmware writes GNSS time into
        // its clock a few seconds after the fix, and this reading may have come before that.
        Assert.Equal(
            [Cmd.DeviceQuery, Cmd.AppStart, Cmd.RunCliCommand, Cmd.GetDeviceTime, Cmd.GetContacts],
            server.Script.Commands);
        Assert.Equal(["gps fix"], server.Script.CliLines);
        Assert.Null(supervisor.State.CompanionClock!.GnssFix);
        Assert.Equal(GnssFixReasons.Fix, supervisor.State.CompanionClock.GnssFixReason);
        Assert.Equal(Epoch - 3600, server.Script.Time);
        Assert.True(logger.Any("not set from the hub (companion GNSS fix true, host time source ntp)"));
        Assert.True(logger.Any("gnss: fix, not yet settled"));

        // Still there a period later: now it is a fix, in the state and in the agent's file.
        var settled = await NextReadingAsync();
        Assert.True(settled.GnssFix);
        Assert.Equal(GnssFixReasons.Fix, settled.GnssFixReason);
        Assert.True(settled.ToJson()["gnssFix"]!.GetValue<bool>());
        // The line follows the reading (it is written outside the supervisor's lock).
        await Wait.Until(() => logger.Any("gnss: fix; the companion's clock is GNSS time"), "the settled fix in the log");
        Assert.Equal(2, FixQueries);

        // Lost (indoors): false at once. Back: the wait starts again.
        server.Script.GnssFixLine = GnssFixEarlierSearching;
        var lost = await NextReadingAsync();
        Assert.False(lost.GnssFix);
        Assert.Equal(GnssFixReasons.Searching, lost.GnssFixReason);
        await Wait.Until(() => logger.Any("gnss: no fix now (the firmware had one earlier; the receiver is searching)"), "the lost fix in the log");
        // The documentation's spelling of the same line is the same reading.
        server.Script.GnssFixLine = GnssLastFix;
        var last = await NextReadingAsync();
        Assert.False(last.GnssFix);
        Assert.Equal(GnssFixReasons.ReceiverOff, last.GnssFixReason);
        server.Script.GnssFixLine = GnssFixNow;
        Assert.Null((await NextReadingAsync()).GnssFix);
        Assert.True((await NextReadingAsync()).GnssFix);
        // The position never reaches the log.
        Assert.False(logger.Any("55.676098"));
    }

    [Theory]
    [InlineData("searching", "gnss: no fix since the companion started; the receiver is searching", GnssFixReasons.Searching)]
    [InlineData("off", "gnss: no fix since the companion started; the receiver is not running", GnssFixReasons.ReceiverOff)]
    [InlineData("earlier", "gnss: no fix now (the firmware had one earlier; the receiver is not running)", GnssFixReasons.ReceiverOff)]
    [InlineData("last", "gnss: no fix now (the firmware had one earlier; the receiver is searching)", GnssFixReasons.Searching)]
    [InlineData("absent", "gnss: no GNSS receiver in this firmware", GnssFixReasons.NoReceiver)]
    public async Task Without_a_fix_the_firmware_s_no_is_false_and_the_clock_is_set_from_a_host_with_NTP(string gnss, string said, string reason)
    {
        server.Script.SetGnss(gnss);
        HostTimeIs(HostTimeSource.Ntp);
        await StartConnectedAsync();
        Assert.Equal(
            [Cmd.DeviceQuery, Cmd.AppStart, Cmd.RunCliCommand, Cmd.GetDeviceTime, Cmd.SetDeviceTime, Cmd.RunCliCommand, Cmd.GetDeviceTime, Cmd.GetContacts],
            server.Script.Commands);
        Assert.False(supervisor.State.CompanionClock!.GnssFix);
        Assert.Equal(reason, supervisor.State.CompanionClock.GnssFixReason);
        Assert.Equal(reason, supervisor.State.CompanionClock.ToJson()["gnssFixReason"]!.GetValue<string>());
        Assert.False(supervisor.State.CompanionClock.ToJson()["gnssFix"]!.GetValue<bool>());
        Assert.Equal(Epoch, server.Script.Time);
        Assert.True(logger.Any(said));
        // The hub changes no setting on a radio (4.11): `gps fix` is the only CLI line it sends.
        Assert.All(server.Script.CliLines, line => Assert.Equal(GnssFixReply.Command, line));
        Assert.False((await NextReadingAsync()).GnssFix);
    }

    [Fact]
    public async Task A_firmware_whose_CLI_does_not_know_the_command_is_asked_once_per_link_and_the_fix_stays_unknown()
    {
        // Protocol 14, so the CLI is there, but no gps commands in it: "Unknown command".
        server.Script.ProtocolVersion = Wire.CliProtocolVersion;
        await StartConnectedAsync();
        Assert.Equal(1, FixQueries);
        Assert.Null(supervisor.State.CompanionClock!.GnssFix);
        Assert.Equal(GnssFixReasons.NotReported, supervisor.State.CompanionClock.GnssFixReason);
        Assert.True(supervisor.State.CompanionClock.ToJson().ContainsKey("gnssFix"));
        Assert.Null(supervisor.State.CompanionClock.ToJson()["gnssFix"]);
        Assert.True(logger.Any("gnss: the firmware does not report a fix (its CLI does not know the command); `gps fix` is not asked again on this link"));
        Assert.Null((await NextReadingAsync()).GnssFix);
        Assert.Equal(1, FixQueries);

        // A new link is a new question (the companion may have been reflashed in between).
        server.Script.SetGnss("searching");
        server.DropConnections();
        await Wait.Until(() => connectedEvents == 2, "the second connect");
        Assert.Equal(2, FixQueries);
        Assert.False(supervisor.State.CompanionClock!.GnssFix);
    }

    [Fact]
    public async Task An_answer_that_is_not_the_documented_line_is_dropped_and_the_fix_unknown_until_one_parses()
    {
        server.Script.SetGnss("fix");
        server.Script.GnssFixLine = "> Fix (7 sat)";
        await StartConnectedAsync();
        Assert.Null(supervisor.State.CompanionClock!.GnssFix);
        Assert.True(logger.Any("gnss: answer to `gps fix` dropped: GnssFixReply: not a reply to `gps fix` (14 bytes)"));
        server.Script.GnssFixLine = GnssNoFix;
        Assert.False((await NextReadingAsync()).GnssFix);
        Assert.Equal(2, FixQueries);
    }

    [Fact]
    public void The_fix_is_the_firmware_s_word_and_true_only_once_it_has_lasted_the_settle_time()
    {
        var settle = RadioOptions.DefaultGnssFixSettle;
        Assert.Equal(TimeSpan.FromSeconds(10), settle);
        Assert.Null(CompanionClockRules.FixOf(null, null, settle));
        Assert.Null(CompanionClockRules.FixOf(GnssFixState.NotReported, null, settle));
        Assert.False(CompanionClockRules.FixOf(GnssFixState.Never, null, settle));
        Assert.False(CompanionClockRules.FixOf(GnssFixState.Earlier, null, settle));
        Assert.False(CompanionClockRules.FixOf(GnssFixState.NoReceiver, null, settle));
        Assert.Null(CompanionClockRules.FixOf(GnssFixState.Current, null, settle));
        Assert.Null(CompanionClockRules.FixOf(GnssFixState.Current, TimeSpan.Zero, settle));
        Assert.Null(CompanionClockRules.FixOf(GnssFixState.Current, TimeSpan.FromSeconds(9.999), settle));
        Assert.True(CompanionClockRules.FixOf(GnssFixState.Current, TimeSpan.FromSeconds(10), settle));
        Assert.True(CompanionClockRules.FixOf(GnssFixState.Current, TimeSpan.FromHours(3), settle));
        // A no is a no however long an earlier run lasted.
        Assert.False(CompanionClockRules.FixOf(GnssFixState.Never, TimeSpan.FromHours(3), settle));
    }

    [Fact]
    public void A_reading_is_the_companion_s_second_at_its_middle_against_the_hub_s_clock_and_the_contract_s_shape()
    {
        var at = Start + TimeSpan.FromMilliseconds(310);
        var sample = new CompanionClockSample(Epoch + 1, at, 0, null, GnssFixReasons.NotReported);
        Assert.Equal(1190, sample.OffsetMs);
        Assert.Equal(1, sample.DriftSeconds);
        var json = sample.ToJson();
        Assert.Equal(Epoch + 1, json["epochSeconds"]!.GetValue<uint>());
        Assert.Equal(Core.Journal.Timestamps.Wire(at), json["sampledAt"]!.GetValue<string>());
        Assert.Equal(1190, json["offsetMs"]!.GetValue<double>());
        // One shape (P5-02), in the API and in the agent's file (P5-17): null when the companion
        // did not say, and the word that stood in for it is nowhere.
        Assert.True(json.ContainsKey("gnssFix"));
        Assert.Null(json["gnssFix"]);
        Assert.Equal("not_reported", json["gnssFixReason"]!.GetValue<string>());
        Assert.DoesNotContain("unknown", json.ToJsonString(), StringComparison.Ordinal);
        Assert.True(new CompanionClockSample(Epoch, at, 0, true, GnssFixReasons.Fix).ToJson()["gnssFix"]!.GetValue<bool>());
        Assert.False(new CompanionClockSample(Epoch, at, 0, false, GnssFixReasons.Searching).ToJson()["gnssFix"]!.GetValue<bool>());
        // Behind by 0.81 s: the companion says Epoch - 1 at Epoch + 0.310.
        Assert.Equal(-810, new CompanionClockSample(Epoch - 1, at, 0, null, GnssFixReasons.NotReported).OffsetMs);
        Assert.Equal(-1, new CompanionClockSample(Epoch - 1, at, 0, null, GnssFixReasons.NotReported).DriftSeconds);
    }

    [Fact]
    public async Task Goes_blind_when_nothing_is_heard_for_the_configured_time_and_back_on_a_frame()
    {
        await StartConnectedAsync();
        server.Silent = true;

        // Exactly the limit is still connected; one millisecond past it is blind.
        time.Advance(BlindAfter);
        supervisor.Refresh();
        Assert.Equal(RadioConnection.Connected, supervisor.State.Connection);
        time.Advance(TimeSpan.FromMilliseconds(1));
        await Wait.Until(() => supervisor.State.Connection == RadioConnection.Blind, "the blind flip from the tick");
        await Wait.Until(() => States.Any(s => s.Connection == RadioConnection.Blind), "a Changed snapshot saying blind");
        Assert.True(supervisor.State.IsConnected);

        // The next frame, a push, flips it back and moves LastHeardAt.
        server.Silent = false;
        var pushes = new List<byte[]>();
        supervisor.Pushed += frame => pushes.Add(frame);
        server.PushFrame(MsgWaitingFrame());
        await Wait.Until(() => supervisor.State.Connection == RadioConnection.Connected, "connected again after the push");
        await Wait.Until(() => pushes.Count == 1, "the push to be handed on");
        Assert.Equal(time.GetUtcNow(), supervisor.State.LastHeardAt);
        Assert.Equal([MsgWaitingFrame()], pushes);
        Assert.Equal(RadioConnection.Connected, States[^1].Connection);
    }

    // open-questions 3.4 (P5-04): blind is a state of its own first, then the link is checked;
    // a companion that answers nothing is reopened through the reconnect loop, with the reason
    // in the state (the `radio` event) and in the log.
    [Fact]
    public async Task A_blind_radio_that_does_not_answer_the_link_check_is_reopened_and_says_why()
    {
        linkCheckTimeout = TimeSpan.FromMilliseconds(200);
        // No periodic clock reading in between: the only query after the connect is the check.
        clockSamplePeriod = TimeSpan.FromHours(1);
        await StartConnectedAsync();
        server.Silent = true;
        var before = States.Count;
        time.Advance(BlindAfter + TimeSpan.FromMilliseconds(1));
        await Wait.Until(() => States.Any(s => s.Connection == RadioConnection.Disconnected && s.Reason == DisconnectReason.Silent), "the silent link given up");
        // The companion answers again: the reopened port finds it.
        server.Silent = false;

        var after = States.Skip(before).ToList();
        var blindAt = after.FindIndex(s => s.Connection == RadioConnection.Blind);
        var silentAt = after.FindIndex(s => s.Connection == RadioConnection.Disconnected && s.Reason == DisconnectReason.Silent);
        Assert.True(blindAt >= 0 && blindAt < silentAt, $"blind at {blindAt}, silent at {silentAt}");
        Assert.Null(after[silentAt].CompanionClock);
        Assert.True(logger.Any("blind: nothing heard since"));
        Assert.True(logger.Any("link check: no answer within 0.2 s while blind; reopening tcp:127.0.0.1"));

        await Wait.Until(() => connectedEvents == 2, "the connect on the reopened port");
        Assert.Equal(2, server.Accepted);
        Assert.Equal(RadioConnection.Connected, supervisor.State.Connection);
        Assert.Null(supervisor.State.Reason);
        Assert.True(logger.Any("reconnect (tcp:127.0.0.1"));
        Assert.Contains(States, s => s.Reconnecting?.NextAttemptAt is not null && s.Reason == DisconnectReason.Silent);
    }

    // An answer to the link check is a frame heard: the radio is connected again and stays open.
    [Fact]
    public async Task A_blind_radio_that_answers_the_link_check_is_connected_again_on_the_same_link()
    {
        linkCheckTimeout = TimeSpan.FromSeconds(30);
        // No periodic clock reading: its answer would be heard before the radio was ever blind.
        clockSamplePeriod = TimeSpan.FromHours(1);
        await StartConnectedAsync();
        var reads = server.Script.Commands.Count(code => code == Cmd.GetDeviceTime);
        var link = supervisor.Link;
        // Nothing is heard only because nothing is said: the companion is there.
        time.Advance(BlindAfter + TimeSpan.FromMilliseconds(1));
        await Wait.Until(() => States.Any(s => s.Connection == RadioConnection.Blind), "the blind flip");
        await Wait.Until(() => server.Script.Commands.Count(code => code == Cmd.GetDeviceTime) > reads, "the link check");
        await Wait.Until(() => supervisor.State.Connection == RadioConnection.Connected, "connected again on the answer");
        Assert.Same(link, supervisor.Link);
        Assert.Equal(1, server.Accepted);
        Assert.Equal(time.GetUtcNow(), supervisor.State.LastHeardAt);
        Assert.False(logger.Any("reopening"));
    }

    [Fact]
    public async Task Reconnects_with_backoff_after_the_fake_drops_the_connection()
    {
        await StartConnectedAsync();
        var before = States.Count;
        server.DropConnections();
        await Wait.Until(() => connectedEvents == 2, "the second connect");
        Assert.Equal(2, server.Accepted);
        Assert.Equal(RadioConnection.Connected, supervisor.State.Connection);
        Assert.Null(supervisor.State.Reason);

        var after = States.Skip(before).ToList();
        var lost = after.First();
        Assert.Equal(RadioConnection.Disconnected, lost.Connection);
        Assert.Equal(DisconnectReason.Lost, lost.Reason);
        var waiting = after.First(s => s.Reconnecting?.NextAttemptAt is not null);
        Assert.Equal(1, waiting.Reconnecting!.Attempt);
        Assert.Equal(Start + TimeSpan.FromMilliseconds(100), waiting.Reconnecting.NextAttemptAt);
        Assert.Equal(DisconnectReason.Lost, waiting.Reason);
        Assert.Contains(after, s => s.Connection == RadioConnection.Connecting);
        Assert.True(logger.Any("link closed by the companion"));
        Assert.True(logger.Any("reconnect (tcp:127.0.0.1"));
        Assert.True(logger.Any("attempt 1 in 100 ms"));
        // Contacts were read again on the new link.
        Assert.Equal(2, server.Script.Commands.Count(code => code == Cmd.GetContacts));
    }

    [Fact]
    public async Task Retries_with_the_backoff_while_the_companion_is_not_there_and_connects_when_it_appears()
    {
        var port = FreePort();
        supervisor = Build(port);
        await supervisor.StartAsync(CancellationToken.None);
        await Wait.Until(() => logger.Any("attempt 3 in 200 ms"), "the third attempt to be scheduled");
        Assert.True(logger.Any("attempt 2 in 100 ms"));
        Assert.True(logger.Any("attempt 1 failed"));
        // Off the snapshot of that moment: 200 ms later the state is Connecting.
        Assert.Equal(RadioConnection.Disconnected, States.First(s => s.Reconnecting?.Attempt == 3).Connection);

        server.Start(port);
        await Wait.Until(() => connectedEvents == 1, "the connect once the fake listens");
        Assert.Equal(RadioConnection.Connected, supervisor.State.Connection);
        Assert.Null(supervisor.State.Reconnecting);
    }

    [Fact]
    public async Task A_device_that_is_not_a_companion_is_closed_and_retried()
    {
        server.Script.Broken = true;
        server.Start();
        supervisor = Build(server.Port);
        await supervisor.StartAsync(CancellationToken.None);
        await Wait.Until(() => server.Accepted >= 2, "a second attempt after the identity query failed");
        Assert.True(logger.Any("identity query failed: companion answered ERR 1"));
        Assert.Equal(0, connectedEvents);
        server.Script.Broken = false;
        await Wait.Until(() => connectedEvents == 1, "the connect once the fake behaves");
    }

    [Fact]
    public async Task Stopping_closes_the_link_and_the_connection()
    {
        await StartConnectedAsync();
        await supervisor.StopAsync(CancellationToken.None);
        Assert.Equal(RadioConnection.Disconnected, supervisor.State.Connection);
        Assert.Null(supervisor.Link);
        await Wait.Until(() => server.OpenConnections == 0, "the fake to see the close");
    }

    [Fact]
    public async Task Refreshing_the_contacts_on_demand_reads_the_list_again()
    {
        await StartConnectedAsync();
        server.Script.AddContact(StaffKey, "Anne");
        var contacts = await supervisor.RefreshContactsAsync();
        Assert.Equal(["Hans", "Peter", "Anne"], contacts.Select(contact => contact.Name));
        Assert.Equal(["Hans", "Peter", "Anne"], supervisor.State.Contacts.Select(contact => contact.Name));
    }

    [Fact]
    public async Task With_no_radio_configured_the_supervisor_does_nothing_and_says_so()
    {
        supervisor = new RadioSupervisor(new RadioOptions(), new Logger<RadioSupervisor>(logger), time);
        Assert.False(supervisor.HasRadio);
        await supervisor.StartAsync(CancellationToken.None);
        // BackgroundService.StartAsync schedules ExecuteAsync; its one log line follows at once.
        await Wait.Until(() => logger.Any("radio: none configured"), "the no-radio line");
        await supervisor.ExecuteTask!;
        Assert.Equal(RadioConnection.Disconnected, supervisor.State.Connection);
        Assert.Equal("none", supervisor.State.Transport);
        Assert.Empty(States);
    }

    [Fact]
    public void The_endpoint_is_parsed_from_BCENTRAL_RADIO()
    {
        Assert.Null(RadioEndpoint.Parse(null));
        Assert.Null(RadioEndpoint.Parse(""));
        Assert.Null(RadioEndpoint.Parse("none"));
        Assert.Equal(new RadioEndpoint(TransportKind.Serial, "/dev/ttyACM0", 0), RadioEndpoint.Parse("serial:/dev/ttyACM0"));
        Assert.Equal(new RadioEndpoint(TransportKind.Tcp, "localhost", 5000), RadioEndpoint.Parse("tcp:localhost:5000"));
        Assert.Equal("tcp:localhost:5000", RadioEndpoint.Parse("tcp:localhost:5000")!.ToString());
        Assert.Equal("serial:/dev/ttyACM0", RadioEndpoint.Parse("serial:/dev/ttyACM0")!.ToString());
        Assert.Throws<ArgumentException>(() => RadioEndpoint.Parse("serial:"));
        Assert.Throws<ArgumentException>(() => RadioEndpoint.Parse("tcp:localhost"));
        Assert.Throws<ArgumentException>(() => RadioEndpoint.Parse("tcp:localhost:70000"));
        Assert.Throws<ArgumentException>(() => RadioEndpoint.Parse("usb:/dev/ttyACM0"));
        Assert.IsType<TcpTransport>(RadioEndpoint.Parse("tcp:localhost:5000")!.CreateTransport());
        Assert.IsType<SerialTransport>(RadioEndpoint.Parse("serial:COM3")!.CreateTransport());
    }

    [Fact]
    public void The_options_come_from_the_environment_with_the_P1_07_defaults()
    {
        var options = RadioOptions.FromEnvironment(name => name switch
        {
            RadioOptions.RadioVariable => "tcp:localhost:5000",
            RadioOptions.BlindMinutesVariable => "5",
            _ => null,
        });
        Assert.True(options.HasRadio);
        Assert.Equal(TimeSpan.FromMinutes(5), options.BlindAfter);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)], options.ReconnectDelays);

        var defaults = RadioOptions.FromEnvironment(_ => null);
        Assert.False(defaults.HasRadio);
        Assert.Equal(TimeSpan.FromMinutes(15), defaults.BlindAfter);
        Assert.Throws<ArgumentException>(() => RadioOptions.FromEnvironment(name => name == RadioOptions.BlindMinutesVariable ? "0" : null));
        Assert.Throws<ArgumentException>(() => RadioOptions.FromEnvironment(name => name == RadioOptions.BlindMinutesVariable ? "soon" : null));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
