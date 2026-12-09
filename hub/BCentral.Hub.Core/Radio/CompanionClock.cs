using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;

namespace BCentral.Hub.Core.Radio;

// The contract's gnssFixReason (P5-17): why gnssFix is what it is, in the firmware's own terms.
// The hub changes no setting on a radio (docs/open-questions.md 4.11) — it does not send
// `gps on` — so the least it owes the operator is which of these it is.
public static class GnssFixReasons
{
    // The firmware reports a fix now (gnssFix is true once it has for GnssFixSettle, null before).
    public const string Fix = "fix";
    // No fix now, and the receiver is running: it is looking for one.
    public const string Searching = "searching";
    // No fix now, and the receiver is not running: switched off (the firmware's default), or
    // asleep between two periodic acquisitions.
    public const string ReceiverOff = "receiver_off";
    // This firmware or board has no GNSS receiver.
    public const string NoReceiver = "no_receiver";
    // The firmware says nothing about a fix: it has no `gps fix` command, or it was not asked.
    public const string NotReported = "not_reported";

    public static readonly IReadOnlyList<string> All = [Fix, Searching, ReceiverOff, NoReceiver, NotReported];
}

// One reading of the companion's clock against the hub's (contract: CompanionClock, P4-15).
// CMD_GET_DEVICE_TIME answers whole seconds; the companion's second is taken at its middle
// (+500 ms) — the same rule as the app's reading of the Date header — so OffsetMs is the best
// estimate of companion minus hub at SampledAt. MonotonicMs is Stopwatch time at the reading,
// for ages that must not move when the system clock is stepped. GnssFix is what the firmware
// said about its GNSS fix at this reading (CompanionClockRules.FixOf): true, false, or null when
// it said nothing; GnssFixReason is why (CompanionClockRules.ReasonOf, one of GnssFixReasons).
public sealed record CompanionClockSample(uint EpochSeconds, DateTimeOffset SampledAt, long MonotonicMs, bool? GnssFix, string GnssFixReason)
{
    public double OffsetMs => EpochSeconds * 1000.0 + 500 - SampledAt.ToUnixTimeMilliseconds();

    // The contract's clockDriftSeconds: companion minus hub, whole seconds.
    public int DriftSeconds => (int)Math.Clamp((long)EpochSeconds - SampledAt.ToUnixTimeSeconds(), int.MinValue, int.MaxValue);

    // The contract's CompanionClock: gnssFix is true, false or null — "not known" is null, in
    // /radio/state and in companion-clock.json alike (P5-17: the file is this object; no word
    // stands in for null any more).
    public JsonObject ToJson()
    {
        return new JsonObject
        {
            ["epochSeconds"] = EpochSeconds,
            ["sampledAt"] = Timestamps.Wire(SampledAt),
            ["offsetMs"] = OffsetMs,
            ["gnssFix"] = GnssFix,
            ["gnssFixReason"] = GnssFixReason,
        };
    }
}

// The rules around the companion's clock, pure so they are tested as such.
public static class CompanionClockRules
{
    // The hub sets the companion's clock from the box (P4-04's connect-time set) only while the
    // companion reports no GNSS fix — a fix is the better clock and is left alone — and the box
    // itself has NTP: a clock that is not synchronised must never be pushed into a companion,
    // whose firmware only moves its clock forward.
    public static bool ShouldSetCompanionClock(bool? gnssFix, HostTimeReading host)
    {
        return gnssFix != true && host.Source == HostTimeSource.Ntp;
    }

    // CompanionClockSample.GnssFix from the firmware's answer to `gps fix` (P5-06), nothing else:
    //   no answer (a firmware before the CLI, or one that does not know the command)  → null, not known
    //   no receiver, no fix since start, or a fix that is gone                         → false
    //   a fix now, reported for less than `settle`                                     → null
    //   a fix now, reported for `settle` or longer                                     → true
    // The wait is the firmware's own: it writes GNSS time into its clock only after the fix has
    // been valid for three seconds (RadioOptions.DefaultGnssFixSettle), and `true` is what lets a
    // box with no clock of its own step to the companion's — so `true` must mean the clock that
    // was read is GNSS time, not only that the receiver sees the sky. `currentFor` is how long
    // the unbroken run of "fix now" answers has lasted on this link; null when there is none.
    public static bool? FixOf(GnssFixState? said, TimeSpan? currentFor, TimeSpan settle)
    {
        return said switch
        {
            null or GnssFixState.NotReported => null,
            GnssFixState.Current => currentFor is not null && currentFor.Value >= settle ? true : null,
            _ => false,
        };
    }

    // CompanionClockSample.GnssFixReason from the same answer (P5-17):
    //   no answer                                            → not_reported
    //   no receiver                                          → no_receiver
    //   a fix now, settled or not                            → fix
    //   no fix now, `acq` in the line (the receiver runs)    → searching
    //   no fix now, no `acq` (the receiver does not run)     → receiver_off
    public static string ReasonOf(GnssFixReply? reply)
    {
        return reply?.State switch
        {
            null or GnssFixState.NotReported => GnssFixReasons.NotReported,
            GnssFixState.NoReceiver => GnssFixReasons.NoReceiver,
            GnssFixState.Current => GnssFixReasons.Fix,
            _ => reply.Searching ? GnssFixReasons.Searching : GnssFixReasons.ReceiverOff,
        };
    }
}
