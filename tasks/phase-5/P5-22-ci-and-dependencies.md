# P5-22 — CI and dependencies: one Node version, Dependabot sees every pin, the image job has room, a run-log push builds nothing

**Depends on:** —
**Model:** claude-opus-5-5

## Goal

Four things about the build itself that the reports and the first pushed run turned up. The
hub image builds the app on another Node than CI tests it on. Dependabot does not look at
several of the pinned images. The box image job needs about 30 GB and nobody has checked
that the runner has it. And since `run-all.ps1` pushes after every outcome, a commit that
only adds a line to the run log starts four workflows.

## Read first

`.github/workflows/*.yml`, `.github/dependabot.yml`, `.github/scripts/`, `hub/Dockerfile`,
every Dockerfile and compose file in the tree (`git ls-files '*Dockerfile*' '*compose*.yml'`),
the repository section of `box/check.sh` (it greps the workflows), `tasks/run-all.ps1` (what
it commits and pushes, and when), `SECURITY.md`, `tasks/phase-5/reports/P5-07.md`,
`P5-09.md` and `P5-11.md`, `docs/open-questions.md` 4.27 and 4.28.

## Scope

In:
- **One Node version (4.28).** `hub/Dockerfile` builds the app on `node:26` under a comment
  that says 22; the workflows test on 22. A `.node-version` file at the root names the
  major; every workflow's `setup-node` reads it (`node-version-file`); the Dockerfile's
  comment names the tag it pins; a check in `box/check.sh`'s repository section fails when
  the Dockerfile's major differs from the file. The version is 26. If a tool the project
  uses does not run on 26, the report names it and the one version becomes the highest on
  which everything runs, the Dockerfile included: one version is the rule, not the number.
  `engines` in the `package.json` files stay minimums and are not raised.
- **Dependabot sees every pin** (P5-09). The `docker` ecosystem does not read compose
  files. `.github/dependabot.yml` gets a `docker-compose` entry for every directory that
  holds a compose file with an image pinned by digest, and a `docker` entry for every
  directory with a Dockerfile that has none; the grouping and the ignores of the existing
  entries stay. A test (where the workflow checks live) lists those directories from the
  tree and fails when one is missing from the file. The report says which pins no ecosystem
  can follow (the cosign digest quoted in two documents) and which existing check holds
  them equal.
- **The image job has room** (P5-11). The `image` job's first step prints `df -h /`, removes
  what the build does not use (`/usr/share/dotnet`, `/usr/local/lib/android`, `/opt/ghc`,
  `/opt/hostedtoolcache/CodeQL`, and `docker image prune -af`), prints `df -h /` again, and
  fails with an `::error::` that names the number when less than 30 GiB is free.
  `box/check.sh` holds the step and the 30.
- **A run-log push builds nothing (4.27)**, and is still scanned. The build and test
  workflows (App, Hub, Box, E2E) get `paths-ignore` on `push` for
  `tasks/phase-*/RUN-LOG.md` and `tasks/phase-*/reports/*.log`; GitHub skips a workflow
  only when every changed file of the push matches, so the push that carries a task's merge
  still runs everything. The secret scan and the hooks test must run on **every** push,
  attempt logs included (a session's log is exactly where a secret-shaped string could
  turn up): if they are jobs of a workflow that now has a path filter, they move to a
  workflow of their own without one. `box/check.sh`'s workflow checks follow, and a new one
  holds that no path filter stands on the workflow with the secret scan.
- **The dependency graph** (found 2026-12-09): Dependabot alerts were switched on and
  inactive, because the repository's dependency graph was off, and
  `deploy/check-repo-settings.sh` did not notice. The script reports the dependency graph
  as a fifth setting, read the way GitHub's API offers it (the report says which call); its
  tests in `box/check.sh` gain the off case. If the API cannot say it without more than
  read access, `SECURITY.md`'s list of settings names it as the one checked by hand.
- **The lockfiles' open alerts** (2026-12-09: with the dependency graph on, Dependabot
  listed 12 open alerts, those read all in `app/package-lock.json`, development-only and
  transitive: `tinypool` and `cross-spawn` critical, `cross-spawn` high, `minimatch` and
  `glob` lower). `npm audit --audit-level=high` is clean in every directory with a lockfile
  (the task lists them), by updating the packages that pull the old versions in, or by an
  `overrides` entry with the reason beside it; never `npm audit fix --force`. The report has
  `npm audit` before and after for each lockfile, and the same for `dotnet list package
  --vulnerable --include-transitive` in `hub/`. The app, hub and e2e checks still pass.
- **`docs/decisions.md`** rows for these, `SECURITY.md` one sentence for the scan on every
  push.

Out: rulesets and tag protection (a repository setting, the maintainer's); CodeQL; the
content of `run-all.ps1`.

## Acceptance

- `box/check.sh`, app and hub tests green; `actionlint` clean on every workflow (the
  repository's own install script).
- The report lists, for each workflow, what a push of only `RUN-LOG.md` starts (expected:
  the secret scan and nothing else), and says that the proof is the first pushes after the
  merge: the reviewer reads them in the Actions list.

## Verify

```
box/check.sh
cd app && npm run check && npm run test
cd hub && dotnet build -warnaserror && dotnet test
npm run e2e
```
