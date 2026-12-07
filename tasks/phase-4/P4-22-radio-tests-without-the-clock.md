# P4-22 — The radio tests do not race the wall clock

**Depends on:** P4-21.
**Model:** claude-opus-5-5

## Goal

`RadioTests.A_send_is_sent_then_delivered_and_every_fact_reaches_the_stream` failed on CI on
2026-12-07 ("timed out waiting for … to be delivered", 15 s) on a merge commit, and passed on
the next two runs of the same `main`. A test that fails one run in three is not a gate. The
cause is a wall-clock race: the rig gives the hub an ack window of 0.3–0.5 s
(`BCENTRAL_RADIO_ACK_MIN/MAX_SECONDS` in `RadioRig.StartAsync`) while the fake companion
acks after 50 ms — fine on a workstation, lost on a loaded shared runner, where the ack
lands after the window has closed and the hub has moved on. After this task every radio
test's outcome is decided by what the fake does, never by how fast the runner is.

## Read first

`hub/BCentral.Hub.Tests/Http/RadioTests.cs` (`RadioRig.StartAsync`, the settings, every
`WaitForStatus`), `hub/BCentral.Hub.Tests/Radio/TestSupport.cs` (`Wait.Until`),
`hub/BCentral.Hub.FakeCompanion/CompanionScript.cs` (`AckDelay`, `Scheduled`),
`hub/BCentral.Hub.Core/Radio/RadioOptions.cs` (the ack window and the gap),
`tasks/phase-4/reports/P4-05.md` (what the window means), `tasks/CONVENTIONS.md` (Tests).

## Scope

In:
- `RadioRig.StartAsync`'s default ack window becomes wide — 5 s minimum, 10 s maximum, or
  whatever the hub accepts — so that a delivered message is delivered however slow the
  runner; the tests that exercise the window's *expiry* (the give-up chains at lines ~273,
  ~608, ~647 and any other that relies on no ack arriving) pass a tight window through
  `settings` explicitly, next to their `AckDelay = null`, with a comment saying the window
  is what is under test there. No test keeps a tight window and a real ack together.
- `Wait.Until`'s default and `WaitForStatus`'s 15 s: raised to 60 s. A wait that is right
  takes the same time as before; only a wait that would have failed takes longer, and the
  message then names the state it saw (`status` so far, the chain) rather than only what it
  waited for.
- A sweep of the other hub tests for the same shape: a wall-clock window shorter than a
  second combined with a real event that must arrive inside it — the SSE "within 5 s"
  assertions of P4-17 (keep the 5 s, those are generous), the peer scheduler's 60 s
  (`PeerSyncService` tests use a fake clock already? verify), the invitation lifetime in
  e2e (20 s, fine). Report each as kept or changed.
- CI: `dotnet test` in `hub.yml` runs the radio tests with the same settings as locally
  (no runner-specific numbers); if the job needs `--blame-hang-timeout` to fail fast on a
  hang rather than after the job's own limit, add it with a generous value (10 min).
- `FOLLOWUPS.md`: the entry of 2026-12-07 marked done.

Out: the hub's production defaults for the window (`RadioOptions.DefaultAckWindow*`),
which are the radio's business, not the tests'.

## Acceptance

- `dotnet test` green ten times in a row locally (`for ($i=0; $i -lt 10; $i++) { dotnet test
  --no-build }` after one build, the count in the report), and green on the branch's CI run.
- `git grep -n "AckMinSecondsVariable" hub/BCentral.Hub.Tests` shows the rig's wide default
  and the explicit tight settings only in the tests that assert give-up.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
```
