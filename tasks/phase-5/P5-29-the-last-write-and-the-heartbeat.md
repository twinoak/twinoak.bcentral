# P5-29 — The last write before a page goes, and a heartbeat that keeps its beat

**Depends on:** —

## Goal

Two places where the sync protocol does not do what it says.

- **A write made in the last 300 ms before a browser goes stays on that device** until the
  browser is opened again. The app pushes `LOCAL_WRITE_DELAY_MS` (300 ms) after a local write.
  P5-27 found that this was P5-23's first follow-up: a Close that never left its browser.
  Someone who closes an operation and shuts the lid has closed it on that tablet only; every
  other screen shows it open and offers no new one.
- **The contract promises a `heartbeat` every 15 s; the hub sends one only after 15 s in
  which nothing else was written to that stream** (`EventsRoute.cs` arms its timer again on
  every pass of the loop). A busy stream has none. The board takes the hub's time only from
  a heartbeat, so it waits 15 s after the last event (walkthrough step 1c: 15.1 s, P5-28) and
  says "this PC's clock" for as long as the stream stays busy.

## Read first

`app/src/sync/syncClient.svelte.ts` (`localWrite`, `LOCAL_WRITE_DELAY_MS`, the push, the
stream's reader and how it counts missed heartbeats), `app/src/sync/index.ts` (the
`visibilitychange` listener), `hub/BCentral.Hub/Events/EventsRoute.cs`, `Limits.Heartbeat`,
the hub's `EventsTests`, `contract/sync-protocol.md` (the event stream, "The board's clock",
the client's push step), `contract/sync-api.openapi.yaml` (the `heartbeat` row),
`app/src/components/IncidentSwitcher.svelte` (the "open for" duration),
`app/src/store/incidents.ts` (open since, P5-27), `e2e/walkthrough.spec.ts` step 1c and its
timings, `e2e/open-operations.spec.ts`, `tasks/phase-5/reports/P5-27.md` (follow-ups 1 to 3)
and `P5-28.md` (step 1c), `docs/open-questions.md` 4.45 and 4.46.

## Scope

In:
- **A page that is hidden sends what it holds at once (4.45).** On `visibilitychange` to
  hidden and on `pagehide`, the sync client starts its push in that same turn, without the
  300 ms, and the request is made with `keepalive` so that it outlives the page. A body over
  the limit `keepalive` allows is sent without it; the limit is a named constant with its
  source beside it. Whatever the handler needs is at hand when the event comes: nothing in
  it waits for the device's database before the request is made. A visible page keeps its
  300 ms.
- **Tests for it.** A client test: a local write, then the hidden event; the fake `fetch`
  has the push, with `keepalive`, before any timer runs. e2e: a browser presses Close on an
  operation and its page is closed at once (closed, not killed); a second browser reads the
  operation as closed and is offered a new one. The report says, per engine of the smoke
  spec, whether the push left.
- **The stream keeps its beat (4.46).** The hub writes a `heartbeat` when a stream opens,
  after the replay, and then every 15 s whatever else is written. The contract's two texts
  say "one when the stream opens, then every 15 s". The client's rule of two missed
  heartbeats is unchanged; a test holds that a stream with an event every second still gets
  its heartbeats. `EventsTests` reads the opening heartbeat where it reads the first message.
- **The board has the hub's clock at once.** The report gives step 1c's waits before and
  after; the walkthrough keeps printing them.
- **"Open for …" in the top bar** counts from when the operation has been open since (its
  latest reopening, else its creation), by the same function as P5-27's warning line.
- **A board in a second tab of the same browser** kept the "two open" line for more than
  20 s after the other operation was closed elsewhere (P5-27, seen once). Reproduce it: one
  browser with a journal tab and a board tab, the other operation closed from a second
  browser. The report names the cause. It is fixed here when the cause is how one tab learns
  what another tab's round stored; otherwise the report names the file and what is needed.

Out: a browser that is killed or loses power (the write is on the device and goes when it is
opened again); a different delay for a visible page; reading `Retry-After` in the client
(4.43 keeps the present rule).

## Acceptance

- App tests, lint, format check, hub tests and e2e green.
- The report gives, per engine, whether the hidden push left, and step 1c's waits before and
  after.

## Verify

```
cd app && npm run check && npm run lint && npm run format:check && npm run test
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
npm --prefix contract run lint
npm run e2e
```
