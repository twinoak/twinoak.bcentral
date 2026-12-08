# P5-11 — Box updates: A/B root, releases listed from GitHub, signatures checked, one button

**Depends on:** P5-05

## Goal

A box updates itself without losing anything and without anyone carrying a file to it. The
box's portal lists the releases published on GitHub, an admin picks one and presses
**Install**; the box downloads the release's root-filesystem bundle, checks that it was built
and signed by this repository's own release workflow, writes it to the root slot it is not
running from, reboots into it on trial, and keeps it only if it comes up healthy — otherwise it
falls back by itself. `/data` (the journal, the certificate, the devices, the configuration) is
never touched by an update. A full re-flash with Raspberry Pi Imager is for new boxes only.

## Read first

`box/build.md`, `box/pi-gen/*`, `box/provision.sh`, `box/verify-image.sh`, `box/agent/*`,
`box/systemd/*`, `.github/workflows/box.yml` and the release workflow (P5-09 prepares
signing — read its task file; if P5-09 has not run, this task adds the signing it needs to
the box workflow itself), `contract/sync-api.openapi.yaml` (`/box/*`),
`contract/sync-protocol.md` ("Box lifecycle"), `docs/security.md` ("On the box"),
`docs/box-hardware.md`, the Pi 5 bootloader documentation on `autoboot.txt` and `tryboot`
(`tryboot_a_b`), the sigstore/cosign documentation on keyless verification of a blob with a
bundle (`cosign verify-blob --bundle --certificate-identity … --certificate-oidc-issuer …`).

## Scope

In:
- **Partition layout** (new boxes; no box is deployed yet, so no migration of an old
  layout): a small FAT `autoboot` partition with `autoboot.txt` (`tryboot_a_b=1`), two slots
  each with its own boot partition and root partition (A and B), and `/data` last, grown at
  first boot as today. `box/build.sh` and `postrun.sh` produce it; `box/verify-image.sh`
  checks it; the full `.img.xz` ships with slot A populated and slot B empty. Decide and
  report the sizes (a root slot must hold the root with room for the next ones: at least
  2× today's root) and whether each slot carries its own boot partition (the tryboot A/B
  mechanism expects that) or the slots share one.
- **The update bundle**: the release workflow (on a `v*` tag) produces, beside the full
  image, `bcentral-box-<version>.update.tar` — the slot's boot files and root filesystem
  image (compressed), a `manifest.json` (`version`, `imageVersion`, `hubDigest`,
  `schemaVersion` of the hub's store, `minFromVersion` if any, sizes and SHA-256 of each
  part), and the bundle is signed **keyless with cosign from the workflow's GitHub OIDC
  identity**, the signature bundle attached to the release as
  `bcentral-box-<version>.update.tar.sigstore.json`. No private key exists anywhere.
- **Checking for updates, on the box, with no import and no account**: the agent asks
  GitHub's public API for the repository's releases
  (`GET https://api.github.com/repos/twinoak/twinoak.bcentral/releases`, unauthenticated, at
  most once an hour and only while the uplink is up, `ETag`/`If-None-Match` so a repeat is
  free) and keeps the list of releases that carry both the update bundle and its signature
  bundle, with tag, name, date, prerelease flag and the release notes' text. The repository
  is a setting in `box.json` (`updates.repository`, default `twinoak/twinoak.bcentral`, a
  fork sets its own). Nothing is downloaded until someone asks.
- **The portal** (Settings → Box → Updates, admin only): the running version and slot; the
  list from the box (newest first, prereleases only behind "show test releases"), each with
  its notes and a state: *installed*, *newer*, *older*, *cannot install* (its
  `schemaVersion` is older than the data on this box — the old version would refuse the
  journal — or `minFromVersion` is above the running version), with the reason; **Install**
  on one of them; while an operation is open the button asks for a typed confirmation
  ("Indsatsen er åben — opdatér alligevel"). Progress (downloading n of m MB, verifying,
  writing, rebooting) comes over the existing `box` event; the last update's outcome stays
  on the page.
