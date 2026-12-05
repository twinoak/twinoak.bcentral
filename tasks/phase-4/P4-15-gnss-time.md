# P4-15 — The companion's GNSS clock as the box's time source

**Depends on:** P4-05, P4-09.

## Goal

A box with no uplink still has true time: the T096 companion's GNSS-disciplined clock feeds
the box's `chrony`, so journal entries written on the box carry `clockTrust: ntp` after a
week without power in the area, and the clients that take their time from the box do too.

## Read first

`docs/box-hardware.md` ("Time without an uplink"), `app/src/radio/serial.ts` /
`hub/.../Radio/Protocol` (`CMD_GET_DEVICE_TIME`, `RESP_CODE_CURR_TIME`, `CMD_SET_DEVICE_TIME`
— the companion only moves its clock forward), `tasks/phase-4/reports/P4-05.md`, `P4-09.md`,
`chrony`'s `SOCK`/`SHM` refclock documentation, `lib/clock.svelte.ts` in the app (how
`clockTrust` is decided today).

## Scope

In:
- **Hub**: on connect and every 60 s, read the companion's time together with a local
  monotonic timestamp; keep the latest sample and the offset; expose it on `GET /radio/state`
  as `companionClock: {epochSeconds, sampledAt, offsetMs, gnssFix: true|false|unknown}`. The
  GNSS-fix flag comes from the companion where the firmware reports it (self info / a GNSS
  status command if the companion build has one; otherwise `unknown`, and the sample is
  used only if it differs from a previously synced system clock by less than 2 s — say which
  path the firmware allows). **The hub stops setting the companion's clock from the Pi**
  (P4-04's connect-time `SetTime`) when the companion reports a GNSS fix; it keeps doing so
  when there is no fix and the Pi is itself NTP-synced.
- **Box agent**: writes each sample to `chrony` through a `SOCK` refclock (`refclock SOCK
  /run/chrony.meshcore.sock refid GNSS precision 1e-1 offset 0`), so `chrony` disciplines the
  system clock from it when no NTP server is reachable and compares the two when one is.
  `chronyc tracking` state in `/data/status.json` (`time: {source: gnss|ntp|rtc, stratum,
  offsetMs}`); the portal's Box status shows it.
- **Hub's own `clockTrust`** (P4-02): `ntp` when `chrony` reports a synchronised source
  (NTP or the GNSS refclock), else `unknown` — read via `chronyc -c tracking` in the agent
  and handed to the hub through `status.json`.
- **Clients** (P4-06): a client takes its clock from the hub (`Date` header plus offset
  measurement on `/auth/me`) when the hub reports `ntp`; its entries then carry `ntp` and the
  top-bar clock chip is green without the operator confirming anything. A client whose hub
  reports `unknown` behaves as today.
- Tests: hub sampling with the fake companion (time advancing, fix true/false); the agent's
  SOCK writer against a fake socket; the trust propagation to a client with a mocked hub.

Out: positioning from GNSS (the box does not move); PPS (the T096 offers none over USB).

## Acceptance

- Box without uplink, companion with GNSS fix: `chronyc tracking` shows the GNSS refclock as
  source within 5 minutes of boot; `/box/status` says `time.source: gnss`; a note written on
  a laptop at the table carries `clockTrust: ntp`; the clock chip needs no confirmation.
- Uplink connected: chrony prefers NTP and reports the GNSS offset within a second.
- Companion without fix (indoors): source falls back to `rtc`/`ntp`, nothing is claimed.
- `dotnet test`, `box/check.sh`, `npm run test` green.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
box/check.sh
cd app && npm run test
```
