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

## How it fits together

```mermaid
flowchart LR
    subgraph field["In the field"]
        R1["Field radios<br/>(MeshCore, per street)"]
        R2["Residents' own<br/>MeshCore radios"]
    end

    subgraph table["At the staff table"]
        IPAD["iPad<br/>(Safari)"]
        LAPTOP["Laptop<br/>(Windows / macOS)"]
        BOARD["Projector<br/>#/board"]
    end

    subgraph box["The box — Raspberry Pi 5 in the kit, on UPS + power bank"]
        AP["wlan-ap<br/>USB wifi adapter #1<br/>staff wifi, WPA2, 5 GHz<br/>client isolation"]
        CADDY["Caddy<br/>HTTPS for &lt;short&gt;.box.bcentral.dk"]
        HUB["Hub container<br/>journal of record · radio owner<br/>sync · live events (SSE)"]
        AGENT["Box agent<br/>wifi · uplink · cert · UPS · status"]
        UP["wlan-up<br/>USB wifi adapter #2<br/>client of any network"]
        T096["Heltec T096<br/>MeshCore companion on USB<br/>+ GNSS clock"]
    end

    subgraph uplink["Whatever uplink exists (optional)"]
        WLAN["A neighbour's / the clubhouse WLAN"]
        ETH["Ethernet · phone tethering · LTE"]
    end

    subgraph internet["The internet (when there is one)"]
        IHUB["Internet hub<br/>hub.bcentral.dk<br/>same container, no radio"]
        LE["Let's Encrypt<br/>+ deSEC DNS (box.bcentral.dk)"]
        HOME["Laptop taken home"]
    end

    IPAD -- "HTTPS" --> AP
    LAPTOP -- "HTTPS" --> AP
    BOARD -- "HTTPS" --> AP
    AP --> CADDY --> HUB
    HUB -- "USB serial" --> T096
    T096 -. "LoRa 869 MHz mesh" .- R1
    T096 -. "LoRa 869 MHz mesh" .- R2
    AGENT --- HUB
    HUB -- "NAT, internet only<br/>never the uplink's LAN" --> UP
    UP --- WLAN
    UP --- ETH
    WLAN --> IHUB
    ETH --> IHUB
    HUB -- "peer sync, box initiates" --> IHUB
    AGENT -- "DNS-01, renew" --> LE
    HOME -- "HTTPS, failover" --> IHUB
```

**Normal day:** nothing runs. **Power cut, internet still up:** the box runs on its UPS and
power bank, the staff join its wifi, and the journal mirrors to the internet hub every minute
through whatever uplink the agent has. **Mobile network gone:** the uplink drops, and nothing
at the table changes — the box *is* the network, the radio is in the box, every device keeps
sending and receiving through it. When an uplink returns, the box catches the internet hub up
by itself.

### Why a separate box, and why two wifi adapters

- **The radio has to be shared.** The staff is several people on a mix of iPads, Macs and
  Windows laptops. iPads cannot talk to a USB radio at all, and a radio on one laptop is a
  radio only that laptop can use. With the companion radio in the box, every browser at the
  table sends and receives through the hub, and the hub is the one writer of radio facts, so
  two operators' sends are ordered and never duplicated.
- **The network has to exist without anyone's router.** The box brings its own staff wifi
  (`wlan-ap`) and answers its own name locally, so the table works in a basement with nothing
  else powered. No client needs internet, an app store or a driver.
- **The AP radio is never the uplink.** A single wifi chip that is both access point and
  client has to follow the upstream network's channel, drops the staff wifi when the uplink
  roams, and mixes a trusted and an untrusted network on one interface. Two identical
  single-antenna USB adapters (ALFA AWUS036ACS, in-tree `rtw88_8821au`) give one radio per
  job, one driver, one spare in the kit, and fixed names by USB port: swap the plugs and the
  roles swap, deterministically. With no adapter in the AP port the Pi's built-in wifi is the
  staff AP (at most 8 devices), never the uplink; with one there it is kept quiet. Bluetooth is
  switched off.
- **An uplink is a hostile network.** `wlan-up` joins whatever is there — a neighbour's
  WLAN, a phone, LTE. The firewall lets the staff reach the internet through it and nothing
  else: no forwarding into that network's private ranges, no inbound connections, and the
  box's own traffic limited to DNS, NTP and HTTPS.
- **HTTPS under a real name, with no uplink.** Browsers give device keys, service workers and
  the clipboard only to a secure context. Each box has a real certificate for
  `<short>.box.bcentral.dk`, issued and renewed on the box itself (its private key never
  leaves it) whenever it has an uplink, and the box answers that name locally. The one rule
  this adds: the box must be online at least once every 60 days.
- **Power and time are the box's job too.** A UPS HAT bridges a power cut and shuts the box
  down cleanly; the companion's GNSS keeps the clock honest with no internet, so journal times
  are trustworthy at 03:00 in a blackout.

The internet hub is the same container on a small Linux VM: a peer the boxes sync to, a home
for the laptop taken home, and an off-site copy of the journal. It holds no radio, no DNS
credentials and no box's private key. Details: [docs/architecture-v2.md](docs/architecture-v2.md),
[docs/box-hardware.md](docs/box-hardware.md), [docs/security.md](docs/security.md).

## Who gets in

