# P5-24 — Defects from the second round: the update's audit row, one sign for clock offsets, refused entries, the old box by its address

**Depends on:** —

## Goal

Five defects the second round's reports and the first pull requests after it turned up.
The first is not a suspicion: `BoxUpdateTests.An_update_is_rows_of_the_audit_log_each_written_once_per_record`
failed on both of the first two pull-request runs on GitHub's 2-CPU runner (2026-12-09, #38
and #39: expected "trust_root_unreachable, from 1.4.0 to 1.5.0", got "from 1.4.0 to 1.5.0")
while passing on the workstation. A row that is written once and too early loses its reason
for good.

## Read first

The hub's update routes and the code that writes the `box_update_*` audit rows (P5-19),
`box/agent/box_update.py` (how and when the update record is written),
`BoxUpdateTests`, the hub's peer sync service (`PeerSyncService.RunRound`, `Record`),
`box/agent/box_agent.py` and `box_agent_parse.py` (the time block: `gnssOffsetMs`,
`companionOffsetSeconds`), `contract/sync-api.openapi.yaml` (`BoxStatus.time`,
`BoxStatus.update`, the audit kinds, `TakeoverStatus`, the backup manifest),
`box/agent/box_backup.py` (the manifest, the old-box watch), `box/provision.sh` (its own
`apt-get` and port 80), `box/bin/box-apt`, the app's sync client (refused entries, the
rejected list of P5-16), `tasks/phase-5/reports/P5-15.md` … `P5-19.md`,
`docs/open-questions.md` 4.29, 4.30 and 4.31.

## Scope

In:
- **The update's audit rows are written once and complete.** Find why a row can be written
  before its reason is there, in the product, not in the test: the agent's update record
  must change only by writing a whole file and renaming it, and a final state must carry its
  reason code in that same write; the hub writes the row for a state only from a record it
  read whole. The test then runs 200 times in a row on two CPUs (the report says how the
  two CPUs were imposed) without a failure, and no `Task.Delay` or retry in the test stands
  in for the fix.
- **A fourth event (4.29).** An update that never reached the trial boot — refused, a failed
  download, a bad signature, no room — is `box_update_failed` with its code;
  `box_update_rolled_back` is only for a trial boot that was undone. Contract, the audit
  page's two languages, tests.
- **One sign for clock offsets (4.30).** `time.gnssOffsetMs` copies chrony's sign and
  `companionOffsetSeconds` uses the opposite one for the same fact (P5-18). Both now mean:
  positive when the other clock is ahead of the box's. The contract says it in each field's
  description, the fixtures are corrected, and a test feeds one companion 0.4 s ahead and
  reads both fields positive.
- **`syncing` on a peer row** (P5-17) is set and cleared under the same lock that decides
  `409 sync_running`, so the row never says "not syncing" while a round is refused as
  running; a test holds a round open and reads both.
- **Refused entries** (P5-16): an entry the hub refused is no longer counted as waiting to
  be sent and is not offered again by itself. The rejected list is kept in the device's
  database, with the time of the refusal, and survives a reload; each row has "Try again",
  which offers that one entry once more. Refused incidents and register objects keep their
  present behaviour. Tests for the count, the list after a reload, and the single retry.
- **The old box by its address (4.31).** A backup's manifest carries the BSSID of the box's
  own access point. After a takeover the watch raises `oldBoxSeenAt` only for that BSSID; the
  SSID alone raises nothing (a neighbour's network with the same name is not the old box).
  A copy without a BSSID in its manifest is not watched for, and the status says so. Scan
  fixtures: the old BSSID, another BSSID with the same SSID, neither.
- **`box/provision.sh`'s own `apt-get`** in a live re-provision opens port 80 through
  `box-apt` (or the same transient unit), not through a shell trap (P5-18).

Out: reading the association id inside every write transaction (P5-15's one-transaction
window on a box with no journal); deleting `box.updateAudit.*` meta rows; `iw scan` on an
associated adapter (a line of the manual list).

## Acceptance

- Hub, app, agent tests and e2e green; the 200 runs in the report with their wall time.
- The report names the cause of the early row in one paragraph, with the file and line.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run test
box/check.sh
npm run e2e
```
