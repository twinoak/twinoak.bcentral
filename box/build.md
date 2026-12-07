# Building, flashing and maintaining the box image

The image is `bcentral-box-<version>.img.xz` plus its `.sha256`: Raspberry Pi OS Lite (Debian 13
"trixie", arm64, kernel 6.18 — since P4-19; P4-08 built on bookworm/6.12) with the box's stage on
top (`box/pi-gen/`), built by pi-gen inside Docker. The *Box* workflow builds it on every `v*` tag
(called by the *Release* workflow, which signs it: `docs/release.md`) and on a manual dispatch, then
mounts the result and checks it (`box/verify-image.sh`); this page is how to build it on a workstation, how to write it to the NVMe, what the Pi 5's EEPROM must
say, and how to get into a running box for maintenance.

## Build locally

Needs: Docker (Linux, or Docker Desktop on Windows or macOS), `git`, GNU `tar`, about 12 GB of
free disk and an hour. Nothing else: pi-gen runs in its own privileged container with trixie's
static `qemu-user` inside it, so the host needs no qemu or binfmt setup, and nothing is mounted
from the host (Docker Desktop on Windows has no problem with it). The hub image is copied from the
registry with skopeo — installed, or run from its container when it is not.

```
box/build.sh --version 0.5.0 --hub-image ghcr.io/twinoak/bcentral-hub:0.5.0@sha256:<digest>
```

Without the `@sha256:…` the digest is the one the tag points at now.

For a development build with a hub built from the checkout (the image on GHCR is published only
on tags), build the hub for arm64 first — the Dockerfile compiles on the build platform and only
the runtime stage is arm64, so this is minutes, not hours — and hand the archive over:

```
docker buildx build --platform linux/arm64 -f hub/Dockerfile -t bcentral-hub:dev-arm64 \
  --output type=docker,dest=box/build/hub-arm64.tar .
box/build.sh --version 0.0.0-dev --hub-archive box/build/hub-arm64.tar
```

What the script does, in order (`box/build.sh` is short; read it):

1. Clones pi-gen's `arm64` branch into `box/build/pi-gen/` and checks out the pinned commit
   (`PI_GEN_REF`, named with its date in the script); moving the pin is a deliberate change here.
   pi-gen has no `trixie` branch: since the trixie release its `master` is trixie 32-bit and
   `arm64` is trixie 64-bit (`RELEASE=trixie`, `ARCH=arm64` hard-wired); the `bookworm-arm64`
   branch P4-08 used is frozen.
2. Takes the hub image's digest from `--hub-image` (or resolves the tag), copies **that digest**, for
   `linux/arm64`, into a docker-archive tar (`skopeo copy`), and reads the image id (the sha256 of its config) out of the
   archive. Both go into `/etc/bcentral/image.env` on the box; `box-hub-image` refuses to run an
   image whose id differs after `docker load`. The box never pulls (`pull_policy: never`).
3. Lays the stage out: `box/pi-gen/stage-bcentral/` plus `files/box/` (this directory) and the
   archive; writes pi-gen's `config` from `box/pi-gen/config` with the version, a throwaway
   first-user password (pi-gen insists on one; `provision.sh` removes it) and the date; installs
   `postrun.sh` and `run-in-container.sh`; skips stage2's own export, stages 3–5 and the trixie
   stage2's **cloud-init sub-stage** (the box is configured by its portal and agent, never by
   cloud-init or netplan; `ENABLE_CLOUD_INIT=0` alone would still install the packages).
4. Builds pi-gen's container image (Debian trixie, as pi-gen's own `build-docker.sh` does) and
   runs the build privileged. `run-in-container.sh` makes arm64 binaries run in the chroots the
   way pi-gen does it on trixie: the host's binfmt entry when it works in an empty chroot, else
   the container's own `qemu-aarch64` registered with the F flag. Inside, the stage runs
   `box/provision.sh --image` in the chroot — the same script a human runs on a live Pi OS Lite.
5. `postrun.sh` appends the 1 GiB `data` partition (ext4, label `data`) to the raw image, compresses
   it with xz and writes the `.sha256`. Output: `box/build/out/`.

What the trixie base changes under the box, and what `provision.sh` does about it (P4-19):

