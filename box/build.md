# Building, flashing and maintaining the box image

The image is `bcentral-box-<version>.img.xz` plus its `.sha256`, and beside it the update bundle
`bcentral-box-<version>.update.tar` that a running box installs by itself ("Two slots and updates"
below): Raspberry Pi OS Lite (Debian 13
"trixie", arm64, kernel 6.18 — since P4-19; P4-08 built on bookworm/6.12) with the box's stage on
top (`box/pi-gen/`), built by pi-gen inside Docker. The *Box* workflow builds it on every `v*` tag
(called by the *Release* workflow, which signs it: `docs/release.md`) and on a manual dispatch, then
mounts the result and checks it (`box/verify-image.sh`); this page is how to build it on a workstation, how to write it to the NVMe, what the Pi 5's EEPROM must
say, and how to get into a running box for maintenance.

## Build locally

Needs: Docker (Linux, or Docker Desktop on Windows or macOS), `git`, GNU `tar`, about 30 GB of
free disk (the raw disk image is 14.2 GiB, sparse, before it is compressed) and an hour. Nothing else: pi-gen runs in its own privileged container with trixie's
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
   archive. Both go into `/etc/bcentral/image.env` on the box; `box-hub-image` verifies the archive
   before `docker load` (the config blob has that sha256, and every image the archive's index
   names has that config), refuses one that differs without loading it, and records the id Docker
   reports after the load in `/data/box/hub-image.loaded`, which later boots compare with, so the
   check holds on Docker's classic image store and on containerd's (P5-34). The box never pulls
   (`pull_policy: never`).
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
5. `postrun.sh` takes pi-gen's two filesystems out of its image and lays the box's disk out
   around them ("Two slots and updates"): slot A populated, slot B empty, the 1 GiB `data`
   partition (ext4, label `data`) last. It compresses the disk with xz and writes the `.sha256`;
   and from the same two filesystems it makes the update bundle, its `.sha256` and a copy of its
   manifest (`bcentral-box-<version>.update.json`, which a box reads to judge a release without
   downloading it). The bundle is made only when the version is a release version
   (`1.2.3` or `1.2.3-rc.1`) and the hub's schema version is known. Output: `box/build/out/`.

`--min-from-version <version>` writes `minFromVersion` into the manifest: a box running anything
older is told to install the versions in between first. Leave it out unless a release needs it.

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
| `DOCKER_CE_VERSION` | `5:29.10.1-1~debian.13~trixie` | `docker-ce` and `docker-ce-cli` are installed at exactly this version from Docker's repository, checked, and **held** |
| `DOCKER_COMPOSE_PLUGIN_VERSION` | `5.8.1-1~debian.13~trixie` | `docker-compose-plugin` likewise, **held**; `provision.sh` then asserts the installed plugin is **2.24 or newer** (`COMPOSE_MIN_VERSION`), the first that reads `env_file: required: false` of `box/compose/docker-compose.yml` |
| `KERNEL_PACKAGE_VERSION` | `1:6.18.65-1+rpt1` | a check, not an install: `linux-image-rpi-2712` and `linux-image-rpi-v8` come with pi-gen's stages, and `provision.sh` stops when either is at another version — a kernel that moved under the two wifi drivers is a decision, not a side effect of a rebuild. Both are **held**, with the versioned kernels they depend on (`linux-image-6.18.65+rpt-rpi-2712`, `…-rpi-v8`) |

