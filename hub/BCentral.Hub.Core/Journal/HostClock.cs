namespace BCentral.Hub.Core.Journal;

// What the host's chrony reports as its time source (contract: BoxStatus.time.source), plus
// Unknown for a hub that has no reading at all (a box whose agent has not written status.json
// yet or whose reading has gone stale, an internet hub whose host is not synchronised or cannot
// say).
public enum HostTimeSource
{
    Unknown,
    None,
    Rtc,
    Ntp,
    Gnss,
}

// One reading of the host's time source, as the box agent wrote it into status.json's `time`
// block (`chronyc -c tracking`): the source, chrony's stratum and offset, and when it was read.
public sealed record HostTimeReading(HostTimeSource Source, int? Stratum, double? OffsetMs, DateTimeOffset At)
{
    public static readonly HostTimeReading Nothing = new(HostTimeSource.Unknown, null, null, DateTimeOffset.MinValue);

    // chrony has a synchronised source of true time: an NTP server, or the GNSS reference clock
    // fed from the companion (P4-15). The orphan local source (rtc) and "not synchronised" are not.
    public bool IsSynchronised => Source is HostTimeSource.Ntp or HostTimeSource.Gnss;

    public static HostTimeSource SourceOf(string? word)
    {
        return word switch
        {
            "gnss" => HostTimeSource.Gnss,
            "ntp" => HostTimeSource.Ntp,
            "rtc" => HostTimeSource.Rtc,
            "none" => HostTimeSource.None,
            _ => HostTimeSource.Unknown,
        };
    }

    public static string WordOf(HostTimeSource source)
    {
        return source switch
        {
            HostTimeSource.Gnss => "gnss",
            HostTimeSource.Ntp => "ntp",
            HostTimeSource.Rtc => "rtc",
            HostTimeSource.None => "none",
            _ => "unknown",
        };
    }
}

// The hub's view of its host's clock, and with it the hub's own clockTrust (tasks/CONVENTIONS.md:
// `ntp` when chrony reports sync, else `unknown`, never `manual`). On a box the HTTP layer
// updates it from the agent's status.json every poll; a reading older than MaxAge is stale and
// counts as no reading (the agent writes every 10 s). The internet hub has no agent: there the
// HTTP layer asks the kernel whether the host's clock is synchronised (KernelClock, P5-04) and
// hands in a reading with the source `ntp` while it is — `unknown` otherwise, as before.
public sealed class HostClock
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(60);

    private readonly object gate = new();
    private HostTimeReading current = HostTimeReading.Nothing;

    public HostTimeReading Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    public bool IsSynchronised => Current.IsSynchronised;

    // The contract's clockTrust word for what the hub writes right now.
    public string ClockTrust => IsSynchronised ? ClockTrusts.Ntp : ClockTrusts.Unknown;

    // Raised when the source word changes (not on every poll).
    public event Action<HostTimeReading>? Changed;

    // `now` is the hub's clock; a reading whose `At` is more than MaxAge before it is stale.
    public void Update(HostTimeReading? reading, DateTimeOffset now)
    {
        var next = reading is null || now - reading.At > MaxAge ? HostTimeReading.Nothing : reading;
        bool changed;
        lock (gate)
        {
            changed = current.Source != next.Source;
            current = next;
        }
        if (changed)
        {
            Changed?.Invoke(next);
        }
    }
}
