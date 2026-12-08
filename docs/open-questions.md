# Open questions for the users

Questions that only the staff can answer. Each one names what is built today, the options,
and what each costs. Take them to the association before the first drill.

## 1. One journal or one per incident? (raised 2026-10-29 — **closed 2026-12-05** after the first drill: model A, one open operation, points with assigned radios, tags by rule; see `docs/decisions.md` and task P4-14)

**Today:** several incidents can be open at once, and an incoming message lands in whichever
incident the operator happens to be looking at. That is a guess, and it is wrong: the radio
does not know which incident Hans is answering. Only roger is unambiguous (`R12` belongs to
`#12`, and `#12` has an incident). Free text has no deterministic home.

**Question for the staff:** when the power is out and three things are happening at once —
water in no. 4, a tree on Søndergade, a resident without medication — do you keep one journal
for the night, or three?

**Option A — one open journal at a time, incidents as labels.** One staff journal per operation
(the paper practice); the three things are cases inside it, set on an entry by the operator or
inherited from the `#n` a roger answers. Everything incoming lands in the open journal, always.
"Only case 2" is a filter. A message arriving with no journal open waits visibly in a queue.
Small change: the app allows one open incident per device, and a later optional `caseLabel`
on entries. One click fewer per incoming message.

**Option B — inbox and manual assignment.** Incoming messages land in an inbox with no
incident; the operator stamps each with one, like a message clerk with a case-number stamp.
Deterministic, but one more click on every incoming message at 03:00, and a contract change
(`incidentId` optional on `message_in`, a new `assign` entry type).

**Until decided:** nothing is changed in the app. Test with one incident open at a time.

**Built meanwhile (2026-11-16, P3-05): points.** Any journal line can be opened as a *point*
(*punkt*) with a title — "this is now open until handled" — closed with a reason and
reopened; the open points are a card in the journal's side column and the first list on the
handover page. That is the light answer to "several things going on in one journal": the
things to follow up on are named and listed, without cases, labels or an inbox. The question
itself — one journal or one per incident — stays open for the users.

## 2. Open items: newest first, or most overdue first? (raised 2026-10-29 — closed 2026-12-05: with roger gone the list is "undelivered messages", oldest first by definition)

**Resolved by P4-00 (2026-12-05):** the journal's side card and the handover's list are
"Undelivered messages" — radio messages not yet at the recipient's radio — oldest first in
both: the groups of the side card in the order of their oldest message, the messages within a
group oldest first. A delivered message leaves the list; nothing waits for a human answer.
The question is moot.

