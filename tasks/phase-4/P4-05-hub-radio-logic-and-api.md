# P4-05 — Hub: outbox, inbox, queue, and the radio API

**Depends on:** P4-03, P4-04.

## Goal

The hub is the single writer of every radio fact: it transmits outgoing messages one at a
time with the contract's retry rule, records sent / delivered / given up, drains incoming
messages into the journal with dedupe, runs the send-to-all queue with its gap and pause, and
exposes it all through the contract's `/radio/*` routes and SSE.

## Read first

`contract/text-protocol.md` (every rule), `contract/sync-protocol.md` (single-writer section),
`contract/sync-api.openapi.yaml` (`/radio/*`), `app/src/radio/outbox.svelte.ts`,
`inbox.svelte.ts`, `sendQueue.svelte.ts`, `app/src/store/outgoing.ts`,
`tasks/phase-0/reports/P0-05.md`, `P0-06.md`, `tasks/phase-1/reports/P1-01.md`,
`tasks/phase-3/reports/P3-07.md`, `P3-08.md`, `tasks/phase-4/reports/P4-00.md`.

## Scope

In — `BCentral.Hub.Core/Radio/` and `BCentral.Hub/Radio`:
- `Compose`: `ØVELSE ` for drill incidents, the 160-byte rule (reject with the byte count),
  `refersTo` for replies, `batchId` for send-all. Two simultaneous sends to one recipient are
  two messages, transmitted in the order the hub accepted them.
- `CompanionContacts`: the hub, not the radio, decides which contacts the companion knows.
  Before a send, the recipient's key must be in the companion's table (`CMD_ADD_UPDATE_CONTACT`
  with the register's label as the name); the hub keeps the companion's table equal to the
  register's keyed entries as far as capacity allows (`DeviceInfo.maxContacts` from the
  companion), prefers entries assigned to open points and recently heard ones when it must
  choose, and reports in `/radio/state` how many of the register's radios the companion
  holds (`contacts: {known, registered, max}`). A send to a radio that cannot be loaded fails
  with a named error, never silently. The contact list the companion learns by itself
  (adverts) is read but never trusted as the register.
- `Outbox`: one transmission at a time; `TextMessage` with the companion-aligned timestamp
  (never backwards), `RESP_CODE_SENT` → `sent`, ack → `delivered`, resend with the same
  timestamp up to the configured attempts, then `given_up`; every transition a
  `status_change` written by the hub (`operator` = the operator from the request that caused
  it, or `hub` for radio-driven ones); P3-08's `transmitting` vs `waiting` and `Cancel`.
- `Inbox`: on `PUSH_CODE_MSG_WAITING` and after connect, drain; sender by key prefix →
  register entry (unknown → `private` entry with the key, as P0-06); `message_in` with
  `dedupeKey`; nothing in the text is parsed; channel messages logged only.
- `SendQueue`: the batch loop with the gap setting, paused while disconnected, resumed on
  connect, `batchId` on every message, re-queue of `pending` mesh messages on start.
- Manual give-up (`given_up` with text) through the hub — the only writer.
- HTTP: `/radio/state`, `/radio/contacts`, `/radio/send`, `/radio/send-all`, `/radio/retry`,
  `/radio/cancel`, `/radio/give-up`, with the contract's error shapes; every change fans out
  on SSE (`entry` and `radio` events).
- Settings in config: attempts, gap seconds, blind minutes, ack window bounds, companion
  contact policy (sync all / assigned-first).
- Tests, against the fake companion from P4-04: send → sent → delivered; no ack ×3 →
  given_up with equal timestamps and attempts 0,1,2; an incoming text from the fake → one
  `message_in`, nothing else changes; the same incoming delivered twice → one entry; two
  concurrent sends to one recipient → two messages in acceptance order, never a duplicate;
  send-all of 25 with a 0.1 s gap → 25 messages, one `batchId`, spaced; disconnect
  mid-queue → paused, reconnect → resumes; cancel while waiting works, while transmitting is
  refused; a register of 120 keyed radios against a fake with `maxContacts` 100 → the hub
  loads 100 by the policy, `/radio/state` says 100/120, and a send to an unloaded one fails
  with the named error.

Out: the app (P4-06); the box (P4-08+).

## Acceptance

- All tests above green; `dotnet format` clean.
- Manual: a real radio on the hub's USB and a phone — `POST /radio/send` arrives as `#1 …`,
  `delivered` arrives on SSE within the ack window, and a reply typed on the phone appears as
  a `message_in` within a second.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
```
