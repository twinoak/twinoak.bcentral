using System.Globalization;
using System.Text.RegularExpressions;

namespace BCentral.Hub.Core.Radio.Protocol;

// What the companion's firmware says about its GNSS receiver when asked `gps fix`.
public enum GnssFixState
{
    // "> Fix (n sat): lat, lon" — the receiver has a valid fix now.
    Current,
    // "> Fix <age> ago (n sat)…" or "> Last fix <age> ago (n sat)…" — it had one since it started
    // and has none now (indoors, or the receiver is switched off between periodic acquisitions).
    Earlier,
    // "> No fix…" — no valid fix since the node started (also a receiver that is switched off).
    Never,
    // "Error, gps provider not found" — a build or a board without a GNSS receiver.
    NoReceiver,
    // "Unknown command" — a firmware with the CLI but without the gps commands: it says nothing
    // about a fix.
    NotReported,
}

// The companion's answer to the CLI line `gps fix`, run through CMD_RUN_CLI_COMMAND (66). Source:
// MeshCore firmware (github.com/meshcore-dev/MeshCore, commit a2921870, 2026-12-03) —
// examples/companion_radio/MyMesh.cpp:1107-1120 (the command and its reply frame),
// src/helpers/CommonGpsPrefs.cpp:118-146 (the reply texts), docs/companion_cli.md "View the last
// GPS fix".
//
// RESP_CODE_CLI_REPLY layout:
//   0      code (29)
//   1..    the reply line, ASCII, not NUL-terminated, at most 160 bytes
//
// The reply line is one of (snprintf formats of CommonGpsPrefs.cpp):
//   "> Fix (%d sat): %.6f, %.6f"                      a valid fix now: satellites, lat, lon
//   "> Fix %s ago (%d sat): %.6f, %.6f"               the last fix, its age as <n>s | <n>m | <n>h
//   "> Fix %s ago (%d sat), acq %s: %.6f, %.6f"       the same while the receiver is searching
//   "> No fix"                                        no fix since start, receiver off
//   "> No fix, acq %s"                                no fix since start, searching for that long
//   "Error, gps provider not found"                   no GNSS in this build
//   "Unknown command"                                 MyMesh.cpp:1115, a CLI without `gps`
// The earlier fix has two spellings and both are read, each by its exact prefix (P5-17):
// "> Fix <age> ago" is what the code at a2921870 prints, "> Last fix <age> ago" what the
// firmware's own docs/companion_cli.md documents — whichever of the two upstream settles on, the
// hub reads it. `acq <time>` is there only while the receiver is running (isActive): Searching.
// Anything else is not this reply and throws: a frame that does not parse is dropped, never
// guessed at. The position in the line is not kept — the hub wants the fix, not the place.
public sealed partial record GnssFixReply(GnssFixState State, int? Satellites, bool Searching = false)
{
    // The CLI line that asks for it.
    public const string Command = "gps fix";

    public static GnssFixReply Parse(ReadOnlySpan<byte> frame)
    {
        Bytes.ExpectCode(frame, [Resp.CliReply], nameof(GnssFixReply));
        Bytes.ExpectLength(frame, 2, nameof(GnssFixReply));
        var line = Bytes.Utf8(frame[1..]);
        if (line == "Error, gps provider not found")
        {
            return new GnssFixReply(GnssFixState.NoReceiver, null);
        }
        if (line == "Unknown command")
        {
            return new GnssFixReply(GnssFixState.NotReported, null);
        }
        var never = NeverLine().Match(line);
        if (never.Success)
        {
            return new GnssFixReply(GnssFixState.Never, null, never.Groups["acq"].Success);
        }
        var current = CurrentLine().Match(line);
        if (current.Success)
        {
            return new GnssFixReply(GnssFixState.Current, Count(current, line));
        }
        var earlier = EarlierLine().Match(line);
        if (earlier.Success)
        {
            return new GnssFixReply(GnssFixState.Earlier, Count(earlier, line), earlier.Groups["acq"].Success);
        }
        throw new FrameException($"{nameof(GnssFixReply)}: not a reply to `{Command}` ({frame.Length} bytes)");
    }

    private static int Count(Match match, string line)
    {
        if (!int.TryParse(match.Groups["sat"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var satellites))
        {
            throw new FrameException($"{nameof(GnssFixReply)}: satellite count out of range ({line.Length} bytes)");
        }
        return satellites;
    }

    private const string Position = @"-?[0-9]+\.[0-9]{6}, -?[0-9]+\.[0-9]{6}";
    private const string Duration = "[0-9]+[smh]";

    [GeneratedRegex(@"\A> Fix \((?<sat>[0-9]+) sat\): " + Position + @"\z", RegexOptions.CultureInvariant)]
    private static partial Regex CurrentLine();

    // The two exact prefixes of an earlier fix, "> Fix " and "> Last fix ", and nothing looser.
    [GeneratedRegex(@"\A> (?:Fix|Last fix) " + Duration + @" ago \((?<sat>[0-9]+) sat\)(?<acq>, acq " + Duration + @")?: " + Position + @"\z", RegexOptions.CultureInvariant)]
    private static partial Regex EarlierLine();

    [GeneratedRegex(@"\A> No fix(?<acq>, acq " + Duration + @")?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NeverLine();
}