**The pins are held (P5-33).** A pinned install is true only until the next `apt-get`: pi-gen's
own export step (`export-image/02-set-sources`) runs `apt-get dist-upgrade` on the image after the
box's stage, and on the first Release run (2026-12-18) it moved Docker to 29.10.2, which Docker had
released in between. So `provision.sh` ends its package step with `apt-mark hold` on every pinned
package — dpkg's own selection, kept in `/var/lib/dpkg/status` on the root — and every later
`apt-get` leaves them where they are: the export's dist-upgrade logs them as kept back.
`verify-image.sh` checks the versions and the holds. On a box, `box-apt` keeps them held: it refuses
`--allow-change-held-packages` and `APT::Ignore-Hold`, simulates every install, upgrade and removal
first (`apt-get -s`) and refuses one that would move a held package, naming it. **The pins move only
by a change of `provision.sh`**: a re-run releases Docker's holds for its own pinned install and
holds again after it.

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
`rtw88_8821au` and `mt76x0u` are built for them and their firmware files are there; a GPT
with the six partitions `autoboot`, `boot-a`,
`boot-b`, `root-a`, `root-b`, `data` at their sizes, the root slot at least twice the root
filesystem, slot B empty, `autoboot.txt` as `box-slot autoboot a` prints it, `cmdline.txt` and
`fstab` naming `PARTLABEL=root-a` and `PARTLABEL=boot-a`, the cosign binary at its pinned
SHA-256, `box-update-commit` enabled and the two update units not, and the hub's schema version
in `image.env`; the command line carries the overlay root and the
regulatory domain and no `resize`; `config.txt` includes `bcentral.txt`; the box's packages are
installed with their versions printed and cloud-init, Raspberry Pi Connect,
dphys-swapfile, `raspberrypi-net-mods` and `rpi-usb-gadget` are not; netplan is installed (Pi's
`network-manager` depends on `netplan.io`) and inert, with no YAML under `/etc/netplan`; the box's units are enabled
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
(`http://192.168.4.1`) are on the admin card.

## Two slots and updates

The disk (P5-11; `box/pi-gen/postrun.sh` makes it, `box/bin/box-slot` reads it). GPT, and the
names are the partition labels, which is how everything on the box finds a partition:

| # | Label | Size | What |
| --- | --- | --- | --- |
| 1 | `autoboot` | 64 MiB, FAT | `autoboot.txt`, read by the bootloader before anything else: `tryboot_a_b=1`, the default slot's boot partition under `[all]`, the other's under `[tryboot]` |
| 2 | `boot-a` | 512 MiB, FAT | slot A's firmware, kernel, initramfs, `config.txt` and `cmdline.txt` (`root=PARTLABEL=root-a`) |
| 3 | `boot-b` | 512 MiB, FAT | slot B's; empty on a new box |
| 4 | `root-a` | 6 GiB, ext4 | slot A's read-only root |
| 5 | `root-b` | 6 GiB, ext4 | slot B's; empty on a new box |
| 6 | `data` | 1 GiB in the image, grown to the disk at first boot | `/data`: the journal, the certificate, the devices, the configuration. An update never writes here |

Each slot has its own boot partition: a kernel and its modules move together, and the
bootloader's A/B switch is a switch of boot partition. The root filesystem was 2.6–2.7 GiB when
the slots were drawn (P4-19, P5-11), grew to 3096 MiB on the first Release run — over half the
slot, which failed the build — and is 2504 MiB since P5-33 (1913 MiB of files in the stage's
root), so a 6 GiB slot holds more than twice it.
pi-gen sizes it from the apparent size of the stage's root plus 20 % and 200 MiB, so what the
root carries counts 1.2 times. It no longer carries: the hub image uncompressed (it is
`/var/lib/bcentral/hub-image.tar.gz`, gzip, which `docker load` reads itself — a release's archive
from skopeo is 272 MB as a tar and 96 MB as gzip), apt's binary caches and package lists (the
export step and `box-apt update` fetch the lists again), documentation but the copyright files,
manual and info pages, translations (`provision.sh`'s `slim`, and
`/etc/dpkg/dpkg.cfg.d/bcentral-slim` so a later install brings none). `verify-image.sh` prints
the root's size and its 15 largest directories with every image. **The sizes are fixed for a disk's life** — a
release whose root no longer fits needs a re-flash. `postrun.sh` refuses to build when a
filesystem does not fit its slot and says so when the root passes half of it;
`verify-image.sh` fails an image whose root slot is under twice its root filesystem
(`BOX_ROOT_SLOT_MIB` and its neighbours at the top of `postrun.sh` move the sizes, for every box
flashed from then on).

