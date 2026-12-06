# P4-18 — Portal follow-through: the first device, presence before login, the screenshot set

**Depends on:** P4-10, P4-11.

## Goal

The box's first ten minutes hold together end to end: the wizard shows that the button was
pressed before anyone types a password, the done screen says exactly how the first device gets
in on the HTTPS address, the contract and `docs/security.md` say the same thing, "renew now"
exists, and the screenshot set that P4-10's half-finished run deleted is back.

## Read first

`tasks/phase-4/reports/P4-10.md` (all of *Follow-ups* and *Open questions* — this task closes
most of them), `reports/P4-11.md`, `contract/sync-api.openapi.yaml` (`/box/*`, `/auth/*`),
`contract/sync-protocol.md` ("Box lifecycle"), `docs/security.md` ("Two passwords"),
`tasks/CONVENTIONS.md`.

## Scope

In:
- **Contract** (`sync-api.openapi.yaml`, `sync-protocol.md`): `GET /box/presence` →
  `{open, until}` answers **without a session, in setup mode only** (404 elsewhere); the
  setup-session enrolment proof is **dropped** from `POST /auth/enroll` (a browser on
  `http://192.168.4.1` cannot use it); the "Box lifecycle" section states the first-device
  rule: the wizard enrols nobody; the first browser on `https://<name>` enrols with the admin
  password ("Enrol this device"), after which vouching takes over; `POST /box/certificate/renew`
  (admin, operational mode) runs P4-11's `lego` renewal now and answers with the `cert` block;
  `POST /peers/pair` gets the `name_mismatch` code for a box name the internet hub refuses;
  `GET /box/config` on a fresh box answers 404 `not_found`, declared. The OpenAPI equality
  test keeps the hub honest.
- **Hub**: the routes above; `Sessions.Resolve` falls through to the setup cookie in setup
  mode when the `__Host-` cookie's session is gone (P4-10's finding); tests for each.
- **Agent** (P4-09): `uplink.scan` (`[{ssid, signal, band}]` from `iw dev wlan-up scan`) in
  `status.json` while in setup mode; `power.history` (`[{at, percent}]`, one sample a minute,
  24 h) so the status page's sparkline is the box's.
- **App**: the welcome step polls `/box/presence` and shows "the button was pressed" live
  before the password field is enabled; the done screen's text follows the contract (open
  `https://<name>`, "Enrol this device" with the admin password, then let the others in with
  codes); the cert card's "renew now"; the pairing wait says how long it waited;
  `hubClient.test.ts` pins the 5xx rule from P4-10.
- **Screenshots**: run `npm run screenshots` **in the foreground and wait for it**; every
  capture P4-10's commit deleted (the 1440x900 set: journal, register, settings, handover,
  print, queue, radio, style guide) is back beside the new wizard, label and box captures;
  replace the `SCREENSHOTS_LINE` placeholder in `tasks/phase-4/reports/P4-10.md` with the
  real line and a one-line note that P4-18 ran it.
- **Docs**: `docs/security.md` already says the first device comes in with the admin password
  on HTTPS; check `docs/architecture-v2.md` ("The box, as a system") and `app/README.md` (the
  staff guide's "setting up a box" page) say the same; `docs/decisions.md` gets the rows
  P4-10 listed as candidates, dated 2026-12-05 with "(found by P4-10)".
- Danish: P4-10's table of new strings is reviewed against `tasks/CONVENTIONS.md`'s rules
  (plain words, no anglicisms); corrections in `da.json`, the changed ones listed in the report.

Out: the factory reset asking for a fresh export (open question — leave it, note it); a
public name-availability lookup (the pairing judges the name; `name_mismatch` is enough).

## Acceptance

- `dotnet test`, `npm run check/lint/test/build`, `npm run screenshots` green, all run in
  the foreground; the screenshot folder holds both the old and the new sets (`git status`
  shows no deleted captures).
- e2e (P4-07 harness): a fresh browser in setup mode sees "press the button" turn into "the
  button was pressed" without logging in; after the switch to operational mode a fresh
  browser on the HTTPS origin enrols with the admin password and then vouches a second
  browser in with a code.
- Manual (real box, iPad): P4-10's ten-minute path, timed, including the first device on
  `https://<name>` with the admin password — recorded in the report.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run lint && npm run test && npm run build && npm run screenshots
npm run e2e
box/check.sh
```
