# P5-34 — The box's own Docker setup, tested before hardware

**Depends on:** —

## Goal

The first boot on the real Pi (2026-12-19, `v0.0.0-test.2`, box `test1`) failed four times
before the hub answered, and every fault had passed every check:

1. `box/udev/7x-*.rules` imported `ID_PATH` and compared it on one line. udev evaluates the
   match keys before `IMPORT{builtin}`, so no rule matched: the built-in radio kept `wlan0` and
   the box had no AP. (Fixed by hand: the import is a line of its own.)
2. Docker 29 starts on the containerd image store, where `docker image inspect '{{.Id}}'` is the
   manifest's digest, not the config's. `box-hub-image` therefore removed the right hub image at
   every boot. P5-33's report predicted it. (Fixed by hand: `daemon.json` keeps the classic
   store, `"containerd-snapshotter": false`.)
3. docker0 took 172.30.0.0/24 from `daemon.json`'s address pool, the hub network's fixed subnet,
   and compose could not create the hub's network. (Fixed by hand: the pool is 172.29.0.0/16.)
4. Compose interpolated the `$` of the setup passphrase hash in `/data/box/hub.env`, so the setup
   login always failed. (Fixed by hand: `format: raw`.)

CI never runs the box's udev rules, never starts Docker with the box's `daemon.json`, never
loads the baked hub archive, and never brings up the box's compose project. This task makes it
do all four, so the next fault of this kind fails a pull request instead of a first boot.

## Read first

`box/check.sh` (how `--docker` runs two containers, one `--privileged`), `box/check/Dockerfile`,
`.github/workflows/box.yml`, `box/docker/daemon.json`, `box/bin/box-hub-image`,
`box/bin/box-hub`, `box/bin/box-data`, `box/compose/`, `box/udev/`, `box/bin/box-ap-radio`,
`box/build.sh` (how the hub archive and `BCENTRAL_HUB_IMAGE_ID` are made),
`tasks/phase-5/reports/P5-33.md` (the containerd follow-up), `tasks/phase-5/FOLLOWUPS.md`
(the 2026-12-19 lines), `docs/open-questions.md` 4.52.

## Scope

In:
- **The box's Docker, started for real.** A new mode of `box/check.sh` (and its container, run
  `--privileged` like the loop mount; Docker in Docker) that:
  - starts `dockerd` with the box's own `box/docker/daemon.json` (the data root in a temporary
    directory);
  - builds a hub image from the checkout (amd64 is fine in CI), saves it as the box does
    (`docker save | gzip`), writes an `image.env` the way `box/build.sh` does, and runs
    `box/bin/box-hub-image` against it: it must say `loaded and verified`. A second run must say
    present without loading again. A tampered archive (one byte of the config changed) must be
    refused;
  - runs `box-data` and `box-hub` (stand-ins only where a box path cannot exist in a container,
    each named in the report) so the box's compose project comes up, with a `hub.env` whose
    hash holds `$`; the hub's health check must pass, and a setup login with the documented
    passphrase must answer what the contract says for a box in setup mode without the presence
    window (and, with `/data/presence` written, a session);
  - fails with the step's name when any of that does not hold.
- **The image check does not depend on the image store (4.52).** `box-hub-image` verifies the
  archive itself before it loads it: the config blob named in the archive's `manifest.json` has
  the sha256 `BCENTRAL_HUB_IMAGE_ID`, and Docker's load checks every layer against the config's
  `diff_ids`. After a verified load it records what Docker reports as the id in a file under
  `/data`, and later boots compare against that record. The test above runs with the classic
  store and again with `"containerd-snapshotter": true`; both pass. `daemon.json` keeps the
  classic store all the same.
- **The udev rules, evaluated.** `box/check.sh` runs `udevadm test` on each rule file against
  a wifi netdev: a `mac80211_hwsim` radio when the runner's kernel offers the module, with
  `ID_PATH` set as on the real Pi (the platform paths of the two USB ports and of the SDIO
  host), and asserts the name each rule assigns. Where the kernel does not offer `mac80211_hwsim`,
  the check says it was skipped and why, and the static check of 2026-12-19 (no line imports
  and compares) still runs. The report says which happened on GitHub's runner.
- **The hub's stop** (P5-31's follow-up): the box's compose gives the hub a `stop_grace_period`
  of 30 s, so the inbox's last try and its report line are not cut by Docker's kill.
- **CI.** The Box workflow runs the new mode on every push and pull request that touches `box/`,
  `hub/` or `contract/`.

Out: an ARM emulator for the image; the AP's radio (no hostapd in CI); the certificate.

## Acceptance

- `box/check.sh` green, the new mode included, locally on the workstation and on GitHub's runner.
- The report shows each of the four faults of 2026-12-19 reintroduced on a scratch branch and
  failing the new check, with the line that fails, and then removed again.

## Verify

```
box/check.sh
cd hub && dotnet build -warnaserror && dotnet test
```
