# P5-31 — Two dependency majors, TypeScript 7 held back, and the captures the fourth round left

**Depends on:** P5-29, P5-30
**Model:** claude-opus-5-5

## Goal

Three Dependabot pull requests of 2026-12-10 cannot be merged as they are, each for a reason
a person has to deal with once: `@eslint/js` 10 (#44: `npm run lint` fails),
`prettier-plugin-svelte` 4 (#46: `npm run format:check` fails) and TypeScript 7 (#48:
`npm ci` does not resolve). Beside them, the fourth round's reports left screens without a
capture and three strings nothing uses.

## Read first

`app/package.json`, `app/eslint.config.js`, `app/.prettierrc`, `.github/dependabot.yml` (the
`vite-stack` group and why it exists, `docs/open-questions.md` 4.38), the three pull
requests' failing steps as named above, `app/scripts/screenshots.mjs` and the screens test
(P5-25), `tasks/phase-5/reports/P5-27.md` … `P5-30.md`, `docs/open-questions.md` 4.48,
`tasks/RUNBOOK.md` (what CI runs is part of every verify).

## Scope

In:
- **`@eslint/js` 10.** The bump, and what its recommended rules now report is fixed in the
  code. A rule is switched off only with a line beside it that says why.
- **`prettier-plugin-svelte` 4.** The bump, then `npm run format`. The reformatting is a
  commit of its own on the task branch (its subject starts with the task id too), so the
  rest of the diff stays readable.
- **TypeScript 7 is held back (4.48).** `.github/dependabot.yml` ignores the major for
  `typescript` in `/app`, with a comment that names what refuses it. The report names the
  package or packages whose peer range refuses 7, from `npm ci`'s own output in a scratch
  copy, and says what to look for before the line is taken out again.
- **Two more groups in `.github/dependabot.yml`**, majors included, as `vite-stack` is:
  `eslint-stack` (`eslint`, `@eslint/*`, `typescript-eslint`, `eslint-plugin-*`,
  `eslint-config-*`, `globals`) and `prettier-stack` (`prettier`, `prettier-plugin-*`).
- **Captures** in `screenshots.mjs`: the sync popover's refused list with a row that names
  its hub and "Try again" on an operation's row; the wizard's stick step while it reads and
  after no answer; whatever P5-29 and P5-30 added to a screen (the radio page's line). The
  full run is committed.
- **Three unused strings** (`journal.incident.state.open`, `register.unknownLabel`,
  `portal.setupMode`) are removed from both catalogs, with `npm run check` and the tests as
  the judge. One that turns out to be used stays, and the report says where it is used.
- **The manual list** is held against what the reports of P5-29 and P5-30 say no machine
  showed. Each is a line; none is ticked.
- **The ledgers.** `docs/open-questions.md` 4.48 marked ended; `tasks/phase-5/FOLLOWUPS.md`
  lines that this round ended are ticked; `README.md`'s status says the fifth round has run.

Out: TypeScript 7 itself; any other major; the Hubs table's Danish header.

## Acceptance

- App check, lint, format check, tests, the screenshots run, hub tests, `box/check.sh` and
  e2e green.
- The report lists every lint finding the new rules made and what was done about each.

## Verify

```
cd app && npm ci && npm run check && npm run lint && npm run format:check && npm run test && npm run screenshots
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
box/check.sh
npm run e2e
```
