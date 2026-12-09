using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio;

// The hub's view of its companion radio and the one owner of the link (radioStore.svelte.ts
// without the browser): connects the configured transport on start, reads the identity, reads
// the companion's clock (and sets it, under the P4-15 rule), reads the contacts; reconnects with
// the P1-07 backoff when the link is lost or an attempt fails; moves LastHeardAt on every frame
// and reads `blind` off the clock, and checks the link when it is blind — a companion that does
// not answer is reopened through the same loop (P5-04); reads the companion's clock again every ClockSamplePeriod,
// asking the firmware for its GNSS fix before each reading (P5-06);
// hands every push to Pushed (the outbox and the inbox of P4-05 listen there) and a snapshot to
// Changed on every change of state. With no radio configured it says so once and does nothing.
public sealed class RadioSupervisor : BackgroundService
{
    private readonly RadioOptions options;
    private readonly ILogger<RadioSupervisor> logger;
    private readonly TimeProvider time;
    private readonly HostClock hostClock;
    private readonly IFrameTransport? transport;
    private readonly object gate = new();

    // Disconnected, Connecting or Connected; Blind is read off the clock in Compute().
    private RadioConnection connection = RadioConnection.Disconnected;
    private RadioConnection published = RadioConnection.Disconnected;
    private DisconnectReason? reason;
    private DateTimeOffset? lastHeardAt;
    private SelfInfo? selfInfo;
    private DeviceInfo? deviceInfo;
    private CompanionClockSample? companionClock;
    private DateTimeOffset? lastSampleAt;
    // The GNSS fix on the live link (P5-06): when the unbroken run of "fix now" answers began
    // (the provider's monotonic timestamp, so a stepped system clock does not move it), whether
    // this link's firmware has turned out not to report a fix, and what the log last said.
    private long? fixSince;
    private bool fixUnreported;
    private string? fixSaid;
    private IReadOnlyList<Contact> contacts = [];
    private ReconnectStatus? reconnecting;
    private CompanionLink? link;

    // `transportFactory` replaces the one the endpoint would create (the tests hand in a TCP
    // transport to a fake on a port of their own); `time` replaces the system clock; `hostClock`
    // is the host's time source (P4-15), unknown when not given.
    public RadioSupervisor(RadioOptions options, ILogger<RadioSupervisor> logger, TimeProvider? time = null, Func<IFrameTransport>? transportFactory = null, HostClock? hostClock = null)
    {
        this.options = options;
        this.logger = logger;
        this.time = time ?? TimeProvider.System;
        this.hostClock = hostClock ?? new HostClock();
        transport = transportFactory?.Invoke() ?? options.Endpoint?.CreateTransport(logger);
    }

    public bool HasRadio => transport is not null;

    // The live link, for P4-05's outbox and inbox; null while not connected.
    public CompanionLink? Link
    {
        get
        {
            lock (gate)
            {
                return link;
            }
        }
    }

    public RadioState State
    {
        get
        {
            lock (gate)
            {
                return Snapshot();
            }
        }
    }

    // A snapshot on every change: connection, reason, identity, contacts, the reconnect loop's
    // position, and the blind flip.
    public event Action<RadioState>? Changed;

    // Every push frame (code >= 0x80) from whichever link is live, so a listener survives a
    // reconnect.
    public event Action<byte[]>? Pushed;