**As it was:** the open-items panel (messages not yet roger'd) is newest first, like every other
list. With 25 open, the one that has waited longest is at the bottom.

**Question for the staff:** when you glance at the open items, do you want to see what you
just sent, or what has gone unanswered longest?

**Options:** newest first (consistent with the journal), or oldest-open first (the overdue one
on top, like the "last heard from" panel). One line of code either way; the answer is about
how the staff work.

## 3. Review of phase 4 (2026-12-07): the questions the reports raised

Collected from the 23 phase-4 reports' *Open questions*. Each one names what is built, the
options, and the **assumption the phase-5 tasks are written against** — change the
assumption before the run and the task file with it, otherwise that is what gets built. The
questions marked *staff* need the association, not the maintainer.

| # | Question | Built today | Assumed for phase 5 |
| --- | --- | --- | --- |
| 3.1 (staff) | A given-up radio message that was then sent by courier: does it leave "Undelivered messages" and the handover's given-up list, or stay until retried? (P4-00) | Stays, with the reason "sent via Courier" | **Leaves both lists**: a given-up message whose reason is a courier handoff is the courier copy's business now (P5-03) |
| 3.2 | Should `updatedAt` on incidents and register entries be stamped by the hub on ingest instead of by the client's clock? (P4-01) | The client's clock; a laptop hours off wins or loses edits it should not | **The hub stamps on ingest** — hubs have trusted time (GNSS, NTP), clients do not; the rule becomes "the hub that received it last wins" (P5-02) |
| 3.3 | May an admin device log in with the staff password? (P4-03) | The device's role decides its password | **Kept**: the admin password is the portal's; an admin at the table enrols a staff device too |
| 3.4 | A `blind` radio: reopen it by itself, or leave it as the operator's cue? (P4-04) | The operator's cue | **Reopen by itself** after a failed link check — a box in a cupboard has no operator (P5-04) |
| 3.5 | The 160-byte text limit makes a 173-byte frame, one over `MaxFrameLength` 172 (P4-05) | A 160-byte message is given up | **The real radio decides** (manual acceptance: send 159 and 160 bytes); until then nothing changes |
| 3.6 (staff) | Should closing a point release the contacts assigned to it? (P4-14) | No: a release is its own entry | **Yes, on close** — one release per contact written by `closePoint`; reopening does not re-assign (P5-03) |
| 3.7 (staff) | One point per outgoing message, or several? (P4-14) | One | **One**, until a drill asks for two |
| 3.8 | Should an entry signed with a *previous* key be accepted on ingest, or only verify in exports? (P4-16) | Accepted, indefinitely | **Accepted for 7 days after the rotation**, then refused with `key_rotated`: a browser that wrote offline before its key moved has a week to push; a stolen key does not write forever. The device row gets `validUntil` per previous key (P5-10) |
| 3.9 | Does a re-enrolment that keeps an id need more than an invitation code? (P4-16) | The code alone | **The voucher must name the device** (pick it from the devices list when minting) — the code alone cannot take over an existing id (P5-10) |
| 3.10 | Should a revoked device's old entries count as "ok" in the verifier's report? (P4-16) | Yes, with the device marked revoked | **Kept**, plus a separate count "signed by a since-revoked device" (P5-10) |
| 3.11 | A cap on open invitation codes? (P4-17) | None: 200 a minute is possible | **3 open per device, 10 per association**; the eleventh is 429 `invitations_paused` (P5-02) |
| 3.12 (staff) | Should a factory reset require a fresh export? (P4-10, P4-18) | Typed words + the button | **Yes**: an export downloaded within the last 10 minutes, or the admin types "uden eksport" (P5-03) |
| 3.13 | "Renew now" ignores Let's Encrypt's five-duplicates-a-week limit (P4-18) | Plain button | **The card says the days left and refuses with more than 60 days left unless pressed twice** (P5-03) |
| 3.14 | Should the board always show the open operation? (P4-13) | The browser's selection first | **The open operation, always** — P4-14 made one open at a time the rule (P5-03) |
| 3.15 | Task branches triggering CI? (P4-20) | `main` and pull requests | **Yes for `task/**`**: check, lint, unit tests and hub tests on every push; e2e, Pebble and the image on `main` and PRs (P5-07) |
| 3.16 (staff) | Who holds the private half of the internet hub's backup key, and where is it written? (P4-11) | "With the kit's paper" | The association decides; the drill checklist carries the line |
| 3.17 | The setup passphrase `bcentral-setup` on every kit label? (P4-08) | A fixed word in three places | **Kept** — presence (the button) is the control, not the word |
| 3.18 | Which companion command reports the GNSS fix? (P4-15) | Unknown: `gnssFix` is null, the 2-second rule stands in | **Looked up in the MeshCore firmware source** (P5-06 runs with `meshguide.dk` added to the session). **Answered 2026-12-07 (P5-06):** the CLI line `gps fix` through `CMD_RUN_CLI_COMMAND` (66), firmware protocol 14 and later; `gnssFix` is `true`/`false` from its reply, `null` and the 2-second rule only for a firmware that does not answer. Not yet tried against a real T096 (`docs/manual-acceptance.md` §8) |
| 3.19 | The deSEC token never expires (P4-11) | No rotation | **A yearly line on the maintenance list** (`docs/drill-checklist.md`), not code |
| 3.20 | AAAA records for boxes? (P4-11) | `A` only | **Kept**: the box's wifi is IPv4 only |
| 3.21 | Should backups on the USB stick be encrypted? (P5-12, 2026-12-08) | No stick backups yet | **Yes, with `age` to an association backup key** whose private half is printed on the admin card. A lost stick holds personal data otherwise; the price is that restoring needs the admin card |
| 3.22 | How many copies on the stick? (P5-12) | — | **Every copy for 48 h, daily for 30 days, weekly for a year, `before-update` for 90 days**, all settings in `box.json`; never the newest deleted |
| 3.23 | What counts as "activity" for the hourly backup? (P5-12) | — | **Any change the hub would sync**: a new entry, an incident or a register change. A box that is merely on writes nothing |
| 3.24 | Restore into a running box, or only onto a fresh one? (P5-12) | — | **Only a spare box in setup mode takes over, with the presence button** — a takeover replaces the journal, so it is a reset, not a menu item |
| 3.25 | Does a backup carry the secrets (wifi passphrases, DNS token, certificate key, the hub's private key)? (P5-12, 2026-12-08) | — | **Yes, all of them**, inside the `age` encryption: a spare box must take over with no uplink, no admin workstation and no re-enrolment. The price: the backup key is now the key to everything on the stick, so it is on the admin card, kept like the admin password (decided 2026-12-08: kit card and admin card) |
| 3.26 | Does the spare clone the dead box's hub identity or rotate it? (P5-12) | — | **Rotate**: a new `hubId` and key, the old one revoked through the successor mechanism. A half-dead box that wrote after the copy can never collide with the spare's numbering |
| 3.27 | Should the box's display show a fresh "let someone in" code on a button press? (P5-13, 2026-12-08) | Vouching needs an enrolled device | **No.** Anyone who can press the button would get into the journal with the staff password alone; today it takes an enrolled person. The display shows the wifi QR only. Revisit if a drill shows the table needs it |