A browser at the table is an **enrolled device**: a key pair made in the browser (the private
key cannot be read, not even by the app), let in by a six-digit code that any colleague already
logged in can show — no admin needed, nothing installed. The staff password unlocks a device on
each hub once; the admin password runs the box's portal and is the way back in when every device
is gone. Settings → Hub has a read-only **Devices** line listing the association's devices (name,
this device, who let it in, revoked), which says "Read from the hub when it answers" until the
hub has answered. Setting up or wiping the box also needs a press on the box's own button. Every journal
line is signed by the device that wrote it, so an export can be checked afterwards with
`bcentral verify`. The full model is [docs/security.md](docs/security.md); what is attacked by
tests is [docs/threat-model.md](docs/threat-model.md).

## Decisions so far

- Licence: MIT; the enclosure designs in `hardware/` are CERN-OHL-P-2.0
- App: Vite + Svelte 5 + TypeScript PWA, offline-first, any browser (Chrome, Edge, Safari on
  iPad); since phase 4 the browser is a client of the box and touches no radio
- Hub: C# / ASP.NET Core on .NET 10 LTS, SQLite, one Docker image for the box and the internet
- Box: Raspberry Pi 5, Raspberry Pi OS Lite trixie (kernel 6.18), read-only root, flashable image
- Domain: `bcentral.dk` (DNS at Simply.com, `box.bcentral.dk` delegated to deSEC)
- Language: English throughout; the UI is translatable, Danish first
- Full log in [docs/decisions.md](docs/decisions.md); what the users still have to decide in
  [docs/open-questions.md](docs/open-questions.md)

## Status

- **Phases 0–3** — the browser app — are merged and were drilled once with the association
  (2026-11-22).
- **Phase 4** — the box — is built and tested end to end without hardware (P4-00 … P4-22):
  the hub with its radio logic and peer sync, the app as its client with device keys and
  vouching, the flashable box image and agent, the setup portal, certificates on the box, the
  internet hub's hardened deployment, the projector board, one operation at a time with radios
  assigned to points, GNSS time, signed journal entries, a threat model with an adversarial
  test suite, and the CI and secret hygiene for a public repository. The browser radio layer of
  phases 0–3 is retired to the branch `archive/browser-radio`.
- **Phase 5a** — the review of phase 4, plus box updates from GitHub releases, backups to a
  USB stick with a spare box taking over, and the panel display — has run (P5-00 … P5-13;
  the reports are in [tasks/phase-5/reports/](tasks/phase-5/reports/)), and so have the
  second round from its own review (P5-14 … P5-22) and a third round from that one's
  (P5-23 … P5-25: the e2e suite under the hub's real Content-Security-Policy, the defects the
  second round left, and the portal's and the documents' leftovers), and a fourth round
  (P5-26 … P5-28: the hub's writers take turns, more than one open operation, and the third
  round's leftovers), and a fifth round (P5-29 … P5-31: the last write before a page goes and
  the stream's heartbeat, radio messages kept until the journal has them, and two dependency
  majors with TypeScript 7 held back), and P5-32 and P5-33 (the Pi's built-in wifi as the
  access point while the adapters are backordered; the image's pins and size). On 2026-12-19 the
  release rehearsal's image booted on the real Pi 5 and reached operational mode after four
  fixes by hand, and the sixth round, written from what that first boot showed, has run
  (P5-34 … P5-37: the box's own Docker and udev rules tested before hardware, the setup wizard
  across its own wifi swap, the 4.26" e-paper panel that was fitted, and the leftovers — two
  flaky tests, a boot without failed units, `box-add.sh --no-pairing`).
  What is still open is in
  [docs/open-questions.md](docs/open-questions.md) §4 and
  [tasks/phase-5/FOLLOWUPS.md](tasks/phase-5/FOLLOWUPS.md).
- **Hardware**: the box's parts list and two enclosures, printed and Peli 1400, are in
  [hardware/enclosure/](hardware/enclosure/) — a first pass, to be fitted against the real
  parts.
- **Next:** deployment on real hardware — the release images, the deSEC delegation, the
  internet hub on a VM, the box flashed and walked through
  [docs/manual-acceptance.md](docs/manual-acceptance.md) with a real radio, an iPad and the
  sky. Phase 5b (more than one association, a second box, Discord, a radio relay) follows the
  next drill.

Start with [docs/architecture-v2.md](docs/architecture-v2.md), then [contract/](contract/), then
[spec/ROADMAP.md](spec/ROADMAP.md) and [tasks/](tasks/). The history of the idea is
[docs/brainstorm-2026-10-28.md](docs/brainstorm-2026-10-28.md).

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
| `box/` | the Raspberry Pi image and its agent: networking, TLS, power, time, provisioning |
| `contract/` | the data format and protocols both sides build against |
| `docs/` | architecture, hardware, security, threat model, decisions, open questions, manual acceptance |
| `hardware/` | the box's enclosures (printed, Peli 1400): parts lists with prices, STL/STEP/DXF, the CadQuery source — CERN-OHL-P-2.0 |
| `deploy/` | the internet hub's deployment, and the admin scripts for adding and removing boxes |
| `e2e/` | the end-to-end harness: a box hub, an internet hub, the fake companion, three laptops and the projector run the phase-4 walkthrough, the two-hub failover included (`npm run e2e` at the root), every page under the hub's real Content-Security-Policy; one smoke spec also runs in WebKit and Firefox (`npx playwright install webkit firefox` once) |
| `spec/` | roadmap and phase plans |
| `tasks/` | task files per phase, runbook, reports |
