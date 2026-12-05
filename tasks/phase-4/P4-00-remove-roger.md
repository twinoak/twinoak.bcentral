# P4-00 — Remove roger, `#n`, "close" and the journal folder from the app

**Depends on:** P3-09.

## Goal

The app matches text protocol v2: no `R`/`Rn` parsing, no human-confirmation state, no `#n`
on the air, no "Unconfirmed messages" list, no Close action. A radio message is pending →
sent → delivered, or given up. Everything that existed only to support confirmation goes,
and nothing that remains refers to it.

## Why

The first drill (2026-11-22): nobody sent `R`, the list of unconfirmed messages could not be
cleared, and the staff did not miss the state once it was explained what "delivered" means.
Decided 2026-12-05. The contract and `contract/examples/walkthrough.json` are already
updated; this task makes the app follow.

## Read first

`contract/text-protocol.md` (v2, short), `contract/journal.schema.json` (`message_out`,
`status_change`), `docs/decisions.md` (2026-12-05 rows), `app/src/store/incoming.ts`,
`outgoing.ts`, `status.ts`, `journalView.ts`, `handoverView.ts`, `lib/rowActions.ts`,
`components/StatusSlots.svelte`, `OpenItemsPanel.svelte`, `Timeline.svelte`,
`tasks/phase-3/reports/P3-03.md`, `P3-08.md`, `P3-09.md`.

## Scope

In — remove, then make the remaining code and copy consistent:
- **Numbering**: `seqNo` from types, store, compose (`outgoing.ts` no longer reserves or
  prefixes; the `#n ` prefix and its byte cost are gone; the drill prefix stays), the
  per-recipient counters in `meta`, the `#n` fixed prefix in the correction form (P3-02).
- **Roger**: `incoming.ts` roger rules and their tests; `roger` from the status type, the
  manual statuses (`manualStatusesFor("mesh")` becomes `given_up` only), the status column's
  third slot — the column has **two slots: sent · delivered** (P3-03's shapes otherwise
  unchanged; given up is `✕` in the delivered slot); `journalText`'s roger sentence;
  the "answered after close" history line.
- **Close** (P3-09): the `closed` status on messages, the Close action and its key `L`, the
  dash slot; `closed`/`reopened` stay for incidents and points.
- **Lists**: "Unconfirmed messages" (journal side card and handover list) becomes
  **"Undelivered messages"** / *"Ikke leverede beskeder"*: mesh messages whose status is
  `pending`, `sent` (waiting) or `given_up`, oldest first; a delivered message leaves the
  list. The handover's "given up" list stays (it is the subset needing a decision: retry,
  courier, give up for good — "for good" is now simply leaving it, so that third button goes
  too, or becomes "open a point"; decide and report).
- **Handover "send by courier"** on a given-up message (P3-07): unchanged.
- **i18n**: every key with `roger`, `bekræft*`, `unconfirmed`, `close`-for-messages, `seqNo`,
  `#n` removed or reworded in both files; the `?` overlay and `app/README.md` updated; the
  staff guide's sentence about delivered: "delivered means the message is on the recipient's
  radio; if it needs following up, open a point".
- **Journal folder (P1-04 mirror)**: removed entirely — the File System Access mirror
  (`store/mirrorFile.ts`, `mirror.svelte.ts`), the folder handle in `meta`, the Settings
  card, the status chip's folder state and the permission re-ask on start. The hub's data
  partition and its backups (P4-11) are the copy that matters; the browser keeps its
  IndexedDB cache so journaling without the box still works, and `navigator.storage.persist()`
  stays with its warning reworded to "this browser may clear its local copy; the box keeps
  the journal". Export (JSON) and print stay.
- **Print / export**: strips with two states; export unchanged in shape (the schema already
  has no `seqNo`).
- **Docs**: `docs/open-questions.md` §2 (open items newest/oldest) is closed as moot (the
  undelivered list is oldest first by definition); `docs/brainstorm-2026-10-28.md` gets a
  one-line note at the top of §5 pointing at text-protocol v2 (the rest stays as history).
- Tests: every removed rule's tests removed; new tests: a two-slot column for each state;
  the undelivered list membership; `walkthrough.json` (updated) round-trips and renders.
- `grep -ri "roger\|seqNo\|#n \|unconfirmed\|mirror\|journal folder" app/src` finds nothing but the
  archived comment that says it was removed.

Out: the hub (never had it); anything new.

## Acceptance

- The walkthrough fixture renders with two-slot columns and no confirmation anywhere; a
  delivered message is not in "Undelivered messages"; a given-up one is, with Retry.
- Compose sends the text as typed (drill prefix only); the byte counter reflects it.
- `npm run check`, `lint`, `test`, `build` green; screenshots refreshed.

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run build && npm run screenshots
```
