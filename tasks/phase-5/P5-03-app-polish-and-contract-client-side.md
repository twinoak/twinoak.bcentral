# P5-03 — The app's side of the tightening, and the polish list

**Depends on:** P5-02
**Model:** claude-opus-5-5

## Goal

The app follows P5-02's contract and the decisions of `docs/open-questions.md` §3 that are
the app's (3.1, 3.6, 3.12, 3.13, 3.14), and the small things the phase-4 reports listed
are done in one pass: renames, layouts, wording, the missing columns and buttons.

## Read first

`docs/open-questions.md` §3, `tasks/phase-4/reports/P4-02.md` (the contract changes),
the *Follow-ups* of P4-00, P4-06, P4-10, P4-13, P4-14, P4-18, P4-19 (the driver column),
`docs/design.md`, `tasks/CONVENTIONS.md`.

## Scope

In:
- **Decisions**: a given-up radio message whose reason is a courier handoff leaves
  "Undelivered messages" and the handover's given-up list (3.1); `closePoint` writes one
  release per assigned contact, reopening assigns nothing (3.6); the factory reset wants an
  export downloaded in the last 10 minutes or the typed phrase "uden eksport" (3.12);
  "Renew now" shows the days left and refuses with more than 60 days left unless pressed
  twice within a minute, and says Let's Encrypt allows five duplicates a week (3.13); the
  board shows the open operation and ignores the browser's selection (3.14).
- **Contract**: the validator reads P5-02's patterns from the schema; the invitation caps'
  429 is a sentence on the "Let someone in" card; `Device.sessions` in the devices table;
  `certificate.email` as a wizard field; `gapSeconds` as a number in the queue page's
  estimate.
- **Polish**: `OpenItemsPanel.svelte` → `UndeliveredPanel.svelte` (and its hook);
  `DATABASE_VERSION` 3 with a migration that drops the folder handle and the `seqNo:*`
  counters; the handover's incoming column no longer wraps three words to a line; the copy
  of `journal.undelivered.paused` and `send.noRadioQueue` (one action, one sentence); the
  Points card's title and filter buttons at 320 px; a Point select on "Send to all";
  `hubRadio.cancel` as a button on the queue row; the queue page's "earliest" from the hub's
  per-message estimate when the hub serves one, else as today; the status page's
  *Interfaces* table shows `driver`; the wizard's done screen stops polling and says "the
  box has switched — open the new address"; the board at `xl` below 2200 px stacks the
  latest column; the band's lost-stream sentence; the quiet strip wraps to a second line.
- `app/vite.config.ts`: the default base is `/` (the hub's), `PAGES_BASE` goes, the preview
  URL and `scripts/screenshots.mjs` follow, `docs/decisions.md`'s 2026-10-29 row gets a
  reversal row.
- i18n: every new or changed key in both files; the Danish listed in the report for P5-08.

Out: the Danish review itself (P5-08); multi-point messages (3.7, kept at one).

## Acceptance

- `npm run check && npm run lint && npm run test && npm run build` green; the screenshot
  set regenerated in the foreground; `npm run e2e` green (the harness's step for the courier
  handoff and the point close updated).

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run build && npm run screenshots
npm run e2e
```
