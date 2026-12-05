# P4-08 — The box image: a flashable Raspberry Pi 5 image with the hub preinstalled

**Depends on:** P4-03.

## Goal

`bcentral-box-<version>.img.xz`, built by CI, written with Raspberry Pi Imager onto the Pi 5
that becomes the box. It boots into setup mode by itself: a setup wifi, a portal address,
the hub running, nothing to install by hand.

## Read first

`docs/box-hardware.md` (the exact parts and the settings that follow — udev naming by
USB port path, onboard wifi disabled, `usb_max_current_enable`, AP on 5 GHz non-DFS, the
companion as `/dev/meshcore`), `docs/architecture-v2.md` ("The box, as a system"), `tasks/CONVENTIONS.md` (Box),
`contract/sync-protocol.md` ("Box lifecycle"), `tasks/phase-4/reports/P4-03.md`
(the hub image and its environment).

## Scope

In — `box/`:
- **Image build** with pi-gen (`box/pi-gen/`: a custom stage on top of `stage2` of Pi OS Lite
  Bookworm arm64, Pi 5 target), built in GitHub Actions on amd64 with the documented
  qemu/binfmt setup, producing `.img.xz` + `.sha256` as a release artifact on tags. A
  `box/build.md` that says how to build locally.
- **Partitions**: boot, root (read-only overlay — `raspi-config nonint do_overlayfs` applied
  at build, with a documented way to disable it for maintenance), and a `data` ext4
  partition mounted at `/data` that grows to the card on first boot (the only writable
  partition; Docker's data root, the hub's `/data`, logs with a size cap, `box.env`).
- **Preinstalled**: Docker Engine + compose plugin, the hub image for arm64 pulled into the
  image at build (so first boot needs no internet), `hostapd`, `dnsmasq`, `nftables`,
  `caddy`, `chrony`, `network-manager`, `lego` (P4-11), `shellcheck`-clean scripts.
- **Hardware wiring** from `docs/box-hardware.md`: `config.txt` entries, udev rules for
  `wlan-ap` / `wlan-up` (by USB port path, the paths documented and labelled) and
  `/dev/meshcore`, NVMe root/data layout, watchdog.
- **Hardware specifics the image must get right** (each one a line in `box/check.sh` where
  it can be checked without a Pi, and a line in the manual acceptance where it cannot):
  - *NVMe boot*: the image is written to the NVMe (Raspberry Pi Imager through a USB–M.2
    adapter, or `dd` from a booted SD); `config.txt` has `dtparam=pciex1` (Gen 2 default;
    `pciex1_gen=3` documented as optional); the Pi 5 EEPROM's default `BOOT_ORDER` already
    tries NVMe after SD — `box/build.md` says how to check and set it with
    `rpi-eeprom-config`, and sets `POWER_OFF_ON_HALT=1` so the UPS can cut power after a
    clean halt.
  - *Overlay root on NVMe*: `raspi-config nonint do_overlayfs` must be applied against the
    NVMe root, with `/data` as the third partition; verify the resulting `cmdline.txt`.
  - *Wifi adapters*: packages `firmware-misc-nonfree` (the `mt7610u.bin` blob), `hostapd`,
    `iw`; regulatory domain `DK` set at boot (`cfg80211.ieee80211_regdom=DK` on the kernel
    command line and `country_code=DK` in `hostapd.conf`); `wlan-ap` marked **unmanaged** in
    NetworkManager (`/etc/NetworkManager/conf.d/`) so hostapd owns it, `wlan-up` managed;
    `rfkill` unblocked; the setup AP on 2.4 GHz channel 6 (works with every client), the
    operational AP on 5 GHz channel 36, 20 MHz, WPA2-PSK, `ieee80211d=1`.
  - *udev*: `wlan-ap` / `wlan-up` by the **USB port path** of the two blue ports (paths
    discovered on the real Pi 5 and written into `box/udev/70-bcentral-wifi.rules` with a
    comment naming the physical port); `/dev/meshcore` by the T096's USB vendor/product ids
    (no serial match — any T096 works), plus `ENV{ID_MM_DEVICE_IGNORE}="1"` so **ModemManager
    never probes the companion's serial port** (it would otherwise send AT commands into
    MeshCore); the hub container gets the device by that stable name.
  - *Network isolation* (`docs/security.md`): `ap_isolate=1` in hostapd; `nftables` on
    `wlan-ap` allows only DHCP, DNS and the hub's ports inbound, forwards from the AP network
    only to the uplink's default route and **never to RFC1918 ranges behind the uplink**;
    on every uplink interface (`wlan-up`, `eth0` when it is the uplink, `usb0`, `wwan0`) the
    input policy is drop with nothing but established traffic allowed back (an uplink is a
    hostile network: a neighbour's WLAN, a phone); the box's **own** outbound traffic is
    limited to 53, 123 and 443 (plus 80 for the OS package mirrors named in the rule file),
    so a compromised container or agent cannot open arbitrary connections; `docker0` gets no
    forward to RFC1918 either; everything else dropped and counted; SSH closed unless the
    portal opened it.
  - *dnsmasq*: `stop-dns-rebind` with `rebind-domain-ok=/<box domain>/`, so the local answer
    for the box's own name (a private address) is not refused as a rebind; **captive-portal
    probes** (`captive.apple.com`, `connectivitycheck.gstatic.com`, `www.msftconnecttest.com`,
    `nmcheck.gnome.org`, `detectportal.firefox.com` — the exact list and the body each OS
    expects in `box/captive/README.md`) are answered with the box's address **only while the
    uplink is down**, with Caddy returning the expected bodies, so phones and iPads stay on
    the staff wifi during an outage instead of dropping it for "no internet"; with the uplink
    up they are forwarded untouched. Nothing else is ever answered locally.
  - *Onboard radios off*: `dtoverlay=disable-wifi`, `dtoverlay=disable-bt`.
  - *USB current*: `usb_max_current_enable=1`.
  - *RTC*: `dtparam=rtc_bbat_vchg=3000000` so the ML2020 on J5 trickle-charges; `chrony`
    configured with the RTC as last resort and the GNSS refclock socket prepared for P4-15.
  - *UPS HAT*: I2C enabled (`dtparam=i2c_arm=on`); the DFRobot HAT's fuel gauge read by the
    agent (P4-09) for `status.json` and a **clean shutdown at a configurable charge level**;
    the HAT's power-off behaviour verified against `POWER_OFF_ON_HALT`.
  - *Cooling*: the active cooler needs no config; the agent reports SoC temperature.
  - *No AP adapter at boot* (unplugged, failed): setup/portal falls back to the Ethernet port
    with a link-local address and the LED error pattern, so a box is never unreachable.
- **Services** (systemd units in `box/systemd/`): `box-agent` (P4-09, here a stub that
  writes `/data/status.json`), `box-hostapd` (setup SSID `BCentral-setup` until configured,
  then the staff SSID), `dnsmasq` with the local name answer, `nftables` NAT rules selecting
  the uplink interface, `caddy` with a setup-mode config (HTTP on 192.168.4.1 reverse
  proxy to the hub) and an operational config (HTTPS with the cert from `/data/cert`),
  `docker compose` for the hub with `BCENTRAL_ROLE=box`, the hardware watchdog
  (`/dev/watchdog` via systemd `RuntimeWatchdogSec`), and a `box-led` unit driving the
  Pi 5's activity LED pattern (setup: slow blink; operational: steady; cert < 14 days:
  double blink; no uplink: off, documented).
