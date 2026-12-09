# P5-14 — The ledger and the docs catch up, second round: decisions, corrected statements, the manual list

**Depends on:** —
**Model:** claude-opus-5-5

## Goal

The documents say what phase 5a built. Every statement the 14 phase-5 reports found wrong is
corrected, `docs/manual-acceptance.md` carries every check a report left pending, and
`docs/open-questions.md` §3 says how each question ended. No code changes in this task.

## Read first

`tasks/phase-5/reports/P5-00.md` … `P5-13.md` (*Decisions taken*, *Follow-ups*, *Open
questions*), `tasks/phase-5/FOLLOWUPS.md`, `docs/open-questions.md` §3 and §4,
`docs/manual-acceptance.md`, `docs/decisions.md`, `docs/security.md`, `box/build.md`,
`box/nftables/bcentral.nft`, `contract/sync-protocol.md` ("Time"), `tasks/RUNBOOK.md`,
`tasks/CONVENTIONS.md`, `README.md`, `docs/design.md`.

## Scope

In:
- **`docs/decisions.md`**: each report's *Decisions taken* is held against the table; a
  decision with no row gets one, dated with the report's date, newest first. The two
  candidates P5-07 named (the e2e names on one site; what a task branch runs in CI) get rows.
  The 2026-12-06 row that says `POST /sync/passwords` keeps its text and gains "(renamed
  `POST /sync/association` by P5-02)"; history is not rewritten.
- **`docs/security.md`**: "On the internet hub" says the hub publishes no port at all, only
  Caddy's 80 and 443 (it says "localhost only"); "On the box" lists what answers on the AP
  network — the portal (Caddy), DNS and DHCP (dnsmasq), NTP (chrony) — checked line by line
  against the input chain of `box/nftables/bcentral.nft`, and nothing else; `/sync/passwords`
  becomes `/sync/association`.
- **`box/build.md`**: netplan is installed and inert (it says "not installed").
- **`contract/sync-protocol.md`, "Time"**: the board takes the hub's time from the heartbeat
  (P5-01), the journal from the `Date` header for the `ntp` stamping; the section says which
  is which (`docs/open-questions.md` 4.4: both stay).
- **`docs/open-questions.md` §3**: every row 3.1–3.27 ends with how it ended, in the last
  cell: "built: P5-xx", "kept", or "open: <what>", from the reports. 3.8–3.10 no longer read
  as proposals. §4 is not edited.
- **`docs/manual-acceptance.md`**, every line in the file's form (`- [ ] [P5-xx] … Record: …`):
  - a new section **"Backups to a stick and the takeover (P5-12)"** with every manual check
    of the P5-12 report: the first backup after *Use this stick*; no copy while idle; a copy
    within the hour after a note; the stick pulled during a write; the weekly copy after 8
    days off; the copies read on a Windows laptop with `age`; the whole takeover timed from
    "box dead" to "iPad journaling"; the two cards printed from an iPad (each on one A6 page,
    both QR codes read by a phone); and the "never run outside tests" list (`lsblk`'s real
    output for a stick, an exFAT stick, `docker exec` of the three hub commands, the timer
    on a real boot, typage in Safari on `http://192.168.4.1`);
  - P5-05's seven real-box checks (first-boot units after two boots, `swapon --show`, the
    reconcile, `box-apt update`, the LED's eight patterns, the Ethernet fallback keeping its
    link-local address, the consumer of the `resize` word) in the section they belong to;
    its "after the real box" list held against section 13, what is missing added;
  - P5-04: the internet hub's log says `host clock: synchronised`;
  - P5-11's three unconfirmed points (the Pi 5 bootloader reads `autoboot.txt` and honours
    `tryboot_a_b` on a GPT disk on NVMe; `box-firstboot` grows GPT partition 6; a trial too
    broken to reach `box-update-commit` returns to the old slot after a power cycle);
  - P5-13's four unsettled points (the X1202's charge-control pin and its level; whether the
    FIT0992's pins are the X1202's; the 5" display's controller, refresh time and
    orientation; `gpioget`'s bias on the power-loss pin);
  - the sections are renumbered so the numbers run in order and "Last of all: the lost box"
    is the last one. Section 4 (pairing) is rewritten by P5-15, not here.
  The report gives `grep -c '^- \[ \]'` before and after and shows that no line was lost.
- **`tasks/RUNBOOK.md`**, under Add-dir: a task that needs the MeshCore firmware names a
  checkout of `meshcore-dev/MeshCore` and a commit (P5-06: `../meshguide.dk` does not hold
  it). **`tasks/CONVENTIONS.md`**: a task that changes `contract/` has `npm run e2e` in its
  verify list (P5-02).
- **`README.md`** and **`docs/design.md`**: one sentence each for the Devices line under
  Settings and its loading state (P5-01).

Out: any code or test; any string in `app/src/i18n/`; `hardware/enclosure/`;
`tasks/phase-5/FOLLOWUPS.md` (the reviewer's); section 4 of the manual list.

## Acceptance

- A table in the report: for each of the 14 reports, the decision rows added, the manual
  lines added and the statements corrected (or "nothing").
- `git diff --stat` in the report shows only `docs/`, `contract/sync-protocol.md`,
  `box/build.md`, `tasks/RUNBOOK.md`, `tasks/CONVENTIONS.md` and `README.md`.
- The checks below are green (several of them read these documents).

## Verify

```
box/check.sh
cd hub && dotnet test
cd app && npm run test
```
