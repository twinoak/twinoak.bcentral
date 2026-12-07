# P5-06 — The GNSS fix, read from the companion firmware

**Depends on:** P5-02
**Add-dir:** ../meshguide.dk

## Goal

`gnssFix` is a fact the firmware reports, not a rule about how far the clock moved: the
hub asks the T096's companion firmware for its fix state, the agent passes it to chrony's
refclock as a fix flag, and a box with a dead RTC battery steps to GNSS time at boot.

## Read first

`tasks/phase-4/reports/P4-15.md` (all of it: the 2-second rule, the socket, the open
questions), `hub/BCentral.Hub.Core/Radio/*` (the parsers and their fixtures), the MeshCore
companion protocol and the T096 firmware sources under `../meshguide.dk/` (added to the
session; the files that document the companion commands and the GNSS/location telemetry),
`box/agent/*` (the `time` block), `docs/open-questions.md` §3 (3.18).

## Scope

In:
- The companion command that reports the fix (a GNSS status query, custom vars, or location
  telemetry — found in the firmware source, named in the report with the file and line), its
  frame layout as a parser with a fixture recorded from the source (byte layout in comments,
  as the other parsers), `CompanionClockSample.GnssFix` set from it, the fake companion
  answering it.
- `BoxStatus.time.gnssFix` and `CompanionClock.gnssFix` from the firmware's answer; the
  2-second rule stays only when the firmware says nothing (an older build), stated in the
  contract's description.
- The agent's refclock writer sends the fix flag; chrony's `refclock SOCK` line and the
  `companion-clock.json` handover unchanged in shape.
- The staff guide's clock paragraph (P4-15's follow-up): why the chip is green at the table
  and what to do when it is not.

Out: anything that needs the sky (the manual-acceptance list has it: GNSS as reference
within 5 minutes of boot, the offset over an hour, how long until RTC and GNSS agree).

## Acceptance

- Hub and agent tests green with the new fixture; the report names the firmware source
  file, the command id and the layout; if the firmware has no such command, the report says
  so with the evidence and the 2-second rule stays, documented as final.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
box/check.sh
```