- **First boot**: hostname `bcentral-box` (the association's `<short>` becomes the hostname
  after setup), unique machine id, SSH off by default (below), `/data/box.env` created with
  the setup passphrase from the kit label (a fixed, documented setup passphrase: acceptable
  **only together with the presence rule** — setup mode offers nothing but the portal, the
  portal sets the real secrets, and nobody gets past the wizard's first screen without
  touching the box).
- **Physical presence**: the Pi 5's onboard power button (or an external momentary button on
  its J2 header, the same signal) is the "I am holding this box" proof. `logind.conf` gets
  `HandlePowerKey=ignore`; a `box-presence` unit reads the `gpio-keys` KEY_POWER event from
  `/dev/input` and writes the unix time to `/data/presence`; the hub treats the window as
  open for 10 minutes after it (P4-01: setup login and factory reset are 403
  `presence_required` outside it); the LED fast-blinks while the window is open. Verify on
  the real Pi what a second press and a long press do (firmware power-off behaviour) and
  write it into the wizard's text ("one short press"). The enclosure needs the hole or the
  external button — noted in `docs/box-hardware.md`.
- **SSH**: `sshd` installed, disabled; when the portal turns it on it binds to `wlan-ap` and
  `eth0` only (never an uplink interface), `PasswordAuthentication no`, `PermitRootLogin no`,
  `AuthorizedKeysFile /data/ssh/authorized_keys` (the admin pastes a public key in the
  portal); no `pi` user; the `box` user has no password and `sudo` through that key only.
- **Container hardening** (`box/compose/docker-compose.yml`): the hub runs `read_only: true`
  with a `tmpfs` for `/tmp`, `cap_drop: [ALL]`, `security_opt: [no-new-privileges:true]`,
  non-root `user`, `/data/hub` as its only writable mount, `/dev/meshcore` passed through
  with `group_add: dialout`, no docker socket, `restart: unless-stopped`, json-file logs with
  `max-size`; the image is referenced **by digest** (the one baked into the box image) — the
  box never pulls `latest`, and a hub update arrives only as a new box image or an explicit
  portal action with a digest (phase 5). `lego` is preinstalled for P4-11.
- **Factory reset**: a script that wipes `/data` and returns to setup mode; wired to a button
  on the portal later and to holding a GPIO pin at boot (documented, optional).
- **Checks without a Pi**: `shellcheck` on every script, `hostapd -t`, `dnsmasq --test`,
  `nft -c -f`, `caddy validate` for both configs, `docker compose config`, all in
  `box/check.sh` run by CI; the pi-gen build itself runs in the release workflow and on a
  manual dispatch.

Out: the agent's apply logic (P4-09); the portal UI (P4-10); certificates (P4-11).

## Acceptance

- `box/check.sh` passes in CI; the release workflow produces an `.img.xz` on a tag (run it
  once by manual dispatch and record the image size and build time in the report).
- Manual (reviewer, a real Pi 5 with the `docs/box-hardware.md` stack): flash the NVMe, boot
  with no SD card, `BCentral-setup` appears on the AP adapter (and `wlan-up` is the other
  one — swap the plugs and confirm the names follow the ports), `http://192.168.4.1` shows
  the hub's placeholder portal, `/healthz` is 200, `/dev/meshcore` exists and ModemManager
  has not touched it (`journalctl -u ModemManager`), the root is read-only (`touch /x`
  fails), `/data` is writable, a power cut during a write to `/data` does not brick it (the
  overlay root comes back; fsck on `data`), pulling the wall power keeps the box up on the
  UPS HAT and the agent logs the battery level.

## Verify

```
box/check.sh
```