| On Pi OS Lite trixie | The box |
| --- | --- |
| `resize` on the kernel command line and `rpi-resize.service` grow the root partition to the disk at first boot | the word is removed and the unit disabled and masked: the root is never grown, the `data` partition behind it is (`box-firstboot`). **Pending the real box:** which program reads the `resize` word (`rpi-resize.service`, the initramfs, or both) is not written here until a box has answered — `cat /proc/cmdline` and `journalctl -b -g resize` on the first boot of a flashed NVMe (P5-05) |
| pi-gen's export leaves `/etc/machine-id` at `uninitialized`, and the box's root is an overlay that forgets: **every boot is a first boot to systemd**. Units with `ConditionFirstBoot=yes` run each time, and PID 1 runs a preset pass that enables every unit Debian's default preset (`enable *`) names — `ssh`, `avahi-daemon`, `bluetooth`, the apt timers, `rpi-resize`, `systemd-networkd` | P5-05: `provision.sh` finds the units that carry the condition and masks each (on this image `first-boot-complete.target`, `regenerate_ssh_host_keys.service`, `rpi-resize.service`, `sshd-keygen.service`, `systemd-firstboot.service`), and installs `/etc/systemd/system-preset/00-bcentral.preset` — `disable *` — so the pass enables nothing: what runs on a box is what `provision.sh` enabled. `box-firstboot` still pins the machine id on the command line, so the journal keeps one id |
| `raspberrypi-net-mods` (Raspberry Pi's own network adjustments; depends on `network-manager` and `raspi-config`) and `rpi-usb-gadget` (the Pi as a USB network gadget, with a unit of its own) are installed | both removed (P5-05); nothing depends on either, and the box takes no network configuration from its boot partition |
| `rpi-swap` (a systemd generator reading `/etc/rpi/swap.conf`) replaces `dphys-swapfile` | `/etc/rpi/swap.conf.d/bcentral.conf` sets `Mechanism=none` |
| `rpi-connect-lite` (Raspberry Pi Connect) is installed; `cloud-init` writes a netplan file at first boot | both purged (the build never installs cloud-init). netplan itself stays — Raspberry Pi's `network-manager` package depends on `netplan.io` — and is inert: it ships no NetworkManager configuration and `provision.sh` removes any `/etc/netplan/*.yaml`, so the agent's NetworkManager files are the only network configuration |
| `mt7610u.bin` moved from `firmware-misc-nonfree` to `firmware-mediatek`; `rtw88/rtw8821a_fw.bin` is in `firmware-realtek` | both named in `packages.txt` (Pi OS Lite's own stage installs them too) |
| `raspi-config nonint do_overlayfs` | the same mechanism as on bookworm (`overlayroot` + `overlayroot=tmpfs` on the command line, read from the `trixie` branch), so `overlayroot=tmpfs:recurse=0` stays |
| Docker's apt repository has a `trixie` suite | `provision.sh` picks it by the root's `VERSION_CODENAME` and refuses any other release |
| Docker 29's nftables firewall backend is opt-in and experimental | the iptables `DOCKER-USER` chain stays the hook (`box-docker-forward`) |
| `raspberrypi-sys-mods` ships `Storage=volatile` for journald and the watchdog as drop-ins under `/usr/lib` | the box's drop-ins under `/etc` sort later and win (`Storage=persistent` on `/data`, `RuntimeWatchdogSec=15s`) |

The build log is `box/build/out/build-docker.log`; with `--keep` the container stays for a look
(`docker run -it --privileged --volumes-from bcentral-pigen debian:trixie bash`), and
`--keep --continue` runs the build again in that container's work tree — the finished stages are
not rebuilt, only what changed runs again (pi-gen's `CONTINUE=1`), which turns a fix in the box's
stage from an hour into minutes. An `--apt-proxy http://host:3142` speeds up repeated builds
through an apt cache.

Pinned by the build: the pi-gen commit, the hub image digest, the check toolchain's base images,
and since P5-05 the versions P4-19's image shipped with, as variables at the top of
`provision.sh`:

| Variable | Version | What it does |
| --- | --- | --- |
| `DOCKER_CE_VERSION` | `5:29.10.1-1~debian.13~trixie` | `docker-ce` and `docker-ce-cli` are installed at exactly this version from Docker's repository |
| `DOCKER_COMPOSE_PLUGIN_VERSION` | `5.8.1-1~debian.13~trixie` | `docker-compose-plugin` likewise; `provision.sh` then asserts the installed plugin is **2.24 or newer** (`COMPOSE_MIN_VERSION`), the first that reads `env_file: required: false` of `box/compose/docker-compose.yml` |
| `KERNEL_PACKAGE_VERSION` | `1:6.18.65-1+rpt1` | a check, not an install: `linux-image-rpi-2712` and `linux-image-rpi-v8` come with pi-gen's stages, and `provision.sh` stops when either is at another version — a kernel that moved under the two wifi drivers is a decision, not a side effect of a rebuild |

Raspberry Pi's and Docker's repositories keep only recent versions: when a pinned one is gone the
build stops at that line. Take the new version from the repository (`apt-cache madison docker-ce`
in a trixie root; the build log names the kernel it found), change the variable **and this
table** (`box/check.sh` compares the two), build, and let `verify-image.sh` confirm the image
carries what the table says. An empty value (`DOCKER_CE_VERSION= box/provision.sh --image`) takes
the repository's current version for a trial build. Not pinned: the other Debian packages
(trixie's own at build time, listed in the deploy `.info` file and in `verify-image.txt`) and
`containerd.io` (Docker's dependency resolves it).

## Verify a built image

```
sudo box/verify-image.sh box/build/out/bcentral-box-<version>.img.xz [sha256:<hub digest>]
```

With the digest it also checks that the hub image baked in was copied from it (P5-09; the workflow
always gives it).

Decompresses to a temporary file, attaches it read-only (`losetup --partscan`), mounts the root
and the boot partition read-only and checks: `/etc/os-release` says trixie; every `/lib/modules`
entry — what `uname -r` will say — is a 6.18 kernel, one `rpi-2712` (Pi 5) and one `rpi-v8`;
`rtw88_8821au` and `mt76x0u` are built for them and their firmware files are there; three
partitions with the third labelled `data`; the command line carries the overlay root and the
regulatory domain and no `resize`; `config.txt` includes `bcentral.txt`; the box's packages are
installed with their versions printed and cloud-init, Raspberry Pi Connect, netplan,
dphys-swapfile, `raspberrypi-net-mods` and `rpi-usb-gadget` are not; the box's units are enabled
and `rpi-resize` is not; the hub archive and `image.env` are in place; no `pi` user, no password,
no SSH host key. Since P5-05 also: Docker's two packages and both kernel packages are at the
versions `provision.sh` pins (read from the script beside it) and the compose plugin is at or over
the floor; every unit in the image with `ConditionFirstBoot=yes` is masked, the preset file says
`disable *`, and a first boot's preset pass run on a copy of `/etc/systemd`
(`systemctl --root … preset-all --preset-mode=enable-only`) adds not one link; `fstab` has no swap
line, no swap unit is enabled and rpi-swap's zram drop-in keeps `zram0` off; port 80 is not open
outbound in the installed ruleset and `box-apt` is in place. The script needs `systemctl` and
`dpkg` beside the mount tools. The Box workflow runs it after every build and uploads
`verify-image.txt` with the image. On a workstation without root, run it in a privileged Debian
container with the repository mounted (`apt-get install xz-utils fdisk util-linux mount e2fsprogs
udev systemd` first).

## Write the image to the NVMe

The box boots from the NVMe (`docs/box-hardware.md`), no SD card in the slot.

- **Raspberry Pi Imager** on a workstation, the NVMe in a USB–M.2 adapter: *Choose OS → Use
  custom*, the `.img.xz`; *Choose storage*, the adapter; **no OS customisation** (the image's own
  first boot does everything; there is no cloud-init on this image to read a customisation).
  Imager verifies the write.
- **Or `dd`** from a Pi booted off an SD card with the NVMe fitted:
  `xz -dc bcentral-box-<version>.img.xz | sudo dd of=/dev/nvme0n1 bs=4M conv=fsync status=progress`.

Check the download first, in the directory it is in. The checksum finds a broken download; the
signature says the file came out of the release workflow on that tag:

```
VERSION=1.0.0-rc.1
sha256sum -c "bcentral-box-$VERSION.img.xz.sha256"
docker run --rm -v "$PWD:/in:ro" -w /in ghcr.io/sigstore/cosign/cosign:v3.1.5@sha256:191099139868a6cd02abae63f2919e0915dcaa7bcc22bda6fbd11fd0dd5599e7 verify-blob \
  --bundle "bcentral-box-$VERSION.img.xz.sigstore.json" \
  --certificate-identity "https://github.com/twinoak/twinoak.bcentral/.github/workflows/release.yml@refs/tags/v$VERSION" \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  "bcentral-box-$VERSION.img.xz"               # Verified OK
```

(In Git Bash on Windows, put `MSYS_NO_PATHCONV=1` in front of `docker`.)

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
  on bookworm and trixie alike). Everything the box must keep lives on `/data`. To change the root:
  `sudo box-overlay disable && sudo reboot`, edit, `sudo box-overlay enable && sudo reboot`; or
  `sudo overlayroot-chroot` for a one-off edit of the lower root without rebooting. From a
  workstation, remove the `overlayroot=…` word from the first line of `cmdline.txt` on the boot
  partition. `box-overlay status` says which state is current and which is next.
- **Verify the command line** after a build or a change: `cat /proc/cmdline` on the box must carry
  `root=PARTUUID=…-02`, `overlayroot=tmpfs:recurse=0`, `cfg80211.ieee80211_regdom=DK` and
  `systemd.machine_id=…` (added by `box-firstboot`), and no `resize`; `findmnt /` must show
  `overlay`, `findmnt /data` the third partition.
- **The wifi adapters**: `lsusb` shows `0bda:0811` (AWUS036ACS) or `0e8d:7610` (AWUS036ACHM) per
  adapter, `dmesg | grep -E 'rtw88|mt76'` the driver that bound, and `status.json`'s
  `interfaces[].driver` the same per interface (`docs/box-hardware.md`).
- **SSH** is off until the portal turns it on (`box-ssh enable`, key in `/data/ssh/authorized_keys`,
  `wlan-ap` only; `--eth0` adds the Ethernet port). There is no password on the box; `sudo` works
  through the key.
- **Logs**: `journalctl -b` (persistent on `/data/log/journal`, capped at 200 MB);
  `docker logs bcentral-hub` (json-file, 3 × 10 MB). `systemctl status box-*` for the box's units.
- **Factory reset**: `sudo box-factory-reset --yes` wipes `/data` and reboots into setup mode. The
  portal wires it to a button in P4-09/P4-10 (presence window required). Holding a GPIO pin at boot
  as an alternative trigger is possible with a `gpio-keys` overlay and a unit that calls the same
  script; it is not wired in P4-08.
- **apt** goes through `sudo box-apt …` (`box-apt update`, `box-apt install <package>`): the OS
  mirrors are plain HTTP and the box's own outbound port 80 is closed, so `apt-get` by itself
  times out. `box-apt` puts one rule into the firewall's `apt` chain, runs `apt-get` with its
  arguments and empties the chain when it ends, however it ends; `sudo nft list chain inet
  bcentral apt` shows an empty chain at any other time. What apt installs is gone at the next
  boot unless the overlay is off (above).
- **No swap**: `swapon --show` prints nothing on a box; the agent reports the same fact as
  `system.swapBytes` (0) in `status.json` and says one line in its log when it is not.
- **The agent's settings** are in `/data/box/agent.env` (`BOX_POWER_OFF_PERCENT=10`, written once
  by `box-data`; edit and `sudo systemctl restart box-agent`). `/data/box.env` holds what is
  secret or the certificate's — the setup passphrase, the DNS token, `BOX_ACME_EMAIL` — and is the
  agent's to write.
- **Re-provision**: the sources are on the box under `/usr/lib/bcentral/src`;
  `sudo box-overlay disable`, reboot, `sudo /usr/lib/bcentral/src/provision.sh`, re-enable, reboot
  — or flash a new image, which is the intended path.

## Run the checks

`box/check.sh` runs every check that needs no Pi: shellcheck on every script, `hostapd` on both AP
configurations and the agent's goldens, `dnsmasq --test`, `nft -c -f`, `nmcli --offline` on every
NetworkManager keyfile (each line must come out again, and three broken files must be refused),
the pins against this file, the first-boot rules, the LED's eight words in the agent, the contract
and `box-led`, `caddy validate` on both
Caddyfiles (the operational one with a throwaway certificate), `docker compose config` with the
hardening asserted on the rendered file, `chronyd -p`, `systemd-analyze verify`, the Python unit
tests, one `grep` per hardware setting from `docs/box-hardware.md`, the trixie base (the pi-gen
branch and pin, the build container, the skipped cloud-init, `provision.sh`'s trixie rules, the
verify script) and the two supported adapters. Where the tools are not on the PATH (Windows, macOS,
the CI runner) it builds `box/check/Dockerfile` — Debian trixie with the box's own versions of
every tool, pinned by digest — and runs itself inside. `--native` and `--docker` force either.
