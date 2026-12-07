# P5-07 — e2e harness growth and CI speed

**Depends on:** P5-01, P5-03
**Model:** claude-opus-5-5

## Goal

The harness covers the board and the two-hub failover, carries no reload workarounds, runs
on every task branch, and the CI run is minutes shorter because the images are cached.

## Read first

The *Follow-ups* of reports P4-06, P4-07, P4-13, P4-17, P4-20, P4-21; `e2e/*`,
`.github/workflows/*.yml`, `docs/open-questions.md` §3 (3.15).

## Scope

In:
- **Scenarios**: a third browser context on `#/board` in the walkthrough (the chips, the
  assignments, the band when the stream drops); the two-hub failover (the box blocked → "via
  internet hub" → a note written there arrives at the box when it is back) — the e2e
  internet hub already runs Kestrel HTTPS (P4-12), so pairing over `https://` works in the
  stack; U3's 20-second code lifetime moves to a hub of its own in the compose file so every
  other hub keeps the contract's number (P4-17's open question).
- **Workarounds**: with P5-01 merged, `git grep -c "reload(" e2e/` is 0 and the comments that
  named the defects are gone.
- **CI**: `docker/build-push-action` with `cache-from: type=gha` for the hub and the fake
  images before `npm run e2e`; task branches run check, lint, unit tests and hub tests on
  every push (`push: branches: [main, "task/**"]` on `app.yml` and `hub.yml`'s test job),
  e2e, Pebble and the image stay on `main` and pull requests (3.15); one browser install
  step shared by `app.yml` and `e2e.yml`; `actionlint` as a CI step (the binary by checksum,
  like gitleaks); the CI run's wall time before and after in the report.
- **Hygiene**: `e2e/` linted and formatted by the app's ESLint and Prettier (the config
  widened, or a root run); `npm run format:check` made runnable in CI (`.prettierignore` for
  the README, one `npm run format` commit, listed); `hub/dev/docker-compose.yml` points at
  the e2e stack with `E2E_KEEP=1` instead of describing it twice, and gains the `.env`
  arrangement for its hashes; `run.mjs` deletes `e2e/.env` on `down`.
- **Screenshots**: the capture folder moves from `tasks/phase-2/reports/screens/` to
  `docs/screens/` (every reference updated: the reports keep their text with a note at the
  top of the folder); a seeded `generateSecret` and a fixed PDF date in `screenshots.mjs`
  so the set is reproducible — but CI still only uploads it (a byte comparison is a later
  decision).

Out: the hub's logic; new app features.

## Acceptance

- `npm run e2e` green with the two new scenarios; the task-branch CI proven by this task's
  own branch run (link it in the report); the cached image build measured.

## Verify

```
npm run e2e
cd app && npm run lint && npm run format:check
```
