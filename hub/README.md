# hub

The hub (C#/ASP.NET Core, Docker): the journal of record for an operation, the owner of the
MeshCore companion radio on the box, union merge of every device's entries, peer sync with
other hubs, live updates to clients (SSE), and the server of the app itself. One container,
two deployments: the box in the kit (with radio) and the internet hub (without).

See `docs/architecture-v2.md`, `docs/security.md`, `contract/sync-protocol.md`, `spec/ROADMAP.md`
phase 4 and `tasks/CONVENTIONS.md` (Hub).

## What is here (P4-02, P4-03, P4-04, P4-05, P4-09)

The core (P4-02): a SQLite store of entries that are never changed, schema validation at the
door, union merge, the derivations the radio logic needs, the hub's own identity. The HTTP server
(P4-03): the contract's auth (device keys, vouching, challenge-response, sessions, invitations,
admin, audit), the sync routes, the event stream, peers and pairing, the app served at `/`, and
the Dockerfile. The companion link (P4-04): the MeshCore companion protocol in C#, the link over
USB serial or TCP, the radio supervisor, and a fake companion. The radio logic (P4-05): the hub as
the single writer of every radio fact — the outbox, the inbox, the send queue, the companion's
contact table kept equal to the register, and `/radio/*` with the `radio` event. The box portal's
API (P4-09): `/box/*` on a box, talking to the host-side agent through files (below).

| Project | Holds |
| --- | --- |
| `BCentral.Hub` | the executable: `serve` (default) and the CLI (`backup`, `identity`, `hash-password`, `box add`, `box revoke`, `box list`, `verify`); `Http/` (host, options, limits, middleware, errors, static app), `Contract/` (the OpenAPI document, request validation, route metadata), `Auth/`, `Sync/`, `Events/`, `Peers/` (pairing, the peer directory for CORS, `PeerClient` — this hub as a client of a peer: the hub-role login and the password push), `Radio/` (the `/radio/*` routes and the fan-out of radio facts to `/events`), `Box/` (the `/box/*` routes, the files shared with the agent, the merged status and the `box` event) |
| `BCentral.Hub.Core` | `Store/` (migrations, `SqliteStore`, `Migrator`), `Validation/` (`SchemaValidator` over `contract/journal.schema.json`), `Merge/` (`Union`, `NewestWins`, RFC 8785 `Jcs`), `Derive/` (status chain, points, undelivered, corrections), `Journal/` (the contract's words and field readers; P4-16: `Signing` — the keys, the P1363 signatures, an entry's bytes —, `DeviceKeyRing`, `Signatures` the ingest rule, `JournalVerifier` the check after the fact), `Radio/` (`Protocol/` — every constant, frame helper, parser and payload builder of the companion protocol —, `CompanionLink`, `Transports/` serial and TCP, `RadioSupervisor`, `RadioOptions`, `RadioState`; P4-05: `Compose`, `RadioJournal`, `CompanionContacts`, `Outbox`, `Inbox`, `SendQueue`, `RadioService`, `RadioStateJson`) |
| `BCentral.Hub.Tests` | xunit: the store, the merge rules, a property test for union, tenancy, the derivations; `Http/` hosts the hub in process and tests every route against the contract, the radio routes against the fake companion; `Radio/` the protocol with the app's fixtures, the link over an in-memory transport and over TCP against the fake companion, the supervisor, the compose and contact-policy rules; `Adversarial/` (P4-17) attacks every control of `docs/security.md` against a hub with two associations seeded — one class per theme of `docs/threat-model.md`, every test named after its row, every test ending with a sweep of the log for every secret the suite ever used; `FixtureSecretsTests` (P4-20) walks the repository's fixture and example folders and fails on a token, key or secret that does not say `not-real` (`tasks/CONVENTIONS.md`, "Secrets") |
| `BCentral.Hub.FakeCompanion` | a TCP companion for tests and demos: `FakeCompanionServer` and `CompanionScript` in process, and a console app (`dotnet run --project BCentral.Hub.FakeCompanion -- --port 5000`) that takes `silent`, `resume`, `drop`, `down`, `up` and `msg <text>` on stdin and, with `--control-port`, over TCP (P4-07's harness) |

## Building

Needs the .NET SDK 10.0 (`global.json` pins the major and rolls forward within it) and the
repository checked out whole: the contract is read from `../contract/`, never copied in.

```
cd hub
dotnet format --verify-no-changes
dotnet build -warnaserror
dotnet test
docker build -t bcentral-hub:dev -f Dockerfile ..     # the image, from the repository root
```

Every warning is an error (`Directory.Build.props`), and `.editorconfig` is enforced by
`dotnet format`; run `dotnet format` without the flag to fix what it reports.

## Running from source

```
cd hub
BCENTRAL_DATA=../data BCENTRAL_PUBLIC_URL=http://localhost:5000 \
BCENTRAL_ADMIN_PASSWORD_HASH="$(echo 'admin-regn-kort-4-vest' | dotnet run --project BCentral.Hub -- hash-password)" \
dotnet run --project BCentral.Hub
```

The server finds `contract/` and `app/dist` (build the app first: `npm --prefix ../app run
build`) by walking up from the executable. Every environment variable is in `deploy/README.md`;
the CLI commands are `dotnet run --project BCentral.Hub -- <command>`:

| Command | What |
| --- | --- |
| `serve` (default) | the server; configured by the environment |
| `identity` | the hub's `deviceId` (minted on first start) |
| `backup` | a dated copy under `<data>/backups/` |
| `backup-info` | P5-12: what the journal holds, as one JSON line — the association, the counts, every device's highest `deviceSeq`, the newest `updatedAt` of the register and the incidents, the hub version and the store's schema. The box agent compares it with the newest copy on the stick ("has the journal changed?") and runs it on a decrypted copy before a takeover; a store a newer version wrote is refused here, exit 1, unchanged |
| `backup-set <dir>` | P5-12: the hub's part of one stick backup written into `<dir>`: `store.sqlite` (SQLite's backup API, `integrity_check`), `journal-export.json` (the signed envelope `verify` reads) and `info.json` (what `backup-info` prints, for the manifest). The agent encrypts them |
| `takeover --backup-at <time> [--name <box>]` | P5-12: run by the box agent on a restored store before the hub starts on it: a new `hubId` and signing key, the old hub device revoked and kept as a known device, the succession recorded for the peers (`POST /peers/succession` at the next round), an audit row `taken over by <new hubId> from backup <time>`. The new hub's own entries start at `deviceSeq` 1 |
| `hash-password` | a PBKDF2-HMAC-SHA256 hash (600 000 iterations) of the password read from stdin, for `BCENTRAL_*_PASSWORD_HASH` |
| `box add <short>` | a one-time pairing code for the box `<short>` (24 hours); run on the internet hub |
| `box revoke <short>` | the lost box's hub device revoked (as `DELETE /admin/devices/{id}` would: the running hub answers its next call 401 `device_revoked`, closes its streams at the next heartbeat) and its peer row removed, so its name leaves the CORS allowlist and `/auth/me`'s `hubs`; `deploy/box-remove.sh` calls it (P4-11) |
| `box list` | the paired boxes with their hub device, state and last-seen; the pending pairing codes; the revoked boxes |
| `verify <export.json>` | P4-16: every entry's signature in an export checked against the devices the file carries (`-` reads stdin; `--data` adds this hub's devices); one line per device, one per failing entry (id, device, `deviceSeq`, reason — never a text or a signature), one per gap in a device's `deviceSeq` run, then the verdict; exit 0 when every entry verifies against a known device, 1 otherwise |
| `verify --store` | the same check over this hub's own journal and devices (what `POST /box/verify-journal` answers on a box) |
| `signatures on\|off` | P5-10: the association's `requireSignatures` flag — `off` lets unsigned entries in (an old journal to take over), `on` refuses them again; stamped so the peers take it at the next round, an audit row `signatures_changed`; exit 2 on anything but `on` or `off`, 1 before the hub's first start |