    // Once per successful connect, after identity, clock and contacts are done; the inbox
    // drains the companion's message queue on it (P4-05).
    public event Action? Connected;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (transport is null)
        {
            logger.LogInformation("radio: none configured ({Variable} is none)", RadioOptions.RadioVariable);
            return;
        }
        logger.LogInformation("radio: {Transport}, blind after {Minutes} min", transport.Description, options.BlindAfter.TotalMinutes);
        try
        {
            var attempt = 0;
            var immediate = true;
            while (!stoppingToken.IsCancellationRequested)
            {
                attempt++;
                var delay = DelayBefore(attempt, immediate);
                if (delay > TimeSpan.Zero)
                {
                    lock (gate)
                    {
                        reconnecting = new ReconnectStatus(attempt, time.GetUtcNow() + delay);
                    }
                    Publish();
                    logger.LogInformation("reconnect ({Transport}): attempt {Attempt} in {Delay} ms", transport.Description, attempt, delay.TotalMilliseconds);
                    await Task.Delay(delay, stoppingToken);
                }
                lock (gate)
                {
                    reconnecting = new ReconnectStatus(attempt, null);
                }
                using var lostSignal = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                if (!await OpenAsync(lostSignal, attempt, stoppingToken))
                {
                    continue;
                }
                attempt = 0;
                immediate = false;
                try
                {
                    for (; ; )
                    {
                        await Task.Delay(options.Tick, lostSignal.Token);
                        Refresh();
                        var silent = await CheckBlindLinkAsync(lostSignal.Token);
                        if (silent is not null)
                        {
                            // Closing the port ends the silent link's read loop; only then is the
                            // transport opened again, so no old reader sees the new stream.
                            await transport.DisconnectAsync();
                            await silent.Completion;
                            break;
                        }
                        await SampleClockWhenDueAsync(lostSignal.Token);
                    }
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // The link closed; the loop goes round again with the backoff.
                }
                await transport.DisconnectAsync();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
        finally
        {
            await TeardownAsync();
        }
    }

    // Re-reads the clock: the blind flip happens without a frame. Raises Changed only when the
    // connection word changed.
    public void Refresh()
    {
        bool changed;
        lock (gate)
        {
            changed = Compute(time.GetUtcNow()) != published;
        }
        if (changed)
        {
            Publish();
        }
    }

    // Reads the contact list from the companion again (on demand; also run on every connect).
    public async Task<IReadOnlyList<Contact>> RefreshContactsAsync(CancellationToken cancellationToken = default)
    {
        CompanionLink? open;
        lock (gate)
        {
            open = link;
        }
        if (open is null)
        {
            throw new CompanionClosedException();
        }
        return await RefreshContactsAsync(open, cancellationToken);
    }

    // The latest reading of the companion's clock; null while there is none (not connected, or
    // the reading on connect failed).
    public CompanionClockSample? CompanionClock
    {
        get
        {
            lock (gate)
            {
                return companionClock;
            }
        }
    }

    // The companion's clock for a sender timestamp (the outbox, P5-04): the reading the supervisor
    // keeps fresh (on connect, then every ClockSamplePeriod), or one taken now when there is none.
    public async Task<CompanionClockSample> CompanionClockAsync(CancellationToken cancellationToken)
    {
        CompanionLink? open;
        CompanionClockSample? kept;
        lock (gate)
        {
            open = link;
            kept = companionClock;
        }
        if (open is null)
        {
            throw new CompanionClosedException();
        }
        return kept ?? (await SampleClockAsync(open, cancellationToken)).Sample;
    }

    // --- opening and closing a link --------------------------------------------------------

    // Opens the link: transport, identity, clock, contacts, listeners. False when the transport
    // would not open or the thing on it is not a companion; the loop retries with the backoff.
    private async Task<bool> OpenAsync(CancellationTokenSource lostSignal, int attempt, CancellationToken cancellationToken)
    {
        var device = transport!;
        lock (gate)
        {
            connection = RadioConnection.Connecting;
        }
        Publish();
        try
        {
            await device.ConnectAsync(cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            lock (gate)
            {
                connection = RadioConnection.Disconnected;
            }
            Publish();
            logger.LogWarning("connect ({Transport}): attempt {Attempt} failed: {Error}", device.Description, attempt, error.Message);
            return false;
        }
        var opened = new CompanionLink(device, new CompanionLinkOptions { DefaultTimeout = options.CommandTimeout }, logger);
        opened.FrameReceived += _ => Heard();
        opened.PushReceived += frame => OnPush(frame);
        opened.Closed += failure => ClosedByLink(opened, failure, lostSignal);
        lock (gate)
        {
            link = opened;
            fixSince = null;
            fixUnreported = false;
            fixSaid = null;
        }
        opened.Start();
        try
        {
            var identity = await opened.QueryAsync(options.AppName, null, cancellationToken);
            lock (gate)
            {
                selfInfo = identity.Self;
                deviceInfo = identity.Device;
            }
            if (identity.Device is null)
            {
                logger.LogInformation("companion: \"{Name}\" {Key}…, firmware predates the device query", identity.Self.Name, identity.Self.PublicKey[..12]);
            }
            else
            {
                logger.LogInformation("companion: \"{Name}\" {Key}…, firmware {Firmware} ({Built}), board {Board}, protocol {Protocol}",
                    identity.Self.Name, identity.Self.PublicKey[..12],
                    Blank(identity.Device.FirmwareVersion), Blank(identity.Device.FirmwareBuildDate), Blank(identity.Device.ManufacturerModel), identity.Device.FirmwareVer);
            }
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            logger.LogWarning("identity query failed: {Error}", error.Message);
            lock (gate)
            {
                link = null;
                connection = RadioConnection.Disconnected;
                companionClock = null;
                lastSampleAt = null;
                reason = error is CompanionTimeoutException ? DisconnectReason.Silent : reason;
            }
            await device.DisconnectAsync();
            Publish();
            return false;
        }
        lock (gate)
        {
            connection = RadioConnection.Connected;
            reason = null;
            reconnecting = null;
        }
        Publish();
        logger.LogInformation("connected ({Transport}) on attempt {Attempt}", device.Description, attempt);

        await SyncClockAsync(opened, cancellationToken);
        try
        {
            await RefreshContactsAsync(opened, cancellationToken);
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            logger.LogWarning("contact list failed: {Error}", error.Message);
        }

        // The companion may have gone away while the clock and contacts were read.
        bool still;
        lock (gate)
        {
            still = link == opened;
        }
        if (still)
        {
            Connected?.Invoke();
        }
        return true;
    }

    // On connect: one reading of the companion's clock, then — only while the companion reports
    // no GNSS fix and the box itself is NTP-synchronised (CompanionClockRules) — the hub's time
    // is set into the companion and the clock read again, so the published reading is the clock
    // as it now stands. The firmware only moves its clock forward, so a companion that is ahead
    // stays ahead; the journal is stamped by the hub either way. A fix the firmware reports now
    // counts here whether it has settled or not: a clock about to be set from the satellites is
    // left alone.
    private async Task SyncClockAsync(CompanionLink opened, CancellationToken cancellationToken)
    {
        try
        {
            var reading = await SampleClockAsync(opened, cancellationToken);
            var before = reading.Sample;
            var fix = reading.FixNow ? true : before.GnssFix;
            var drift = before.DriftSeconds;
            if (Math.Abs(drift) > RadioOptions.ClockDriftLimit.TotalSeconds)
            {
                logger.LogWarning("clock drift: companion was {Drift} s {Direction} the hub (limit {Limit} s); the journal keeps the hub's clock",
                    Math.Abs(drift), drift > 0 ? "ahead of" : "behind", RadioOptions.ClockDriftLimit.TotalSeconds);
            }
            var host = hostClock.Current;
            if (!CompanionClockRules.ShouldSetCompanionClock(fix, host))
            {
                logger.LogInformation("clock: companion has {Companion} (hub {Hub}); not set from the hub (companion GNSS fix {Fix}, host time source {Source})",
                    Iso(before.EpochSeconds), Timestamps.Wire(before.SampledAt), FixWord(fix), HostTimeReading.WordOf(host.Source));
                return;
            }
            var requested = (uint)time.GetUtcNow().ToUnixTimeSeconds();
            await opened.CommandAsync(Payloads.SetTime(requested), [Resp.Ok], null, cancellationToken);
            var after = (await SampleClockAsync(opened, cancellationToken)).Sample;
            var delta = (long)after.EpochSeconds - before.EpochSeconds;
            var verdict = delta == 0 ? "unchanged" : delta > 0 ? $"moved forward {delta} s" : $"moved back {-delta} s";
            logger.LogInformation("clock: companion had {Before}, hub sent {Requested}, companion now {After} ({Verdict}; host time source {Source})",
                Iso(before.EpochSeconds), Iso(requested), Iso(after.EpochSeconds), verdict, HostTimeReading.WordOf(host.Source));
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            logger.LogWarning("clock sync failed: {Error}", error.Message);
        }
    }

    // A reading of the companion's clock and whether the firmware reported a fix at it, settled
    // or not.
    private readonly record struct ClockReading(CompanionClockSample Sample, bool FixNow);

    // The firmware's word on its GNSS fix first (P5-06), then one CMD_GET_DEVICE_TIME against the
    // hub's clock; kept as the latest reading and published (the box's file writer and
    // /radio/state follow Changed). GnssFix is CompanionClockRules.FixOf of the answer.
    private async Task<ClockReading> SampleClockAsync(CompanionLink opened, CancellationToken cancellationToken)
    {
        var reply = await ReadGnssFixAsync(opened, cancellationToken);
        var seconds = await opened.GetTimeAsync(null, cancellationToken);
        var fixNow = reply?.State == GnssFixState.Current;
        CompanionClockSample sample;
        string? say = null;
        lock (gate)
        {
            var live = link == opened;
            TimeSpan? currentFor = null;
            if (live)
            {
                var now = time.GetTimestamp();
                fixSince = fixNow ? fixSince ?? now : null;
                currentFor = fixSince is null ? null : time.GetElapsedTime(fixSince.Value, now);
            }
            var fix = CompanionClockRules.FixOf(reply?.State, currentFor, options.GnssFixSettle);
            sample = new CompanionClockSample(seconds, time.GetUtcNow(), Environment.TickCount64, fix, CompanionClockRules.ReasonOf(reply));
            if (live)
            {
                companionClock = sample;
                lastSampleAt = sample.SampledAt;
                var word = reply is null ? null : FixLine(reply, fix);
                if (word is not null && word != fixSaid)
                {
                    fixSaid = word;
                    say = word;
                }
            }
        }
        if (say is not null)
        {
            logger.LogInformation("gnss: {Fix}", say);
        }
        logger.LogDebug("companion clock {Companion}, offset {Offset} ms", Iso(seconds), sample.OffsetMs);
        Publish();
        return new ClockReading(sample, fixNow);
    }

    // Asks the firmware `gps fix` (GnssFixReply). Null when it says nothing: a firmware before the
    // CLI is not asked; one that answers ERR, "Unknown command" or not at all is asked once per
    // link and then left alone; an answer that does not parse is logged and dropped.
    private async Task<GnssFixReply?> ReadGnssFixAsync(CompanionLink opened, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (link != opened || fixUnreported || deviceInfo is null || deviceInfo.FirmwareVer < Wire.CliProtocolVersion)
            {
                return null;
            }
        }
        string silence;
        try
        {
            var reply = await opened.GetGnssFixAsync(null, cancellationToken);
            if (reply.State != GnssFixState.NotReported)
            {
                return reply;
            }
            silence = "its CLI does not know the command";
        }
        catch (FrameException error)
        {
            logger.LogWarning("gnss: answer to `{Command}` dropped: {Error}", GnssFixReply.Command, error.Message);
            return null;
        }
        catch (CompanionErrorException error)
        {
            silence = error.Message;
        }
        catch (CompanionTimeoutException error)
        {
            silence = error.Message;
        }
        lock (gate)
        {
            if (link == opened)
            {
                fixUnreported = true;
            }
        }
        logger.LogInformation("gnss: the firmware does not report a fix ({Reason}); `{Command}` is not asked again on this link", silence, GnssFixReply.Command);
        return null;
    }

    // What the log says when the firmware's word changes; never the position.
    private static string FixLine(GnssFixReply reply, bool? fix)
    {
        return reply.State switch
        {
            GnssFixState.Current when fix == true => "fix; the companion's clock is GNSS time",
            GnssFixState.Current => "fix, not yet settled",
            GnssFixState.Earlier when reply.Searching => "no fix now (the firmware had one earlier; the receiver is searching)",
            GnssFixState.Earlier => "no fix now (the firmware had one earlier; the receiver is not running)",
            GnssFixState.Never when reply.Searching => "no fix since the companion started; the receiver is searching",
            GnssFixState.Never => "no fix since the companion started; the receiver is not running (the hub does not switch it on: `gps on` is the kit builder's)",
            _ => "no GNSS receiver in this firmware",
        };
    }

    // Every ClockSamplePeriod on the hub's clock, from the tick loop; a failed reading is logged
    // and the previous one stands (a lost link ends the loop by itself).
    private async Task SampleClockWhenDueAsync(CancellationToken cancellationToken)
    {
        CompanionLink? open;
        lock (gate)
        {
            open = link;
            if (open is null || connection != RadioConnection.Connected || lastSampleAt is null || time.GetUtcNow() - lastSampleAt.Value < options.ClockSamplePeriod)
            {
                return;
            }
            // Claimed now, so a slow reading is not asked for twice.
            lastSampleAt = time.GetUtcNow();
        }
        try
        {
            await SampleClockAsync(open, cancellationToken);
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            logger.LogWarning("companion clock not read: {Error}", error.Message);
        }
    }

    // The link check of a blind radio (open-questions 3.4), from the tick loop: connected, nothing
    // heard for BlindAfter — one CMD_GET_DEVICE_TIME with LinkCheckTimeout. An answer (any frame)
    // is "heard" and the radio is connected again. No frame at all: the companion is silent behind
    // an open port, which only reopening the port can mend — the link is given up with the reason
    // `silent`, said in the log and in a published state (the `radio` event), and returned for the
    // loop to close and reconnect with the backoff. Null when the link stays.
    private async Task<CompanionLink?> CheckBlindLinkAsync(CancellationToken cancellationToken)
    {
        CompanionLink? open;
        DateTimeOffset? heardBefore;
        lock (gate)
        {
            open = link;
            heardBefore = lastHeardAt;
            if (open is null || Compute(time.GetUtcNow()) != RadioConnection.Blind)
            {
                return null;
            }
        }
        logger.LogInformation("blind: nothing heard since {LastHeard}; checking the link", heardBefore is null ? "the connect" : Timestamps.Wire(heardBefore.Value));
        try
        {
            await open.GetTimeAsync(options.LinkCheckTimeout, cancellationToken);
            return null;
        }
        catch (CompanionTimeoutException)
        {
            // Judged below: silence, unless something else was heard meanwhile.
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            // An ERR or a garbled answer is an answer; a closed link is the read loop's to report.
            logger.LogInformation("link check: {Error}", error.Message);
            return null;
        }
        lock (gate)
        {
            if (link != open || lastHeardAt != heardBefore)
            {
                return null;
            }
            link = null;
            connection = RadioConnection.Disconnected;
            companionClock = null;
            lastSampleAt = null;
            reason = DisconnectReason.Silent;
        }
        logger.LogWarning("link check: no answer within {Seconds} s while blind; reopening {Transport}", options.LinkCheckTimeout.TotalSeconds, transport!.Description);
        Publish();
        return open;
    }

    private static string FixWord(bool? gnssFix)
    {
        return gnssFix is null ? "not known" : gnssFix.Value ? "true" : "false";
    }

    private async Task<IReadOnlyList<Contact>> RefreshContactsAsync(CompanionLink open, CancellationToken cancellationToken)
    {
        var list = await open.GetContactsAsync(null, cancellationToken);
        lock (gate)
        {
            contacts = list;
        }
        logger.LogInformation("contacts: {Count}", list.Count);
        Publish();
        return list;
    }

    // The read loop ended on its own: the device went away. The main loop sees the cancelled
    // signal, closes the transport and tries again.
    private void ClosedByLink(CompanionLink closed, Exception? failure, CancellationTokenSource lostSignal)
    {
        lock (gate)
        {
            if (link != closed)
            {
                return;
            }
            link = null;
            connection = RadioConnection.Disconnected;
            companionClock = null;
            lastSampleAt = null;
            reason = failure is not null && transport!.Kind == TransportKind.Serial ? DisconnectReason.Unplugged : DisconnectReason.Lost;
        }
        if (failure is null)
        {
            logger.LogWarning("link closed by the companion");
        }
        else
        {
            logger.LogWarning("link lost: {Error}", failure.Message);
        }
        Publish();
        try
        {
            lostSignal.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The loop has already moved on.
        }
    }

    private async Task TeardownAsync()
    {
        CompanionLink? open;
        lock (gate)
        {
            open = link;
            link = null;
            connection = RadioConnection.Disconnected;
            companionClock = null;
            lastSampleAt = null;
            reason = null;
            reconnecting = null;
        }
        if (transport is not null)
        {
            await transport.DisconnectAsync();
        }
        if (open is not null)
        {
            await open.Completion;
        }
        Publish();
    }

    // --- readings --------------------------------------------------------------------------

    private void Heard()
    {
        bool changed;
        lock (gate)
        {
            var now = time.GetUtcNow();
            lastHeardAt = now;
            changed = Compute(now) != published;
        }
        if (changed)
        {
            Publish();
        }
    }

    private void OnPush(byte[] frame)
    {
        logger.LogDebug("push {Code} ({Bytes} bytes)", Hex.Code(frame[0]), frame.Length);
        Pushed?.Invoke(frame);
    }

    // Under the gate.
    private RadioConnection Compute(DateTimeOffset now)
    {
        if (connection != RadioConnection.Connected || lastHeardAt is null)
        {
            return connection;
        }
        return now - lastHeardAt.Value > options.BlindAfter ? RadioConnection.Blind : RadioConnection.Connected;
    }

    // Under the gate.
    private RadioState Snapshot()
    {
        var now = time.GetUtcNow();
        return new RadioState(Compute(now), reason, lastHeardAt, options.BlindAfter, selfInfo, deviceInfo, companionClock, contacts, reconnecting, transport?.Description ?? "none", now);
    }

    private void Publish()
    {
        RadioState snapshot;
        lock (gate)
        {
            snapshot = Snapshot();
            published = snapshot.Connection;
        }
        Changed?.Invoke(snapshot);
    }

    private TimeSpan DelayBefore(int attempt, bool immediate)
    {
        var index = immediate ? attempt - 2 : attempt - 1;
        if (index < 0 || options.ReconnectDelays.Count == 0)
        {
            return TimeSpan.Zero;
        }
        return options.ReconnectDelays[Math.Min(index, options.ReconnectDelays.Count - 1)];
    }

    private static string Iso(uint epochSeconds)
    {
        return Timestamps.Wire(DateTimeOffset.FromUnixTimeSeconds(epochSeconds));
    }

    private static string Blank(string value)
    {
        return value.Length == 0 ? "?" : value;
    }
}
