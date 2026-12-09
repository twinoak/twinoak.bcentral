# P5-15 — The association id travels with the pairing

**Depends on:** —

## Goal

A box and its internet hub end up in the same association without anyone copying an id from
one machine to the other. Today each hub mints its own association id at first start, the
box's compose file passes none and the wizard has no field, so pairing a fresh box with a
deployed internet hub is refused (`409 association_mismatch`, P5-02) until somebody reads
the box's id from its log and puts it into the internet hub's `hub.env`
(`docs/manual-acceptance.md` section 4; P5-00's first follow-up). After this task a fresh
box takes the internet hub's id at pairing, and only a fresh box.

## Read first

`contract/sync-api.openapi.yaml` ("Tenancy", `GET /hub`, `POST /peers/pair`, the box's own
pairing route, `AssociationData`), `contract/sync-protocol.md` (pairing, signatures: what an
entry's signature covers), the hub's `Peers/` code and its store schema (every table with an
association id), `deploy/box-add.sh`, `deploy/bcentral`, `deploy/README.md`,
`docs/security.md` (tenancy, pairing), `docs/manual-acceptance.md` section 4,
`tasks/phase-5/reports/P5-00.md` and `P5-02.md`, the app's pairing card (the wizard's
pairing step and Settings → Box), `app/src/test-support/fakeHub.ts`, the pairing steps of
`e2e/`, `docs/open-questions.md` 4.1.

## Scope

In:
- **The rule (4.1).** The internet hub's association is the one that stays. When the box,
  at pairing, reads another `associationId` from the internet hub's `GET /hub`:
  - the box **adopts** that id if, and only if, its own store holds no journal entry, no
    incident and no register row, counted in one read transaction;
  - otherwise it answers `409 association_mismatch` as today, and the body now carries both
    ids and `adoptable: false`, so the portal can show them with the by-hand way out.
  Nothing else decides: no setting, no override.
- **Adoption** happens on the box before the pairing code is spent, in one transaction:
  every row keyed by the old id is re-keyed (the task lists the tables from the schema in
  its report: devices, association data, audit rows, peers, the hub's own identity row and
  whatever else carries the id); open invitation codes are deleted; an audit row
  `association_adopted` with the old and the new id is written under the new id. Every
  component that holds the id in memory sees the new one before the pairing call is
  answered; whether that is done by reading the id from one place or by the hub restarting
  itself while the portal waits for `/healthz` and repeats the (then idempotent) call is the
  implementer's choice, stated in the report. A fault in the middle leaves the old id and an
  unspent code.
- **Devices enrolled before the pairing** (the first device comes in right after the wizard;
  pairing may happen later under Settings → Box) keep their device ids, keys and sessions.
  A client that sees the same `hubId` under another `associationId` drops its cached copy of
  that hub's data and reads it again (a client is a cache of the hub). Objects a client made
  offline under the old id and never pushed are refused by the hub like any object of
  another association and stay on the device as rejected objects, in its export; the pairing
  card says so before the admin presses Pair: "Par, før boksen tages i brug" with the reason.
- **The internet hub** changes nothing in what it checks: after an adoption the ids are
  equal and `POST /peers/pair` goes on as today. `BCENTRAL_ASSOCIATION_ID` keeps its meaning
  on both roles and is documented in `deploy/README.md` as the way to choose an id before a
  hub's first start.
- **Contract**: the 409 body (`ours`, `theirs`, `adoptable`, reason `box_not_empty`), the
  pairing answer's `associationAdopted`, the audit kind, `contract/sync-protocol.md`
  ("Pairing").
- **The portal**: the pairing card shows, before Pair, the internet hub's association id and
  the box's when they differ, with one of two sentences: the box will join it (empty box),
  or it cannot (a box with a journal) and what to do instead. Danish and English.
- **`app/src/test-support/fakeHub.ts`** serves `associationId` and `/sync/association`
  (P5-02's and P5-03's follow-up), so the card's two states are tested without a hub.
- **Docs**: `docs/manual-acceptance.md` section 4 is rewritten: a fresh box paired in the
  wizard, both hubs then print the same id (`[P5-15]`, with what to record); the by-hand
  procedure stays as the documented way for a box that already has a journal.
  `docs/security.md` gets the paragraph: who can cause an adoption (an admin session on the
  box, inside the presence window in the wizard, with a pairing code minted on the internet
  hub's host), and what it can never do (touch a box that has a journal; change the
  internet hub).
- **Tests.** Hub, with two real hub instances as P5-02's pairing test runs them: a fresh box
  adopts (equal ids, the audit row, the enrolled device still logs in, a round then carries
  an entry each way); a box with one entry, one incident or one register row refuses, each
  case leaving the store's dump byte-identical and the code unspent; a fault injected inside
  the transaction leaves the old id. e2e: the walkthrough's pairing starts from two hubs
  with **different** ids (the harness no longer hands both the same id) and ends syncing.

Out: more than one association on a hub (phase 5b); changing an internet hub's id; joining
two associations that both have a journal.

## Acceptance

- Hub, app and e2e green; the report lists the re-keyed tables and shows the store dump
  comparison of the three refusing cases.
- `docs/manual-acceptance.md` section 4 no longer tells anyone to edit `hub.env` for a fresh
  box.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run test
box/check.sh
npm run e2e
```
