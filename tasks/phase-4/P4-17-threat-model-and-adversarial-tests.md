# P4-17 — Threat model and adversarial tests

**Depends on:** P4-10, P4-16.

## Goal

Every control in `docs/security.md` has a test that attacks it and fails to get through —
written by a session that did not build the controls, against the running system, so the
work is not grading itself. The output is a table anyone can read: asset, attacker, control,
the test that proves it.

## Read first

`docs/security.md` (all of it), `contract/sync-protocol.md` (authorization, ownership,
failover), `tasks/phase-4/reports/P4-03.md`, `P4-06.md`, `P4-09.md`, `P4-10.md`, `P4-16.md`,
`tasks/CONVENTIONS.md` (Hub security invariants, Box).

## Scope

In:
- `docs/threat-model.md`: one row per attacker/entry point from `docs/security.md`'s table
  plus the ones below, with the control and the **test id** that proves it (a test name in
  the hub tests, a case in `box/check.sh`, or an e2e scenario). A row without a test is
  marked so, with why.
- `hub/BCentral.Hub.Tests/Adversarial/` — one test class per theme, each test named after
  its threat-model row, run against a real `WebApplicationFactory` hub (two associations
  seeded, one hub pair for the peer cases):
  - *Tenant isolation*: every route in the contract, called with association A's session and
    association B's ids (entries, incidents, register, devices, invitations, peers, audit,
    radio, box) → 404 and no row touched; `/sync/summary` and `/sync/since` never list B's
    devices; SSE for A never carries an event of B.
  - *Ownership*: a staff session pushing entries with another device's `deviceId`, a
    `message_in`, a mesh `status_change`, a foreign `incidentId`, a `deviceSeq` gap or
    duplicate; a hub-role session pushing for a device of the other association.
  - *Auth*: replayed nonce; a nonce of hub A used on hub B; a signature with the wrong key;
    `unixTime` outside the window; login for a revoked device; a code guessed 6 times; 10
    wrong codes in the association then a right one; an expired code; enrolling with an
    already used `publicKey`; `role: hub` in a browser's enrol body; the admin bootstrap with
    a wrong admin password N times → lockout; a session cookie reused after
    `DELETE /admin/devices`; a staff cookie on an `/admin/*` route; every state-changing
    route without `X-BCentral-Request`; a CORS preflight from an unknown origin; a peer whose
    device was revoked pushing entries dated before the revocation.
  - *Signatures* (P4-16): a valid entry re-signed by another enrolled device; a field
    modified after signing; an unsigned entry with `requireSignatures` on; a hub-signed
    `message_in` claimed by a non-hub device; `bcentral verify` on a tampered export →
    non-zero exit.
  - *Limits and robustness*: a 2 MiB body, 100-deep JSON, 10 000 entries in one envelope, a
    fourth SSE connection per device, 200 invitations in a minute, a 10 000-character
    `text`, a `label` with control characters, a ULID of the wrong length — each answered
    with the contract's error, the hub healthy afterwards (`/healthz`), and nothing from the
    request body in the log at Information.
  - *Headers and cookies*: every response of a route-table walk carries P4-03's headers; the
    cookie is `__Host-bcentral` with HttpOnly, Secure, SameSite=Strict; HSTS present over
    HTTPS and absent over HTTP; the CSP contains neither `unsafe-inline` nor `unsafe-eval`.
  - *Logs*: a log sink; after the whole suite, no password, code, nonce, cookie, signature,
    key or entry `text` appears in it.
  - *SQL*: a static test that lists the tenant tables from the migrations and asserts every
    statement in the store that names one contains `association_id`.
- `box/check.sh` gains an `adversarial` section: the hostile `box.json` cases of P4-09 plus
  a `boxName` of 64 characters, a `url` pointing at a private address, a `timezone` with
  `..`, a token with a newline — each rejected before rendering, with the per-item result.
- `e2e/`: scenario "the uninvited": a third browser context on the box's URL without a code
  sees only the enrol card and gets 401/404 on every API call it can be made to issue; a
  device revoked from the portal loses its SSE within 5 s and its next action shows the
  logged-out state; the vouching code shown on the board stops working when its minute is
  up.
- `deploy/check-headers.sh <url>`: a post-deployment script (curl) that checks the headers,
  the cookie flags, the TLS redirect, and that `/admin/*` and `/box/*` are 401
  unauthenticated — for the reviewer to run against `https://hub.bcentral.dk` and a real
  box; its output goes in the report.
- Anything found is fixed in this task when it is small, or written to
  `tasks/phase-4/FOLLOWUPS.md` as a **blocker** with the failing test left in place
  (`Skip` is not allowed — a failing test stays red); the report lists each.

Out: penetration testing of the OS image (a reviewer's manual step: `nmap` from the AP
network and from the uplink side, recorded in the report); fuzzing of the companion
protocol (the parsers are fixture-tested and drop what does not parse).

## Acceptance

- `docs/threat-model.md` exists with a test id on every row that has a test; `dotnet test`
  green with the adversarial suite counted in the report (tests per theme); `box/check.sh`
  green; `npm run e2e` green with "the uninvited".
- Manual: `deploy/check-headers.sh` against the deployed internet hub and a box, output in
  the report; `nmap -sS -sU --top-ports 100` from a client on the box wifi shows only 53, 67,
  80 (redirect) and 443; from the uplink side nothing answers.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
box/check.sh
npm run e2e
shellcheck deploy/*.sh
```
