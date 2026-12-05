# hub

The hub (C#/ASP.NET Core, Docker): the journal of record for an operation, the owner of the
MeshCore companion radio on the box, union merge of every device's entries, peer sync with
other hubs, live updates to clients (SSE), and the server of the app itself. One container,
two deployments: the box in the kit (with radio) and the internet hub (without).

See `docs/architecture-v2.md`, `spec/ROADMAP.md` phase 4 and `tasks/CONVENTIONS.md` (Hub).

## What is here (P4-02)

The core, with no HTTP yet: a SQLite store of entries that are never changed, schema
validation at the door, union merge, the derivations the radio logic needs, and the hub's own
identity. The HTTP server is P4-03, the companion link P4-04, the radio logic P4-05.

| Project | Holds |
| --- | --- |
| `BCentral.Hub` | the executable: today the CLI (`backup`, `identity`); P4-03 adds the server |
| `BCentral.Hub.Core` | `Store/` (migrations, `SqliteStore`, `Migrator`), `Validation/` (`SchemaValidator` over `contract/journal.schema.json`), `Merge/` (`Union`, `NewestWins`, RFC 8785 `Canonical`), `Derive/` (status chain, points, undelivered, corrections), `Journal/` (the contract's words and field readers) |
| `BCentral.Hub.Tests` | xunit: the walkthrough round-trip, the merge rules, a property test for union, tenancy, the derivations against the walkthrough |
| `BCentral.Hub.FakeCompanion` | a TCP companion for tests and demos (P4-04; a stub until then) |

## Building

Needs the .NET SDK 10.0 (`global.json` pins the major and rolls forward within it) and the
repository checked out whole: the schema is read from `../contract/`, never copied in.

```
cd hub
dotnet build -warnaserror
dotnet test
dotnet format --verify-no-changes
```

Every warning is an error (`Directory.Build.props`), and `.editorconfig` is enforced by
`dotnet format`; run `dotnet format` without the flag to fix what it reports.

## Running

Nothing listens yet. The CLI works on the store directly:

```
dotnet run --project BCentral.Hub -- identity                 # the hub's deviceId (minted on first start)
dotnet run --project BCentral.Hub -- backup                   # a dated copy under <data>/backups/
```

Options and their defaults:

| Option | Environment | Default | What |
| --- | --- | --- | --- |
| `--data <dir>` | `BCENTRAL_DATA` | `./data` | the data directory; the store is `bcentral.sqlite` in it (`/data` in the image) |
| `--backups <dir>` | — | `<data>/backups` | where `backup` writes |
| `--contract <dir>` | `BCENTRAL_CONTRACT` | `/contract` if it exists, else the repository's `contract/` found by walking up from the executable | where `journal.schema.json` is |

## The store

One SQLite file in WAL mode, a 10 s busy timeout, one connection per operation. The first
migration (`BCentral.Hub.Core/Store/Migrations/0001_initial.sql`) creates `entries`,
`incidents`, `register`, `devices`, `sessions`, `peers`, `audit` and `meta`; every tenant table
has `association_id` as the first column of its primary key, and every statement filters on it
(a test reads the SQL and checks). Entries are inserted and never updated or deleted;
`(association_id, device_id, device_seq)` is unique, so a device that forked is caught.
Incidents and register entries are replaced whole by the version with the newest `updatedAt`
(on a tie, the one whose RFC 8785 canonical form sorts higher). Every object is validated
against `contract/journal.schema.json` before its statement runs.

The hub's own `deviceId` is minted on the first start and kept in `meta`, with a gap-free
`deviceSeq` counter for the entries the hub creates itself (the radio facts, P4-05).

## Backup and restore

**The hub's data is the copy that matters**: the clients keep only a cache. `bcentral backup`
takes a consistent copy of the whole store through SQLite's online backup (the equivalent of
`sqlite3 .backup`) and writes it as `bcentral-<yyyyMMdd-HHmmss>.sqlite` under the backups
directory (`/data/backups` in the image). P4-11 runs it nightly on the box and ships the files
off-host, encrypted.

To restore:

1. Stop the hub (the container, or the `dotnet` process).
2. In the data directory, move `bcentral.sqlite` aside together with `bcentral.sqlite-wal` and
   `bcentral.sqlite-shm` if they exist (they belong to the old file and must not be mixed with
   the restored one).
3. Copy the chosen backup to `bcentral.sqlite`.
4. Start the hub. It applies any migration newer than the backup on the way up; `bcentral
   identity` prints the same `deviceId` as before, because it is in the file.

A backup can also be opened read-only with any SQLite tool, or by the hub itself with
`--data` pointing at a directory that holds it under the name `bcentral.sqlite`.
