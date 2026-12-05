# P4-04 — Hub: the companion link in C#, and a fake companion

**Depends on:** P4-02. (Parallel with P4-03; file order runs it after.)

## Goal

The hub can talk to a MeshCore companion over USB serial or TCP exactly as the browser did:
frames, commands, pushes, contacts, send, ack, next-message. Plus a fake companion (TCP) that
behaves like a real one, so everything above this layer is testable on a workstation and in
CI without a radio.

## Read first

`app/src/radio/serial.ts` (the whole file — constants, frame helpers, parsers, payload
builders, `CompanionLink`, timing rules), `app/src/radio/serial.test.ts` (the fixtures to
port), `app/src/radio/radioStore.svelte.ts` (connect/reconnect/blind rules, clock drift),
`tasks/phase-0/reports/P0-04.md`, `tasks/phase-1/reports/P1-07.md`, `tasks/CONVENTIONS.md`.

## Scope

In — `BCentral.Hub.Core/Radio/`:
- `Protocol/`: every constant and layout from `serial.ts` as C# (`Frames.Extract`,
  `Frames.Wrap`, parsers `SelfInfo`, `DeviceInfo`, `Contact`, `ContactMessage` v1/v3, `Sent`,
  `Ack`, `CurrentTime`, payload builders `TextMessage`, `SetTime`, `AddContact`,
  `AppStart`, `DeviceQuery`), pure, byte-layout comments kept.
- `CompanionLink`: one command at a time, expected response codes, quiet period, push inbox,
  `WaitForPush`, `SetTime`, `GetTime`, `GetContacts`, `Query`, `NextMessage`, `SendText`,
  exactly the behaviour of the TypeScript class; transports `SerialTransport`
  (`System.IO.Ports`, DTR/RTS asserted, 1200 ms boot wait, read loop) and `TcpTransport`
  (MeshCore's TCP companion framing, same `<`/`>` frames).
- `RadioSupervisor` (a `BackgroundService`): configured transport (`BCENTRAL_RADIO=serial:
  /dev/ttyACM0|tcp:host:port|none`), connect on start, reconnect with the P1-07 backoff on
  failure or disconnect, clock sync on connect, drift logged, contacts refreshed on connect
  and on demand, `LastHeardAt` on every frame, `blind` after the configured minutes, a
  `RadioState` snapshot and a change event other services subscribe to.
- `BCentral.Hub.FakeCompanion`: a console app and a reusable in-process class that listens
  on TCP and speaks the companion protocol: a configurable self, a contact list, replies
  `RESP_CODE_SENT` with an ack id, then `PUSH_CODE_SEND_CONFIRMED` after a configurable
  delay (or never, to test give-up), can inject incoming messages from a contact
  (`PUSH_CODE_MSG_WAITING` → `CMD_SYNC_NEXT_MESSAGE` drain), can drop the connection. Used
  by this task's tests, by P4-05, and by the e2e harness (P4-07).
- Tests: the full `serial.test.ts` fixture set ported (frame splitting at every cut,
  parsers, builders); `CompanionLink` against the fake over TCP (command/response, push
  inbox, next-message drain); supervisor: connect, blind after fake-clock minutes, reconnect
  after the fake drops the connection.

Out: outbox, inbox→journal (P4-05); the radio HTTP API (P4-05).

## Acceptance

- Ported tests green with the same fixtures as the TypeScript ones.
- `dotnet run --project hub/BCentral.Hub.FakeCompanion -- --port 5000` and the supervisor
  configured with `tcp:localhost:5000` reach `connected`, list the fake's contacts, and go
  `blind` when the fake goes silent.
- Manual: a real companion on USB (record board, firmware, port) reaches `connected` with
  self info and contacts logged.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
```
