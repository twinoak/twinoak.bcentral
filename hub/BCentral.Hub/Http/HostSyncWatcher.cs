using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Http;

// How the hub asks whether its host's clock is synchronised: true, false, or null when the host
// cannot say. The kernel's answer by default (KernelClock); the tests hand in their own.
public sealed record HostSyncProbe(Func<bool?> Read);

// The internet hub's clockTrust (P5-04). A box hears its host's time source from the agent
// (BoxStatusWatcher); the internet hub has no agent and said `unknown` on everything, although
// its host runs NTP. Here it asks the kernel every few seconds — the same fact
// `timedatectl show -p NTPSynchronized` prints — and hands the answer to the HostClock: `ntp`
// while the host's clock is synchronised, no reading (`unknown`) when it is not or cannot say.
// Never `manual`, and never on a box, where the agent's reading is the one that counts.
public sealed class HostSyncWatcher : BackgroundService
{
    private readonly HubOptions options;
    private readonly HostClock hostClock;
    private readonly HostSyncProbe probe;
    private readonly TimeProvider clock;
    private readonly ILogger<HostSyncWatcher> logger;

    public HostSyncWatcher(HubOptions options, HostClock hostClock, HostSyncProbe probe, TimeProvider clock, ILogger<HostSyncWatcher> logger)
    {
        this.options = options;
        this.hostClock = hostClock;
        this.probe = probe;
        this.clock = clock;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.IsBox)
        {
            return;
        }
        bool? last = null;
        var first = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            var synchronised = probe.Read();
            var now = clock.GetUtcNow();
            hostClock.Update(synchronised == true ? new HostTimeReading(HostTimeSource.Ntp, null, null, now) : null, now);
            if (first || synchronised != last)
            {
                logger.LogInformation("host clock: {State} (hub clockTrust {Trust})",
                    synchronised switch { true => "synchronised", false => "not synchronised", null => "the host does not say" },
                    hostClock.ClockTrust);
                first = false;
                last = synchronised;
            }
            try
            {
                await Task.Delay(Limits.HostSyncPoll, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                return;
            }
        }
    }
}
