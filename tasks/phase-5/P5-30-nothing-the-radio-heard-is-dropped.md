# P5-30 — Nothing the radio heard is dropped for a store that refuses a write

**Depends on:** —

## Goal

P5-26's first follow-up. `Inbox.DrainAsync` takes a message out of the companion's queue
and writes it to the journal. When the store refuses the write — a `StoreBusyException`
after the gate's wait, or any other store error — the inbox logs the text and goes on to
the next message. The companion no longer holds the message, so the log line is all that is
left of it: a radio message the journal never shows. It was so for any store error before
P5-26; the queue only made it visible.

## Read first

`hub/BCentral.Hub.Core/Radio/Inbox.cs` (`DrainAsync` and its catch),
`Radio/RadioJournal.cs`, `Radio/RadioService.cs` (what starts a drain, the service's stop),
`Radio/RadioFanout.cs` (P5-26's handling of a refused event), `Store/WriterGate.cs`
(`StoreBusyException`), the radio state in `contract/sync-api.openapi.yaml` and the radio
page that shows it, `hub/BCentral.Hub/Box/BoxStatusWatcher.cs` (`NoticeShutdown`), the hub's
radio tests and their fake companion, `tasks/phase-5/reports/P5-26.md` (the table of writers
that are not routes; follow-ups 1 and 2), `docs/open-questions.md` 4.47.

## Scope

In:
- **A message taken from the companion is kept until it is in the journal (4.47).** What
  the inbox could not write it holds in memory, in the order it arrived, with the time it
  was received. Held messages are written first, before anything newer, so the journal has
  them in the order the radio heard them and with their own receive times.
- **The inbox tries again by itself.** While it holds anything, it tries again at a fixed
  interval (the store's wait, from the same constant), not only when the next message
  arrives. The interval is given by the service's clock, so a test moves it.
- **Written once.** A message whose journal write succeeded and whose event was then refused
  (P5-26: `RadioFanout` logs it) is not written again.
- **The radio state counts them.** The radio state gains the number of messages heard and
  not yet in the journal; the radio page shows one warning line while it is above zero, in
  both languages, with the count under `{n}` and two forms. Contract, hub test, app test.
- **At a stop of the service** the inbox tries once more. What it still holds then is logged
  with its text, as today, and the log line says how many.
- **Tests, none with a sleep standing in for an order:** the store refuses the first writes
  and then takes them (the message is in the journal once, with its receive time); a second
  message that arrives meanwhile comes after it; the count rises and falls; an event refused
  after the write does not write the message twice; the retry runs with no new message.
- **`BoxStatusWatcher.NoticeShutdown`** writes its mark and its notes in one transaction
  (P5-26's second follow-up): a refusal leaves neither, and the next poll writes both.

Out: keeping held messages across a restart of the hub (the report says what a restart
loses and what a file beside the store would cost); writing a push's events in the
transaction of its import; a read that SQLite refuses as busy; a peer round's `lastAttempt`
after a refused write.

## Acceptance

- Hub tests, app tests and e2e green; `dotnet format` and the build clean.
- The report says what each kind of stop (the service's stop, a restart of the hub, a kill)
  does to a held message.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run lint && npm run format:check && npm run test
npm --prefix contract run lint
npm run e2e
```
