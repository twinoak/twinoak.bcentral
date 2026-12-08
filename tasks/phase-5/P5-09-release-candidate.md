# P5-09 — Release candidate: a tag, both images, signatures

**Depends on:** P5-05, P5-11
**Model:** claude-opus-5-5

## Goal

`v1.0.0-rc.1` exists: the hub image on GHCR with its digest written into `deploy/`, the box
image built by the *Box* workflow on the tag with `verify-image.txt` as its record, both
signed with cosign, the box's A/B update bundle and its signature bundle attached (P5-11), and a
deployment README that installs on Debian 13.

## Read first

`.github/workflows/hub.yml` and `box.yml`, `deploy/README.md`, `deploy/env.example`,
`box/build.md`, the *Follow-ups* of reports P4-03, P4-08, P4-11, P4-19, P4-20 (the signing
line), `docs/decisions.md` (images by digest, never `latest`).

## Scope

In:
- The release workflow (on `v*`): builds and pushes the hub image, writes its digest into
  `deploy/env.example` by a pull request or a documented step (decide and report), builds the
  box image with that digest baked in, runs `box/verify-image.sh`, attaches `.img.xz`,
  `.sha256` and `verify-image.txt` to the GitHub release; `cosign sign` (keyless, GitHub
  OIDC) on the hub image and `cosign sign-blob` on the box image, with the verification
  commands in `deploy/README.md` and `box/build.md`; `deploy/docker-compose.yml`'s `caddy`
  pinned by digest.
- `deploy/README.md` on Debian 13 (Docker's `trixie` suite), the restore walkthrough re-read
  against the script; `hub/dev/Dockerfile.box-cert` on `debian:trixie-slim` (P4-19's note).
- The tag itself and the dispatch are the maintainer's: the task prepares the workflow and
  a `docs/release.md` with the exact steps (tag, wait, read the digest, verify the
  signatures, flash), and proves the workflow on a `v0.0.0-test` tag it then deletes — or
  reports that it cannot push tags and leaves the test to the maintainer.

Out: the deSEC delegation, the internet hub's host — the maintainer's.

## Acceptance

- The release workflow green on a test tag (or the reason it could not run, with the
  maintainer's steps); `cosign verify` of the test image passes as the README says;
  `box/check.sh` green.

## Verify

```
box/check.sh
cd hub && dotnet build -warnaserror
```
