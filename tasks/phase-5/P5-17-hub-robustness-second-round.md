# P5-17 — Hub robustness, second round: the first start, one undelivered rule, patterns that agree, why there is no fix

**Depends on:** —

## Goal

The hub's own loose ends from the phase-5 reports, each small, each with a test: a race at
the very first start, a list the hub and the app derive differently, patterns that .NET and
the browser read differently, and a GNSS state the hub knows and tells nobody.

## Read first

The hub's migration code and how the container's health check opens the store,
`hub/BCentral.Hub.Core/Derive/Undelivered.cs` and the app's undelivered derivation,
`SendQueue` and `RadioService`, the ingest path (signature, `validUntil`, `known`),
`Limits.cs`, the invitation caps, `GnssFixReply`/`GnssFixState`,
`hub/BCentral.Hub/Box/CompanionClockWriter.cs`, the `backup-set` command (P5-12),
`contract/sync-api.openapi.yaml` (every `pattern:`), `box/agent/box_agent_config.py`
(its patterns end `(?![\s\S])`), `tasks/phase-5/reports/P5-02.md`, `P5-03.md`, `P5-04.md`,
`P5-06.md`, `P5-09.md`, `P5-10.md`, `P5-12.md`, `docs/open-questions.md` 4.6, 4.7, 4.10, 4.11.

## Scope

In:
- **Two processes open a brand-new store** (P5-09): the hub and a CLI command — the
  container's health check runs one — race in the migration (`UNIQUE constraint failed:
  schema_migrations.version`, seen once). Migrations run inside `BEGIN IMMEDIATE` with a
  busy timeout of 30 s and read the version again inside the transaction; the one that comes
  second finds the schema current and goes on. Test: eight openers on one new file at the
  same instant, fifty rounds, the health-check command among them, none fails.
- **One undelivered rule (4.6)**: the hub's derivation learns what the app's has since P5-03
  — a given-up radio message that was then sent another way has left the undelivered list —
  so "Retry all" on the queue skips it. One fixture journal under `contract/fixtures/` is
  read by the hub's test and the app's test, and both must derive the same list from it.
- **`SendQueue`'s loop** survives a state-change handler that throws (P5-04), with the same
  guard as `RadioService`; a test injects a failing handler and the next message still goes.
- **`known` before the signature** (P5-10): an entry the store already holds (same id, same
  content) answers `known` whatever its key's `validUntil`; only an entry that is new is
  judged, and may then be `key_rotated`.
- **Patterns** (P5-02): `Incident.name`, `Incident.createdBy` and `Device.name` refuse
  control characters like the eight fields of P5-02. Every pattern in the contract that ends
  in a bare `$` is rewritten to end `(?![\s\S])`, so .NET, ajv and Python agree about a
  trailing line feed; a contract test lists every `pattern:` and fails on a bare `$`. One
  file `contract/fixtures/patterns-hostile.json` (schema name, value, accept or refuse) is
  run by the hub's tests, the app's tests and the agent's tests.
- **Invitation caps (4.7)**: one audit row `invitations_paused` when a pause begins, with
  the device that hit the cap; not one per refused request.
- **The request limit (4.10)**: 1200 requests a minute for a device's session, `429
  rate_limited` with `Retry-After`, named in the contract; a test holds the number in the
  contract's text equal to the constant in `Limits.cs`.
- **GNSS** (P5-06): `GnssFixReply` reads both spellings of the fix line, `> Fix … ago` (what
  the firmware at `a2921870` prints) and `> Last fix … ago` (what `companion_cli.md`
  documents), by exact prefix, with a fixture for each. `/radio/state` and the box status
  gain `gnssFixReason`, one of `fix`, `searching`, `receiver_off`, `no_receiver`,
  `not_reported` (a firmware without the command), from the state the hub already keeps;
  contract and fixtures. `companion-clock.json` says `"gnssFix": null` when it is not known:
  the word `unknown` is gone from the hub (the agent reads null already; P5-18 removes the
  word there). The hub does not send `gps on` and changes no setting on a radio (4.11).
- **`backup-set`** (P5-12) leaves no `store.sqlite-wal` or `-shm` beside its copy, and the
  copy holds an entry written just before the command while another connection keeps
  writing (a test with a writer).
- **e2e**: with the fake companion at `gnss fix`, `GET /radio/state` on the box hub reads
  `gnssFix: true`, `gnssFixReason: fix`; switched to searching, `false` and `searching`.

Out: keeping the verification report across a restart; a per-message `earliestAt`; the
peer watermark with a second box; any change to what the hub sends to a radio.

## Acceptance

- Hub, app, agent tests and e2e green; the race test's fifty rounds in the report.
- The report lists every pattern that changed its ending.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run test
box/check.sh
npm run e2e
```
