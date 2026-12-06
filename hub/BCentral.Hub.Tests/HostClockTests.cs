using BCentral.Hub.Core.Journal;
using Xunit;

namespace BCentral.Hub.Tests;

// The hub's own clockTrust off the host's time source (P4-15): ntp for a synchronised chrony
// (NTP or the GNSS reference clock), unknown for the orphan RTC source, for "not synchronised",
// for no reading, and for a reading older than the agent's write period allows.
public sealed class HostClockTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Unknown_until_a_reading_arrives_then_the_source_decides()
    {
        var clock = new HostClock();
        Assert.Equal(ClockTrusts.Unknown, clock.ClockTrust);
        Assert.Equal(HostTimeSource.Unknown, clock.Current.Source);

        clock.Update(new HostTimeReading(HostTimeSource.Ntp, 3, -0.012, Now), Now);
        Assert.Equal(ClockTrusts.Ntp, clock.ClockTrust);
        clock.Update(new HostTimeReading(HostTimeSource.Gnss, 1, 0.5, Now), Now);
        Assert.Equal(ClockTrusts.Ntp, clock.ClockTrust);
        clock.Update(new HostTimeReading(HostTimeSource.Rtc, 10, 0, Now), Now);
        Assert.Equal(ClockTrusts.Unknown, clock.ClockTrust);
        clock.Update(new HostTimeReading(HostTimeSource.None, null, null, Now), Now);
        Assert.Equal(ClockTrusts.Unknown, clock.ClockTrust);
        clock.Update(null, Now);
        Assert.Equal(HostTimeSource.Unknown, clock.Current.Source);
    }

    [Fact]
    public void A_stale_reading_counts_as_none()
    {
        var clock = new HostClock();
        clock.Update(new HostTimeReading(HostTimeSource.Ntp, 3, 0, Now), Now + HostClock.MaxAge);
        Assert.Equal(ClockTrusts.Ntp, clock.ClockTrust);
        clock.Update(new HostTimeReading(HostTimeSource.Ntp, 3, 0, Now), Now + HostClock.MaxAge + TimeSpan.FromMilliseconds(1));
        Assert.Equal(ClockTrusts.Unknown, clock.ClockTrust);
        Assert.Equal(HostTimeSource.Unknown, clock.Current.Source);
    }

    [Fact]
    public void Changed_fires_on_a_change_of_source_only()
    {
        var clock = new HostClock();
        var changes = new List<HostTimeSource>();
        clock.Changed += reading => changes.Add(reading.Source);
        clock.Update(new HostTimeReading(HostTimeSource.Ntp, 3, 0, Now), Now);
        clock.Update(new HostTimeReading(HostTimeSource.Ntp, 2, 0.3, Now), Now);
        clock.Update(new HostTimeReading(HostTimeSource.Gnss, 1, 0, Now), Now);
        clock.Update(null, Now);
        clock.Update(null, Now);
        Assert.Equal([HostTimeSource.Ntp, HostTimeSource.Gnss, HostTimeSource.Unknown], changes);
    }

    [Fact]
    public void The_words_are_the_contract_s()
    {
        foreach (var word in new[] { "gnss", "ntp", "rtc", "none" })
        {
            Assert.Equal(word, HostTimeReading.WordOf(HostTimeReading.SourceOf(word)));
        }
        Assert.Equal(HostTimeSource.Unknown, HostTimeReading.SourceOf(null));
        Assert.Equal(HostTimeSource.Unknown, HostTimeReading.SourceOf("atomic"));
        Assert.Equal("unknown", HostTimeReading.WordOf(HostTimeSource.Unknown));
    }
}
