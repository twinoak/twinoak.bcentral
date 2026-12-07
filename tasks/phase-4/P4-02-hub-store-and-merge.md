# P4-02 — Hub: solution, store, validation, merge

**Depends on:** P4-01.

## Goal

The hub's core, with no HTTP yet: a SQLite store of entries that are never changed, schema
validation at the door, and union merge — proven against the contract examples and a
property test, so everything above it can trust it.

## Read first

`tasks/CONVENTIONS.md` (Hub section), `contract/journal.schema.json`,
`contract/sync-protocol.md`, `app/src/store/journalStore.ts`, `status.ts`, `dedupeKey.ts`,
`journalView.ts` (the derivations the hub must reproduce for its own radio logic later).

## Scope

In:
- `hub/BCentral.Hub.sln` with the four projects from the conventions (`net10.0`, a `global.json`
  pinning SDK 10.0 with `rollForward: latestFeature`), `Directory.Build.props`
  (nullable, warnings as errors, LangVersion latest), `.editorconfig`, `dotnet format` in
  the verify line. A `README.md` in `hub/` on building and running.
- `BCentral.Hub.Core`:
  - `Store/`: `Migrations/0001_initial.sql` (tables `entries`, `incidents`, `register`,
    `devices`, `meta`; `entries(id PK, device_id, device_seq, incident_id, type, timestamp,
    json)` with `UNIQUE(device_id, device_seq)` and indexes on incident, type, refers_to,
    dedupe_key; incidents/register with `updated_at`), `Migrator`, `SqliteStore`
    (`AppendEntries`, `UpsertIncidents`, `UpsertRegister`, `Summary`, `Since`,
    `EntriesForIncident`, …), WAL on, busy timeout, one connection per operation.
  - `Validation/SchemaValidator`: loads `contract/journal.schema.json` (path from config,
    default `../contract` in dev, `/contract` in the image), validates envelopes and single
    entries; `ValidationError` names the entry id and the JSON pointer.
  - `Merge/Union`: given an envelope → accepted / known / rejected per the protocol; `known`
    = same id already stored (byte-identical JSON is not required — same id is same fact);
    `message_in` with a known `dedupeKey` but new id → `known` (the contract's dedupe);
    incidents and register by `updatedAt` rule.
  - `Derive/`: `StatusOf`, `PointsFor`, `UndeliveredFor` (corrected 2026-12-07, P5-00: it said
    `UnconfirmedFor`, and P4-00 removed "unconfirmed") — ports of `status.ts` /
    `journalView.ts` sufficient for the radio logic and the summary endpoints; tested
    against `walkthrough.json` for the same results the app's tests assert.
  - **The register is master data, not operation data.** It has no incident scope, it
    survives every operation, and it is expected to hold 50–100 radios and 30–50 external
    contacts prepared long before any operation (decided 2026-12-05). The store keeps it as
    its own table with `updatedAt`, indexes on `publicKey` and `street`, and the merge rule
    from the contract; a client that joins receives it before anything else (P4-06 orders the
    first sync so).
  - **The hub's data is the copy that matters** (the clients' journal folder is gone, P4-00):
    a `Backup` operation (`sqlite3 .backup`-equivalent through the connection) to a dated file
    under `/data/backups`, callable from a CLI and later from P4-11's nightly job; a restore
    path documented in `hub/README.md`.
  - **Tenancy from the first migration**: `association_id` on every table (entries, incidents,
    register, devices, sessions, peers, audit), every store method takes the tenant and every
    query filters on it; a test that a store opened for tenant A never returns a row of B.
  - Own identity: the hub's `deviceId` (ULID minted on first start, stored in `meta`) and
    gap-free `deviceSeq` for the entries it will create itself.
- `BCentral.Hub.Tests`: the walkthrough round-trips (import → summary → since → identical);
  union is idempotent and commutative (import A then B equals B then A, for generated
  envelopes — a small property test with `FsCheck` or a hand-rolled generator); a rejected
  entry leaves the store unchanged; `UNIQUE(device_id, device_seq)` violation with a
  different id is rejected with a named reason (a device that forked); `updatedAt` rule.

Out: HTTP, radio, Docker (next tasks).

## Acceptance

- `dotnet build` with zero warnings; `dotnet test` green; `dotnet format --verify-no-changes`.
- Importing `contract/examples/walkthrough.json` twice yields `accepted: 13, known: 0` then
  `accepted: 0, known: 13`.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
```
