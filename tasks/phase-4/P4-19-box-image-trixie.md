# P4-19 — The box image on Raspberry Pi OS Trixie (kernel 6.18), AWUS036ACS supported

**Depends on:** P4-09, P4-11.

## Goal

The box image is built on the current Raspberry Pi OS (Debian 13 "trixie", kernel 6.18 LTS —
the Lite image released 2026-10-06) instead of Bookworm/6.12, so the in-tree `rtw88_8821au`
driver (kernel 6.13+, good from 6.14) makes the ALFA **AWUS036ACS** (Realtek RTL8811AU, one
RP-SMA, USB 2.0) a supported AP and uplink adapter beside the AWUS036ACHM — the hardware
ordered 2026-12-05 is 2× ACS.

## Read first

`tasks/phase-4/reports/P4-08.md` (every decision about pi-gen, the overlay root, the
partition layout and `config.txt` — this task changes the base, not the design), `P4-09.md`,
`P4-11.md` (`lego` in the image), `docs/box-hardware.md`, `tasks/CONVENTIONS.md` (Box).

## Scope

In — `box/`:
- `box/build.sh`: pi-gen's **trixie** branch (`arm64`), pinned to a commit named in a comment
  with its date, as P4-08 pinned `bookworm-arm64`; the build container and the stage list
  updated to what that branch expects; `box/build.md` says what changed.
- Everything P4-08 derived from Bookworm re-derived for Trixie and recorded in the report:
  the overlay-root mechanism (`raspi-config nonint do_overlayfs` on trixie — read that
  branch's script, do not assume Bookworm's command-line words), `overlayroot`,
  `firmware-misc-nonfree` and the `mt7610u`/`rtw88` firmware packages, `network-manager`,
  `hostapd`, `dnsmasq`, `nftables`, `caddy`, `chrony`, `lego`, Docker's trixie repository,
  `ModemManager`'s ignore rule, the `gpio-keys` power-button event, `logind.conf`.
- **Adapters**: udev names `wlan-ap` / `wlan-up` by USB port path as before (the rule does not
  care which chipset is in the port); `hostapd.conf` rendered by the agent works for both
  `mt76x0u` and `rtw88_8821au` on 5 GHz channel 36 at 20 MHz WPA2 (no 80 MHz, no driver-
  specific options; `ieee80211ac=1` only if both drivers accept it — test with `hostapd -t`
  against both in CI; if any option differs per driver the agent reads the driver name from
  `/sys/class/net/<if>/device/driver` and renders deterministically per driver, tested);
  `box/check.sh` lists the two supported adapters with their USB ids (`0bda:0811` RTL8811AU,
  `0e8d:7610` MT7610U) and the agent's `status.json` reports the driver per interface.
- `docs/box-hardware.md`: AWUS036ACS as the primary adapter (2× ordered), AWUS036ACHM as the
  equal alternative, the chipset check at delivery (`lsusb`), the kernel requirement;
  `docs/architecture-v2.md`'s OS line; `docs/decisions.md` row.
- `box/check.sh` green on the new base; the release workflow builds the Trixie image on a
  manual dispatch; image size and build time in the report.

Out: any change to the agent's behaviour beyond the driver name; the hub.

## Acceptance

- `box/check.sh` passes in CI; the release workflow produces a Trixie-based `.img.xz`
  (`/etc/os-release` says trixie, `uname -r` 6.18.x — both checked by a script that mounts
  the image in CI and recorded in the report).
- Manual (real Pi 5, 2× AWUS036ACS, the T096): P4-08's manual list again on the new image —
  `BCentral-setup` appears on the ACS in the AP port, the other ACS joins the home WLAN as the
  uplink, `/dev/meshcore` is there and untouched by ModemManager, the overlay root is
  read-only, the presence button works; `dmesg` shows `rtw88_8821au` and no out-of-tree
  module.

## Verify

```
box/check.sh
```
