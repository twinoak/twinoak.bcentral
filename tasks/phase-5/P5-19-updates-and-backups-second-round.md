# P5-19 — Updates and backups, second round: the audit log, reasons as codes, a takeover that cannot stop halfway, the old box seen

**Depends on:** P5-18

## Goal

What P5-11 and P5-12 left open that matters on the day they are needed: an update leaves no
trace in the audit log, its refusals are English sentences in a Danish portal, a power cut
in the wrong second of a takeover can leave the spare half restored, a dead box switched on
again beside its replacement is not noticed without an uplink, and a stick in a blue port
puts SuperSpeed signalling next to the radios.

## Read first

`box/agent/box_update.py`, `box/bin/box-update-commit`, `box/agent/box_backup.py`,
`box/bin/box-data`, the hub's `Auth/Audit.cs` and the box routes for updates and backups,
`contract/sync-api.openapi.yaml` (`BoxStatus.update`, `BoxStatus.backup`, `TakeoverStatus`,
the audit kinds), `docs/restore.md`, `docs/security.md`, `docs/box-hardware.md` (the port
rule), `tasks/phase-5/reports/P5-11.md` and `P5-12.md`, `docs/open-questions.md` 4.16, 4.17,
4.20 and 4.21.

## Scope

In:
- **An update is in the audit log (4.16).** The hub writes `box_update_started` (from and to
  version, the admin's device), `box_update_committed` and `box_update_rolled_back` (with
  the reason code) from the agent's update record, each once per update (keyed by the
  record's id), by whichever hub is running when the record shows it: the committed or
  rolled-back row is therefore written by the slot that came up. They are exported with the
  other audit rows. No journal entry is written: the journal is the staff's communication.
- **Reasons as codes** (P5-11): every refusal of an install and every failed step has a
  code beside its English sentence, in one table in the agent and one enum in the contract;
  a test holds the two equal. The list is what the code can say today, nothing invented;
  the failure to reach Sigstore's trust root is its own code and names the host it could
  not reach (4.17: the root is still fetched, not shipped). The portal shows the code's
  translation when it has one and the box's sentence otherwise (the Danish is P5-21's).
- **A stick at SuperSpeed is refused (4.21).** The agent reads the stick's USB device
  `speed` from sysfs (the block device's USB ancestor). `5000` or more: the stick is not
  adopted, nothing is written to it, and the status says `refused: superspeed`; the portal's
  sentence tells the admin to move it to a black port. `480` or less is fine whatever the
  stick's connector. A missing `speed` file is logged once and allowed. Tests with sysfs
  trees for 480, 5000, 10000 and none. `docs/box-hardware.md` gets the line.
- **The takeover is staged** (P5-12). Everything is decrypted and checked into
  `/data/.takeover-<stamp>/` first; then the hub is stopped; then the switch is a numbered
  list of renames inside `/data` (one filesystem), the old directories going to
  `/data/.before-takeover-<stamp>/`. A marker file holding the list and the number of the
  last finished step is written before the first rename, updated after each, and removed
  after the last. At boot `box-data` finds a marker and finishes the list from the recorded
  step (each rename is safe to repeat). A test stops the process after every single step and
  restarts: the box ends fully restored every time, never between, and a stop before the
  marker leaves it untouched in setup mode. The leftovers are deleted after the first
  healthy start as the restored box.
- **The old box seen on the wifi** (P5-12): for 14 days after a takeover the agent scans on
  `wlan-up` every 5 minutes, also while the uplink is associated. A BSS with the box's own
  SSID and a BSSID that is not its own AP's sets `takeover.oldBoxSeenAt` and the BSSID; the
  portal's existing warning then shows with no uplink. Tests with scan fixtures: own BSSID
  only, another BSSID with the same SSID, another SSID.
- **Docs**: `docs/restore.md` and `docs/security.md` say what a power cut during a takeover
  leaves; `docs/manual-acceptance.md` gets `[P5-19]` lines: the power pulled at three
  different moments of a takeover, the old box switched on beside the spare (the warning
  within five minutes), a stick in a blue port (refused, with the sentence).

Out: an e2e takeover; shipping the trust root; release notes as markdown (4.18: plain text
stays); the retention of `before-update` copies as a setting; whether the takeover asks for
the setup passphrase (4.20: it does).

## Acceptance

- `box/check.sh`, hub and app tests green.
- The report has the takeover test's table: the step the process was stopped after, and the
  state the box came back in.

## Verify

```
box/check.sh
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run test
npm run e2e
```
