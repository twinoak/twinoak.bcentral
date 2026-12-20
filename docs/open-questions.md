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

**How they ended (P5-14, 2026-12-09).** Phase 5a has run. "Built today" is the state at the
review of 2026-12-07, and "Assumed for phase 5" is what the tasks were written against; the last
cell of every row now ends with **Ended:** — "built: P5-xx" (the assumption was built by that
task, as it describes), "kept" (nothing was changed, as assumed), or "open: <what>". Nothing in
this section is a proposal any more; the questions phase 5a raised in turn are §4.

| # | Question | Built today | Assumed for phase 5 |
| --- | --- | --- | --- |
| 3.1 (staff) | A given-up radio message that was then sent by courier: does it leave "Undelivered messages" and the handover's given-up list, or stay until retried? (P4-00) | Stays, with the reason "sent via Courier" | **Leaves both lists**: a given-up message whose reason is a courier handoff is the courier copy's business now (P5-03) — **Ended:** built: P5-03 |
| 3.2 | Should `updatedAt` on incidents and register entries be stamped by the hub on ingest instead of by the client's clock? (P4-01) | The client's clock; a laptop hours off wins or loses edits it should not | **The hub stamps on ingest** — hubs have trusted time (GNSS, NTP), clients do not; the rule becomes "the hub that received it last wins" (P5-02) — **Ended:** built: P5-02 (the hub stamps a client session's push; between hubs the newest stamp wins). The app follows the hub's stamp since P5-16 (§4.2): the push answer names it, and the local copy takes it |
| 3.3 | May an admin device log in with the staff password? (P4-03) | The device's role decides its password | **Kept**: the admin password is the portal's; an admin at the table enrols a staff device too — **Ended:** kept |
| 3.4 | A `blind` radio: reopen it by itself, or leave it as the operator's cue? (P4-04) | The operator's cue | **Reopen by itself** after a failed link check — a box in a cupboard has no operator (P5-04) — **Ended:** built: P5-04 (a link check of 3 s every tick while `blind`; silent → reopened) |
| 3.5 | The 160-byte text limit makes a 173-byte frame, one over `MaxFrameLength` 172 (P4-05) | A 160-byte message is given up | **The real radio decides** (manual acceptance: send 159 and 160 bytes); until then nothing changes — **Ended:** open: the 159- and 160-byte sends on a real radio (`docs/manual-acceptance.md`, "Radio on USB" and "Questions the hardware answers") |
| 3.6 (staff) | Should closing a point release the contacts assigned to it? (P4-14) | No: a release is its own entry | **Yes, on close** — one release per contact written by `closePoint`; reopening does not re-assign (P5-03) — **Ended:** built: P5-03 |
| 3.7 (staff) | One point per outgoing message, or several? (P4-14) | One | **One**, until a drill asks for two — **Ended:** kept |
| 3.8 | Should an entry signed with a *previous* key be accepted on ingest, or only verify in exports? (P4-16) | Accepted, indefinitely | **Accepted for 7 days after the rotation**, then refused with `key_rotated`: a browser that wrote offline before its key moved has a week to push; a stolen key does not write forever. The device row gets `validUntil` per previous key (P5-10) — **Ended:** built: P5-10 (`previousKeys[].validUntil`, `key_rotated` for a client's push after it; a hub's push and a peer's page are not held to it, §4.14) |
| 3.9 | Does a re-enrolment that keeps an id need more than an invitation code? (P4-16) | The code alone | **The voucher must name the device** (pick it from the devices list when minting) — the code alone cannot take over an existing id (P5-10) — **Ended:** built: P5-10 (`forDeviceId` on the mint; any other code claiming a known id is `code_not_for_device`) |
| 3.10 | Should a revoked device's old entries count as "ok" in the verifier's report? (P4-16) | Yes, with the device marked revoked | **Kept**, plus a separate count "signed by a since-revoked device" (P5-10) — **Ended:** built: P5-10 (`signedByRevoked` beside `ok`) |
| 3.11 | A cap on open invitation codes? (P4-17) | None: 200 a minute is possible | **3 open per device, 10 per association**; the eleventh is 429 `invitations_paused` (P5-02) — **Ended:** built: P5-02 (the 429 sentence in the app: P5-03) |
| 3.12 (staff) | Should a factory reset require a fresh export? (P4-10, P4-18) | Typed words + the button | **Yes**: an export downloaded within the last 10 minutes, or the admin types "uden eksport" (P5-03) — **Ended:** built: P5-03 |
| 3.13 | "Renew now" ignores Let's Encrypt's five-duplicates-a-week limit (P4-18) | Plain button | **The card says the days left and refuses with more than 60 days left unless pressed twice** (P5-03) — **Ended:** built: P5-03 |
| 3.14 | Should the board always show the open operation? (P4-13) | The browser's selection first | **The open operation, always** — P4-14 made one open at a time the rule (P5-03) — **Ended:** built: P5-03 |
| 3.15 | Task branches triggering CI? (P4-20) | `main` and pull requests | **Yes for `task/**`**: check, lint, unit tests and hub tests on every push; e2e, Pebble and the image on `main` and PRs (P5-07) — **Ended:** built: P5-07 (App: check, lint, format:check, unit tests, actionlint; Hub: the `test` job) |
| 3.16 (staff) | Who holds the private half of the internet hub's backup key, and where is it written? (P4-11) | "With the kit's paper" | The association decides; the drill checklist carries the line — **Ended:** built: P5-25 (the line in `docs/drill-checklist.md`, "Before the drill", with the holder and the place as blanks); the association fills them in |
| 3.17 | The setup passphrase `bcentral-setup` on every kit label? (P4-08) | A fixed word in three places | **Kept** — presence (the button) is the control, not the word — **Ended:** kept |
| 3.18 | Which companion command reports the GNSS fix? (P4-15) | Unknown: `gnssFix` is null, the 2-second rule stands in | **Looked up in the MeshCore firmware source** (P5-06 runs with `meshguide.dk` added to the session). **Answered 2026-12-07 (P5-06):** the CLI line `gps fix` through `CMD_RUN_CLI_COMMAND` (66), firmware protocol 14 and later; `gnssFix` is `true`/`false` from its reply, `null` and the 2-second rule only for a firmware that does not answer. Not yet tried against a real T096 (`docs/manual-acceptance.md` §8) — **Ended:** built: P5-06; open: the replies of a real T096 (`docs/manual-acceptance.md`, "Time under the sky") |
| 3.19 | The deSEC token never expires (P4-11) | No rotation | **A yearly line on the maintenance list** (`docs/drill-checklist.md`), not code — **Ended:** built: P5-25 (`docs/drill-checklist.md`, "Once a year": a new token with the same policy, Apply, the old one deleted) |
| 3.20 | AAAA records for boxes? (P4-11) | `A` only | **Kept**: the box's wifi is IPv4 only — **Ended:** kept |
| 3.21 | Should backups on the USB stick be encrypted? (P5-12, 2026-12-08) | No stick backups yet | **Yes, with `age` to an association backup key** whose private half is printed on the admin card. A lost stick holds personal data otherwise; the price is that restoring needs the admin card — **Ended:** built: P5-12 |
| 3.22 | How many copies on the stick? (P5-12) | — | **Every copy for 48 h, daily for 30 days, weekly for a year, `before-update` for 90 days**, all settings in `box.json`; never the newest deleted — **Ended:** built: P5-12; the 90 days of `before-update` copies are a constant, not in `box.json` (the other three are settings) |
| 3.23 | What counts as "activity" for the hourly backup? (P5-12) | — | **Any change the hub would sync**: a new entry, an incident or a register change. A box that is merely on writes nothing — **Ended:** built: P5-12 (a copy when the hub's change marker has moved since the newest copy) |
| 3.24 | Restore into a running box, or only onto a fresh one? (P5-12) | — | **Only a spare box in setup mode takes over, with the presence button** — a takeover replaces the journal, so it is a reset, not a menu item — **Ended:** built: P5-12 (the takeover page asks for the setup passphrase first, §4.20) |
| 3.25 | Does a backup carry the secrets (wifi passphrases, DNS token, certificate key, the hub's private key)? (P5-12, 2026-12-08) | — | **Yes, all of them**, inside the `age` encryption: a spare box must take over with no uplink, no admin workstation and no re-enrolment. The price: the backup key is now the key to everything on the stick, so it is on the admin card, kept like the admin password (decided 2026-12-08: kit card and admin card) — **Ended:** built: P5-12 |
| 3.26 | Does the spare clone the dead box's hub identity or rotate it? (P5-12) | — | **Rotate**: a new `hubId` and key, the old one revoked through the successor mechanism. A half-dead box that wrote after the copy can never collide with the spare's numbering — **Ended:** built: P5-12 (`POST /peers/succession`) |
| 3.27 | Should the box's display show a fresh "let someone in" code on a button press? (P5-13, 2026-12-08) | Vouching needs an enrolled device | **No.** Anyone who can press the button would get into the journal with the staff password alone; today it takes an enrolled person. The display shows the wifi QR only. Revisit if a drill shows the table needs it — **Ended:** kept (P5-13: the display shows the wifi QR only, never a code) |

## 4. Review of phase 5a (2026-12-09): the questions the reports raised

Collected from the 14 phase-5 reports' *Follow-ups* and *Open questions*. As in §3: each row
names what is built, and the **assumption the second round's tasks (P5-14 … P5-22) are
written against** — change the assumption and the task file before the run, otherwise that
is what gets built. *staff* marks the association's questions; *hardware* marks the ones
only the real box answers (they are lines in `docs/manual-acceptance.md`).

| # | Question | Built today | Assumed for the second round |
| --- | --- | --- | --- |
| 4.1 | How does the association id get from one hub to the other? (P5-00, P5-02) | Each hub mints its own; pairing refuses a mismatch; somebody copies the box's id into the internet hub's `hub.env` | **The box adopts the internet hub's id at pairing, only while it holds no entry, incident or register row**; a box with a journal is refused with both ids shown and the by-hand way stays documented (P5-15). *Built so (P5-15): the adoption is one transaction and needs no restart; the portal asks the box what a pairing would do before a code is typed (`POST /peers/pair/preview`)* |
| 4.2 | Is "the hub that received it last wins" right for the register? An edit made offline at 10:00 and pushed at 12:00 replaces one made and pushed at 11:00 (P5-02) | Yes, since P5-02 | **Kept**: hubs have trusted time, clients do not. The app follows the hub's stamp and stops toasting about a device's own edits (P5-16) — **Ended:** built: P5-16 (the push answer's `stamped`; an edit not yet pushed wins locally; the toast only when what came back reads differently) |
| 4.3 | Should the staff see when each device was last seen? (P5-01) | A "last seen" that is empty for most rows, because it is per hub and not synced | **No**: the staff's line shows name and state; last seen stays in the admin's list (P5-16) — **Ended:** built: P5-16 |
| 4.4 | One source of hub time in the app, the heartbeat, also for the journal? (P5-01) | The board uses the heartbeat, the journal the `Date` header | **Kept, both**; the contract's "Time" says which is which (P5-14) |
| 4.5 | A page loaded before the pairing cannot reach the internet hub: its CSP does not name it (P5-07) | Nobody is told; failover fails until a reload | **The board reloads itself; any other page shows a notice with a Reload button** and never reloads under someone's typing (P5-16) — **Ended:** built: P5-16 (the page asks its browser about each hub of its list; the document is fetched afresh before the reload, for the service worker's copy) |
| 4.6 | Should the queue's "Retry all" skip messages that went by courier? (P5-03) | It includes them: the hub does not know the handoff rule | **Skip them**: one undelivered rule, proven on one fixture by hub and app (P5-17) — **Ended:** built: P5-17 (`contract/fixtures/undelivered.json`; `text-protocol.md`, "Undelivered") |
| 4.7 | Should hitting the invitation cap be audited? (P5-02) | No | **One audit row when a pause begins** (P5-17) — **Ended:** built: P5-17 (the row names the device that hit the cap) |
| 4.8 | Keep `POST /sync/passwords` as an alias for a hub of the previous version? (P5-02) | Renamed to `/sync/association`, no alias | **No alias**: no hub of the old version is deployed |
| 4.9 | Should a message closed as `hub stopped` be offered differently from any other given-up message? (P5-04) | The same, with that text | **Kept** |
| 4.10 | The per-device limit of 1200 requests a minute: the number wanted, and named in the contract? (P5-04) | In `Limits.cs`, enforced since P5-04 | **Kept, and named in the contract** (P5-17) — **Ended:** built: P5-17 (a test holds the contract's number equal to `Limits.RequestsPerDevice`) |
| 4.11 | The GNSS receiver is off by default in the firmware: does the hub send `gps on`? (P5-06) | No; a box whose radio was never told reads "no fix" for ever | **No**: the hub changes no setting on a radio. It reports *why* there is no fix, the portal says the receiver is off, and `gps on` is a line of the kit-building checklist (P5-17, P5-20) — **Ended (the hub's half):** built: P5-17 (`gnssFixReason` in `/radio/state` and the box status; the portal's sentence and the checklist line are P5-20's) |
| 4.12 (hardware) | Is `filter 1` on the GNSS reference clock good enough? (P5-06) | `filter 1`: every whole-second reading goes into chrony | **Kept until the hour of offsets is recorded outdoors** (manual list, "Time under the sky") |
| 4.13 | A code minted for a device decides the id for whoever types it. Should the browser have to name that id too? (P5-10) | The voucher's pick is the whole proof | **Kept**: a browser that lost its key cannot prove an id; the voucher sees whom they let in |
| 4.14 | Is it right that a hub's push and a peer's page are not held to a key's `validUntil`? (P5-10) | Not held | **Kept**: what a hub offers was accepted by a hub already; the other reading strands a long-offline box's entries |
| 4.15 | `bcentral signatures on\|off` under the narrow sudoers line? (P5-10) | Needs full sudo on the host | **Kept**: a rare switch stays behind full sudo |
| 4.16 | Does an update leave an audit row, or a note in an open operation's journal? (P5-11) | Neither | **Audit rows for started, committed and rolled back; no journal entry** — the journal is the staff's communication (P5-19) |
| 4.17 | Ship Sigstore's trust root in the image, so an update needs GitHub only? (P5-11) | Fetched at the first verification and cached on `/data` | **No**: a shipped root goes stale and then refuses every update. The refusal names the host that could not be reached (P5-19) |
| 4.18 | Render a release's notes as markdown? (P5-11) | Plain text | **Plain text, kept**: text fetched from the internet is not turned into markup in the admin's portal |
| 4.19 | Does a drill count as an open operation for the typed confirmation before an update? (P5-11) | Yes | **Kept** |
| 4.20 | The takeover page asks for the setup passphrase before it shows its buttons, one step more than P5-12 described | Asked | **Kept**: the passphrase is on the admin card, which the takeover needs anyway |
| 4.21 | A backup stick in a blue (USB 3) port (P5-12) | Accepted; the box cannot tell from the stick | **Refused while the stick runs at SuperSpeed** (sysfs `speed` 5000 or more), with "move it to a black port"; a USB 3 stick in a black port runs at 480 and is fine (P5-19) |
| 4.22 | The display on a box that has no configuration yet (P5-13) | Blank through the wizard | **Kept**: no model can be known before the wizard; the "Setup" screen shows on a box that waits for its certificate |
| 4.23 | Which language does the display speak? (P5-13) | English | **`display.language`, `da` or `en`, set by the wizard from the browser's language** and changeable in Settings (P5-21) — **Ended:** built (P5-21); without the field the screens are Danish |
| 4.24 (staff) | "Tavlen" for the projector board (a staff room has a whiteboard too) or "Storskærmen"? "Løsn" for releasing a contact from a point, or "Frigør"? (P5-08) | Tavlen, Løsn | **Kept until the staff say otherwise** (ask at the next drill) |
| 4.25 (staff) | The board's `xl` type scale on a 1920 × 1080 projector shows two full journal rows: keep it or fall back to `l`? (P5-03) | `xl` | **Kept**; judged on the real projector (manual list, "The projector") |
| 4.26 | Which display goes in the box: the Waveshare 5", the 4.26", or the LilyGo T5 4.7" already in the drawer? (maintainer, 2026-12-09) | Drivers for the Waveshare 5" and 2.9" | **Decided 2026-12-19: the Waveshare 4.26" (4.54), driven since P5-36 (`waveshare-4in26`).** A T5 is a small computer of its own and needs a firmware and a serial link — a task of its own if ever chosen |
| 4.27 | Should a push that only adds a line to the run log start CI? (2026-12-09: `run-all.ps1` pushes after every outcome) | Four workflows per run-log commit | **No build or test for a push that changes only `RUN-LOG.md` and attempt logs; the secret scan still runs on every push** (P5-22) |
| 4.28 | One Node version (P5-09) | The hub image builds the app on 26, CI tests on 22 | **26 everywhere, from one `.node-version` file**; if a tool does not run on 26, the highest version on which everything does (P5-22) |
| 4.29 | An update that never reached the trial boot (refused, a failed download, a bad signature): which audit event? (P5-19) | `box_update_rolled_back` with the reason code | **A fourth event, `box_update_failed`**; rolled back is only a trial boot that was undone (P5-24) — **Ended:** built: P5-24 |
| 4.30 | `time.gnssOffsetMs` and `companionOffsetSeconds` have opposite signs for the same fact (P5-18) | The first copies chrony's sign, the second is positive when the companion is ahead | **One convention: positive means the other clock is ahead of the box's**, in both fields (P5-24) — **Ended:** built: P5-24 |
| 4.31 | The old box is recognised on the wifi by its SSID alone; a neighbour's network with the same name would raise the warning (P5-19) | SSID | **By the BSSID carried in the backup's manifest**; the SSID alone raises nothing (P5-24) — **Ended:** built: P5-24 |
| 4.32 | `receiver_off` covers a GNSS receiver switched off and one asleep between two periodic acquisitions (P5-17) | One word | **Kept**: the kit does not use periodic mode |
| 4.33 | The pairing card offers a second way out for a box with a journal: the internet hub takes the box's id by hand, which deletes the internet hub's store (P5-15) | Offered on the card | **Off the card**, in `docs/manual-acceptance.md` only: "export, factory reset, pair first" is the way the portal names (P5-25) — **Ended:** built: P5-25 |
| 4.34 | The chip for a backup stick in a blue port: for everyone at the table, or admins only? (P5-19) | Everyone | **Kept**: whoever sits at the box can move the stick |
| 4.35 | One request without credentials to every announced hub at every page load, to learn whether the page's CSP lets it through (P5-16) | Done at every load | **Kept**: a few hundred bytes, and it is what makes the Reload notice appear before a failover is needed |
| 4.36 | The e2e harness runs Chromium only; the iPads run Safari (P5-16) | Chromium | **One smoke spec in WebKit and Firefox under the hub's real header**; the full suite stays on Chromium (P5-23) — **Ended:** built: P5-23 |
| 4.37 | After an adoption the box's newer password hashes replace the internet hub's (P5-15; P4-11's rule, the newest wins) | The wizard's passwords become the association's on the internet hub | **Kept for the first box**: that is how the association's passwords get there. A second box joining an association that has passwords is phase 5b's question |
| 4.38 | Dependabot proposed vite 8 alone, which does not install beside the Svelte plugin (#31, 2026-12-09) | One pull request per package | **vite, its plugins and vitest are one group** in `.github/dependabot.yml` (done by hand, 2026-12-09) |
| 4.39 | With more than one operation open, which is "the" open one — for the board, the switcher and the radio's incoming records? (P5-23: two browsers each made one within a sync round) | The newest by `createdAt` in the hub's inbox and on the board; the switcher lists the second among the closed ones | **The one that has been open the longest** (since its creation or its latest reopening; equal times by the lower id), the same in the app and the hub from one list of cases. Every other open one is listed as open, with a warning line until someone closes it; nothing is refused or merged. This replaces "newest": an operation in use at the table keeps the board and the radio's records when a second one arrives from a device that was apart (P5-27) — **Ended:** built: P5-27 (`contract/fixtures/open-operations.json`; `sync-protocol.md`, "More than one open operation") |
| 4.40 | Should "Try again" exist for a refused incident or register entry? (P5-24) | Offered again only when it is edited | **Yes: the same button and the same single offer as for an entry** (P5-28) — **Ended:** built: P5-28 (`syncClient.svelte.ts` `retry`, the sync popover's list; `sync-protocol.md`, the client's push step) |
| 4.41 | A write that cannot start because another writer has the store: what does the caller get? (2026-12-09, the Hub workflow on `main`: a push stood ten seconds behind a writer that never paused) | `500` after the busy timeout; SQLite's wait is not a queue | **Writers in one hub process wait in the order they asked; past the store's wait a route answers `503 store_unavailable` with `Retry-After`** (P5-26) — **Ended:** built: P5-26 |
| 4.42 | Does the audit log get a page in the app? (P5-24: `GET /admin/audit` has no screen; its rows are read with curl) | No page | **Undecided (maintainer); not in the fourth round** |
| 4.43 | After a `503 store_unavailable` the app tries again after 1 s and 2 s and moves to the next hub at the third failure within 30 s; it does not read `Retry-After` (P5-26) | As described (the failover rule of 2026-12-05) | **Kept**: a store that takes no write for that long is a hub in trouble, and the other hub is what failover is for |
| 4.44 | Should the hub say anything when it files an incoming text while two operations are open? (P5-27) | It files it under the one open the longest and says nothing | **Kept**: the screens carry the warning line |
| 4.45 | A write made in the last 300 ms before a page goes stays on the device until the browser is opened again (P5-27: a Close that never left its browser) | The push waits 300 ms after a local write | **A page that is hidden sends what it holds at once, with `keepalive`** (P5-29) |
| 4.46 | The contract says a heartbeat every 15 s; the hub sends one only after 15 s without another event (P5-28) | A busy stream has no heartbeat, and the board waits 15 s for the hub's clock | **One when the stream opens, then every 15 s whatever else is sent** (P5-29) |
| 4.47 | A radio message that arrives while the store refuses a write is logged and dropped (P5-26) | The log line is all that is left of it | **Kept in memory in the order heard and written at the next try; the radio state counts them** (P5-30). Not kept across a restart of the hub |
| 4.48 | TypeScript 7 does not install beside the present tools (#48, 2026-12-10) | Dependabot proposes it | **Held back by an `ignore` for the major, with the reason beside it, until `npm ci` resolves with it** (P5-31) — **Ended:** built: P5-31 (`.github/dependabot.yml` ignores `typescript` `>= 7` in `/app`; typescript-eslint 8.76's peer range `<6.1.0` is what refuses it now, svelte-check 4.8.1 takes 7) |
| 4.49 | Should the stick read's 30 s come from the hub rather than a constant in the app, and should the no-answer sentence say "take the power out"? (P5-28) | A constant; "take the power out for ten seconds" | **Kept** until the power button's behaviour is ticked on the manual list (section 13) |
| 4.50 | The ALFA adapters are backordered (2026-12-14): can the box start on the Pi's built-in wifi as the AP, with Ethernet as the uplink? | No: the built-in radio is off in the image, and without an adapter the portal is on the Ethernet port for link-local peers only | **Yes, when and only when no adapter is in the AP port at boot**; at most 8 clients, never AP and client at once, said on the status card and the display. The adapter stays the primary (P5-32) |
| 4.51 | The first Release run's box image has a 3096 MiB root filesystem, over half its 6144 MiB slot (2026-12-18) | The half rule fails the build | **Back under half by carrying less (a cache, a second copy, the hub image compressed if `docker load` reads it), aiming at 2900 MiB**; the slot size and the rule stay (P5-33) — **Ended:** built: P5-33 (2504 MiB: the hub archive gzip-compressed, no apt caches or lists, no documentation but the copyright files, no manual pages, no translations; the pins held as well) |
| 4.52 | Docker 29's containerd image store reports a manifest digest as the image id, so `box-hub-image` refused the right hub image on the real Pi (2026-12-19; P5-33 predicted it) | `daemon.json` keeps the classic store (by hand, 2026-12-19) | **The check verifies the archive's config digest before the load and records Docker's id after it**, so it holds on either store; the classic store stays configured (P5-34) — **Ended:** built: P5-34 (`box-hub-image` checks the archive's manifest, config and index before `docker load`, makes a container of the loaded image, and records Docker's id in `/data/box/hub-image.loaded`; `box/check.sh --box-docker classic|containerd` runs it on both stores) |
| 4.53 | The setup wizard's state is the open tab's only; after Apply swaps the wifi it could not reach its last step (2026-12-19) | A reload starts at the welcome step | **On load, a wizard whose box has an applied configuration opens the last step** (certificate state, TXT record, the address to open next); "Set up again" one click away (P5-35) — **Ended:** built: P5-35 (a lost Apply answer is "reconnecting" until the status's `lastApply` moves; the hub waits for the agent's result even when the browser has gone; e2e S4, S4b, S4c) |
| 4.54 | The panel fitted is the Waveshare 4.26" HAT (800 × 480), not the 5" (2026-12-19) | The 5" and 2.9" drivers | **A third driver, `waveshare-4in26`**; the 5" stays (P5-36). Ends 4.26 — **Ended:** built: P5-36 (the screens laid out for 800 × 480, goldens in both languages; the enclosure's window for the 4.26" is still to be drawn, `tasks/phase-5/FOLLOWUPS.md`) |
| 4.55 | A box set up before the internet hub exists needs a name and a DNS token but no pairing code (2026-12-19) | `box-add.sh` always asks the hub for a code over ssh | **`box-add.sh --no-pairing`** does the deSEC part alone; the wizard's pairing is skipped (P5-37) — **Ended:** built: P5-37 (no ssh and no code; it says so and prints the command for the code to type later under Settings → Box; `deploy/golden/box-add.no-pairing.dry-run.txt`) |
| 4.56 | The hub's console log takes text from outside as it is: a request's path (CodeQL alert 19), a radio message's text, a peer's reasons. A line feed in it starts a line that reads like the hub's own (2026-12-20) | The default console logger | **One line per record: control characters and backslashes are escaped by the hub's own console formatter**, for every record, not call by call (P5-38) — **Ended:** built: P5-38 (`OneLineConsoleFormatter` writes time, level, category and message on one line and an exception's frames as indented continuation lines; the escaping is `LogText` in `BCentral.Hub.Core`, called by the formatter alone; `ConsoleLogTests` read the console as lines; `docs/security.md`, "The hub's log") |

Rows 4.29–4.38 were added the same evening from the second round's own reports; their tasks are
P5-23 … P5-25.

Rows 4.39–4.42 were added on 2026-12-10 from the third round's reports and one red Hub run on
`main`; their tasks are P5-26 … P5-28.

Rows 4.43–4.49 were added the same afternoon from the fourth round's reports; their tasks are
P5-29 … P5-31. Row 4.50 was added on 2026-12-14 (P5-32).

Rows 4.52–4.55 were added on 2026-12-19, after the first boot on the real Pi; their tasks are
P5-34 … P5-37. Row 4.56 was added on 2026-12-20 (P5-38).

Left where they are, with no task (each is a line in `tasks/phase-5/FOLLOWUPS.md`): the peer
pull's watermark with a second box (phase 5b), keeping the verification report across a hub
restart, a per-message `earliestAt`, periodic GNSS mode and `GPS_GUARD`, more than 30
releases in the list, the retention of `before-update` copies as a setting, a storage mode
through the UPS's charge pin, an e2e takeover.
