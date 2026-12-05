# P4-10 — The box portal: first-boot setup and Settings → Box

**Depends on:** P4-06, P4-09.

## Goal

A non-developer takes a freshly flashed box from the kit to operational in ten minutes on
an iPad: join `BCentral-setup`, open `http://192.168.4.1`, walk through five steps. Later,
the same screens live under Settings → Box for changes.

## Read first

`contract/sync-api.openapi.yaml` (`/box/*`), `contract/sync-protocol.md` ("Box lifecycle"),
`docs/design.md`, `tasks/phase-4/reports/P4-06.md` (setup-mode awareness), `P4-09.md`.

## Scope

In — in the app, same design system, Danish first:
- **Setup wizard** (served in setup mode, the only screens besides login): 
  1. Welcome: what this box is; "press the button on the box" (polls `/box/status` until
     `presence.open`), then the kit label's setup password → `/auth/login`.
  2. Association: name and box name (`<short>.box.bcentral.dk` — the domain comes from the internet hub's configuration, availability checked against
     the internet hub when an uplink exists, else accepted provisionally and marked).
  3. Staff wifi: SSID (default `BCentral-<association>`), passphrase (generated, shown once,
     "print this" button producing the kit label page).
  4. Uplink: none / wifi (scan via an agent-provided list in `status.json`, pick, passphrase)
     / Ethernet / phone tethering / LTE (APN); live result from `status.json` after apply.
  5. Passwords — **staff** (use) and **admin** (this portal), both generated and shown once,
     on the label — then internet-hub pairing (type the pairing code that `box-add.sh`
     printed, or skip) and the certificate (the box's own DNS token from `box-add.sh`, or
     `manual` — P4-11).
  Apply → progress per item from `/box/apply` → "Switching to operational mode: reconnect to
  wifi *X* and open `https://<name>`" — with the certificate step's state (issued / waiting
  for uplink) made explicit, and what to do if it does not arrive (P4-11's rules).
- **Devices** (admin): the enrolled devices with name, who vouched for them, which hub,
  last seen, sessions; revoke per device; "change staff password" / "change admin password"
  (generated, shown once, logs that role out). Enrolling is normally not done here — any staff device
  vouches with a code (P4-06); the setup wizard enrols the device it runs on as the first.
  One exception, so there is never a dead end when every enrolled device is gone: with the
  **admin password**, the portal's login card offers "Enrol this device" — the same
  bootstrap the wizard uses — recorded in the audit as enrolled by admin.
- **Settings → Box** (operational mode, admin): the same sections as cards with current
  values from `/box/status`, Apply per card, plus: certificate (days left, "renew now"), peers
  (last sync, sync now), SSH toggle with an authorised-key field (a pasted public key, P4-08), reboot, factory reset
  (typed confirmation **and** the button press — P4-01's presence rule), image and
  hub versions, "download box status" (JSON) for support.
- **Box status page** (*Boksens tilstand*), the first entry under Settings → Box and reachable
  from the uplink chip: everything the agent knows, grouped, live over the SSE `box` event,
  each value with its unit and its time of measurement:
  - *Network*: every interface with name, role (AP / uplink / Ethernet), MAC, IPv4, state;
    the AP's SSID, channel, band and the **client list** (hostname if known, IP, MAC, signal
    dBm, connected since); the uplink's kind, SSID/APN, signal, gateway, DNS, public IP when
    known, and a "test internet" button (reaches the internet hub's `/healthz`).
  - *Power*: source (mains / battery), battery percent and voltage, estimated minutes left,
    the shutdown threshold, input current if the HAT reports it; a small 24-hour sparkline
    from the agent's ring buffer.
  - *Time*: chrony source (GNSS / NTP / RTC), stratum, offset, GNSS fix (P4-15), the companion
    clock offset.
  - *Storage*: `/data` used/free, NVMe temperature and SMART health (`smartctl -H` / `nvme
    smart-log` via the agent), last backup time and size.
  - *System*: image version, hub version, uptime, SoC temperature, throttling flags
    (`vcgencmd get_throttled`), load, memory, watchdog state, overlay root on/off.
  - *Radio*: companion present (`/dev/meshcore`), board and firmware, its public key, state
    (connected / blind), last heard, contacts known/registered/max, queue phase.
  - *Certificate*: name, issuer, days left, last renewal attempt and result.
  - *Peers*: each with last sync time and outcome.
  "Download status" gives the raw JSON; "Copy" on any block copies it as text for a support
  message.
- **Status chips**: on a box, the status cluster gets an "Uplink" chip (ok/warn/off) and the
  cert warning folds into the clock-like pattern (warn < 14 days, danger expired/absent).
- **Kit label page**: printable A6 with SSID, passphrase, box URL, setup password, "box must
  be online within 60 days" — from the design's print styles.
- i18n complete; the Danish strings reviewed by the reviewer as in P1-09 (table in the report).
- Tests: wizard state machine with a mocked `/box/*`; apply progress rendering; the label page;
  the status page against a fixture `status.json` with every block populated and one with
  blocks missing (a box without UPS or GNSS shows "not fitted", never an error).

Out: the internet hub's pairing UI (P4-11 issues pairing codes by CLI for now).

## Acceptance

- Against the hub in box role with a fake `/data` and the agent stubbed: the wizard
  completes, `box.json` holds what was typed, `apply` results render, the label prints.
- Manual (real box, iPad): the ten-minute path above, timed and recorded in the report.
- `npm run check`, `lint`, `test`, `build` green; screenshots of the wizard steps added.

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run build && npm run screenshots
```
