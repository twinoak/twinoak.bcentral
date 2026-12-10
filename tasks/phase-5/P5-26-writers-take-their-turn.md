# P5-26 — Writers take their turn: a push is not kept out by a writer that never pauses

**Depends on:** —

## Goal

On 2026-12-09 the Hub workflow failed on `main` (commit `52f76a3`, run 48413029882):
`BoxBackupTests.Backup_set_leaves_no_wal_or_shm_beside_its_copy_and_holds_the_entry_written_just_before_while_a_writer_writes`
ended after 10 s with `SQLite Error 5: 'database is locked'`. P5-25 saw the same once on the
workstation and took it for the backup step. It is not the backup. The stack is
`HubClient.Push` at `BoxBackupTests.cs:511` → `SyncRoutes.PushEntries` → `Union.Import` →
`SqliteStore.Transact` → `BeginTransaction`: the push *before* the backup command starts.
The test's writer thread calls `AppendHubEntry` without a pause, and the push never got the
write lock.

SQLite's wait for a lock is not a queue. A connection that finds the store busy sleeps and
asks again; a writer that commits and begins again at once has the lock back before the
sleeper looks. In the hub, any code that writes one transaction after another does the same
to a tablet's push: the tablet waits ten seconds and gets a 500. Nothing is lost (the app
offers the entry again), but the table sees a failed round, and `main` turns red at random.

## Read first

`hub/BCentral.Hub.Core/Store/SqliteStore.cs` (`Transact`, `ConnectionString`,
`BusyTimeoutSeconds`, `CopyInto`, and every other place a write begins),
`SqliteStore.Auth.cs` (`AppendAudit`, `NextAuditId`), `Migrator.cs` (its own
`BusyTimeoutSeconds` and the opener's wait), `Merge/Union.cs` (`Import`),
`hub/BCentral.Hub/Sync/SyncRoutes.cs` (`PushEntries`), `Peers/PeerSyncService.cs`,
`Http/Errors.cs`, the contract's `Unavailable` response and `store_unavailable`,
`hub/BCentral.Hub.Tests/Http/BoxBackupTests.cs` (the test above),
`tasks/phase-5/reports/P5-17.md` (the backup's retry, the two openers), `P5-24.md` (how 200
runs on two CPUs with `/tmp` on a tmpfs were made), `P5-25.md` (its follow-up),
`docs/open-questions.md` 4.41.

## Scope

In:
- **One queue for the writers of a hub process.** Every write transaction of `SqliteStore`
  begins behind one gate per store file, shared by every `SqliteStore` on the same path in
  the process. The gate is first come, first served, and the turn is handed over: the writer
  that finishes gives it to the one that has waited longest, so a writer that comes straight
  back stands behind those already waiting. A `lock` or a `SemaphoreSlim` alone does not
  promise that order; the report says what the gate is made of and why the order holds. The
  code that writes stays synchronous, as it is.
- **Nothing writes round the gate.** A source test holds that `BeginTransaction` and `BEGIN`
  occur in the store only inside the gate and in the opener (`Open`, the migrator), which
  runs before anyone else has the store. A write that runs without a transaction today moves
  into one.
- **Readers do not wait at the gate.** A test: a writer is held inside its transaction, and a
  read of the journal answers meanwhile.
- **One limit for the wait** (4.41). A writer waits at the gate at most the store's busy
  timeout (10 s today), counted from when it asked. Past it the store throws one named
  exception. A route answers `503 store_unavailable` with `Retry-After` — the contract's
  `Unavailable`, added to every writing route that does not list it — and never a 500. A
  write inside the gate that SQLite itself refuses as busy (another process held the file
  past the timeout) gets the same answer. The report lists every writer that is not a route
  (the peer round, the radio's inbox, the audit log, the watchers) and what each does with
  the exception. SQLite's own busy timeout stays as it is: it is for the other processes
  (`backup`, `backup-set`, `takeover`, a second opener).
- **The app's side.** A test of the sync client: a push answered `503 store_unavailable`
  leaves its entries waiting, the next round sends them, and none lands on the refused list.
- **Tests, none with a sleep standing in for an order:**
  - *The order.* A is held inside its transaction by a hook. B asks, then C; the test waits
    until the gate counts each as waiting. A is released: B runs before C, and a D that asks
    while B runs comes after C.
  - *No writer kept out.* One thread writes without a pause; another client makes 200
    pushes. Each succeeds, and while a push waited the loop's thread got at most one more
    turn (the gate counts turns; the test reads the counts, not a clock).
  - *The test that failed*, unchanged, 200 runs in a row on two CPUs with `/tmp` on a tmpfs
    (P5-24's method), none failed. The same loop on the tree before the fix, with how many of
    how many failed, so the report shows that the condition reproduces the fault. If it does
    not reproduce there, the report says under which condition it did.
  - *The limit.* The gate is held past a limit the test sets short: the route answers
    `503 store_unavailable` with `Retry-After`, and nothing was written.
- **The backup's copy step** (`CopyInto`) keeps its retry. The report says whether any
  failure of either loop was in the copy step, with the stack if one was.

Out: a queue between processes; asynchronous writes; one transaction for a whole peer round;
a different busy timeout.

## Acceptance

- Hub tests, app tests and e2e green; `dotnet format` and the build clean.
- The report names what the gate is made of, lists the code that writes one transaction
  after another, and gives both loops' counts and wall times.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run test
npm --prefix contract run lint
npm run e2e
```
