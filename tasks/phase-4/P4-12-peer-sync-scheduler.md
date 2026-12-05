# P4-12 — Peer sync between hubs, uplink-aware

**Depends on:** P4-11.

## Goal

A box and the internet hub keep each other's journals complete without anyone pressing a
button: whenever the box has an uplink, both directions sync within a minute; when it does
not, nothing is lost and nothing retries pointlessly.

## Read first

`contract/sync-protocol.md`, `contract/sync-api.openapi.yaml` (peers), `tasks/phase-4/reports/P4-03.md`
(peers CRUD), `P4-09.md` (uplink in `status.json`), `P4-11.md` (pairing).

## Scope

In:
- `PeerSyncService` (`BackgroundService` in the hub): for each configured peer, the protocol's
  round (summary → since per device → push own new entries), on a schedule (every 60 s while
  the box's `status.json` says the uplink is up; immediately on uplink-up; never while down),
  with per-peer state in `meta` (last attempt, last success, last error, counts) exposed on
  `GET /peers` and on SSE as a `peer` event; `POST /peers/{id}/sync-now`.
- Both hubs run it; the internet hub syncs back to boxes only when a box calls (boxes are
  not reachable from the internet) — the protocol's "who initiates" section decides; the
  box initiates and pulls as part of its round.
- Peer calls carry the hub-role session of P4-01 (challenge-response with the hub's own key;
  a 401 means log in again, once, then report the failure); entries from a hub that the other
  side has revoked are refused from the moment of revocation whatever their timestamps — the
  unsynced tail of a lost box is lost by design, and the report says so.
- The register, enrolled devices (public keys, names, vouchers, revocations — never anything
  secret) and incidents sync in the same round as entries, register and devices first, so a box
  provisioned from the internet hub has the association's 100 radios before its first
  operation; `updatedAt` decides on both sides.
- Idempotency and partial failure: a round that dies halfway leaves the stores valid and
  the next round finishes it (watermarks per device, not per round).
- The app's "Last synced" chip (P4-06) gains the peer line on a box: "Internet hub: 40 s ago"
  or "waiting for uplink".
- Tests: two hubs in-process (`WebApplicationFactory` ×2) with the fake uplink flag toggled:
  entries created on each side meet on both; a round interrupted after `since` and before
  `push` completes next time; no network calls while the uplink flag is down.

Out: more than one internet hub; conflict UI (there are no conflicts by construction).

## Acceptance

- Tests green; `e2e/` gains a scenario with two hubs where a note typed on a client of the box
  appears on a client of the internet hub within 90 s of the uplink flag going up.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
npm run e2e
```
