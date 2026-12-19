# P5-37 — Leftovers of the fifth round and of the first boot

**Depends on:** P5-34, P5-35, P5-36
**Model:** claude-opus-5-5

## Goal

What the reports of P5-29 … P5-33 and the first boot on the real Pi (2026-12-19) left, none of
it a blocker, all of it in the way of the next hardware test.

## Read first

`tasks/phase-5/reports/P5-29.md` … `P5-33.md` (Follow-ups, Open questions),
`tasks/phase-5/FOLLOWUPS.md` (the 2026-12-18 and 2026-12-19 lines), the files each item names,
`deploy/box-add.sh` and `deploy/README.md` step 8, `docs/open-questions.md` 4.55.

## Scope

In:
- **Two flaky tests.** `StoreTests.The_hubs_own_entries_get_a_gap_free_deviceSeq_that_survives_a_restart`
  (failed once on GitHub, #58) and the WebKit smoke step K6 "no page error on any screen", which
  reported two unexpected Content-Security-Policy refusals (#63). For each: the cause, found by
  running it many times on two CPUs as P5-24 did, and fixed in the product when it is the
  product's. The report gives the loop counts before and after.
- **The handover page's "open for"** counts from when the operation has been open since, as
  the top bar does since P5-29.
- **The fake hub sends the opening heartbeat** the real hub sends since P5-29.
- **Boot noise**: `systemd-remount-fs.service` fails at every boot on the overlay root; find why
  and make it not fail (or not run) with the reason in the report. `systemd-udev-settle` is
  deprecated: `box-ap-radio` and `box-hostapd` wait for what they need without it, and the
  report says what that is.
- **What pi-gen's export step leaves in the root** (P5-33): its package lists and apt's binary
  caches are emptied in `root.img` by `postrun.sh`; `box/build.sh` copies only tracked files of
  `box/` (no `__pycache__`). The root's used size before and after in the report.
- **`deploy/box-add.sh --no-pairing`**: the deSEC part alone (the A record and the box's one-TXT
  token) for a box set up before the internet hub exists; it says so, and the wizard's pairing is
  skipped (4.55). `--dry-run` and its golden file cover the new flag.
- **The firmware settings** (`POWER_OFF_ON_HALT`, `WAKE_ON_GPIO`): `box-firstboot` already says
  they differ; `box/build.md` gives the commands for doing it from an SD card, step by step, as it
  was done on 2026-12-19.
- **`npm audit`'s moderate advisory** in `/app` (P5-31): fixed if a lockfile refresh within
  semver ranges clears it, else the report says what holds it.
- **The ledgers**: `docs/open-questions.md` 4.52–4.55 marked ended where built,
  `tasks/phase-5/FOLLOWUPS.md` ticked, `README.md`'s status says the sixth round has run, the
  manual list held against the reports of P5-34 … P5-36.

Out: moving the Docker pin to 29.10.2; a cap on held radio messages; keeping held messages across
a restart.

## Acceptance

- `box/check.sh`, app tests, lint, format check, hub tests and e2e green.
- The report gives the two flaky tests' causes and loop counts.

## Verify

```
box/check.sh
cd app && npm run check && npm run lint && npm run format:check && npm run test
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
npm --prefix contract run lint
npm run e2e
```
