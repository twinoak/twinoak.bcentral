# P4-13 — The board: a projector view of what the journal knows

**Depends on:** P4-06.

## Goal

One screen on the projector in the staff room that everyone looks up at: open points, radio
messages that have not arrived, the last things that happened, and whether the radio and the
box are alive — live, large, with no interaction. It is derived from the journal only; the
whiteboard stays the place for what the staff *think*.

## Why

First drill (2026-11-22): the staff wanted a shared point of reference instead of five
screens; the box's SSE stream makes it one more client.

## Read first

`docs/design.md` (tokens, type scale — the board uses them at projector size),
`docs/architecture-v2.md`, `contract/sync-api.openapi.yaml` (`/events`),
`tasks/phase-4/reports/P4-06.md` (the sync client and SSE handling), `store/journalView.ts`,
`store/handoverView.ts` (points, undelivered, quiet radios are already derived there).

## Scope

In:
- Route `#/board` (also linked from Settings → "Open the board"), full-viewport, no shell
  (no top bar, no nav), `F` or a button toggles browser fullscreen, cursor hidden after 3 s.
  Logs in like any client (the projector's browser enters the staff password once).
- **Header**: incident name (drill tint and the on-air word when a drill), the clock
  (large, from the box's time via a `Date` header on `/auth/me` — the projector PC's clock is
  not trusted), radio state chip, uplink chip (on a box), the operator on duty (latest
  handover note), and a **staleness indicator**: "live" while SSE heartbeats arrive, a
  full-width warning band after 30 s without one — on a projector nobody watches a small
  chip, so this is the one place a band is right (note it in `docs/design.md` "As built").
- **Columns**, three at ≥ 1600 px, stacked below:
  1. **Open points** (*Åbne punkter*): title, age, origin (who/time), oldest first; the
     count in the title; closed in the last 10 minutes shown struck through at the bottom,
     then gone.
  2. **Undelivered messages** (*Ikke leverede beskeder*): recipient, text (one line), state
     (waiting with attempt, given up), age; a running batch shows as one row with its
     progress (`12/25 delivered`).
  3. **Latest** (*Seneste*): the last 12 journal lines newest first — time, who, text, with
     the two-slot status column for outgoing radio messages — exactly the journal's rows at
     board size.
  A fourth strip at the bottom: **Quiet radios** (*Stille radioer*), the register entries
  with a radio not heard from in longer than the blind threshold, quietest first, as chips.
- **Type and density**: base 28 px (the design's scale ×1.75), two sizes via `?size=l|xl`
  for small rooms and big ones, high-contrast mode honoured, light background (projectors
  wash out dark themes), everything readable from 6 m: no text under 20 px.
- **Live**: every change arrives through the existing SSE client; relative times tick every
  10 s; no polling; a reconnect re-pulls since the last event id (P4-06's client does this —
  the board only subscribes).
- **No interaction** beyond fullscreen and size: no buttons, no links, no hover states.
- i18n complete; a screenshot at 1920×1080 added to the set.

Out: anything the staff would type on the board (that is the whiteboard); maps; charts.

## Acceptance

- With the hub and the fake companion: the board shows the walkthrough fixture's two points,
  the undelivered message and the latest lines; a point closed on a laptop disappears from
  the board within a second; a send-all drains visibly; stopping the hub shows the staleness
  band within 30 s and starting it clears the band and catches up without a reload.
- Readability check in the report: the 1920×1080 screenshot viewed at 25 % — every line still
  legible.
- `npm run check`, `lint`, `test`, `build` green; screenshots refreshed.

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run build && npm run screenshots
```