`verify` ends its verdict with `; N signed by a since-revoked device` when there are any (they
verify and are counted apart, P5-10) and prints a `scoped` line first when every incident in the
file is a drill: a scoped export, not the whole journal.

Options: `--data <dir>` (`BCENTRAL_DATA`, default `./data`), `--backups <dir>`, `--contract <dir>`
(`BCENTRAL_CONTRACT`, `/contract`, or the repository's `contract/`).

## Signed entries (P4-16)

Every entry the hub stores carries a `signature` (`contract/sync-protocol.md`, "Signatures"):
ECDSA P-256 over the RFC 8785 canonical form of the entry without the field (`Core/Merge/Jcs.cs`;
the app's `lib/jcs.ts` is the same function, and `contract/examples/jcs/` holds the vectors both
pass and an entry WebCrypto signed that the hub verifies). `Core/Journal/Signing.cs` is the one
place that signs and verifies — the JWK ↔ key conversions, the P1363 `r||s` base64url encoding, the
entry's bytes — and `Auth/DeviceKeys` is its view for the login signature. The hub's own entries
(the radio facts) are signed in `Writer.AppendHubEntry` with the key `SqliteStore` holds, the one
`/.well-known/bcentral-hub.json` publishes and the hub's own device row carries, so a peer verifies
them like any device's. On ingest (`Sync/Ownership`, used by `POST /sync/entries` and by the peer
round's pull) the order is: unknown device → the signature (`bad_signature`, or
`signature_required` while the association's `require_signatures` flag is on — migration 0003
turned it on everywhere, a new association starts with it on, the CLI's `signatures on|off`
switches it for an operator who must) → `not_your_device` → `device_revoked` → `hub_only`. A
re-enrolment keeps the device's id and moves its key to `previousKeys` (`Devices.Rotated`), so old
entries verify against the ring of keys (`DeviceKeyRing`); a revocation keeps the key too.

