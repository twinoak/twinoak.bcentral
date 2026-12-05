# Building, flashing and maintaining the box image

The image is `bcentral-box-<version>.img.xz` plus its `.sha256`: Raspberry Pi OS Lite (bookworm,
arm64) with the box's stage on top (`box/pi-gen/`), built by pi-gen inside Docker. CI builds it on
every `v*` tag and on a manual dispatch of the *Box* workflow; this page is how to build it on a
workstation, how to write it to the NVMe, what the Pi 5's EEPROM must say, and how to get into a
running box for maintenance.

## Build locally

Needs: Docker (Linux, or Docker Desktop on Windows or macOS), `git`, GNU `tar`, about 12 GB of
free disk and an hour. Nothing else: pi-gen runs in its own privileged container with
`qemu-user-static` inside it, so the host needs no qemu or binfmt setup, and nothing is mounted
from the host (Docker Desktop on Windows has no problem with it). The hub image is copied from the
registry with skopeo — installed, or run from its container when it is not.

```
box/build.sh --version 0.5.0 --hub-image ghcr.io/twinoak/bcentral-hub:0.5.0
```

For a development build with a hub built from the checkout (the image on GHCR is published only
on tags), build the hub for arm64 first — the Dockerfile compiles on the build platform and only
the runtime stage is arm64, so this is minutes, not hours — and hand the archive over:

```
docker buildx build --platform linux/arm64 -f hub/Dockerfile -t bcentral-hub:dev-arm64 \
  --output type=docker,dest=box/build/hub-arm64.tar .
box/build.sh --version 0.0.0-dev --hub-archive box/build/hub-arm64.tar
```

What the script does, in order (`box/build.sh` is short; read it):

1. Clones pi-gen's `bookworm-arm64` branch into `box/build/pi-gen/` and checks out the pinned
   commit (`PI_GEN_REF`); moving the pin is a deliberate change here.
2. Resolves the hub image's manifest digest for `linux/arm64`, copies **that digest** into a
   docker-archive tar (`skopeo copy`), and reads the image id (the sha256 of its config) out of the
   archive. Both go into `/etc/bcentral/image.env` on the box; `box-hub-image` refuses to run an
   image whose id differs after `docker load`. The box never pulls (`pull_policy: never`).
3. Lays the stage out: `box/pi-gen/stage-bcentral/` plus `files/box/` (this directory) and the
   archive; writes pi-gen's `config` from `box/pi-gen/config` with the version, a throwaway
   first-user password (pi-gen insists on one; `provision.sh` removes it) and the date; installs
   `postrun.sh`; skips stage2's own export and stages 3–5.
4. Builds pi-gen's container image (Debian bookworm) and runs the build privileged. Inside, the
   stage runs `box/provision.sh --image` in the chroot — the same script a human runs on a live
   Pi OS Lite.
5. `postrun.sh` appends the 1 GiB `data` partition (ext4, label `data`) to the raw image, compresses
   it with xz and writes the `.sha256`. Output: `box/build/out/`.

