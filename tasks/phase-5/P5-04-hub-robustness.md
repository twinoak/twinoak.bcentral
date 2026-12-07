# P5-04 — Hub robustness: the things a box in a cupboard must do by itself

**Depends on:** P5-02

## Goal

The hub recovers from what the phase-4 reports found it leaving to an operator or to luck:
a radio that went blind with its port open, a transmission cut by a restart, a refused
entry offered every minute forever, a request storm from one device, an events ring that
wrapped, two clocks, contacts the companion learned by itself.

## Read first

The *Follow-ups* of reports P4-03, P4-04, P4-05, P4-09, P4-12, P4-15, P4-18;
`hub/BCentral.Hub.Core/Radio/*` (`RadioSupervisor`, `CompanionLink`, `Outbox`,
`CompanionContacts`), `hub/BCentral.Hub/Events/*`, `hub/BCentral.Hub/Peers/*`,
`docs/open-questions.md` §3 (3.4), `tasks/CONVENTIONS.md`.

## Scope

In — each with a test against the fake companion or the in-process hubs:
- **Blind radio** (3.4): a link check when `blind` (`GetTimeAsync`, 3 s); no answer → reason
  `silent` → the reconnect loop reopens the port; `blind` stays a state the client sees, the
  reopening is logged and a `radio` event says why.
- **Interrupted transmission**: a message left `sent` with no end by a stop is closed on
  shutdown with `given_up` ("hub stopped"), or re-queued on start if the ack window had not
  closed — decide from the contract's status chain and report; never left hanging.
- **Peer rounds**: a per-(peer, device) "refused up to" watermark so a `device_revoked`,
  `hub_only` or `unknown_device` tail is not re-offered every minute; `DELETE /peers/{id}`
  sweeps the peer's `meta` rows.
- **Limits**: `Limits.RequestsPerDevice` enforced in `Guard.Device` (a window from the
  contract's numbers), 429 with `Retry-After`, an adversarial test; `GET /box/presence`
  answers with `Cache-Control: max-age=2`; the `box` event carries `power.history` no more —
  the status does (the stream stays small).
- **Events**: the `reset` message tested through a test knob on the ring size (default
  unchanged).
- **One clock**: `IClock` and `TimeProvider` become one abstraction (Core's), the tests'
  stepping clock serves both; the outbox takes the sender timestamp from the supervisor's
  fresh companion reading instead of reading once per link; the internet hub's `clockTrust`
  comes from its host's NTP state (`timedatectl show -p NTPSynchronized` or chrony in the
  compose).
- **Contacts**: `CMD_REMOVE_CONTACT` with a payload builder, support in the fake, and the
  rule "a contact the companion learned by itself is removed when the table is full and the
  register needs the slot, the register's own never"; a `NEW_ADVERT` push refreshes the
  contact list; an index on the register's `publicKey` and last-heard reads.
- `chronyc -c sources tracking` in one call if chronyc accepts it (agent side is P5-05;
  here the hub's reading of `companion-clock.json` is untouched).

Out: the agent (P5-05); the second box (phase 5b).

## Acceptance

- `dotnet test` green ten times in a row (P4-22's bar for the radio suite); the fake's new
  commands covered; `deploy/README.md` names any new environment variable.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
```