Since P5-10 a previous key carries `validUntil`, the rotation plus `Signing.PreviousKeyLifetime`
(seven days). `Signatures.Judge` takes the moment it judges at: a signature by a previous key
past its `validUntil` is `key_rotated` (audited like every refusal). `Ownership` passes the clock
for a client's session and nothing for a hub's — a peer's push and the pages a round pulls were
accepted by a hub already, and a box that was offline for a fortnight must still be able to hand
its journal over — and the verifier passes nothing: reading is never limited. A staff code keeps
an id only for the device it was minted for (`POST /auth/invitations` with `forDeviceId`,
migration 0005's `invitations.for_device_id`): such a code makes whoever enrols with it that
device, and any other code that claims a known id is 403 `code_not_for_device` without being
spent. The admin-password enrolment keeps an admin device's id as before.

`Core/Journal/JournalVerifier` is the check after the fact — the CLI's `verify` and
`POST /box/verify-journal` — over an export's `devices` or the store's; its report names ids,
never a text or a signature, and counts the verified entries of revoked devices apart
(`signedByRevoked`). It parses a device's keys once per run, at the device's first entry
(`Rings`). The box route keeps the last report in memory (`JournalVerifications`): `GET` answers
it with its `at`, 404 until one has run since the hub started; only `POST` reads the store.

## Pairing and the passwords (P4-11)

`POST /peers/pair` on a box first reads the peer's `GET /hub` and refuses a hub of another
association (409 `association_mismatch`, before the code is spent; P5-02). Then it enrols the
box's key at the internet hub with the pairing code (role `hub`) **under the box's own `hubId`**
(P5-02 — P4-12 let the peer mint an id, which left two device rows for one key: the one the box
logged in as and the one its entries carried), keeps the peer row, and — in the same call — logs
in there as that device (`PeerClient.Login`: the challenge-response with the hub's own key, no
password) and exchanges the association data with `POST /sync/association`
(`PeerRound.ExchangeAssociation`, `PeerClient.TakeAssociation`): the two password hashes and
`requireSignatures` under one `updatedAt`, so the staff and admin passwords typed into the wizard
log in on both hubs from that moment. The receiving side keeps the version with the newest
`updatedAt` and logs out the role whose hash changed, exactly as `POST /admin/password` does, and
answers 200 with the version it holds afterwards, which the caller takes by the same rule
(`Sync/AssociationSync`) — so a password changed at home reaches the table with the next round.
On equal stamps each side keeps its hashes and the signature requirement is on if either has it
on; a hub that holds no hash for a role takes the peer's version whatever the stamps. A failed
exchange does not undo the pairing: the peer row's `lastAttempt` says what happened, an audit row
`peer_sync_failed` is written, and the next round exchanges again. Only a hub-role session may
call `/sync/association` (403 `hub_role_required`); the body is the hashes as the hubs store them
(`pbkdf2-sha256$…`), never a password.

Pairing again with the same `hubId` and key keeps the row (audit detail `pairing again`); an id
some device on the hub already holds cannot be claimed (403 `role_not_claimable`), and a revoked
box does not come back (403 `device_revoked`). `bcentral box list` shows the box's `hubId`, and
`bcentral box revoke` revokes the row the box's entries carry: what the box signs is
`device_revoked` from then on, by whatever road it arrives.

## Peer sync (P4-12)

`Peers/PeerSyncService` is the scheduler, hosted on every hub and active on a box: every second
it reads the agent's `status.json` for `uplink.up`, and while the uplink is up it runs one round
(`Peers/PeerRound`) with every internet peer whose last round is 60 s old — at once when the
uplink comes up, at once on `POST /peers/{id}/sync-now` (202 with the row, `syncing: true`), and
never while the uplink is down: not one call leaves the box then, and `sync-now` answers 409
`uplink_down`; 409 `sync_running` while a round with that peer is under way. On the internet hub
the service does nothing — the internet hub never calls anyone; it syncs back to a box when the
box calls — and `sync-now` there answers 409 `not_initiator`.

A round is the contract's (`sync-protocol.md`, "One round between hubs"), with the hub-role
session of P4-11 (`PeerSession`: the challenge-response login with the hub's own key; a 401 logs
in again once, a second refusal is the round's error): `GET /sync/summary`; the register, the
devices and the incidents the box has not seen (`since` per shape, per peer), applied newest-wins
and fanned out as `register` / `device` / `incident` events; every device's entries above the
box's watermark for (peer, device), page by page through the same union merge and ownership rule
as a push from a hub session; then `POST /sync/devices`, `POST /sync/association` (both ways, above), and envelopes
of up to 1000 entries of every device the peer lacks or is behind on, the first one carrying the
incidents and register entries newer than the push watermark. The watermarks live in `meta`
under `peer.<peerId>.since.<shape>`, `peer.<peerId>.seq.<deviceId>` and
`peer.<peerId>.pushed.<shape>` and move as soon as the page they stand for is stored, so a round
that dies halfway leaves both stores valid and the next round finishes it. The outcome goes on
the peer row — `lastAttempt` (`SyncOutcome`: `pulled` and `pushed` count every object taken,
entries and mutable shapes alike), `lastSuccessAt`, `syncing` — for `GET /peers` and out as the
`peer` event; a failed round is also an audit row `peer_sync_failed` with the step's error code.
A box whose hub device the internet hub has revoked is refused from that moment (`device_revoked`
at the session and at the one new login), whatever its entries' timestamps: the unsynced tail of
a lost box is lost by design.

A tail the peer refuses for good — the entries of a device it has revoked (`device_revoked`), or
`hub_only`, or `unknown_device` — is offered once (P5-04): the box keeps
`peer.<peerId>.refused.<deviceId>` = `<deviceSeq>|<the peer's devicesUpdatedAt>` and starts that
device's push above the mark while the peer's device table is unchanged; when it changes, the
mark is void and the tail is offered once more. A refusal that may pass (a conflict, a signature)
stops the mark short of its entry, which is offered again next round. `DELETE /peers/{id}` removes
every `peer.<peerId>.*` row with the peer.

Two hubs of one association serve one association id: a device row names its association, and a
peer rejects another tenant's devices. The id travels with the pairing (P5-15,
`contract/sync-protocol.md` "Pairing"): a box that holds no journal entry, incident or register
row takes the internet hub's id in `POST /peers/pair`, before the code is spent — one transaction
(`SqliteStore.AdoptAssociation`) re-keys the devices (and the id inside each device's JSON), the
sessions, the peers, the audit rows, the association's own row, the event ring and the used
invitation codes, deletes the unused codes, writes the new id and the former one to `meta`
(`hub.associationId`, `hub.formerAssociationIds`) and an `association_adopted` audit row. The
running hub reads the id from one holder (`HomeAssociation`), so nothing restarts; a session
cookie made under the former id still names its session, and the open event streams are closed
so every client reads the hub again. A box that holds a journal answers 409
`association_mismatch`. `BCENTRAL_ASSOCIATION_ID` chooses an id before the first start only
(deploy/README.md). A box without an agent — the dev
compose, a hub run from source — has no `status.json` and so no uplink: write one by hand with
`{"uplink": {"kind": "ethernet", "up": true}}` (plus `mode`, `at`, `presence`) to let the rounds
run, as `e2e/walkthrough.spec.ts` does.

## The contract is the law

`Contract/OpenApiContract` reads `contract/sync-api.openapi.yaml` at start. Every route declares
its operation in the contract's terms (`.Operation("pushEntries", …)`), and three things hang
off that: the request body is validated against the declared schema before a handler sees it
(400 `invalid_body` with the JSON pointer); with `BCENTRAL_CHECK_RESPONSES=1` every JSON response
is validated against the declared shape (the tests run so, and a drift is a 500 that fails the
test); and `OpenApiTests.The_routes_equal_the_contract` compares the document the hub generates
about its routes — paths, methods, operationIds, parameters, request and response shapes by
reference — with the contract file, both ways. The served document, `GET /openapi.json`, is the
contract file as JSON.

## The companion link

`BCentral.Hub.Core/Radio` talks to a MeshCore companion the way the browser app did before
phase 4: the same frames (`<` towards the radio, `>` from it, a little-endian length, the payload),
the same commands, responses and pushes, the same byte layouts — written above every parser and
tested with the fixtures of `app/src/radio/serial.test.ts`. `CompanionLink` runs one command at a
time over a transport and keeps the pushes (delivery receipts, "message waiting") in an inbox;
`SerialTransport` (`System.IO.Ports`, 115200 baud, DTR/RTS asserted, a 1.2 s boot wait) and
`TcpTransport` carry the frames. `RadioSupervisor` is the background service that owns the link:
it connects on start, reads the companion's identity, reads its clock (and sets it, under the rule
below), reads the contact list, reconnects with the P1-07 backoff (2, 5, 10, 30 s, the last
repeating) when the link is lost or an attempt fails, and reports `blind` when nothing has been
heard for the configured time. While blind it checks the link every tick (P5-04): a
`CMD_GET_DEVICE_TIME` that is not answered within 3 s means the port is open and nobody is
there — the state goes `disconnected` with the reason `silent`, the log says so, and the port is
reopened with the same backoff; a companion that answers is simply connected again (a quiet mesh
is not a dead link, and `blind` stays a state the operator sees). Configuration (read by `RadioOptions.FromEnvironment` when the
server starts; `deploy/README.md` has the same table):

| Variable | Default | Meaning |
| --- | --- | --- |
| `BCENTRAL_RADIO` | `none` | `serial:/dev/ttyACM0`, `tcp:<host>:<port>`, or `none` |
| `BCENTRAL_RADIO_BLIND_MINUTES` | `15` | connected but nothing heard for this long is `blind` |
| `BCENTRAL_RADIO_ATTEMPTS` | `3` | transmissions of one message (the same timestamp) before `given_up`, 1–10 |
| `BCENTRAL_RADIO_GAP_SECONDS` | `10` | the send queue's gap between two transmissions (decimals allowed) |
| `BCENTRAL_RADIO_ACK_MIN_SECONDS` / `_MAX_SECONDS` | `5` / `20` | the bounds of the receipt window: the companion's estimate plus 2 s, clamped |
| `BCENTRAL_RADIO_CONTACT_POLICY` | `assigned-first` | which register radios go into a companion table smaller than the register: `assigned-first` (assigned to open points, then recently heard, then register order) or `sync-all` (register order) |

### The companion's clock and the hub's own clockTrust (P4-15)

A box with no uplink has no time source but its RTC; the companion (a board with GNSS) has a
better one. The supervisor reads the companion's clock (`CMD_GET_DEVICE_TIME`, whole seconds) on
connect and every 60 s against the hub's own, keeps the latest reading as
`RadioState.CompanionClock` (`/radio/state` → `companionClock`: `epochSeconds`, `sampledAt`,
`offsetMs` with the companion's second taken at its middle, `gnssFix`), and on a box
`CompanionClockWriter` writes every new reading to `companion-clock.json` under `/data` for the
box agent, which hands it to `chrony` as the GNSS reference clock (`box/README.md`).

`gnssFix` is the firmware's own word (P5-06). Before each reading of the clock the supervisor
asks the companion the CLI line `gps fix` — `CMD_RUN_CLI_COMMAND` (66) with the line as text,
answered by `RESP_CODE_CLI_REPLY` (29) with the reply line; MeshCore
`examples/companion_radio/MyMesh.cpp` and `src/helpers/CommonGpsPrefs.cpp`, companion protocol 14
and later (`Wire.CliProtocolVersion`; an older firmware is not asked). `GnssFixReply` parses the
lines the firmware can print and nothing else — the earlier fix in both its spellings, `> Fix
<age> ago` (the code) and `> Last fix <age> ago` (the firmware's documentation), each by its
exact prefix (P5-17) — and `CompanionClockRules.FixOf` and `ReasonOf` make the two values (one
shape since P5-02: `true`, `false` or `null`; `companion-clock.json` is the same object and says
`null` too since P5-17):

| the firmware says | `gnssFix` | `gnssFixReason` |
| --- | --- | --- |
| `> Fix (7 sat): …` — a fix now, reported for 10 s or more (`RadioOptions.GnssFixSettle`) | `true` | `fix` |
| `> Fix (7 sat): …` — a fix now, first seen less than 10 s ago | `null` | `fix` |
| `> Fix 12m ago (6 sat), acq 45s: …`, `> Last fix … acq …`, `> No fix, acq 12m` — the receiver is running | `false` | `searching` |
| `> Fix 12m ago (6 sat): …`, `> Last fix 12m ago …`, `> No fix` — the receiver is not running | `false` | `receiver_off` |
| `Error, gps provider not found` | `false` | `no_receiver` |
| `Unknown command`, `ERR`, no answer, or a protocol below 14 (asked once per link at most) | `null` | `not_reported` |

`gnssFixReason` is in `RadioState.companionClock` and, merged in by `BoxStatusReader`, in
`BoxStatus.time` (null there without a reading). The hub changes no setting on a radio: it does
not send `gps on` (`docs/open-questions.md` 4.11).

The ten seconds are the firmware's: it writes GNSS time into its clock once the fix has been
valid for three of its one-second ticks, so a fix seen for the first time may sit beside a clock
that is not GNSS time yet, and `true` is what lets a box with no clock of its own step to the
companion's. With a reading a minute it means "there at the reading before this one too". The
position in the reply is not kept and not logged; the log says the fix in words when it changes
(`gnss: fix; the companion's clock is GNSS time`).

The hub sets the companion's clock from the box only while the firmware reports no fix (settled
or not) **and** the host's time source is NTP (`CompanionClockRules.ShouldSetCompanionClock`): a
clock that is not synchronised is never pushed into a companion, whose firmware only moves its
clock forward. The companion's GNSS must be switched on for any of this (`gps on`, kept in its
preferences; the firmware's default is off) — `docs/box-hardware.md`.

The fake companion answers the question from protocol 14: `--gnss fix | earlier | last |
searching | off | absent | unknown` at start, `gnss <state>` on stdin and the control port; its default is `unknown`
(protocol 7), a firmware that reports nothing.

The hub's own `clockTrust` on every entry it writes is `HostClock.ClockTrust`: `ntp` while the
agent's `status.json` `time` block says `chrony` has a synchronised source (`ntp`, or `gnss` —
the reference clock above), `unknown` for the RTC's orphan source, for "not synchronised", for
no block, and for a block older than 60 s (`BoxStatusWatcher` reads it every 2 s). `GET /auth/me`
announces it as `clockTrust`, and a client whose hub says `ntp` takes its clock from the hub
(`contract/sync-protocol.md`, "Time"). The internet hub has no agent; since P5-04 it asks its
kernel instead (`KernelClock`: `adjtimex(2)` read-only, the fact `timedatectl show -p
NTPSynchronized` prints — the container shares its host's kernel, so this is the host's chrony or
timesyncd) every 2 s through `HostSyncWatcher`, and says `ntp` while the host's clock is
synchronised, `unknown` when it is not or the host cannot say (not Linux, the call refused).

There is one clock in the hub (P5-04): the `TimeProvider` handed to `HubHost.Build`. The routes,
the sessions, the store's stamps, the radio and the peer rounds all read it (the HTTP layer's
`IClock` is gone), and the tests' stepping clock moves all of them at once.

