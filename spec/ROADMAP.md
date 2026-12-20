# Roadmap

Phases are cut so that each one ends with something a staff can use in a drill. A phase is
done when its last task is merged and the walkthrough at the bottom of the phase passes on a
real radio.

## Phase 0 — walking skeleton

One staff PC, one companion radio, one incident. Everything the text protocol and the journal
need, nothing else. No hub.

| Task | Delivers | Depends on |
| --- | --- | --- |
| P0-01 | Vite + Svelte 5 + TypeScript scaffold; PWA that installs and opens offline; i18n (`en`, `da`); settings page (operator name, device id, hub URL placeholder) | — |
| P0-02 | Journal store in IndexedDB: incidents, register, entries; ULIDs, device sequence, clock trust; every write validated against `contract/journal.schema.json`; export to a `.json` file in the schema's envelope | P0-01 |
| P0-03 | Register screen: add/edit entries, origin, label, binding to a public key picked from the radio's contact list or typed | P0-02 |
| P0-04 | Radio layer: `CompanionLink`, Web Serial and Web Bluetooth transports ported from meshguide; connect/disconnect, self info, contact list, time sync; "blind" indicator when nothing has been heard for a configurable time | P0-01 |
| P0-05 | Send to one recipient: `#n` assignment per recipient per device, `CMD_SEND_TXT_MSG`, `RESP_CODE_SENT` → `sent`, `PUSH_CODE_SEND_CONFIRMED` → `delivered`, retries with the same timestamp, `given_up`; all as `status_change` entries | P0-02, P0-03, P0-04 |
| P0-06 | Receive: `PUSH_CODE_MSG_WAITING` → drain `CMD_SYNC_NEXT_MESSAGE`; `message_in` entries with dedupe key; roger rules exactly per `contract/text-protocol.md`, with unit tests for every rule and counter-example in that document | P0-05 |
| P0-07 | Journal screen: pick/create incident, timeline of entries, derived status per outgoing message, open items per recipient, "last heard from" per register entry, manual entries (note, non-mesh message, manual status change, correction) | P0-06 |
| P0-08 | Send to all: pick recipients, one `message_out` each, a queue screen with per-recipient status, rate limiting with a visible countdown, retry/give-up from the queue | P0-07 |
| P0-09 | Deploy: GitHub Actions build to GitHub Pages; version and build date shown in the UI; "last updated" of the installed PWA | P0-08 |

**Phase 0 walkthrough** (the acceptance test, on a real radio, no internet):

1. Install the PWA, disconnect from the network, close and reopen the browser: it opens.
2. Create an incident. Add two register entries bound to two real radios.
3. Send `#1` to one of them. See `sent`, then `delivered`. On the phone, reply `R1`. See `roger`.
4. Reply from the phone with free text. See it in the journal under that radio, unparsed.
5. Send to all. Watch the queue drain with a countdown; see each recipient's own `#n`.
6. Add a note, a courier message, and mark it delivered by hand.
7. Close the browser, reopen: everything is there. Export: the file validates against the schema.
8. Unplug the radio: the app says it is blind.

## Phase 1 — a solid PWA

Decided 2026-10-29 after the first hardware walkthrough: the hub is fair-weather
functionality and waits; the PWA is what must work when the power is out, so it gets a phase
of its own first. Tasks are written as the walkthrough findings and the association's first
paper drill produce them; the first ones:

