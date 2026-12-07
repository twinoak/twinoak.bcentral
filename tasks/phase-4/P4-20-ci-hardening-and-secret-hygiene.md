# P4-20 — CI hardening and secret hygiene, verified

**Depends on:** P4-17, P4-19.

## Goal

The repository is public. Every layer that keeps a secret out of it and every supply-chain
pin is in place and proven: the hooks, the gitleaks configuration, the CI scans, the pinned
actions, and a CI job that is nothing but check-lint-test for the app (the GitHub Pages
deploy is retired — a hub client without a hub has nothing to deploy).

## Read first

`SECURITY.md`, `tasks/CONVENTIONS.md` ("Secrets"), `.gitleaks.toml`, `.githooks/*`,
`.github/workflows/*.yml`, `.github/dependabot.yml`, `tasks/phase-4/FOLLOWUPS.md` (the Pages
item), `tasks/phase-4/reports/P4-17.md` (the CI parts).

## Scope

In:
- **Hooks and config, verified**: `.githooks/pre-commit` and `pre-push` run under Git for
  Windows' `sh` and under Linux (`#!/bin/sh`, no bashisms — `shellcheck -s sh`); the index
  carries the executable bit (`git update-index --chmod=+x`); a CI job installs gitleaks,
  sets `core.hooksPath`, stages a file with a token-shaped value and asserts the pre-commit
  hook refuses it, then stages `test-…-not-real-…` and asserts it passes — the hook is
  tested, not trusted. `README.md` gets a "Working on this repository" section: install
  gitleaks, `git config core.hooksPath .githooks`, what the hook refuses and why.
- **Fixture rule, tested**: a test (in the hub tests or `box/check.sh`, decide and report)
  walks the fixture and example folders (`box/agent/golden/`, `contract/examples/`,
  `hub/BCentral.Hub.Tests/`, `app/src/**/*.test.ts`, `e2e/`) and asserts that every value
  assigned to a key named `token`, `apiKey`, `secret` or ending in `_TOKEN` / `_KEY` contains
  `not-real`; the existing fixtures already do (renamed 2026-12-07).
- **Workflows**: every `uses:` pinned to a full commit SHA with the version tag in a trailing
  comment (`actions/checkout@<sha> # v4.2.2`), Dependabot's `github-actions` entry keeps them
  moving; the gitleaks download in `hub.yml` verified against the release's
  `gitleaks_<version>_checksums.txt` with `sha256sum -c --ignore-missing`; `permissions:`
  at the top of every workflow, least privilege per job; `deploy.yml` becomes `app.yml`
  (check, lint, test, build, screenshots as an artifact; no Pages) and the Pages
  environment is removed from the repository settings (a reviewer step, noted);
  `box.yml` keeps the image build on dispatch and tags; the release workflow signs nothing
  yet (phase 5: cosign) — written as a follow-up, not done.
- **GitHub settings, checked**: a `deploy/check-repo-settings.sh` using `gh api` that prints
  whether secret scanning, push protection, Dependabot alerts and private vulnerability
  reporting are on for `twinoak/twinoak.bcentral`, exit 1 if any is off — the reviewer runs
  it with their own `gh` login; its output goes in the report.
- `docs/security.md` gets a short "The repository" paragraph pointing at `SECURITY.md` and
  the three layers; `docs/decisions.md` row.

Out: cosign signing of the image and the container (phase 5); history rewriting (nothing
real has ever landed — the one token-shaped fixture value was invented by P4-01 and renamed).

## Acceptance

- All workflows green on the branch (push to a `task/` branch triggers them — if the
  triggers only cover `main`, add `pull_request` and open no PR: say so in the report and
  run the equivalent commands locally); the hook-test job passes; `shellcheck -s sh
  .githooks/*`; the fixture test passes.
- Manual: `deploy/check-repo-settings.sh` with the reviewer's `gh` login reports all four
  settings on.

## Verify

```
shellcheck -s sh .githooks/pre-commit .githooks/pre-push
cd hub && dotnet test
box/check.sh
cd app && npm run check && npm run lint && npm run test
```