## The radio logic (P4-05)

`RadioService` (Core, hosted) is the single writer of radio facts (`contract/sync-protocol.md`):
every mesh `message_out`, every `sent` / `delivered` / `given_up` on one, every mesh `message_in`
and the register entry of an unknown sender are written under the hub's own `deviceId` through
`RadioJournal`, and each one goes out as an `entry` (or `register`) event; the whole radio state
goes out as a `radio` event on every change. The pieces, each the port of its file in
`app/src/radio/` before phase 4:

- `Compose` — the text as typed with `ØVELSE ` in front in a drill incident, the 160-byte rule
  counted in UTF-8 and refused with the count (400 `text_too_long`), the drafts of every entry
  the hub writes, the dedupe key.
- `CompanionContacts` — the hub decides what the companion knows: on connect and on every
  register change it loads the register's keyed entries into the companion's contact table
  (`CMD_ADD_UPDATE_CONTACT`, the label as the name) as far as `DeviceInfo.maxContacts` allows,
  by the contact policy; `/radio/state` reports `contacts: {known, registered, max}`. Before a
  send the recipient's key must be in the table; a radio that cannot be loaded fails with 409
  `contact_not_loadable` (or `given_up` with the reason when the queue reaches it). What the
  companion learned by itself is read for `/radio/contacts` and never trusted as the register.
  When the table is full and the register needs a slot (P5-04), a contact the companion learned
  by itself — the one with the oldest advert — is removed (`CMD_REMOVE_CONTACT`) and the removal
  logged; a register contact is never removed to make room. A `PUSH_CODE_NEW_ADVERT` rereads the
  companion's list, so `/radio/contacts` shows a node heard since the connect. The priority
  order reads the register's keyed entries, the open points' assignments and the newest incoming
  per radio by index (migration `0004`), not the whole journal.