| Task | Delivers | Depends on |
| --- | --- | --- |
| P1-01 | Status as metadata on the message row (no `status_change` lines), send-to-all as one row via `batchId`, newest first everywhere, no `pending` entries written | P0-09 |
| P1-02 | Reply from the row: a Reply button on every incoming message that prefills recipient and transport and links the answer (`refersTo`) | P1-01 |
| P1-03 | Walkthrough fixes: whatever the 2026-10-29 test and the next ones turn up (`tasks/phase-0/FOLLOWUPS.md`, `tasks/phase-1/FOLLOWUPS.md`) | P1-02 |
| P1-04 | Export that cannot be forgotten: journal mirror to a local folder (File System Access API), "print journal since last" as a routine button, `navigator.storage.persist()` with a warning when refused | P1-01 |
| P1-05 | Drill mode (*øvelse*): flag on the incident, `ØVELSE` prefix on outgoing text, drill journals kept apart | P1-01 |
| P1-06 | Register import from CSV (the association's resident list) and export | P1-01 |
| P1-07 | Radio robustness: auto-reconnect when the USB device returns, clear message when Web Serial is missing, BLE reconnect | P1-01 |
| P1-08 | Shift handover view: everything open on one screen for the next operator | P1-03 |
| P1-09 | Operator ergonomics: larger text, contrast, keyboard shortcuts for compose/send/roger, Danish strings reviewed by a human | P1-03 |

**Phase 1 walkthrough:** the phase-0 walkthrough again, with a 25-recipient roll call that
reads as one line, a browser crash mid-queue with no lost entries, a drill incident that
leaves the real journal untouched, and a laptop handed to a second operator who finds every
open item without asking.

## Phase 2 — the design sprint

Decided 2026-10-31: after phase 1 the top of the app had become a stack of coloured bands
and the screens were styled one component at a time. Phase 2 does nothing but bring every
screen onto one design language, `docs/design.md` — a calm operations desk: one typeface,
one accent, colour only where it means something, one 56 px bar that says what needs the
operator.

| Task | Delivers | Depends on |
| --- | --- | --- |
| P2-01 | Tokens, bundled Inter, base and component stylesheets, icons, a style-guide page, the colour-literal test (off, counting) | P1-09 |
| P2-02 | The shell: one top bar with incident, status chips + popovers, nav, operator; every band, banner and the home page removed; drill as the bar's tint; toasts | P2-01 |
| P2-03 | Journal: compose card with tabs above the newest-first row list, side cards, first-run setup card | P2-02 |
| P2-04 | Handover, Send to all, Register, Radio, Settings on the components | P2-03 |
| P2-05 | Print pages, the literal test turned on at zero, a Playwright screenshot set of every screen committed for review, the audit | P2-04 |

**Phase 2 walkthrough:** the phase-1 walkthrough again, by someone who has not seen the app
before, with one question at the end: "what needed you, and how did you know?"

## Phase 3 — workflow streamlining

Started 2026-11-16 from use of the finished phase-2 app: the places where the operator's
hands do more than they should. Tasks are added as the findings come in.

| Task | Delivers | Depends on |
| --- | --- | --- |
| P3-01 | Two compose tabs with one job each: "New record" (note, incoming, outgoing — by hand, non-radio) first, "MeshCore" (radio send only, no transport choice) second; Reply and handover actions rerouted accordingly | P2-05 |
| P3-02 | Correct by editing: one prefilled box; the row shows the corrected text with a "corrected" chip, the original in history; model unchanged | P3-01 |
| P3-03 | Status as a fixed column of three symbol slots (sent · delivered · confirmed), no times in the list; counts in the slots for batch rows | P3-02 |
| P3-04 | Click a row to open it: history and actions in one place, one row open at a time, nothing on hover, no history toggle | P3-03 |
| P3-05 | Points: open / close (with reason) / reopen a follow-up from any line; a Points card in the journal and a first list on the handover page; new `point` entry type in the contract | P3-04 |
| P3-06 | The register is a contact list: `publicKey` optional (origin only with it), `phone` added; MeshCore tab lists only entries with a radio; P1-06's pending rows removed | P3-05 |
| P3-07 | `#n` and the status chain are MeshCore-only: a phone/courier/verbal outgoing message is a plain record; follow-up is a point; contract and example updated | P3-06 |
| P3-08 | A queued or paused radio message can be marked confirmed / given up by hand (and leaves the queue); only a live transmission hides Mark | P3-07 |
| P3-09 | Close an unconfirmed radio message with one click (optional note): terminal status `closed`, shown as a dash, honest about not being a confirmation; a late `R` is a plain incoming message | P3-08 |

## Phase 4 — the box: hub, radio and sync

Decided 2026-12-05 after the first drill (`docs/architecture-v2.md`): a Raspberry Pi in the
kit is the staff wifi, the journal of record and **the owner of the companion radio**; every
browser — iPads included — is a client of it. The same hub container runs on the internet as
a peer.

**Every task in the table is done** and merged (2026-12-07). The walkthrough below on real hardware
is pending: `docs/manual-acceptance.md`. What the reports left over is
[phase 5a](#phase-5a--the-review-of-phase-4-planned-2026-12-07).

| Task | Delivers | Depends on |
| --- | --- | --- |
| P4-00 | Remove roger, `#n` and message-close from the app (text protocol v2): status is sent → delivered or given up; "Undelivered messages" replaces "Unconfirmed" | P3-09 |
| P4-01 | `contract/sync-api.openapi.yaml` + `sync-protocol.md`: auth (device keys, vouching, hub-role peers, ownership rule), sync (summary / since / entries), events (SSE), radio API, pairing, box portal API (patterns, presence), box lifecycle | P4-00 |
| P4-02 | Hub core in C#: solution, SQLite store (append-only), schema validation at the door, union merge, derivations, own identity | P4-01 |
| P4-03 | Hub HTTP: auth, sync endpoints, SSE, serves the app, OpenAPI-equals-contract test, multi-arch Docker image, compose, GHCR | P4-02 |
| P4-04 | Hub companion link in C# (serial + TCP), parsers with the ported fixtures, radio supervisor, and a fake companion for tests | P4-02 |
| P4-05 | Hub radio logic as the single writer: outbox, inbox, send queue, manual give-up, `/radio/*`, SSE | P4-03, P4-04 |
| P4-06 | App as hub client: login, sync both ways, SSE, radio via hub, offline cache behaviour, `app/src/radio/` retired to a branch | P4-05 |
| P4-07 | End-to-end harness: hub + fake companion + two browsers run the phase-4 walkthrough in CI | P4-06 |
| P4-08 | Box image: pi-gen build of a Pi 5 image with overlay root, data partition, watchdog, hostapd/dnsmasq/nftables/Caddy/Docker, hub preloaded, setup mode, LED, release artifact | P4-03 |
| P4-09 | Box agent: applies `box.json` (wifi, uplink, name/mode, peers, password), writes `status.json`; hub `/box/*` routes | P4-08 |
| P4-10 | Box portal in the app: first-boot wizard in setup mode, Settings → Box, uplink chip, printable kit label | P4-06, P4-09 |
| P4-11 | Certificates and the internet hub: `box.bcentral.dk` delegated to deSEC, `lego` on the box (the key never leaves it), `box-add.sh` on the admin workstation, pairing codes, hardened internet hub deployment with encrypted backups | P4-09 |
| P4-12 | Peer sync scheduler between box and internet hub, uplink-aware, visible in the app | P4-11 |
| P4-13 | The board: a projector view — open points, undelivered messages, latest lines, quiet radios, radio/box state — live over SSE, large type, no interaction | P4-06 |
| P4-14 | One operation open at a time; contacts assigned to points (append-only `assignment`); messages and notes tagged with points by rule (`pointIds`); point filter; board shows assignments | P4-13 |
| P4-15 | The T096's GNSS clock as the box's time source through chrony; `clockTrust: ntp` on the box and its clients with no uplink | P4-05, P4-09 |
| P4-16 | Signed journal entries: device keys sign every entry, the hub verifies on ingest and peer sync, a verify CLI for exports; the journal becomes tamper-evident | P4-06, P4-12 |
| P4-17 | Threat model and adversarial tests: `docs/threat-model.md`, a hub test suite that attacks every control, hostile `box.json` cases, e2e "the uninvited", a post-deployment header check | P4-10, P4-16 |
| P4-18 | Portal follow-through: `/box/presence` before login, the first device with the admin password on HTTPS (contract + docs), "renew now", `name_mismatch`, agent scan and power history, the screenshot set restored | P4-10, P4-11 |
| P4-19 | Box image on Raspberry Pi OS Trixie (kernel 6.18); AWUS036ACS (`rtw88_8821au`) supported beside AWUS036ACHM | P4-09, P4-11 |
| P4-20 | CI hardening and secret hygiene, verified: hooks tested in CI, fixture rule as a test, actions pinned by SHA, gitleaks checksum, Pages deploy retired for plain app CI, repo-settings check | P4-17, P4-19 |
| P4-21 | No password-hash literal in the tree: e2e hashes computed at start, a gitleaks rule and a test for the shape, the historical fingerprints ignored | P4-20 |
| P4-22 | Radio tests do not race the wall clock: wide default ack window in the rig, tight windows only where expiry is under test, longer waits with better messages; ten green runs | P4-21 |

**Phase 4 walkthrough:** a freshly flashed box set up from an iPad in ten minutes; then two laptops and the iPad on the box's wifi, no uplink: a radio message
sent from the iPad arrives on a phone and shows `delivered` on all three screens within a second; a
note typed on one laptop is on the others; the uplink is plugged in and the internet hub shows
the same journal; the box is power-cycled mid-drill and comes back with everything.

## Phase 5a — the review of phase 4 (planned 2026-12-07)

Every task comes from the 23 phase-4 reports' *Follow-ups* and *Open questions*, consolidated
in the review of 2026-12-07; the assumptions behind them are `docs/open-questions.md` §3.
Each task names its model (`tasks/RUNBOOK.md`, "Which model runs a task").

| Task | Delivers | Depends on | Model |
|---|---|---|---|
| P5-00 | The ledger and the docs catch up: every "decisions.md rows for …" from the phase-4 reports written; `docs/manual-acceptance.md` collecting every manual check pending with what to record; wording fixes in docs, conventions and task files | — | Opus |
| P5-01 | Sync client defects: sync resumes after an enrolment or a login (the e2e reloads go), radio actions flush the pending push, the switcher re-reads on revision, the register toast says the right thing, the board's clock from the heartbeat, `/sync/devices` shown under Settings | — | default |
| P5-02 | Contract tightening, hub side: `updatedAt` stamped on ingest, invitation caps, control-character patterns, `pointIds` checked against the incident, association id checked at pairing, `requireSignatures` synced, `GET /openapi.json` listed, the small shapes (`gapSeconds`, 409 codes, `not_initiator`, `gnssFix`, 404s, `certificate.email`, `Device.sessions`) | P5-00 | default |
| P5-03 | App side of P5-02 and the polish list: courier handoff leaves the lists, closing a point releases, factory reset wants an export, renew-now says the days, the board shows the open operation, renames and layout fixes, the driver column, the wizard's done screen | P5-02 | Opus |
| P5-04 | Hub robustness: a blind radio reopens itself, an interrupted transmission closes on shutdown, refused entries stop being re-offered, per-device request limits, the events `reset` tested, one clock service, `CMD_REMOVE_CONTACT`, adverts refresh the contacts, the internet hub's own `clockTrust`, `presence` caching, `power.history` off the stream | P5-02 | default |
| P5-05 | Box agent and image follow-through: periodic reconcile of the uplink profile, the LED from the agent's fields, scan only while a client is on the setup AP, `agent.env`, first-boot units masked under the overlay, package pins, the leftovers of Pi OS removed — and the "after the real box" list kept apart | P5-02 | default |
| P5-06 | The GNSS fix read from the firmware: the companion command, its parser and fixture, `gnssFix` true/false, chrony's socket verified | P5-02 | default |
| P5-07 | e2e harness growth and CI speed: a board context, the two-hub failover scenario, the reload workarounds removed, image caching in CI, task branches run CI, `e2e/` linted, one browser install, the screenshot folder moved | P5-01, P5-03 | Opus |
| P5-08 | Danish review of every phase-4 string against the conventions, in one pass, with a table of what changed for the maintainer | P5-03 | Opus |
| P5-09 | Release candidate: the first `v*` tag, both images on GHCR with digests into `deploy/`, cosign signatures, the box's update bundle, `verify-image.txt` into the record, the deployment README on Debian 13 | P5-05, P5-11 | Opus |
| P5-10 | Keys and the verifier: previous keys accepted for seven days after rotation, re-enrolment of a kept id needs the voucher to name the device, the verifier counts entries of since-revoked devices, `bcentral signatures on|off`, the scoped-export note | P5-02 | default |
| P5-11 | Box updates: A/B root slots with the Pi 5's tryboot, the box lists the releases from GitHub itself, an admin picks one in the portal, the bundle's keyless cosign signature is checked against this repository's release workflow, written to the spare slot, kept only if it boots healthy; `/data` never touched | P5-05 | default |
| P5-12 | Backups to a USB stick in the box: weekly no matter what (also right after a long time off), hourly while the journal changes, many copies thinned by age, `age`-encrypted to the key on the admin card (the kit label split into a kit card and an admin card), mounted only while writing, complete enough that a spare box takes over from it with no uplink (same name, certificate, wifi, journal and devices; the hub identity rotated, the dead box revoked) | P5-05, P5-10 | default |
| P5-13 | The box's panel: the 5" e-paper display (2.9" as the fallback; status readable across the table, the wifi QR for 60 s on a button press, the last word before a battery power-off), the panel LED on GPIO13 next to the ACT LED, the presence button on J2, the UPS's power-loss pin as the power source | P5-05 | default |

### Second round — the review of phase 5a's own reports (planned 2026-12-09)

P5-00 … P5-13 ran on 2026-12-07 … 2026-12-09. Their 14 reports' *Follow-ups* and *Open
questions* are consolidated here; the assumptions are `docs/open-questions.md` §4, what was
left without a task is in `tasks/phase-5/FOLLOWUPS.md`. Same folder, same command
(`.\tasks\run-all.ps1 -Phase 5`): the tasks already on `main` are skipped.

| Task | Delivers | Depends on | Model |
|---|---|---|---|
| P5-14 | The ledger and the docs, second round: decisions rows from the reports, the statements they found wrong, `docs/manual-acceptance.md` with every pending check (a section for backups and the takeover, P5-05's real-box checks, the hardware's open points), §3's questions marked with how they ended | — | Opus |
| P5-15 | The association id travels with the pairing: a fresh box adopts the internet hub's id (never a box with a journal), instead of an id copied by hand into `hub.env` | — | default |
| P5-16 | The sync client, second round: a live client learns the internet hub at once after pairing, the CSP notice and the board's reload, a device's own edits stop toasting, refusals listed with their reasons, the enrol card says "new device", an old tab no longer blocks the database upgrade silently | P5-15 | default |
| P5-17 | Hub robustness, second round: the migration race at the first start, one undelivered rule for hub and app, `known` before the signature, patterns that .NET, ajv and Python read alike, the request limit and the invitation pause in the contract and the audit, both spellings of the GNSS fix line and the reason there is no fix | — | default |
| P5-18 | The box agent, second round: the firewall's uplink set held against the live set, `box-apt` closing port 80 however it ends, the LED at once, `chronyc` once, no test code in the image, the display turned 180° | P5-17 | default |
| P5-19 | Updates and backups, second round: audit rows for an update, refusal reasons as codes, a stick at SuperSpeed refused, a takeover staged so a power cut cannot leave it half done, the old box seen on the wifi | P5-18 | default |
| P5-20 | The portal follows: status rows for what the box reports, the UPS choice, the display's rotation, the takeover line and the stick on the wizard's first screen, tables that fit at 1280 px, the screenshots redone | P5-17, P5-18, P5-19 | Opus |
| P5-21 | Strings, second pass: plural forms in `t()`, the six unclear English strings, one name for each of the two cards, Danish for everything phase 5 added, the update reasons translated, the display in Danish or English | P5-16, P5-20 | Opus |
| P5-22 | CI and dependencies: one Node version, Dependabot on every pinned image, the image job checks its disk, a run-log push builds nothing and is still scanned | — | Opus |

### Third round — what the second round's reports left (planned 2026-12-09)

P5-14 … P5-22 ran on 2026-12-09, all green on GitHub. Their reports' follow-ups are three
tasks; the assumptions are rows 4.29–4.38 of `docs/open-questions.md`.

| Task | Delivers | Depends on | Model |
|---|---|---|---|
| P5-23 | The whole app under the hub's real Content-Security-Policy: no test bypasses the header, any refusal by the browser fails the run, every screen opened under it, inline styles gone, the setup portal's header, and one smoke spec in WebKit and Firefox | — | default |
| P5-24 | Defects from the second round: the update's audit row written once and complete (a test that failed on GitHub's runner), `box_update_failed`, one sign for clock offsets, `syncing` under the lock, refused entries not offered again and kept across a reload, the old box recognised by its BSSID, `provision.sh`'s port 80 through `box-apt` | — | default |
| P5-25 | Leftovers: the wizard shows the TXT record, the takeover step's header, the Hubs table at 1280 px, `previousBoxName`, every count with two forms, the screenshots redone in full, tags on the digest pins, the list of routes that answer without a session held against the contract | P5-23, P5-24 | Opus |

### Fourth round — what the third round's reports left (planned 2026-12-10)

P5-23 … P5-25 ran on 2026-12-09, each on its first attempt. Every push was green on GitHub
but the last one with code: the Hub workflow failed once on `main` with `database is locked`
in a push (P5-26). The assumptions are rows 4.39–4.42 of `docs/open-questions.md`.

| Task | Delivers | Depends on | Model |
|---|---|---|---|
| P5-26 | Writers take their turn: one first-come-first-served gate for the write transactions of a hub process, so a writer that never pauses cannot keep a push out (the test that failed on `main`); a store that stays busy answers `503 store_unavailable`, not 500 | — | default |
| P5-27 | More than one open operation: one rule for which is "the" open one (open the longest; the same in the app and the hub from one list of cases), every open operation listed as open, a warning line while there are two, a second key in every sort | — | default |
| P5-28 | Leftovers: a refusal without an id names the object, the refused list names the hub, "Try again" on every row, the named takeover only when the name differs, a version tag for Pebble, step 1c's wait, the wizard's stick step with no agent, the manual list held against the reports | P5-26, P5-27 | Opus |

### Fifth round — what the fourth round's reports left (planned 2026-12-10)

P5-26 … P5-28 ran on 2026-12-10, each on its first attempt. The App workflow was red on all
three pushes for one unformatted test file (fixed by hand; `tasks/RUNBOOK.md` and
`run-all.ps1` changed so that it does not come back). The assumptions are rows 4.43–4.49 of
`docs/open-questions.md`.

| Task | Delivers | Depends on | Model |
|---|---|---|---|
| P5-29 | A page that is hidden sends what it holds at once, so a Close just before the lid shuts reaches the hub; a heartbeat when a stream opens and then every 15 s whatever else is sent, so the board has the hub's clock at once; "open for" from the reopening; the board in a second tab | — | default |
| P5-30 | A radio message taken from the companion is kept in order until the journal has it, tried again at a fixed interval, counted in the radio state; the shutdown notice's mark and notes in one transaction | — | default |
| P5-31 | `@eslint/js` 10 and `prettier-plugin-svelte` 4 with what they change, TypeScript 7 held back with the reason, two more Dependabot groups, the captures the fourth round left, three unused strings, the manual list | P5-29, P5-30 | Opus |
| P5-32 | The Pi's built-in wifi as the staff AP when no adapter is in the AP port (added 2026-12-14: the adapters are backordered): one rule decided at boot, at most 8 clients, never AP and client at once, said on the status card and the display | — | default |
| P5-33 | The image holds its pins and its size (added 2026-12-18 after the first Release run failed in `verify-image.sh`): Docker's pins held through pi-gen's dist-upgrade, the root filesystem measured and brought back under half its slot | — | Opus |

### Sixth round — the first boot on real hardware (planned 2026-12-19)

`v0.0.0-test.2` was flashed on the Pi 5 on 2026-12-19 (box `test1`, the built-in wifi as the AP,
Ethernet as the uplink, the manual certificate provider through Simply). It reached operational
mode at `https://test1.box.bcentral.dk` after four faults no check had caught were fixed by hand
in `box/` (`tasks/phase-5/FOLLOWUPS.md`). The assumptions are rows 4.52–4.55 of
`docs/open-questions.md`.

| Task | Delivers | Depends on | Model |
|---|---|---|---|
| P5-34 | The box's own Docker setup tested before hardware: dockerd with the box's `daemon.json`, the baked hub archive loaded and verified, the box's compose project up with a `$` in `hub.env`, the udev rules evaluated against a wifi netdev; the image check independent of Docker's image store; the hub's stop grace period | — | default |
| P5-35 | The setup wizard finds its way back after its own Apply: the cause of "Ingen forbindelse til boksen", a wizard that opens the last step when the box was applied, the TXT record and the address to open next, e2e with the network gap | — | default |
| P5-36 | The 4.26" e-paper HAT (800 × 480) fitted on the box: a driver from Waveshare's reference code, `display.model: waveshare-4in26`, the five screens laid out for it, goldens | — | Opus |
| P5-37 | Leftovers: the two flaky tests, the handover's "open for", the fake hub's opening heartbeat, the boot noise, pi-gen's leftovers in the root, `box-add.sh --no-pairing`, the firmware settings' steps, the ledgers | P5-34, P5-35, P5-36 | Opus |
| P5-38 | The code-scanning findings (added 2026-12-20; 18 open CodeQL alerts read against the code): the hub's console log is one line per record with control characters escaped, so nothing from a request, a peer or the radio can forge a line; one reader of Svelte sources replaces seven regex copies in the app's tests; the alerts that are not faults written down with their reasons | — | default |

## Phase 5b — more than one association (after the hardware acceptance and the next drill)

Accounts and data separation on the internet hub; a second box at one table (the single-writer
rule becomes "the hub that owns the radio"); Discord as the first internet-side bridge; a remote
radio relay for the laptop at home; the "prepare radio" page in meshguide. Written as tasks
after the manual acceptance of phase 4 and the drill that follows it.

## Not planned

A custom field app, a situation board, maps, action cards, resource tracking. See the scope
rule in `README.md`.
