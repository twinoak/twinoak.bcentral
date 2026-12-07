# P4-07 — End-to-end harness: hub + fake companion + browsers, no hardware

**Depends on:** P4-06.

## Goal

The phase-4 walkthrough runs as a script: a hub container, the fake companion, two
browser contexts, and assertions on what each screen shows — so every later task can prove
it did not break the table.

## Read first

`spec/ROADMAP.md` (phase-4 walkthrough), `app/scripts/screenshots.mjs`,
`hub/BCentral.Hub.FakeCompanion`, `tasks/phase-4/reports/P4-03.md` … `P4-06.md`.

## Scope

In:
- `e2e/` at the repo root: `docker-compose.e2e.yml` (hub built from the repo, fake companion,
  seeded staff password), `playwright.config.ts`, `walkthrough.spec.ts`:
  1. two contexts log in;
  2. A sends a message to a contact the fake knows → both see `sent`, then `delivered`
     (fake acks after 1 s);
  3. fake injects an incoming text → both see it as a new incoming row within 2 s;
  4. B types a note → A sees it;
  5. A sends to all (3 contacts, 0.5 s gap) → both see one batch row draining;
  6. hub container stopped → both show "not connected", B adds a note; hub started → A sees
     B's note;
  7. fake drops the companion link → both chips go disconnected; fake returns → connected.
  Plus a drill incident assertion (`ØVELSE ` prefix in the fake's received text;
  corrected 2026-12-07, P5-00: it said `ØVELSE #`, and text protocol v2 has no `#n`).
- `npm run e2e` at the root (a small root `package.json`) and a GitHub Actions job running
  it on amd64 with the hub image built in the job.
- Flakiness budget: deterministic waits on SSE events (poll the DOM with explicit
  expectations), no sleeps; the fake's timings are parameters.

Out: real hardware; the box.

## Acceptance

- `npm run e2e` passes locally and in the Actions job; a deliberate break (drop the inbox
  drain) fails step 3.

## Verify

```
npm run e2e
```
