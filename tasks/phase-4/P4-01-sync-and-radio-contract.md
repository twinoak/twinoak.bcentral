# P4-01 — The sync and radio contract

**Depends on:** P4-00.

## Goal

The protocol every peer speaks — browser ↔ box, browser ↔ internet hub, box ↔ internet hub —
written down as `contract/sync-api.openapi.yaml` plus a short `contract/sync-protocol.md`,
before any hub code exists. The hub's served OpenAPI document must later equal this file.

## Read first

`docs/security.md` (all — the auth model comes from it), `docs/architecture-v2.md` (all), `contract/journal.schema.json`, `contract/text-protocol.md`,
`contract/examples/walkthrough.json`, `app/src/store/journalView.ts` (what a client derives),
`app/src/radio/outbox.svelte.ts`, `inbox.svelte.ts`, `sendQueue.svelte.ts` (the behaviour the
hub will own — the API must let a client show what these expose today), `tasks/CONVENTIONS.md`.

## Scope

In — `contract/sync-api.openapi.yaml` (OpenAPI 3.1), with `$ref`s into
`journal.schema.json` for every entry, incident and register shape (no redefinition):

- **Auth** — per `docs/security.md`, which this task reads first. An association is a
  **tenant** (`associationId`, a ULID) on every token, session and row the hub holds; a box
  belongs to exactly one. Two roles: `staff` (use) and `admin` (portal, enrollment,
  revocation). A browser is a **device**. Enrollment is vouching (`docs/security.md`): a logged-in
  staff device calls `POST /auth/invitations` → {code (6 digits), expiresAt (5 min)} and
  shows it; the newcomer's app generates an ECDSA P-256 key pair (WebCrypto, private key
  non-extractable) and calls `POST /auth/enroll` {code, deviceName, publicKey (JWK)} →
  {deviceId} **and** a staff session cookie in one step; the hub stores the public key, name,
  voucher and time, and the audit row records the voucher's device. Identity is proven by
  **challenge-response**: `GET /auth/challenge` → {nonce, expiresAt (60 s)};
  `POST /auth/login` {deviceId, signature over `nonce + "|" + origin + "|" + unixTime`,
  unixTime, password?} → session cookie; the password is required the first time this
  device meets this hub and whenever the session expired, never again within a live
  session. **Devices are tenant data and sync between the association's hubs** (public key,
  name, voucher, revoked flag) in the same round as the register, so a device enrolled at
  the table is recognised by the internet hub from home; sessions stay per hub origin. Codes are single-use,
  allow 5 wrong guesses, and 10 wrong guesses per association within 15 minutes invalidate
  all open codes and pause minting for 15 minutes (429 with `Retry-After`). The first device
  of an association is enrolled with the **admin password** on the HTTPS address right after
  setup (the portal's "Enrol this device"; a browser on `http://192.168.4.1` has no
  `SubtleCrypto`, so the wizard itself enrols nobody — found by P4-10, written into the
  contract by P4-18) or by the `box add` CLI (internet hub). Without a known device key `POST /auth/login` answers 403 `device_not_enrolled`; sessions
  are server-side, keyed by device, 30 days sliding. Rate
  limits and lockout (per device, per IP) with the 429 shape and `Retry-After`. `GET /auth/me`
  → {authenticated, role, associationId, deviceId, hubId, hubRole, appVersion, hubs: [{url,
  role, name}] in priority order}. `POST /auth/logout`. Admin: `GET /admin/devices` (name, voucher, last seen, hub it was enrolled on),
  `DELETE /admin/devices/{id}` (revokes device and sessions, synced to the other hubs), `POST /admin/password`
  {role, newPassword} (logs everyone of that role out), `GET /admin/audit` (login, failed
  login, enrollment, revocation, password change, peer changes — paged). Every state-changing
  route requires the header `X-BCentral-Request: 1` (CSRF). Only `/auth/challenge`,
  `/auth/enroll`, `/auth/login`, `/.well-known/bcentral-hub.json`, `/healthz`, `/version` and
  the app's static files answer without a session. Invitations of role `hub` (pairing codes,
  16 base32 characters, 24 h, single use) are minted only by the hub's CLI, never by
  `POST /auth/invitations`; a browser's enrol body cannot claim role `hub`.