**The bundle.** `bcentral-box-<version>.update.tar` holds `manifest.json`, `boot.img.xz` and
`root.img.xz` — one slot's two filesystems as built, no personal data, no machine id. The
manifest names `version`, `imageVersion`, `hubDigest`, `schemaVersion` (the hub's highest
store migration, which `build.sh` reads from the hub's sources), `minFromVersion` and, per
part, the file, its size and SHA-256 and the raw size and SHA-256. The *Release* workflow signs
the bundle keyless (`cosign sign-blob`, the workflow's own OIDC identity) and attaches
`….update.tar`, `….update.tar.sigstore.json`, `….update.tar.sha256` and `….update.json` to the
release. A release without the bundle and its signature is not offered by any box.

**On the box.** The agent (`box/agent/box_update.py`) asks GitHub's public API for the
repository's releases — unauthenticated, at most once an hour, only while the uplink is up, with
`If-None-Match` — and reads each release's small `….update.json`. The portal (Settings → Box →
Updates) lists them. **Install** starts `box-update.service`, which, refusing at the first
failure: checks free space on `/data`; downloads the bundle and its signature to
`/data/update/` (resumed with `Range`); verifies the signature with `/usr/lib/bcentral/cosign`
against `https://github.com/<repository>/.github/workflows/release.yml@refs/tags/<tag>`;
checks each part's SHA-256; writes the other slot's boot and root partitions and reads them back;
rewrites that slot's `cmdline.txt` and `fstab` for its own labels and this box's machine id;
backs the hub's store up (`bcentral backup`, to `/data/backups/`); and reboots with
`systemctl reboot --reboot-argument="0 tryboot"`. The firewall needs nothing new: the box's own
outbound HTTPS is open already, and that is all an update uses.

**Trial and commit.** The trial flag holds for one boot. On it, `box-update-commit.service`
waits up to five minutes for the hub's `/healthz`, the agent's first `status.json` and — with a
companion plugged in — the radio; then `box-slot commit` rewrites `autoboot.txt` so the new slot
is the default. If they do not come, it reboots, and the bootloader is back on the old slot; so
it is after a crash, the watchdog or a pulled plug. The old slot's agent finds the unfinished
trial and reports it in the portal ("… did not come up; still on …"). The previous version stays
in the other slot until the next update, and an older release can be installed the same way
when its `schemaVersion` is not below the data's.

**cosign** is pinned in three places that `box/check.sh` holds together: `COSIGN_VERSION` and
the two SHA-256 in `box/provision.sh` (the binary the image carries), `cosign-release` in
`.github/workflows/release.yml` (the one that signs), and the image in `box/check/Dockerfile`
(the one the agent's verifier tests run against). Moving the pin is one deliberate change to all
three.

By hand, on a box: `sudo box-slot status`; `sudo systemctl start box-update-check` and
`journalctl -u box-update-check -u box-update -u box-update-commit`; the state is in
`/data/update/` (`releases.json`, `progress.json`, `state.json` during a trial, `last.json`).
A box provisioned on a live Pi OS (`provision.sh` without `--image`) has one root and no
`autoboot` partition: it lists releases and refuses to install them.

**Not confirmed on hardware (P5-11):** that the Pi 5 bootloader takes `autoboot.txt` and
`tryboot_a_b` from a GPT disk on NVMe exactly as it does from the SD card the documentation
describes, and that `box-firstboot` grows GPT partition 6. Both are lines of
`docs/manual-acceptance.md`, section 14 ("Updating the box").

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

A new Pi comes with `POWER_OFF_ON_HALT=0` and no `WAKE_ON_GPIO` line (the first box, 2026-12-19:
`box-firstboot` logs "EEPROM settings differ from box/build.md" and `box-eeprom check` exits 1).

**From an SD card** (P5-37), which touches nothing on the box's NVMe and needs neither its
overlay nor its admin password — the way to do it before a box is set up, or on a box that does
not boot:

1. On a workstation, write **Raspberry Pi OS Lite (64-bit)** to a micro-SD card with Raspberry Pi
   Imager (device Raspberry Pi 5). In Imager's OS customisation set a user and a password, and
   enable SSH if there is no screen and keyboard at hand.
2. `sudo poweroff` the box (or take its power out if it is not running), put the card in the Pi's
   slot and power it on. The factory `BOOT_ORDER` `0xf461` tries the SD card first, so the Pi
   boots the card; the NVMe is not mounted.
3. Log in (on the screen, or `ssh <user>@<the card's hostname>.local` on the same network as the
   Ethernet port) and read the current settings:

   ```
   sudo rpi-eeprom-config
   ```

4. Change them:

   ```
   sudo rpi-eeprom-config --edit
   ```

   In the editor that opens, under `[all]`: set `POWER_OFF_ON_HALT=1`, add `WAKE_ON_GPIO=0`, and
   leave `BOOT_ORDER=0xf461` as it is (add it if the file has none). Save and close the editor;
   the tool writes the new configuration into the bootloader update and says so.
5. `sudo reboot`, log in again, and `sudo rpi-eeprom-config` must now show
   `POWER_OFF_ON_HALT=1` and `WAKE_ON_GPIO=0`.
6. `sudo poweroff`, take the card out, power on. The box boots from its NVMe; on it,
   `sudo box-eeprom check` prints `BOOT_ORDER=0xf461 POWER_OFF_ON_HALT=1 WAKE_ON_GPIO=0` and
   exits 0.

What a halt then does to the UPS HAT and the power button is the manual line named above.

## Maintenance

- **Read-only root.** `/` is a tmpfs overlay on the read-only root partition
  (`overlayroot=tmpfs:recurse=0` in `cmdline.txt`; what `raspi-config nonint do_overlayfs` uses
  on bookworm and trixie alike). Everything the box must keep lives on `/data`. To change the root:
  `sudo box-overlay disable && sudo reboot`, edit, `sudo box-overlay enable && sudo reboot`; or
  `sudo overlayroot-chroot` for a one-off edit of the lower root without rebooting. From a
  workstation, remove the `overlayroot=…` word from the first line of `cmdline.txt` on the boot
  partition. `box-overlay status` says which state is current and which is next.
- **Verify the command line** after a build or a change: `cat /proc/cmdline` on the box must carry
  `root=PARTLABEL=root-a` (or `root-b` after an update), `overlayroot=tmpfs:recurse=0`,
  `cfg80211.ieee80211_regdom=DK` and `systemd.machine_id=…` (added by `box-firstboot`), and no
  `resize`; `findmnt /` must show `overlay`, `findmnt /data` the sixth partition.
  `sudo box-slot status` says which slot runs, which is the default and whether this boot is a
  trial.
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
  times out. `box-apt` runs `apt-get` with its arguments in a transient systemd unit,
  `box-apt.service` (P5-18): the unit puts one rule into the firewall's `apt` chain when it
  starts and its `ExecStopPost` empties the chain when it ends, however it ends — `kill -9` of
  `box-apt` included (the unit's terminal hangs up and `apt-get` ends with it), which a shell
  trap could not promise. The terminal is passed through, so Ctrl-C and apt's questions work as
  before; a second `box-apt` waits for the first. `sudo nft list chain inet bcentral apt` shows
  an empty chain at any other time, and `systemctl status box-apt.service` a run in progress. What apt installs is gone at the next
  boot unless the overlay is off (above). `provision.sh` run again on a live, provisioned box
  runs its own `apt-get update` and `install` the same way, through the `box-apt` beside it
  (P5-24): it opens nothing itself and sets no trap. Since P5-33 the image carries no package
  lists, so `box-apt update` comes first; and `box-apt` refuses a command that would move a held
  package (the pins, above) and says which.
- **No swap**: `swapon --show` prints nothing on a box; the agent reports the same fact as
  `system.swapBytes` (0) in `status.json` and says one line in its log when it is not.
- **The agent's settings** are in `/data/box/agent.env` (`BOX_POWER_OFF_PERCENT=10`, written once
  by `box-data`; edit and `sudo systemctl restart box-agent`). `/data/box.env` holds what is
  secret or the certificate's — the setup passphrase, the DNS token, `BOX_ACME_EMAIL` — and is the
  agent's to write.
- **Re-provision**: the sources are on the box under `/usr/lib/bcentral/src`;
  `sudo box-overlay disable`, reboot, `sudo /usr/lib/bcentral/src/provision.sh`, re-enable, reboot
  — or install a release from the portal (above), or flash a new image.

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

`--docker` also runs what needs a privileged container (P5-34): the udev rules through
`udevadm test` against a wifi netdev with the Pi 5's `ID_PATH` values (a `mac80211_hwsim` radio
where the kernel has the module, and a dummy netdev standing in for one everywhere), and the box's
own Docker started for real — the check image carries the box's pinned `docker-ce` and compose;
`dockerd` starts with `box/docker/daemon.json`, the hub image built from the checkout is saved as
the box carries it, and `box-data`, `box-hub-image` (a tampered config and a tampered layer
refused, then "loaded and verified", then "present") and `box-hub up` run as on a first boot,
until the hub's health check passes and its setup login answers 403 `presence_required`, then 200
with the presence window. Both on the classic image store and on containerd's.
