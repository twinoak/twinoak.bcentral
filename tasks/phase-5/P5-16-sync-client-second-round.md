# P5-16 — The sync client, second round: failover right after pairing, a device's own edits, refusals shown

**Depends on:** P5-15

## Goal

Three things an operator would trip over in the first week. A laptop that was on the box
when it was paired cannot fall back to the internet hub until it happens to write something
(P5-07, fix-next). A device's own register edit can come back as "replaced" (P5-01, P5-02,
P5-03). And when a hub refuses something, the operator sees a number and nothing else
(P5-10).

## Read first

`app/src/sync/syncClient.svelte.ts`, the hub list and failover code, the sync chip and its
popover, the enrol card, `app/src/test-support/fakeHub.ts`, the IndexedDB open/upgrade code,
`contract/sync-api.openapi.yaml` (`/auth/me`, the `peer` event, the push answer,
`RejectedObject`), `contract/sync-protocol.md`, how the box's `Content-Security-Policy`
header gets its `connect-src` (the hub or `box/caddy/`), `e2e/` scenario 12c (the two-hub
failover) and how the harness treats the CSP, `tasks/phase-5/reports/P5-01.md`, `P5-02.md`,
`P5-03.md`, `P5-07.md`, `P5-10.md`, `docs/open-questions.md` 4.2, 4.3 and 4.5.

## Scope

In:
- **A live client learns a new hub at once.** On a `peer` event that names a hub not in the
  client's hub list, the client reads `/auth/me` again (one request, not a sync round) and
  takes the list from it. A client that only listens — the board, a laptop nobody types on —
  then has the internet hub in its list right after the pairing. Test with the fake hub.
- **The page's own CSP (4.5).** A page loaded before the pairing carries a `connect-src`
  without the internet hub and would be refused it. When the hub list gains an origin that
  was not in it when the page was loaded: `#/board` reloads itself at once; every other page
  shows one notice, "Genindlæs for at kunne skifte til internet-hubben", with a Reload
  button, and the sync popover says the same until the reload. No page on which someone can
  type is reloaded by itself. e2e scenario 12c runs with the CSP **enforced** (the harness
  stops bypassing it there) and shows both halves: refused before the reload, failing over
  after it.
- **The radio chip without a session** (P5-07): a client that is logged out shows the radio
  as not known, never the last state it saw ("Forbundet" on a password card).
- **A device's own edits (4.2).** The hub stamps `updatedAt` on ingest and the hub that
  received an object last wins; that stays. The client follows the hub's stamp: on a push's
  acceptance the local copy takes the stamp the hub gave it (the push answer carries
  `{id, updatedAt}` for each accepted incident and register object; add it to the contract
  if it is not there), the written-here flag is cleared on that acceptance, and the
  "replaced" toast appears only when what came back differs in content from what this device
  last wrote. Locally, an edit not yet pushed wins over anything pulled; between pulled
  versions the hub's stamps decide. A test for each sentence.
- **The Devices line (4.3)**: Settings shows the association's devices by name and state
  (enrolled, revoked). No "last seen" on that line; the admin's list keeps its own.
- **Refusals shown** (P5-10): the sync popover's "rejected" number opens a list, newest
  first: the object's kind, its time, its first 60 characters and the hub's reason as a
  sentence. Every value of the contract's reason enum has a sentence in both languages; a
  test walks the enum in the contract and fails on a missing key. `key_rotated` reads: this
  device's key was replaced more than seven days ago; the entry stays on this device and in
  the export.
- **The enrol card** (P5-10): when the answer's device id differs from the one this browser
  held, the card's done state says that this browser is now a new device, with both names,
  and that the old one is still in the list.
- **An old tab holds the database upgrade** (P5-03): on IndexedDB's `blocked` the app shows
  a full-width notice, "Luk andre faner med BCentral, eller genindlæs dem", until the
  upgrade runs; an old tab that receives `versionchange` closes its connection and shows the
  same notice with a Reload button. Test with the fake IndexedDB's events.

Out: the peer pull's watermark with a second box (phase 5b); the hub answering `known`
before it judges a signature (P5-17); plural forms (P5-21).

## Acceptance

- App tests, hub tests and e2e green; scenario 12c's log shows the CSP refusal and the
  failover after the reload.
- The report shows the rejected list and the reload notice as screenshots.

## Verify

```
cd app && npm run check && npm run lint && npm run test
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
npm run e2e
```
