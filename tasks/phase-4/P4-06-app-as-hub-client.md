# P4-06 — The app as a hub client

**Depends on:** P4-05.

## Goal

The browser stops owning a radio and starts being one of several clients of the hub: it
logs in once, syncs its local journal both ways, shows what the hub's radio is doing, sends
through the hub, and keeps working on its cache when the hub is away. iPads are now full
clients.

## Read first

`docs/architecture-v2.md` ("Who writes what", "Sync"), `contract/sync-api.openapi.yaml`,
`contract/sync-protocol.md`, `app/src/store/` (what stays), `app/src/radio/` (what goes),
`app/src/components/StatusChips.svelte`, `ComposeForm.svelte`, `BatchComposeForm.svelte`,
`QueuePage.svelte`, `RadioPage.svelte`, `tasks/phase-2/reports/P2-02.md`,
`tasks/phase-3/reports/P3-01.md`, `P3-08.md`.

## Scope

In:
- **Hubs, plural.** The app's own origin is the primary hub; `/auth/me` gives the rest in
  priority order and the list is cached. The sync client talks to **one hub at a time**: the
  highest-priority reachable one, per the contract's failover rule (own origin unreachable
  for the contract's N/T → next in the list; back up the list as soon as a higher one
  answers, checked every 30 s). Watermarks and SSE event ids are kept **per hub**. Login is
  per hub origin with the same staff password; a fallback hub that needs a login shows the
  login card once. The "Last synced" chip says which hub: "via box" / "via internet hub",
  and the popover explains. A dev override (`VITE_HUB_URL`) for `npm run dev`; a settings
  field "additional hubs" for the odd case, below the announced list, never above it.
  A device key belongs to the **origin** the app was loaded from: the laptop taken home keeps
  running the app installed/cached from the box's origin (service worker, app shell
  cache-first) and fails over to the internet hub over CORS with the same key; opening
  `hub.bcentral.dk` directly in a fresh tab is a different origin, hence a new device that
  needs vouching — the login card there says so.
- **Radio actions go to the hub with the radio.** On a fallback hub without one, the
  MeshCore tab is disabled with the 503's reason ("the radio is on the box; you are
  connected through the internet hub"); records, points and notes work and sync — this is
  exactly the laptop-taken-home case.
- **Getting in** (`docs/security.md`): a browser that is not enrolled sees one card: "Ask
  someone at the table for a code" with six boxes and a device-name field (defaults to the
  browser/OS name); the app generates the device key pair (WebCrypto ECDSA P-256, `extractable: false`,
  the `CryptoKey` stored in IndexedDB `meta`) and the code enrols and logs in at once; on
  every other hub, and whenever a session expired, the app does the challenge-response
  login (`crypto.subtle.sign`) and shows the staff-password card only when the hub asks for
  it (first contact, expired session). `lib/deviceKey.ts` is the one place that touches the
  key; a test proves the key cannot be exported. `navigator.storage.persist()` is requested
  at enrolment and the enrol card tells iPad users to add the app to the home screen (Safari
  deletes a non-installed site's storage — the key with it — after 7 days without use; an
  evicted key means re-enrolling, never a security hole). An enrolled browser whose session
  expired sees the staff-password card. In the top bar's operator chip popover every
  logged-in staff device has **"Let someone in"**: it shows the 6-digit code large, with a
  5-minute countdown and "new code"; the code is also readable on the board (P4-13) when
  an operator turns it on there for a minute, so the projector can enrol the room.
  Logged-out state shows the cached journal read-only with a line saying so.
- **Sync client** (`app/src/sync/`): on start and on every local write, push the local
  device's new entries (`/sync/entries`, from the local `deviceSeq` watermark the hub
  reports in `/sync/summary`); on start and on SSE reconnect, pull `/sync/since` for every
  device the hub lists that the client has not caught up on; apply through the existing
  store paths (union, validated); `/events` SSE applies entries live and updates the radio
  state; exponential backoff on failure with the state visible. **"Last synced"** chip in
  the status cluster (ok when live, warn when stale > 2 min, danger when the hub is
  unreachable), popover with the numbers.
- **Radio via the hub**: the MeshCore tab posts `/radio/send`; send-all posts
  `/radio/send-all`; Retry / Cancel / Give up post their routes; the radio chip shows
  the hub's `RadioState`; the queue page reads the hub's queue; the radio page becomes the
  hub's radio page (state, contacts, drift, log tail from an endpoint if P4-05 exposes one,
  else the state only). The byte counter stays client-side for feedback, the hub remains
  the judge.
- **Register is the hub's.** The local register is a cache: the first sync after login pulls
  the register and incidents *before* entries (a new iPad at the table has every radio and
  contact within seconds); edits (add, edit, CSV import, assignments) go to the local store
  and are pushed at once; a conflict is settled by the contract's `updatedAt` rule and the
  loser is shown a toast "updated on another device". The register picker reads the hub's
  register, and shows for each radio whether the companion currently holds it
  (`/radio/state.contacts`).
- **Planning mode is just the app on the internet hub**: the register prepared there flows to
  the box through peer sync (P4-12) — say so in the staff guide.
- **Retire `app/src/radio/`**: delete it from `main` after moving it to a branch
  `archive/browser-radio` (one commit, "retired by P4-06"); remove Web Serial/BLE
  capability checks, the "browser without Web Serial" message, the `ContactSource`
  indirection; update `README.md`, `app/README.md`, the staff guide: any browser works,
  iPad included.
- **Offline behaviour**: hub unreachable → compose on the MeshCore tab is disabled with a
  one-line reason; records, points, corrections work and queue for push; the top bar says
  "Not connected to the box". Reconnect resumes without a reload.
- **Setup-mode awareness**: when `/auth/me` reports `mode: setup` the app shows only the
  portal routes (P4-10 builds them; here a placeholder page).
- Keyboard, i18n, screenshots updated; `da.json` complete.
- Tests: the enrol card (six boxes, paste of a 6-digit string fills them, wrong code message,
  paused message with the retry time); the invitation popover countdown; sync client against
  two mocked hubs: primary down → fallback within the rule,
  per-hub watermarks, entries written on the fallback reach the primary later through the
  mocked peer sync; primary back → the client returns; (push watermark, pull since, SSE
  apply, backoff on each);
  login gate; compose disabled offline; a Playwright smoke in `npm run screenshots` against
  the hub in Docker is P4-07's — here unit tests only.

Out: the portal UI (P4-10); the box.

## Acceptance

- With the hub from P4-05 and the fake companion in Docker (compose file in `hub/dev/`):
  two browser profiles log in, a message sent from one shows `sent → delivered` on both
  within a second, a note typed on one appears on the other, a text injected by the fake
  shows as incoming on both.
- Stop the hub: both keep showing the journal, can add notes, say they are not connected;
  start it: notes appear on the other side without reload.
- With two hubs in compose (box role + internet role, paired): block the box from one
  browser → within the failover rule it shows "via internet hub", a note typed there
  reaches the other browser via the box once P4-12's sync runs (for this task: appears on
  the internet hub's own journal).
- `app/src/radio/` is gone from `main`; the branch exists.
- `npm run check`, `lint`, `test`, `build` green; screenshots refreshed.

## Verify

```
cd app && npm run check && npm run lint && npm run test && npm run build && npm run screenshots
```
