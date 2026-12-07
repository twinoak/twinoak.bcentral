# P5-01 — Sync client defects the harness has been working around

**Depends on:** —

## Goal

The known defects of the app's sync client (reports P4-07, P4-13, P4-16, P4-18) are fixed and
the e2e harness proves it by *not* reloading any more: a newcomer who joins with a code, a
device that logs in with the password, a browser enrolled with the admin password, a rotated
key — all sync at once; a radio action right after a local write works; an incident created
elsewhere is offered without a reload.

## Read first

`tasks/phase-4/reports/P4-07.md` (the first three follow-ups), `P4-13.md` (the clock, the
projector's "Not logged in"), `P4-16.md` (the re-enrolment reload), `P4-18.md` (the admin
enrolment reload), `app/src/sync/index.ts`, `app/src/sync/client.ts`, `app/src/auth/*`,
`app/src/components/IncidentSwitcher.svelte`, `e2e/walkthrough.spec.ts`,
`e2e/first-device.spec.ts`, `tasks/CONVENTIONS.md` (plain async/await; nothing fuzzy).

## Scope

In:
- `auth.enrol()`, `loginWithPassword()`, the admin enrolment and the re-enrolment all end in
  `sync.syncNow()` (one path, not four copies); a first round that ends `loggedOut` keeps the
  client alive so a later login restarts it without a page load.
- A radio action (`/radio/send`, send-all, give-up, retry) first flushes the coalesced push
  (`sync.localWrite` → push → the action), so an incident or a contact created a moment ago is
  known to the hub; the MeshCore tab's 404 sentence names the incident when the incident is
  what the hub does not know.
- `IncidentSwitcher` re-reads its list on `sync.revision()`; the journal shows a loading state
  instead of the "closed" flash until the entries are in (P4-17's follow-up).
- The board's clock: the SSE heartbeat's `at` is the clock's source (every 15 s, on whichever
  hub the stream is on); the `Date`-header read goes.
- `sync.registerReplaced` toasts only for an entry this device had edited (a "written here"
  flag on the local register row), never on the first pull of an older local copy.
- The hub's CORS policy admits its own origin (or the `CORS policy execution failed` log line
  goes) — the one hub change in this task.
- `/sync/devices` is pulled and a "Devices" line under Settings → Hub lists the enrolled
  devices (name, vouched by, last seen) read-only.
- e2e: every `page.reload()` that stood in for these defects is removed (`walkthrough.spec.ts`
  test 1 after B's enrolment, `pickIncident`, `first-device.spec.ts` F2, the board driver);
  the specs' comments that named the workaround go with them.

Out: queuing radio actions for when the box is back (the contract: no radio action offline);
the register's conflict UI.

## Acceptance

- `npm run e2e` green with zero `reload(` calls in `e2e/*.spec.ts` (`git grep -c "reload("
  e2e/` is 0); the unit tests cover the restart path (a logged-out client, a login, a round
  within a second); hub tests green.

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run build
cd hub && dotnet test
npm run e2e
```