- **Sync.** `GET /sync/summary` → {hubId, devices: [{deviceId, maxSeq}]} (every device the
  hub has entries from, including itself). `GET /sync/since?device=&seq=` → envelope of
  that device's entries with `deviceSeq > seq`, in `deviceSeq` order, paged
  (`limit`, `nextSeq`). `POST /sync/entries` body = the export envelope (`format`,
  `version`, `deviceId`, incidents, register, entries) → {accepted: n, known: n, rejected:
  [{id, reason}]}; the hub validates each entry, unions, and never rejects a batch for one
  bad entry. **Ownership** (part of the contract, tested in P4-03 and attacked in P4-17): a
  `staff` session may push only entries whose `deviceId` is its own device
  (`not_your_device`); a `hub` session (a paired peer) may push entries of any device of the
  same association; `message_in`, and `status_change` with `transport: mesh`, are accepted
  only with a hub's `deviceId` (the single-writer rule); an entry whose `incidentId` is not
  in the tenant is rejected (`unknown_incident`). Anything that names another tenant's id
  answers 404, never 403, so nothing can be enumerated. Register entries and incidents: upsert by id with "latest `createdAt` wins"?
  **No** — they are not append-only today; define it: register entries and incidents are
  replaced by the newest `updatedAt` the contract adds to both (`updatedAt`, required,
  set by the writer; equal timestamps → higher ULID of the *device* wins). This is the one
  change to `journal.schema.json` in this task; say so in its `description`.
- **Events.** `GET /events` (SSE): event `entry` with one entry per message, `incident`,
  `register`, `radio` (the radio state object), `heartbeat` every 15 s; `Last-Event-ID`
  resume with a hub-side event sequence.
- **Radio.** `GET /radio/state` → {connected, state: disconnected|connecting|connected|
  blind, reason?, lastHeardAt?, selfInfo?, clockDriftSeconds?, queue: {phase, waiting,
  sending}}. `GET /radio/contacts` → the companion's contact list (the register's picker
  source). `POST /radio/send` {incidentId, counterpartyId, text, refersTo?} → the created
  `message_out` (the hub prefixes the drill word) or 409 when the recipient has no public key
  / 503 when no radio. `POST /radio/send-all` {incidentId,
  counterpartyIds[], text} → {batchId, messages[]}. `POST /radio/retry` {messageId}.
  `POST /radio/cancel` {messageId} (P3-08's cancel). `POST /radio/give-up` {messageId, text} — the one manual status, so there is one writer for
  mesh status changes. Rate limiting and the 160-byte rule are hub-side; the error shapes
  carry the byte count.
- **Cross-origin.** A client served by one hub may call another hub in its `hubs` list:
  the contract states the CORS rules (allowed origins = the paired hubs' names, credentials
  allowed, `EventSource` with credentials) and that the staff password is the same on every
  hub of one association (the pairing carries the hash), so one login per hub origin is all
  that is needed. Radio routes on a hub without a radio answer 503 `no_radio_here` with the
  url of the hub that has one (relaying is phase 5).
- **Peers and pairing.** A hub is a device too: its own key pair (minted on first start,
  P4-03) is enrolled on the other hub as a device of role `hub`, and peer calls authenticate
  with the same challenge-response as browsers — no password for role `hub`, **no bearer
  tokens anywhere**. Pairing: the internet hub's CLI `bcentral box add <short>` prints a
  one-time pairing code; on the box `POST /peers/pair {url, code}` makes the box enrol itself
  at that url with its public key, fetch and store the peer's `hubId`, name and published key
  (`/.well-known/bcentral-hub.json`), and answer with the peer row. `GET /peers` (url, hubId,
  name, last sync time and outcome), `DELETE /peers/{id}`, `POST /peers/{id}/sync-now`. The
  box initiates every connection. Lost box: on the internet hub `DELETE /admin/devices/{id}`
  of the box's hub device revokes it like any device (sessions die, nothing it signs is
  accepted from that moment, the association's remaining boxes see it revoked in the next
  round); certificate and DNS token are revoked by P4-11's `box-remove.sh`.