- `Outbox` — one transmission at a time: `CMD_SEND_TXT_MSG` with the companion-aligned
  timestamp (never backwards) → `RESP_CODE_SENT` → `sent`; the receipt → `delivered` with the
  round trip; no receipt within the window → the same payload with attempt + 1, up to the
  configured attempts, then `given_up`. A send that is preparing can be cancelled; one that is
  transmitting cannot (409 `transmitting`). The sender timestamp is computed from the
  supervisor's latest reading of the companion's clock (P5-04), not from a reading of the
  outbox's own. A transmission the hub's stop interrupts is closed, never left at `sent`: on a
  clean stop the outbox writes `given_up` with `hub stopped`; after a power loss the next start
  does the same for every message of the hub's still at `sent`. Neither is sent again by itself
  (the receipt may have been on its way; a retry is the operator's).
- `Inbox` — on `PUSH_CODE_MSG_WAITING` and after every connect the companion's queue is
  drained; the sender's key prefix is resolved against the companion's contacts, then the
  register; an unknown sender gets a `private` register entry labelled `unknown <prefix>`; the
  `message_in` carries its dedupe key and a second delivery stores nothing. Messages are filed
  under the open incident; with none open they stay on the companion. Should the journal hold
  more than one open incident (two devices that were apart each made one), it is the one that
  has been open the longest — `Derive/OpenOperations.cs`, the rule of `sync-protocol.md`, "More
  than one open operation", on the cases of `contract/fixtures/open-operations.json` (P5-27).
  A message taken from the companion is kept until the journal has it (P5-30): a write the
  store refuses leaves it held in memory, in the order heard, with its receive time; held
  messages are written first, at the next message and every 10 s (the store's wait) without
  one, and once more at a stop, which logs what is still held with its texts. The radio state
  counts them (`heldMessages`). A restart or a kill of the hub loses them.
- `SendQueue` — the batch loop with the gap, paused while no radio is connected and resumed on
  connect; `batchId` on every message of a send-to-all; the pending messages of the open
  incidents are queued again on start as restored batches.
- `/radio/send`, `/radio/send-all`, `/radio/retry`, `/radio/cancel`, `/radio/give-up` (the one
  manual status, with the operator's reason), `/radio/state`, `/radio/contacts` — in
  `BCentral.Hub/Radio/RadioRoutes.cs`, with the contract's error codes.

The `operator` on the status changes of a run is the operator of the request that caused it
(send, send-all, retry); a run no request caused (a message restored on start) and every
incoming message carry `hub`. The texts the hub writes on the radio's status changes are
English: `attempt 2/3`, `round trip 800 ms`, `no receipt after 3 attempts`, `companion error 3`,
`send failed: …`.

Without a radio, run the fake companion and point the hub at it:

```
dotnet run --project BCentral.Hub.FakeCompanion -- --port 5000      # then BCENTRAL_RADIO=tcp:localhost:5000
```

It answers like a companion (identity, clock, contacts, SENT and the receipt after
`--ack-delay-ms`, or never with `--never-ack`), and takes commands on stdin: `silent` and
`resume` (the hub goes blind, then recovers), `drop` (the hub reconnects at once), `down` and `up`
(the port closes with every connection and the hub's reconnects are refused until `up`), `msg
<text>` (a message from the first contact, pushed as "message waiting" and handed over on the
drain), `advert <n> <name>` (a node the companion hears by itself: a contact with the key byte
`n` repeated, pushed as `PUSH_CODE_NEW_ADVERT`), `contacts`, `sends`, `quit`. The fake also
answers `CMD_REMOVE_CONTACT` (OK, or ERR not found). With `--control-port <n>` the same commands (`quit` excepted)
are taken over TCP, one per connection, answered with the command's output and a last line `ok` —
how the e2e harness (`e2e/`, P4-07) drives the fake in its container, where stdin is one `docker
attach` per run. In tests the same thing is `FakeCompanionServer` on a free port.

## The box portal's API (P4-09)

On a box (`BCENTRAL_ROLE=box`) the `/box/*` routes serve the portal; on an internet hub they answer
501 `not_a_box`. The hub container never touches the host: it shares a directory with the box agent
(`box/agent/`, root on the host) — the hub's `/data`, the host's `/data/hub` — and everything goes
through files written whole and renamed into place:

| File | Written by | Read by |
| --- | --- | --- |
| `box.json` | the hub on `PUT /box/config`, after validating every field against the contract's `BoxConfig` (a failing pattern, length or enum is 400 `invalid_field` with the pointer; a wrong shape 400 `invalid_body`) and the agent's own rules (an SSID of at most 32 bytes; nothing a hostapd or NetworkManager file would need escaped: `" # \ ;`, a leading or trailing space). The passwords are hashed into the store as *pending* and never written; the certificate token is written for the agent and never read back | the agent, on apply |
| `apply.flag` | `POST /box/apply`: a request id | the agent, which removes it |
| `apply-result.json` | the agent: the contract's `ApplyResult` plus the request id | the hub, which waits up to 30 s (`BCENTRAL_APPLY_TIMEOUT_SECONDS`) for the result naming its request — else 504 `agent_timeout` and the flag is removed; a flag already there is 409 `apply_running`. The `passwords` item is the hub's own: pending hashes become the association's passwords (that role's sessions end) and the item reads `applied` |
| `status.json` | the agent, every 10 s | `GET /box/status` (the agent's blocks with the hub's merged in: `radio.state`, `peers`), `Presence` (the button window for setup login and factory reset), and `BoxStatusWatcher`, which publishes the merged status as the `box` event whenever the file changes — without `power.history` (P5-04), which only `GET /box/status` carries |
| `reboot.flag`, `factory-reset.flag` | `POST /box/reboot` (admin) and `POST /box/factory-reset` (admin, the typed confirmation **and** the presence window, else 403 `presence_required`; an audit row) | the agent, which reboots or runs `box-factory-reset --yes` |
| `cert-renew.flag`, `cert-renew-result.json` | `POST /box/certificate/renew` (P4-18; admin, operational mode, a saved configuration): a request id, answered 202 with the `cert` block as it stands once the agent's result names the request — 409 `renewal_running` while a flag is there, 504 `agent_timeout` after 30 s, the flag removed | the agent, which removes the flag, starts `box-cert-force.service` (`box-cert force`, P4-11) and writes the result; the outcome lands in `status.json`'s `cert` block when lego is done |

The agent's low-battery warning (`power.shutdown` in `status.json`, written once before its clean
power-off) becomes one `note` entry under the hub's own device in every open incident, so the
journal says why the box went down. `GET /box/config` answers 404 `not_found` on a box that has
nothing saved yet (declared in the contract since P4-18). `GET /box/presence` is the one box route
without a session: a box in setup mode answers the presence window alone, so the wizard shows "the
button was pressed" before the setup password is typed (`Cache-Control: max-age=2`, P5-04: the
route reads a file on every call); everywhere else it is 404. In setup mode
`Sessions.Resolve` reads the setup cookie when the `__Host-` cookie's session is gone (P4-18).

## The store

One SQLite file in WAL mode, a 10 s busy timeout, one connection per operation. The writers of
a hub process take turns (P5-26, `Store/WriterGate.cs`): every write is a transaction that begins
behind one gate per store file, first come, first served, the turn handed from the writer that
finishes to the one that has waited longest — SQLite's own wait is a sleep and a second look, and
a writer that began again at once kept a tablet's push out for ten seconds. Readers do not stand
at the gate. A writer that has waited the 10 s, or that SQLite refuses as busy because another
process (`backup`, `backup-set`, `takeover`) held the file that long, gets `StoreBusyException`:
a route answers `503 store_unavailable` with `Retry-After`, a CLI command prints one line and
exits 1, the peer round and the box watcher log it and try again at their next tick. Migration
`0001_initial.sql` creates `entries`, `incidents`, `register`, `devices`, `sessions`, `peers`,
`audit` and `meta`; `0002_auth_events.sql` adds `associations` (the password hashes),
`invitations`, `events` (the ring behind `GET /events`) and the devices' public key and
last-seen columns. Every tenant table has `association_id` as the first column of its primary
key and every statement filters on it (`TenancyTests` reads `Sql.cs`); the four statements that
cannot — a login names a device and no tenant, an enrolment names a code and no tenant, the CORS
allowlist is every peer's origin — are listed in `Sql.HubWideStatements` and the test holds the
list to exactly those. Entries are inserted and never updated or deleted;
`(association_id, device_id, device_seq)` is unique, so a device that forked is caught.
Incidents, register entries and devices are replaced whole by the version with the newest
`updatedAt` (on a tie, the one whose RFC 8785 canonical form sorts higher; a device's
`revoked: true` is sticky). For incidents and register entries that `updatedAt` is the hub's
(P5-02): a push from a staff or admin session is stamped on ingest (`Writer.IngestIncident` /
`IngestRegisterEntry`: the hub's clock, or 1 ms after the held version when the clock is not
past it; the same content again is `known` and keeps its stamp), the client's own value is
ignored and logged at Debug, and a hub session's push and a peer pull keep the stamp the other
hub gave. Open invitation codes are capped (`Limits.OpenInvitationsPerDevice` 3,
`OpenInvitationsPerAssociation` 10; the next mint is 429 `invitations_paused` with `Retry-After`
until the oldest expires or is used; one `invitations_paused` audit row with the device when the
pause begins, `Invitations.CapPauseBegins`, none per refusal — P5-17). The per-device request
limit is the contract's number: `Limits.RequestsPerDevice`, 1200 a minute, and a test holds the
two equal. Every journal object is validated against
`contract/journal.schema.json` before its statement runs; every API shape against
`sync-api.openapi.yaml`.

The hub's own `deviceId` (its `hubId`) and its ECDSA P-256 key pair are minted on the first
start and kept in `meta`, with a gap-free `deviceSeq` counter for the entries the hub creates
itself (the radio facts, P4-05) and the hub-wide event sequence. The hub is a device of role
`hub` in its own association from the first start.

## Backup and restore

**The hub's data is the copy that matters**: the clients keep only a cache. `bcentral backup`
takes a consistent copy of the whole store through SQLite's online backup (the equivalent of
`sqlite3 .backup`) and writes it as `bcentral-<yyyyMMdd-HHmmss>.sqlite` under the backups
directory (`/data/backups` in the image). On the internet hub `deploy/backup.sh` runs it nightly,
encrypts the file with `age` and ships it off the host (`deploy/README.md`, "Backups"); on the box
the agent copies it to a USB stick, encrypted the same way (P5-12: `backup-set`, `box/README.md`,
"Backups to a USB stick"; `docs/restore.md`). The copy holds the hub's private key and the password hashes:
handle it as the hub itself.

To restore:

1. Stop the hub (the container, or the `dotnet` process).
2. In the data directory, move `bcentral.sqlite` aside together with `bcentral.sqlite-wal` and
   `bcentral.sqlite-shm` if they exist (they belong to the old file and must not be mixed with
   the restored one).
3. Copy the chosen backup to `bcentral.sqlite`.
4. Start the hub. It applies any migration newer than the backup on the way up; `bcentral
   identity` prints the same `deviceId` as before, because it is in the file. Sessions are in
   the file too, so the devices stay logged in; login nonces and rate-limit windows are in
   memory and start afresh.

A backup can also be opened read-only with any SQLite tool, or by the hub itself with
`--data` pointing at a directory that holds it under the name `bcentral.sqlite`.
