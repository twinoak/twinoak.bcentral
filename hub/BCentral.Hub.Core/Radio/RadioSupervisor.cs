using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio;

// The hub's view of its companion radio and the one owner of the link (radioStore.svelte.ts
// without the browser): connects the configured transport on start, reads the identity, syncs
// the clock, reads the contacts; reconnects with the P1-07 backoff when the link is lost or an
// attempt fails; moves LastHeardAt on every frame and reads `blind` off the clock; hands every
// push to Pushed (the outbox and the inbox of P4-05 listen there) and a snapshot to Changed on
// every change of state. With no radio configured it says so once and does nothing.
public sealed class RadioSupervisor : BackgroundService
{
    private readonly RadioOptions options;
    private readonly ILogger<RadioSupervisor> logger;
    private readonly TimeProvider time;
    private readonly IFrameTransport? transport;
    private readonly object gate = new();

    // Disconnected, Connecting or Connected; Blind is read off the clock in Compute().
    private RadioConnection connection = RadioConnection.Disconnected;
    private RadioConnection published = RadioConnection.Disconnected;
    private DisconnectReason? reason;
    private DateTimeOffset? lastHeardAt;
    private SelfInfo? selfInfo;
    private DeviceInfo? deviceInfo;
    private int? clockDrift;
    private IReadOnlyList<Contact> contacts = [];
    private ReconnectStatus? reconnecting;
    private CompanionLink? link;

    // `transportFactory` replaces the one the endpoint would create (the tests hand in a TCP
    // transport to a fake on a port of their own); `time` replaces the system clock.
    public RadioSupervisor(RadioOptions options, ILogger<RadioSupervisor> logger, TimeProvider? time = null, Func<IFrameTransport>? transportFactory = null)
    {
        this.options = options;
        this.logger = logger;
        this.time = time ?? TimeProvider.System;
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

    private async Task SyncClockAsync(CompanionLink opened, CancellationToken cancellationToken)
    {
        try
        {
            var requested = (uint)time.GetUtcNow().ToUnixTimeSeconds();
            var result = await opened.SetTimeAsync(requested, null, cancellationToken);
            var delta = (long)result.After - result.Before;
            var verdict = delta == 0 ? "unchanged" : delta > 0 ? $"moved forward {delta} s" : $"moved back {-delta} s";
            logger.LogInformation("clock: companion had {Before}, hub sent {Requested}, companion now {After} ({Verdict})",
                Iso(result.Before), Iso(result.Requested), Iso(result.After), verdict);
            // Companion minus hub before the sync. The firmware only moves its clock forward, so a
            // companion that is ahead stays ahead; the journal is stamped by the hub either way.
            var drift = (long)result.Before - result.Requested;
            lock (gate)
            {
                clockDrift = (int)Math.Clamp(drift, int.MinValue, int.MaxValue);
            }
            if (Math.Abs(drift) > RadioOptions.ClockDriftLimit.TotalSeconds)
            {
                logger.LogWarning("clock drift: companion was {Drift} s {Direction} the hub (limit {Limit} s); the journal keeps the hub's clock",
                    Math.Abs(drift), drift > 0 ? "ahead of" : "behind", RadioOptions.ClockDriftLimit.TotalSeconds);
            }
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            logger.LogWarning("clock sync failed: {Error}", error.Message);
        }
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
        return new RadioState(Compute(now), reason, lastHeardAt, options.BlindAfter, selfInfo, deviceInfo, clockDrift, contacts, reconnecting, transport?.Description ?? "none", now);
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
