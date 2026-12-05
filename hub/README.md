# hub

The hub (C#/ASP.NET Core, Docker): the journal of record for an operation, the owner of the
MeshCore companion radio on the box, union merge of every device's entries, peer sync with
other hubs, live updates to clients (SSE), and the server of the app itself. One container,
two deployments: the box in the kit (with radio) and the internet hub (without).

See `docs/architecture-v2.md`, `docs/security.md`, `contract/sync-protocol.md`, `spec/ROADMAP.md`
phase 4 and `tasks/CONVENTIONS.md` (Hub).

## What is here (P4-02, P4-03, P4-04)

The core (P4-02): a SQLite store of entries that are never changed, schema validation at the
door, union merge, the derivations the radio logic needs, the hub's own identity. The HTTP server
(P4-03): the contract's auth (device keys, vouching, challenge-response, sessions, invitations,
admin, audit), the sync routes, the event stream, peers and pairing, the app served at `/`, and
the Dockerfile. The companion link (P4-04): the MeshCore companion protocol in C#, the link over
USB serial or TCP, the radio supervisor, and a fake companion. The radio logic is P4-05 (the
radio routes answer 503 `no_radio_here` and the supervisor is not yet hosted until then), the box
agent P4-09 (the box routes answer 501).

| Project | Holds |
| --- | --- |
| `BCentral.Hub` | the executable: `serve` (default) and the CLI (`backup`, `identity`, `hash-password`, `box add`); `Http/` (host, options, limits, middleware, errors, static app), `Contract/` (the OpenAPI document, request validation, route metadata), `Auth/`, `Sync/`, `Events/`, `Peers/` |
| `BCentral.Hub.Core` | `Store/` (migrations, `SqliteStore`, `Migrator`), `Validation/` (`SchemaValidator` over `contract/journal.schema.json`), `Merge/` (`Union`, `NewestWins`, RFC 8785 `Canonical`), `Derive/` (status chain, points, undelivered, corrections), `Journal/` (the contract's words and field readers), `Radio/` (`Protocol/` — every constant, frame helper, parser and payload builder of the companion protocol —, `CompanionLink`, `Transports/` serial and TCP, `RadioSupervisor`, `RadioOptions`, `RadioState`) |
| `BCentral.Hub.Tests` | xunit: the store, the merge rules, a property test for union, tenancy, the derivations; `Http/` hosts the hub in process and tests every route against the contract; `Radio/` the protocol with the app's fixtures, the link over an in-memory transport and over TCP against the fake companion, the supervisor |
| `BCentral.Hub.FakeCompanion` | a TCP companion for tests and demos: `FakeCompanionServer` and `CompanionScript` in process, and a console app (`dotnet run --project BCentral.Hub.FakeCompanion -- --port 5000`) that takes `silent`, `resume`, `drop` and `msg <text>` on stdin |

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
| `hash-password` | a PBKDF2-HMAC-SHA256 hash (600 000 iterations) of the password read from stdin, for `BCENTRAL_*_PASSWORD_HASH` |
| `box add <short>` | a one-time pairing code for the box `<short>` (24 hours) |

Options: `--data <dir>` (`BCENTRAL_DATA`, default `./data`), `--backups <dir>`, `--contract <dir>`
(`BCENTRAL_CONTRACT`, `/contract`, or the repository's `contract/`).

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
it connects on start, reads the companion's identity, sets its clock (and logs the drift), reads
the contact list, reconnects with the P1-07 backoff (2, 5, 10, 30 s, the last repeating) when the
link is lost or an attempt fails, and reports `blind` when nothing has been heard for the
configured time. Configuration (read by `RadioOptions.FromEnvironment`; the server wires it in
P4-05):

| Variable | Default | Meaning |
| --- | --- | --- |
| `BCENTRAL_RADIO` | `none` | `serial:/dev/ttyACM0`, `tcp:<host>:<port>`, or `none` |
| `BCENTRAL_RADIO_BLIND_MINUTES` | `15` | connected but nothing heard for this long is `blind` |

Without a radio, run the fake companion and point the hub at it:

```
dotnet run --project BCentral.Hub.FakeCompanion -- --port 5000      # then BCENTRAL_RADIO=tcp:localhost:5000
```

It answers like a companion (identity, clock, contacts, SENT and the receipt after
`--ack-delay-ms`, or never with `--never-ack`), and takes commands on stdin: `silent` and
`resume` (the hub goes blind, then recovers), `drop` (the hub reconnects), `msg <text>` (a message
from the first contact, pushed as "message waiting" and handed over on the drain), `contacts`,
`sends`, `quit`. In tests the same thing is `FakeCompanionServer` on a free port.

## The store

One SQLite file in WAL mode, a 10 s busy timeout, one connection per operation. Migration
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
`revoked: true` is sticky). Every journal object is validated against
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
directory (`/data/backups` in the image). P4-11 runs it nightly on the box and ships the files
off-host, encrypted. The copy holds the hub's private key and the password hashes: handle it as
the hub itself.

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
