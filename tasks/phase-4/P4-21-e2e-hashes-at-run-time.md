# P4-21 — No password-hash literal in the tree: the e2e stack hashes at start

**Depends on:** P4-20.

## Goal

GitHub's secret scanning flagged `e2e/docker-compose.e2e.yml` (alert #1, 2026-12-07): seven
`pbkdf2-sha256$600000$…` literals — hashes of the e2e fixture passwords. They are harmless
(the passwords they hash are fixtures in `e2e/support.ts`), but by `tasks/CONVENTIONS.md`
("Secrets") nothing in the tree may look like a credential, and push protection will refuse
the next one. After this task no hash literal exists anywhere in the repository: the e2e
stack computes its hashes when it starts, from the fixture passwords, with the hub's own
`hash-password` command, and a test keeps it that way.

## Read first

`tasks/CONVENTIONS.md` ("Secrets"), `SECURITY.md`, `e2e/run.mjs` (it already makes the
internet hub's self-signed certificate at start — the hashes belong in the same step),
`e2e/docker-compose.e2e.yml`, `e2e/support.ts` (the fixture passwords), `hub/README.md`
(`hash-password`), `tasks/phase-4/reports/P4-20.md` (the fixture-rule test and its open
question about `password`-named keys).

## Scope

In:
- `e2e/run.mjs`: before `docker compose up`, run `hash-password` in the e2e hub image once per
  fixture password (staff, admin, setup) — `docker run --rm -i bcentral-hub:e2e hash-password`
  with the password on stdin — and write `e2e/.env` (already ignored by `*.env`) with
  `E2E_STAFF_HASH`, `E2E_ADMIN_HASH`, `E2E_SETUP_HASH`; the compose file reads
  `${E2E_STAFF_HASH}` etc. (`env_file` or compose's own `.env` lookup — decide and report);
  the fixture passwords are defined **once**, in `e2e/support.ts`, and `run.mjs` imports them
  from there (no second copy). A `$` in a hash is quoted correctly for compose (the literal
  used `$$`); a test of the interpolation proves the hub starts and the e2e login works.
- The seven literals removed from `e2e/docker-compose.e2e.yml`; `hub/dev/docker-compose.yml`
  and `deploy/hub.env.example` checked: the example keeps its `…` placeholder, the dev compose
  keeps reading the shell.
- **The rule, tested**: P4-20's fixture test gains a second assertion — no file in the tree
  (documentation and `*.md` excepted, where the format is explained with `…` in place of
  the values) contains a string matching `pbkdf2-sha256\$\$?600000\$\$?[A-Za-z0-9+/=]{8,}`;
  `.gitleaks.toml` gains a custom rule with the same regex (id `bcentral-password-hash`,
  description "A password hash literal; the e2e stack computes its hashes at start"), so the
  pre-commit hook refuses the next one before GitHub has to. `tasks/CONVENTIONS.md` ("Secrets")
  gets the line: *no password hash literal in the tree; hashes are computed where they are
  used.* P4-20's open question about `password`-named keys is answered in the report: the
  diceware fixture passwords stay (they are not secrets and are not flagged), hashes do not.
- `.gitleaksignore`: the seven historical fingerprints of these literals (commit `5cb395e`
  and whichever later commits carry them), with the header's wording, so CI's whole-history
  scan stays green; `docs/decisions.md` row; the GitHub alert is closed by the reviewer as
  "used in tests" with the reason in the report.

Out: changing the hub's `hash-password` cost or format; the fixture passwords themselves.

## Acceptance

- `npm run e2e` green with no hash literal in the repository (`git grep -E
  'pbkdf2-sha256\$\$?600000\$\$?[A-Za-z0-9+/=]{8,}' -- . ':!*.md'` prints nothing); the
  fixture test and the gitleaks rule both refuse a planted literal (a test for each);
  `.github/scripts/test-hooks.sh` gains the hash case.
- Manual: the reviewer closes secret-scanning alert #1 as "used in tests".

## Verify

```
git grep -nE 'pbkdf2-sha256\$\$?600000\$\$?[A-Za-z0-9+/=]{8,}' -- . ':!*.md' ; test $? -eq 1
npm run e2e
cd hub && dotnet test
box/check.sh
```
