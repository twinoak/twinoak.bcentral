# P5-00 — The ledger and the docs catch up; the manual-acceptance checklist

**Depends on:** —
**Model:** claude-opus-5-5

## Goal

Every decision the phase-4 sessions flagged as "a row for `docs/decisions.md`" is in the
ledger; every document the reports said had gone stale says the right thing; and every
"manual check pending" line across the 23 reports is collected into one checklist the
maintainer walks with the real box, the real domain and the real radio — with what to
record where.

## Read first

`docs/decisions.md` (the format: newest first, one row per decision, reversals as new rows),
every `tasks/phase-4/reports/P4-*.md` — the *Decisions taken*, *Follow-ups* and *Open
questions* sections only — and `docs/open-questions.md` §3.

## Scope

In:
- **`docs/decisions.md`**: one row per flagged decision, dated with the task's date and
  ending "(P4-NN)". The reports list them under *Decisions taken* and in the first line of
  their *Follow-ups*: P4-00, P4-01 (tiebreak, failover numbers, Redocly, enrolment proofs),
  P4-02 (per-tenant keys, the ownership hook, RFC 8785 tiebreak), P4-03 (the served contract
  and the equality test, role decides the password, one association per hub, hub-wide guess
  counting), P4-04, P4-05, P4-06, P4-08 (overlay root mechanism, the hub image as an archive
  by image id, IPv6 off, boot partition writable), P4-09 (the agent's needs-escaping rule,
  `power.source`, the low-battery note, SSID at apply, the nftables set), P4-11 (Debian's lego,
  deSEC in the runtime path, `POST /sync/passwords`, no hub port on the internet hub, and the
  correction of the 2026-12-05 row that still says the internet hub renews), P4-12, P4-13,
  P4-14, P4-15, P4-16, P4-17 (home-bound radio and box routes, empty `RejectedObject.id`, the
  shorten-only lifetime knob), P4-18 (the renew route's shape). Nothing invented: a row only
  where a report flags one; the report's own wording where it has one.
- **Docs**: `docs/architecture-v2.md` §Sync (the three `updatedAt`-paged pulls, devices as
  tenant data — P4-01); `docs/security.md` (the hash travels by `POST /sync/passwords` —
  P4-11); `docs/box-hardware.md` (`/dev/meshcore` matched by vendor id — P4-08; the
  confirmed USB port paths are the real box's, leave the line marked); `docs/design.md`
  §As built gets P4-18's paragraph; `contract/text-protocol.md` says the drill prefix costs
  eight bytes (P4-05); `tasks/CONVENTIONS.md` (Hub): "unique per association", which
  `Microsoft.Extensions` packages Core may reference (P4-04), "one folder per area, one file
  per concern" (P4-03); the task files P4-02 (`UnconfirmedFor` → undelivered) and P4-07
  (`ØVELSE ` prefix) corrected with a note.
- **`docs/manual-acceptance.md`** (new): every "Manual check pending" from the reports as a
  checklist in the order the maintainer will meet them — flash and first boot (P4-08, P4-19),
  wizard and first device from an iPad (P4-10, P4-18), certificate and domain (P4-11), radio
  on USB with a phone (P4-04, P4-05, P4-14: the 159/160-byte frame test, the board, firmware,
  port, round trip, contact counts), time under the sky (P4-15: the numbers to record), the
  laptop taken home (P4-06), the projector (P4-13), the deployed internet hub and the header
  and port scans (P4-17, P4-20), the repo settings script (P4-20), the secret-scanning alert
  (P4-21) — each with the report it closes, the exact commands, and the fields to write
  down. The reports' *Open questions* that the hardware answers (3.5, 3.18, the UPS fuel
  gauge, the power button's presses, the netplan question, the udev paths) are its last
  section.
- `README.md`'s status line and `spec/ROADMAP.md`'s phase-4 table marked done; phase 5a
  linked.

Out: any code; any decision not flagged by a report (those are `docs/open-questions.md` §3).

## Acceptance

- `git grep -n "decisions.md" tasks/phase-4/reports/` lines are each matched by a row in
  the ledger (the report says which); the report lists the count per task.
- `docs/manual-acceptance.md` has no line without a command or a field to record.

## Verify

```
cd app && npm run check
npx markdownlint-cli2 "docs/**/*.md" "tasks/**/*.md"   # if the tool is absent, say so; do not install it
```
