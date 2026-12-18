# P5-33 — The image holds its pins and its size

**Depends on:** —
**Model:** claude-opus-5-5

## Goal

The first run of the Release workflow (tag `v0.0.0-test`, 2026-12-18, run 50373832136) built
the hub image, signed it, built the box image, and then `box/verify-image.sh` failed with
three lines:

```
FAIL the root filesystem (3096 MiB) is more than half its slot
FAIL docker-ce is '5:29.10.2-1~debian.13~trixie', pinned to 5:29.10.1-1~debian.13~trixie
FAIL docker-ce-cli is '5:29.10.2-1~debian.13~trixie', pinned to 5:29.10.1-1~debian.13~trixie
```

**The pins.** `box/provision.sh` installs `docker-ce=5:29.10.1…` as pinned. Afterwards pi-gen's
own `export-image/02-set-sources/01-run.sh` runs a dist-upgrade, and Docker released 29.10.2
in the meantime, so the upgrade moved both packages. Nothing stopped it; the pin held only
until our stage ended.

**The size.** The root slot is 6144 MiB for the life of a box, and the rule is that an image's
root filesystem is at most half of it, so that later images still fit. `box/build.md` says the
root filesystem was 2.6–2.7 GiB; it is now 3096 MiB, 24 MiB over. pi-gen sizes the root
filesystem from what is in it plus a margin, so what grew is in the root.

## Read first

`box/provision.sh` (the pins, `packages()`, `check_pins`, `apt_net`), `box/build.sh`,
`box/pi-gen/` (config, `postrun.sh`, the stage), the pinned pi-gen checkout's
`export-image/` scripts (`box/build.sh` names the commit), `box/verify-image.sh` (the size rule
and `pin_check`), `box/bin/box-hub-image` and `box/systemd/box-hub-image.service` (how
`/var/lib/bcentral/hub-image.tar` is loaded), `box/bin/box-apt`, `box/build.md` (the pins
table, the A/B section with the root size), `docs/release.md`, `docs/open-questions.md` 4.51.

## Scope

In:
- **The pins hold through the image build.** What `provision.sh` pins (docker-ce,
  docker-ce-cli, docker-compose-plugin, and the kernel packages if the same can happen to them)
  cannot be moved by any later step of the build: held after the pinned install
  (`apt-mark hold`), or an equivalent that survives pi-gen's dist-upgrade. The report names the
  mechanism and shows from a build log that the export step left them alone.
  `box/verify-image.sh` checks the holds as well as the versions. `box/bin/box-apt` on a running
  box keeps them held, and says so when an admin's command would move one; the pins move only
  by a change of `provision.sh`, as `box/build.md` says.
- **What the root holds, measured.** Build the image on the workstation (`box/build.sh` with
  a hub archive built from the checkout, as `box/build.md` describes), and list the 15 largest
  directories of the root by apparent size, the size of `hub-image.tar`, and pi-gen's own size
  and margin for the root filesystem. Compare with what P4-19 and P5-11 recorded, and name what
  grew.
- **Back under half the slot (4.51)**, with room to spare: the report gives the new root
  filesystem size, and the goal is at most 2900 MiB. In this order of preference:
  1. stop carrying what the box does not need: a package cache, documentation or locales that
     an earlier step left, a second copy of anything;
  2. carry the hub image compressed in the root, if `docker load` on the box reads that
     compression directly (trixie's Docker 29); the report says which compression and what it
     saves, and the first boot's load time on the Pi becomes a line on the manual list;
  3. only if those do not reach the goal: the report says what else would, and nothing else is
     changed. The slot size and the half rule stay as they are.
- **`box/build.md`** gives the new root size, and the pins table says the pins are held.
- **The release.** `docs/release.md` gets a sentence: a rehearsal that failed is tried again
  with the next tag (`v0.0.0-test.2`), and the failed tag, its hub image version on GHCR and
  its signatures stay until the clean-up.

Out: a different slot size; a change of pi-gen's pinned commit; moving the Docker pin to
29.10.2 (that is a deliberate change of its own, after this one holds).

## Acceptance

- `box/check.sh` green; a full local image build and `box/verify-image.sh` on it, all passed,
  with the counts in the report.
- The report gives the root filesystem's size before and after, and the 15 largest
  directories.

## Verify

```
box/check.sh
docker buildx build --platform linux/arm64 -f hub/Dockerfile -t bcentral-hub:dev-arm64 --output type=docker,dest=box/build/hub-arm64.tar .
box/build.sh --version 0.0.0-dev --hub-archive box/build/hub-arm64.tar
box/verify-image.sh <the image box/build.sh wrote>
```

The build takes about an hour and needs about 30 GiB of free disk. Run it detached and wait
for it, as the e2e runs are waited for; remove `box/build/` afterwards, keeping nothing of it
in the tree.
