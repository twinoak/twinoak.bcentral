# box

The Raspberry Pi 5 in the kit, delivered as a flashable image (`bcentral-box-<version>.img.xz`,
P4-08): Raspberry Pi OS Lite (bookworm, arm64) with a read-only overlay root, a writable `data`
partition, the hardware watchdog, hostapd (the staff wifi), dnsmasq (DHCP, the local name, the
captive-portal probes while the uplink is down), nftables (the firewall and NAT to whichever
uplink is up), Caddy (plain HTTP in setup mode, TLS for the box name afterwards), Docker with the
hub image preloaded, the status LED, the presence button, and the scripts that hold it together.
The box agent that applies the portal's configuration is P4-09; certificates are P4-11.

See `docs/architecture-v2.md` ("The box, as a system"), `docs/box-hardware.md` (the parts and
the settings that follow from them), `docs/security.md` ("On the box"),
`contract/sync-protocol.md` ("Box lifecycle") and `tasks/CONVENTIONS.md` (Box).

## Layout

| Path | Holds |
| --- | --- |
| `build.sh`, `build.md`, `pi-gen/` | the image build: pi-gen (`bookworm-arm64`, pinned) in Docker, the custom stage, the post-run step that adds the `data` partition and compresses; how to build, flash, check the EEPROM and maintain a box |
| `check.sh`, `check/` | every check that runs without a Pi (shellcheck, `hostapd`, `dnsmasq --test`, `nft -c`, `caddy validate`, `docker compose config`, `chronyd -p`, `systemd-analyze verify`, the Python unit tests, and one line per hardware setting); `check/Dockerfile` is the pinned toolchain it runs in |
| `provision.sh`, `packages.txt` | the one idempotent script that turns a Pi OS Lite root into the box — run by the pi-gen stage, or by hand on a live Pi |
| `boot/` | `bcentral.txt` (included from `config.txt`) and the kernel command-line additions |
| `udev/` | `wlan-ap` / `wlan-up` by USB port path, `/dev/meshcore` by USB vendor id, ModemManager told to leave the companion alone |
| `hostapd/` | the setup AP (`BCentral-setup`, 2.4 GHz channel 6) and the operational AP as a complete sample (5 GHz channel 36, 20 MHz) that P4-09 renders |
| `dnsmasq/` | DHCP on the AP network, local name answers from `/run/bcentral/hosts.d`, rebind protection, upstream only while the uplink is up |
| `captive/` | the connectivity-probe hosts answered locally while the uplink is down, and the body each OS expects |
| `nftables/` | the whole firewall as one `inet` table (AP in, uplinks hostile, the box's own outbound limited, no forwarding into private ranges) |
| `caddy/` | `Caddyfile.setup` (HTTP, any host, proxy to the hub), `Caddyfile.operational` (HTTPS for the box name with the certificate under `/data/cert`), the shared captive-probe sites |
| `compose/` | the hub container, hardened (read-only, no capabilities, non-root, `/data/hub` its only writable mount, the companion device by its stable name), the image never pulled |
| `systemd/` | the units and drop-ins: first boot, data, hub image, hub, hostapd, uplink, LED, presence, the stub agent, the Docker forward hook, watchdog, journald, logind |
| `networkmanager/` | `wlan-ap` unmanaged, the uplink dispatcher (DNS upstream, captive answers), the Ethernet profile with link-local fallback |
| `agent/` | `box-agent-stub` (writes `status.json`, replaced by P4-09) and `box-presence` (the power button) in Python, with unit tests |
| `bin/` | the scripts installed under `/usr/lib/bcentral/`: `box-firstboot`, `box-data`, `box-hub-image`, `box-hub`, `box-hostapd`, `box-fallback`, `box-uplink`, `box-caddy-config`, `box-led`, `box-ssh`, `box-overlay`, `box-eeprom`, `box-factory-reset`, `box-docker-forward` |
| `ssh/`, `sudoers/`, `sysctl/`, `tmpfiles/`, `docker/`, `chrony/`, `resolv.conf`, `fstab` | the rest of the configuration, one file per target |

## What a box does on its own

**First boot** (`box-firstboot`, `box-data`, `box-hub-image`, `box-hub`): grows the `data`
partition to the disk, pins the machine id, creates `/data/box.env` with the setup passphrase from
the kit label, loads the hub image from the archive baked into the root (no internet needed),
hashes the setup passphrase for the hub and starts it in setup mode. `box-hostapd` brings up
`BCentral-setup` on `wlan-ap`; dnsmasq hands out `192.168.4.0/24`; Caddy proxies
`http://192.168.4.1` to the hub. Everything else is the portal's (P4-10) through the agent (P4-09).

**No AP adapter**: when `wlan-ap` has not appeared within 30 s, `box-fallback` opens the portal on
the Ethernet port (link-local address, `http://169.254.x.y`) and the LED shows the error pattern.

**The LED** (`box-led`, the Pi 5's `ACT` LED), in priority order: presence window open → fast
blink; error (no AP adapter) → three fast blinks then a pause; setup mode → slow blink;
operational with the certificate under 14 days → double blink; operational with the uplink down →
off; operational → steady on.

**Presence** (`box-presence`): a short press on the Pi 5's power button (or the J2 button) writes
the time to `/data/presence`; the agent mirrors it into `status.json` as a 10-minute window; the
hub accepts setup login and factory reset only inside it. logind ignores the key.

**Read-only root**: `overlayroot=tmpfs:recurse=0` on the kernel command line — the same mechanism
`raspi-config nonint do_overlayfs` uses on bookworm — so `/` is a tmpfs overlay on the read-only
root partition while `/data` and `/boot/firmware` mount normally. `box-overlay disable` turns it
off for maintenance (then `box-overlay enable`), `overlayroot-chroot` edits the lower root without
a reboot.

**SSH** is installed and off. `box-ssh enable` (the portal's toggle, P4-09/P4-10) needs a public
key in `/data/ssh/authorized_keys`, generates the host key under `/data/ssh/host`, and opens port 22
on `wlan-ap` only (`--eth0` adds the Ethernet port when it is not the uplink); never on an uplink.
No password works anywhere: the `box` user has none, `sudo` is by that key.

**Factory reset** (`box-factory-reset --yes`): stops the hub, wipes `/data`, reboots into setup
mode. Wired to the portal in P4-09 (the hub writes the flag, the agent runs this).
