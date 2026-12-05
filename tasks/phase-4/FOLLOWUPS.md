# Phase 4 follow-ups

Findings from review, one line each. Severity: blocker / fix-next / note.

- [x] note (2026-12-05 → written as P4-15): use the companion's GNSS-disciplined clock (`CMD_GET_DEVICE_TIME` on the T096) as a chrony reference on the box, so `clockTrust` is `ntp`-class with no uplink; hub exposes the companion time, the box agent feeds chrony. Small task after P4-09.
