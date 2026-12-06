# Phase 4 follow-ups

Findings from review, one line each. Severity: blocker / fix-next / note.

- [ ] fix-next (2026-12-06, review of the first phase-4 run): `.github/workflows/deploy.yml` deploys the app to GitHub Pages on every push to `main`; once the app is a hub client (P4-06) a Pages deploy without a hub is meaningless and the public copy is stale anyway. Turn it into plain CI (check, lint, test, build, `box/check.sh`, hub tests) and drop the Pages deploy; `app/README.md`'s "deploy" section follows. A small task after the run, or folded into P4-17's CI work.
- [x] blocker (2026-12-06 → written as P4-18): P4-10's session ended with its screenshot step in the background and uncommitted work; the commit that P4-11's session later made deleted the 1440x900 captures and left `SCREENSHOTS_LINE` in the report. `run-all.ps1` now refuses an empty branch, a dirty tree and an uncommitted report, and the runbook says verify runs in the foreground.
- [x] fix-next (2026-12-06 → written as P4-18): the wizard cannot enrol the device it runs on (`SubtleCrypto` is absent on `http://192.168.4.1`); the first device comes in with the admin password on HTTPS. Contract, `security.md`, the done screen.
- [x] note (2026-12-06 → written as P4-19): the box image is built on Bookworm/6.12 as P4-08 said; Raspberry Pi OS Lite is Trixie/6.18 since 2026-10-06, and the in-tree `rtw88_8821au` for the AWUS036ACS needs 6.14+.
- [x] note (2026-12-05 → written as P4-15): use the companion's GNSS-disciplined clock (`CMD_GET_DEVICE_TIME` on the T096) as a chrony reference on the box, so `clockTrust` is `ntp`-class with no uplink; hub exposes the companion time, the box agent feeds chrony. Small task after P4-09.
