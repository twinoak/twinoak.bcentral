# P4-09 — The box agent: apply what the portal saves

**Depends on:** P4-08.

## Goal

A host-side agent on the box turns the desired configuration (`/data/box.json`, written by
the hub from the portal) into reality — wifi, uplink, name, mode, peers, reboot, factory
reset — and reports the box's state back in `/data/status.json`. The hub container never
touches the host.

## Read first

`contract/sync-api.openapi.yaml` (`/box/*`), `contract/sync-protocol.md` ("Box lifecycle"),
`box/` from P4-08, `tasks/CONVENTIONS.md` (Box).

## Scope

In:
- `box/agent/box-agent` — Python 3 (stdlib only, no pip on the box) or bash; decide and
  report (lean Python: JSON, subprocess, inotify-less polling every 2 s is fine). Runs as
  root under systemd, reads `/data/box.json` and `/data/box.env`, applies idempotently:
  - wifi: regenerate `hostapd.conf` (SSID, WPA2 passphrase, country DK, 5 GHz if the Pi 5's
    radio allows with the chosen channel else 2.4), restart `hostapd` only if changed;
  - uplink: NetworkManager profiles for `wifi` (STA on the USB dongle — interface chosen by
    "the wifi interface that is not the AP"), `ethernet`, `tether` (usb0/rndis), `lte`
    (ModemManager with APN); exactly one active; `nftables` NAT rule set regenerated for the
    active one; `dnsmasq` upstream = the uplink's DNS when up, none when down;
  - name and mode: setup → operational when a certificate for `association.boxName` exists
    under `/data/cert` (P4-11's `lego` writes it); switches the Caddy config and the SSID; back to
    setup on factory reset;
  - peers and passwords: nothing to apply — pairing, peers and the password hashes live in
    the hub's own store (P4-01, P4-03); the agent never sees a password;
  - presence: the `box-presence` unit (P4-08) writes `/data/presence`; the agent mirrors it
    into `status.json` as `presence: {open, until}` so the wizard can poll it;
  - certificate: `lego` runs on the box (P4-11); the agent writes `DESEC_TOKEN` from
    `certificate.token` into `/data/box.env`, reports the `cert` block and reloads Caddy when
    `/data/cert` changes;
  - `reboot` and `factory-reset` requests (flag files written by the hub) honoured;
  - UPS: read the DFRobot HAT's fuel gauge over I2C (chip and registers from its datasheet,
    named in the report); `power: {source: mains|battery, percent, voltage, minutesLeft?}` in
    `status.json`; at the configured low level (default 10 %) write a journal-visible warning
    through the hub (`POST /box/events`, or a note if the contract has nothing better —
    decide and report) and run a clean `systemctl poweroff`;
  - `/data/status.json` every 10 s, with every field timestamped: mode; `interfaces[]` {name,
    role, mac, ipv4, state}; `ap` {ssid, channel, band, clients[] {mac, ip, hostname?, signal,
    since} from `hostapd_cli all_sta` + the dnsmasq lease file}; `uplink` {kind, interface,
    up, ssid?, signal?, gateway, dns[], publicIp?, since}; `power` (above, plus a 24 h ring
    buffer file at `/data/power.log`); `time` {source, stratum, offsetMs, gnssFix} (P4-15);
    `storage` {dataUsed, dataFree, nvmeTempC, smartHealthy, lastBackupAt, lastBackupBytes};
    `system` {imageVersion, hubVersion, uptime, socTempC, throttled, load, memFree,
    overlayRoot, watchdog}; `radio` {devicePresent}; `cert` {name, issuer, notAfter,
    daysLeft, lastRenewalAt, lastRenewalResult}. Each block is omitted, not faked, when
    the hardware is not fitted. Hub-side facts (companion state, peers, queue) are the
    hub's own and are merged into `GET /box/status` by the hub.
- Hub side (`BCentral.Hub/Box`): `GET /box/status` reads `status.json`; `GET/PUT /box/config`
  read/write `box.json` with validation against the contract's schema; `POST /box/apply`
  touches `/data/apply.flag` and waits up to 30 s for the agent's per-item result file;
  `POST /box/reboot`, `POST /box/factory-reset` (typed confirmation **and** the presence
  window, else 403 `presence_required`). All 501 on a non-box
  hub; all require the staff cookie; in setup mode they are the only routes besides auth.
- **The agent is the trust boundary.** It runs as root and renders user-typed strings into
  root-owned config files, so it validates every field of `box.json` against the contract's
  patterns itself (the hub validated too; the agent does not trust the container), rejects
  the whole file on the first failing field with a per-item result the portal shows, calls
  every program with an argument list (`subprocess.run([...])`, never `shell=True`, never a
  command built from strings), writes each config file whole to a temporary file and renames
  it into place, and escapes nothing by hand — a value that would need escaping fails
  validation.
- Tests: the agent's config renderers are pure functions with golden files (`hostapd.conf`,
  `nftables.conf`, dnsmasq snippet, NM profile) checked by `box/check.sh`, **including
  hostile inputs** (an SSID with a newline, with `#`, with `"`, of 33 bytes; a passphrase of
  7 and of 64 characters; a `boxName` with a dot or an uppercase letter; an `apn` with a
  space; a `url` with `http://`) — each rejected, nothing rendered; the hub's box routes with
  a fake `/data` directory, including `presence_required`.

Out: the portal UI (P4-10); fetching certificates (P4-11).

## Acceptance

- Golden-file tests pass; `box/check.sh` passes; hub tests green.
- Manual (real Pi): `PUT /box/config` with a staff SSID + wifi uplink to the home WLAN →
  `apply` → the box's SSID changes, the uplink comes up, a laptop on the box wifi reaches
  the internet, `status.json` shows it all; unplug the dongle → status shows uplink down,
  dnsmasq keeps answering the local name.

## Verify

```
box/check.sh
cd hub && dotnet test
```