The build log is `box/build/out/build-docker.log`; with `--keep` the container stays for a look
(`docker run -it --privileged --volumes-from bcentral-pigen debian:bookworm bash`), and
`--keep --continue` runs the build again in that container's work tree — the finished stages are
not rebuilt, only what changed runs again (pi-gen's `CONTINUE=1`), which turns a fix in the box's
stage from an hour into minutes. An `--apt-proxy http://host:3142` speeds up repeated builds
through an apt cache.

Pinned by the build: the pi-gen commit, the hub image digest, the check toolchain's base images.
Not pinned yet: the Debian packages (bookworm's own at build time, listed in the deploy `.info`
file) and Docker's packages from Docker's repository (`DOCKER_CE_VERSION` and
`DOCKER_COMPOSE_PLUGIN_VERSION` in `provision.sh` take exact versions once the first image build
has recorded them).

## Write the image to the NVMe

The box boots from the NVMe (`docs/box-hardware.md`), no SD card in the slot.

- **Raspberry Pi Imager** on a workstation, the NVMe in a USB–M.2 adapter: *Choose OS → Use
  custom*, the `.img.xz`; *Choose storage*, the adapter; **no OS customisation** (the image's own
  first boot does everything; a customised `firstrun.sh` would not run on this image anyway).
  Imager verifies the write.
- **Or `dd`** from a Pi booted off an SD card with the NVMe fitted:
  `xz -dc bcentral-box-<version>.img.xz | sudo dd of=/dev/nvme0n1 bs=4M conv=fsync status=progress`.
- Check the download first: `sha256sum -c bcentral-box-<version>.img.xz.sha256`.

Then fit the NVMe, power the Pi with no SD card, and wait about two minutes: the first boot grows
the `data` partition, pins the machine id, loads the hub image and starts everything; the LED blinks
slowly (setup mode) and `BCentral-setup` is on the air. The passphrase and the portal address
(`http://192.168.4.1`) are on the kit label.

## The Pi 5 EEPROM

Two bootloader settings matter. Check them from a booted box (`box-eeprom check` prints the
current values and exits 1 when they differ) or with `sudo rpi-eeprom-config`:

- `BOOT_ORDER` must try the NVMe (`6`) before USB (`4`). The Pi 5 factory default `0xf461` (read
  right to left: SD, NVMe, USB, then restart) already does, so a box boots from its NVMe with no
  SD card present; an EEPROM that was changed needs `0xf461` (or `0xf416` to prefer USB over NVMe
  for a recovery stick — not the box's setting).
- `POWER_OFF_ON_HALT=1` (with `WAKE_ON_GPIO=0`, which it requires) so a clean halt cuts the PMIC's
  5 V and the UPS HAT sees the box as down instead of holding a halted Pi powered. Whether the
  DFRobot HAT then cuts its own output, and what the power button does after a halt, is a manual
  acceptance line of P4-08 (`tasks/phase-4/P4-08-box-image.md`).

Apply them once per Pi, deliberately — not at first boot, because an EEPROM write during a power
cut is the one thing the image should never risk on its own:

```
sudo box-eeprom apply        # stages POWER_OFF_ON_HALT=1 WAKE_ON_GPIO=0; written at the next reboot
sudo rpi-eeprom-config --edit   # BOOT_ORDER by hand, if it was ever changed
sudo reboot
```

## Maintenance

- **Read-only root.** `/` is a tmpfs overlay on the read-only root partition
  (`overlayroot=tmpfs:recurse=0` in `cmdline.txt`; what `raspi-config nonint do_overlayfs` uses
  on bookworm). Everything the box must keep lives on `/data`. To change the root:
  `sudo box-overlay disable && sudo reboot`, edit, `sudo box-overlay enable && sudo reboot`; or
  `sudo overlayroot-chroot` for a one-off edit of the lower root without rebooting. From a
  workstation, remove the `overlayroot=…` word from the first line of `cmdline.txt` on the boot
  partition. `box-overlay status` says which state is current and which is next.
- **Verify the command line** after a build or a change: `cat /proc/cmdline` on the box must carry
  `root=PARTUUID=…-02`, `overlayroot=tmpfs:recurse=0`, `cfg80211.ieee80211_regdom=DK` and
  `systemd.machine_id=…` (added by `box-firstboot`), and `findmnt /` must show `overlay`,
  `findmnt /data` the third partition.
- **SSH** is off until the portal turns it on (`box-ssh enable`, key in `/data/ssh/authorized_keys`,
  `wlan-ap` only; `--eth0` adds the Ethernet port). There is no password on the box; `sudo` works
  through the key.
- **Logs**: `journalctl -b` (persistent on `/data/log/journal`, capped at 200 MB);
  `docker logs bcentral-hub` (json-file, 3 × 10 MB). `systemctl status box-*` for the box's units.
- **Factory reset**: `sudo box-factory-reset --yes` wipes `/data` and reboots into setup mode. The
  portal wires it to a button in P4-09/P4-10 (presence window required). Holding a GPIO pin at boot
  as an alternative trigger is possible with a `gpio-keys` overlay and a unit that calls the same
  script; it is not wired in P4-08.
- **Re-provision**: the sources are on the box under `/usr/lib/bcentral/src`;
  `sudo box-overlay disable`, reboot, `sudo /usr/lib/bcentral/src/provision.sh`, re-enable, reboot
  — or flash a new image, which is the intended path.

## Run the checks

`box/check.sh` runs every check that needs no Pi: shellcheck on every script, `hostapd` on both AP
configurations, `dnsmasq --test`, `nft -c -f`, `caddy validate` on both Caddyfiles (the operational
one with a throwaway certificate), `docker compose config` with the hardening asserted on the
rendered file, `chronyd -p`, `systemd-analyze verify`, the Python unit tests, and one `grep` per
hardware setting from `docs/box-hardware.md`. Where the tools are not on the PATH (Windows, macOS,
the CI runner) it builds `box/check/Dockerfile` — Debian bookworm with the box's own versions of
every tool, pinned by digest — and runs itself inside. `--native` and `--docker` force either.