- **Installing, as the agent (root), step by step, every step refusing on the first
  failure**: check free space on `/data`; download the bundle and its signature bundle to
  `/data/update/` (resumable with `Range`, from the release asset URLs the API gave, HTTPS
  only, `github.com` and `objects.githubusercontent.com` added to the box's egress rule if
  the output chain needs it); **verify** with a pinned cosign binary in the image
  (checksum-verified at image build): the certificate identity must be this repository's
  release workflow on a `refs/tags/v*` ref
  (`https://github.com/<repository>/.github/workflows/<release workflow>.yml@refs/tags/<tag>`),
  the issuer `https://token.actions.githubusercontent.com`, the transparency-log inclusion
  proof from the bundle, and the tag in the certificate equal to the tag the admin picked;
  then the manifest's SHA-256 for each part; then write the inactive slot's boot and root
  partitions, read them back and compare the hash; set the trial boot (`tryboot` for the
  inactive slot, once); **back up the hub's store** (`bcentral backup` to `/data/backups/`,
  P4-02's operation) right before the reboot; reboot.
- **Trial and commit**: on a trial boot a `box-update-commit` unit waits (up to 5 minutes)
  for the hub's `/healthz`, the agent's first `status.json` and, if a companion is plugged
  in, the radio's `connected` — then makes the slot permanent (`autoboot.txt`'s default) and
  records the outcome. Anything else — a timeout, a crash, the watchdog — reboots, and the
  bootloader's tryboot rule returns to the old slot by itself; the old slot's agent sees the
  failed trial and reports it ("v1.1.0 did not come up; still on v1.0.0"). Nothing on
  `/data` is touched by the failed slot except what its hub wrote, which is why the backup
  is taken first and why the hub's migrations refuse to run on a store newer than they know
  (a test: an older hub opening a newer store exits with a clear error, never writes).
- **Rollback by choice**: an *older* release whose `schemaVersion` the data allows can be
  installed the same way; the previous version stays in the other slot until the next update.
- **Contract**: `GET /box/updates` (the list, the running version, the last outcome),
  `POST /box/updates/install {tag, confirmOpenOperation?}` (202; 409 `update_running`,
  `operation_open`, `cannot_install` with the reason; 503 `no_uplink`), `POST
  /box/updates/check` (refresh now); `BoxStatus.update` block (`state`, `progress`, `tag`);
  `box.json`'s `updates.repository`; all admin, home association only, the hub writes a flag
  file and the agent does the work (as `/box/apply` today).
- **Security** (`docs/security.md`, "On the box"): an update is accepted only with a valid
  keyless signature from this repository's release workflow on a tag; the identity is pinned
  in the image, not read from the network; a compromised GitHub account that can push a tag
  can publish an update — the release workflow runs only on tags pushed by the maintainer, the
  repository's tag protection rule (`v*`) is the reviewer's step, and the threat model gets
  the row. `docs/decisions.md` row; `box/build.md` and the staff guide's "updating the box".
- **Tests**: the agent's release-list parser on recorded API responses (fixtures, including
  a release without the bundle, a prerelease, a draft); the decision table for *newer /
  older / cannot install*; the verifier against a **real** signed test bundle produced by a
  workflow run on a test tag (or, if no tag can be pushed from the session, against
  sigstore's published test vectors with a fixture identity, and the live check on the
  reviewer's list); a wrong identity, a wrong tag, a changed byte and a missing signature each
  refused; the slot logic and the commit unit with a fake bootloader directory in
  `box/check.sh`; the hub's "newer store" refusal.

Out: updating the internet hub (it is a container on a VM: `docker compose pull` by the new
digest, as `deploy/README.md` says); delta updates; automatic installation without an admin
pressing the button (a box never updates itself unasked — only the *check* is automatic).

## Acceptance

- `box/check.sh` green with the new layout and the update sections; agent and hub tests
  green; the release workflow produces the bundle and its signature bundle on a test tag
  (or the reason it could not, with the maintainer's steps).
- Manual (real Pi 5, two releases on GitHub): from the portal, install the newer one — the
  journal, the certificate, the devices and the pairing are all still there afterwards; pull
  the power during the write — the box comes back on the old slot; install a release built to
  fail its health check (a test tag whose hub exits at once) — the box returns to the old
  slot by itself and the portal says so; install the older one back.

## Verify

```
box/check.sh
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run test
```