- **Box.** The portal's API, served by the hub only when `hubRole` is `box`:
  `GET /box/status` (mode: setup|operational; uplink: kind, up, ip; cert: name, daysLeft;
  disk; radio; clients; hub version; image version) from facts the box agent writes to
  `/data/status.json`; `GET /box/config` and `PUT /box/config` — the desired state the
  portal edits: {association: {name, boxName}, wifi: {ssid, passphrase}, uplink: {kind:
  none|wifi|ethernet|tether|lte, wifi?: {ssid, passphrase}, lte?: {apn}}, staffPassword
  (write-only), adminPassword (write-only), certificate: {provider: desec|cloudflare|manual,
  token (write-only)}, timezone} — peers are not in it (pairing is `POST /peers/pair`);
  `POST /box/apply` → the agent applies it and reports per item (applied / failed / needs
  reboot); `POST /box/reboot`; `POST /box/factory-reset`. **Every string has a pattern in the
  schema**, because the agent renders these values into root-owned config files: `boxName`
  `^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?$`; SSIDs 1–32 bytes of UTF-8 with no control
  characters; passphrases 8–63 printable ASCII (0x20–0x7E); `apn` `^[A-Za-z0-9.-]{1,63}$`;
  `timezone` `^[A-Za-z_]+(/[A-Za-z0-9_+-]+)+$`; `url` `https://` only; a value that would
  need escaping is a value that fails validation. **Physical presence**: in setup mode the
  wizard's login, and in operational mode `POST /box/factory-reset`, are accepted only while
  the box's presence window is open (a press on the box's button within the last 10 minutes,
  P4-08); otherwise 403 `presence_required`; `GET /box/status` carries
  `presence: {open, until}`.
  Setup mode (first boot, no certificate yet) serves the portal over plain HTTP on
  `192.168.4.1`; the contract says which routes are reachable in setup mode (auth + box
  only), that the setup session is its own cookie (no `Secure` flag is possible over HTTP,
  so it is named differently, scoped to those routes and dropped when the mode switches),
  and that the PWA is served only in operational mode over HTTPS.
- `contract/sync-protocol.md`: the sync algorithm in words (summary → since per device →
  entries; who initiates; idempotency; what a client does offline; SSE resume), the
  authorization model (device keys; roles `staff`, `admin`, `hub`; the ownership rule; no
  bearer tokens anywhere), and the single-writer rule for radio facts. Examples for one full sync round between a client and a box.

Out: implementation; accounts per association (phase 5).

## Acceptance

- The YAML validates with an OpenAPI 3.1 validator (`npx @redocly/cli lint` or
  `openapi-spec-validator`, pinned in `contract/package.json` or a `requirements.txt` —
  decide and report); every schema used is a `$ref` into `journal.schema.json`.
- `journal.schema.json`'s `updatedAt` change validates `contract/examples/walkthrough.json`
  after the example is updated.
- `sync-protocol.md` answers, in its own text: two clients send to the same recipient at the
  same second — what happens, in which order, and how each client learns the outcome.
- `journal.schema.json` has an optional `signature` on every entry (added 2026-12-05): the
  protocol document states the canonical form (RFC 8785 over the entry without `signature`),
  the key (the creating device's enrolment key; the hub's own key for radio facts), and that
  verification on ingest is turned on by P4-16 — until then hubs accept unsigned entries.
- `sync-protocol.md` has a "Client failover" section: how a client picks a hub (own origin,
  then the announced list in order; a hub is "unreachable" after N failed attempts within
  T seconds; it returns to a higher-priority hub as soon as that one answers), that sync
  watermarks are kept per hub, and what a client shows while on a fallback hub.
- `sync-protocol.md` has a "Box lifecycle" section: flashed → first boot (setup AP + HTTP
  portal) → configured → certificate fetched → operational (HTTPS, PWA) → factory reset.

## Verify

```
cd contract && <the validator command the task pins>
cd ../app && npm run test -- src/store/schema
```
