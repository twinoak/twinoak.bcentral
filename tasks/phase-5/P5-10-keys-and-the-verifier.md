# P5-10 — Keys and the verifier

**Depends on:** P5-02

## Goal

A rotated key stops writing after a week, a kept device id cannot be taken over with a
code alone, the verifier says when a since-revoked device signed a line, and the
`requireSignatures` switch is a command, not a store call — the decisions 3.8, 3.9 and
3.10 of `docs/open-questions.md`.

## Read first

`docs/open-questions.md` §3 (3.8–3.10), `tasks/phase-4/reports/P4-16.md` (all of it),
`contract/sync-protocol.md` ("Signatures"), `hub/BCentral.Hub.Core/Journal/Signing.cs`,
`hub/BCentral.Hub.Core/Journal/JournalVerifier.cs`, `hub/BCentral.Hub/Auth/*`,
`app/src/lib/deviceKey.ts`, `docs/security.md`.

## Scope

In:
- **Previous keys expire** (3.8): each entry of `previousKeys` carries `validUntil` =
  rotation time + 7 days; on ingest an entry signed with a previous key is accepted only
  while that holds, else `key_rotated` (audited); exports verify old entries forever
  (`validUntil` is an ingest rule, not a verification rule); the contract and
  `security.md` say so.
- **Re-enrolment names the device** (3.9): `POST /auth/invitations` takes an optional
  `forDeviceId`; a code minted without it cannot keep an id; the "Let someone in" card gets
  "for this device: …" (a pick from the devices list) and the audit row names both.
- **The verifier** (3.10): a count "signed by a since-revoked device" beside ok / failed /
  unsigned / unknown, in the CLI and the portal; a "scoped export" line when the envelope's
  incidents are all drills (P4-16's follow-up).
- `bcentral signatures on|off` with a line in `deploy/README.md`; the flag synced as
  association data (P5-02).
- `JournalVerifier` parses a device's keys once per run; the box route caches the last
  report with its time and re-runs only on request.

Out: hardware tokens; per-person accounts (phase 5b).

## Acceptance

- `dotnet test` and `npm run test` green with: a previous-key entry accepted on day 6 and
  refused on day 8 (the test clock), a code without `forDeviceId` refused for a known id, the
  verifier's new count on a fixture with a revoked device; the e2e signatures step still
  green.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run test
npm run e2e
```
