# BCentral

**Be central. Beredskabscentral.**

BCentral is a communication desk with a journal for a local emergency preparedness group
(a Danish *grundejerforening*'s *beredskab*). It runs in any browser — a laptop, an iPad — needs
no internet to work, and talks to the field over [MeshCore](https://meshcore.co.uk/) LoRa radios
through a box in the kit that owns the radio.

The assumption it is built for: the power goes out, the mobile network follows within a few
hours, and the only thing left is the mesh. A small staff (*stab*) sits at one PC, people in
the field carry MeshCore radios, and every message in both directions is logged.

## What it is

- 1:1 messages from staff to field and back, with delivery receipts from the radio; what
  needs following up is a point in the journal
- "send to all" as a visible queue, one receipt per recipient
- a register of radios, people and streets
- an append-only journal that survives browser restarts and exports with one click
- a box in the kit (Raspberry Pi) that is the staff wifi, the journal of record and the owner
  of the radio, so laptops and iPads alike send and receive through it; the same hub
  software runs on the internet as a peer whenever there is an uplink

## What it is not

Not a situation board, not a map, not an action-card library, not a resource tracker. Those
live on a whiteboard and on paper, on purpose: they are the least fragile things in the room.
The rule for scope is simple — everything BCentral does must have a paper equivalent, because
in a total failure BCentral is replaced by people on bicycles carrying notes.

## Decisions so far

- Licence: MIT
- App: Vite + Svelte 5 + TypeScript PWA, offline-first, any browser (Chrome, Edge, Safari on iPad): since
  phase 4 the browser is a client of the box and touches no radio
- Hub: C#/ASP.NET Core, packaged in Docker
- Language: English throughout; the UI is translatable, Danish first
- Full log in [docs/decisions.md](docs/decisions.md); what the users still have to decide in [docs/open-questions.md](docs/open-questions.md)

## Status

Phases 0–3 are merged and drilled once with the association. Phase 4 is built and merged
(P4-00 … P4-22); its acceptance on the real box, domain and radio is pending, as the checklist in
[docs/manual-acceptance.md](docs/manual-acceptance.md). Phase 5a, the review of phase 4, is under
way ([spec/ROADMAP.md](spec/ROADMAP.md), [tasks/phase-5/](tasks/phase-5/)). Phase 4 is the box: a
Raspberry Pi in the kit that is the staff wifi, the journal of record and the owner of the
radio, so iPads and laptops alike send and receive through it — see
[docs/architecture-v2.md](docs/architecture-v2.md). The hub runs (P4-02 … P4-05) and the app
is its client (P4-06): login by device key and a code from a colleague, the journal synced both
ways with live updates, radio messages sent through the box, the cached journal when the box is
away. The box image (P4-08) and its agent (P4-09) exist, and the app is the box's portal too
(P4-10): the first-boot wizard in setup mode, Settings → Box and the box status page in
operational mode, the printable kit label. The box fetches its own certificate with `lego`
(P4-11: `box.bcentral.dk` delegated to deSEC, a token per box that may write one TXT record,
the private key never leaving the box), the internet hub has a documented, hardened deployment
with encrypted off-host backups (`deploy/`), and pairing carries the association's passwords to
both hubs. The box keeps the internet hub's journal complete by itself (P4-12): a sync round
every minute while its uplink is up, at once when the uplink comes up, nothing while it is down;
the "Last synced" chip says "Internet hub: 40 s ago" or "waiting for uplink". The board (P4-13)
is the projector in the staff room: `#/board` on any enrolled browser shows the open points, the
undelivered messages, the latest lines, the quiet radios and the radio and box state, live over
the box's event stream, large, with nothing to click. Since P4-14 one operation (*indsats*) is
open per hub at a time, radios are assigned to the points inside it and every message is tagged
with its point by a rule that never guesses: an incoming radio message with its sender's current
assignments, an outgoing one with the point the operator stood in; a point is a filter over the
journal, and the board shows who is on each point. P4-18 closed the portal's loose ends: the
wizard shows that the box's button was pressed before anyone types a password, enrols nobody
(the first device comes in on `https://<name>` with the admin password), the certificate card
has "Renew now", a pairing code minted for another box name is refused by name, and the box
agent reports the networks it sees and 24 hours of its battery. The box image is built on
Raspberry Pi OS trixie with kernel 6.18 (P4-19), so the ALFA AWUS036ACS (in-tree `rtw88_8821au`)
is a supported adapter beside the AWUS036ACHM; every built image is mounted and checked in CI. The
browser radio layer of phases 0–3 is retired to the branch `archive/browser-radio`.
Start with [docs/brainstorm-2026-10-28.md](docs/brainstorm-2026-10-28.md), then [contract/](contract/),
then [spec/ROADMAP.md](spec/ROADMAP.md) and [tasks/](tasks/).

## Working on this repository

The repository is public, and nothing in it is a credential ([SECURITY.md](SECURITY.md)). Two
git hooks keep it so on every clone, and a fresh clone turns them on once:

```
winget install Gitleaks.Gitleaks        # or: brew install gitleaks / apt install gitleaks
git config core.hooksPath .githooks
```

`.githooks/pre-commit` runs [gitleaks](https://github.com/gitleaks/gitleaks) over what you stage
and refuses the commit on a finding; `.githooks/pre-push` scans every commit about to leave the
machine, `--no-verify` commits included. Both refuse to run without gitleaks installed, so a
missing tool is a refused commit, never a skipped scan. What they refuse is anything that looks
like a secret — a token, a key, a password, a private key — unless it says `not-real`
(`test-desec-token-not-real-0001`): that is the one allowance in `.gitleaks.toml`, with no path
exceptions, so a fixture that merely looks random is refused too, and a refused commit is a bug
in the fixture, not in the hook (`tasks/CONVENTIONS.md`, "Secrets"). CI runs the same scanner
over the whole history, tests the hooks themselves on every push (`.github/scripts/test-hooks.sh`),
and `hub/BCentral.Hub.Tests/FixtureSecretsTests.cs` reads every token, key and secret in the
fixture folders. Never bypass the hook; if a real credential lands anyway, rotate it first.

## Layout

| Folder | Holds |
| --- | --- |
| `app/` | the staff's browser app (offline-first PWA) |
| `hub/` | the hub: journal of record, radio owner, peer sync — one container for the box and the internet |
| `box/` | the Raspberry Pi image: networking, TLS, provisioning (phase 4) |
| `contract/` | the data format and protocols both sides build against |
| `docs/` | brainstorms, spec, decisions |
| `deploy/` | how to run a hub |
| `e2e/` | the end-to-end harness: a box hub, an internet hub, the fake companion, three laptops and the projector run the phase-4 walkthrough, the two-hub failover included (`npm run e2e` at the root) |
| `spec/` | roadmap and phase plans |
| `tasks/` | task files per phase, runbook, reports |
