# P4-16 — Signed journal entries

**Depends on:** P4-06, P4-12.

## Goal

Every journal entry carries a signature by the device that created it (or by the hub, for
radio facts), the hub refuses an entry whose signature does not verify against the claimed
device's public key, and an export can be checked by anyone holding it. The journal becomes
tamper-evident.

## Read first

`docs/security.md` ("Signed entries"), `contract/journal.schema.json` (`signature`),
`contract/sync-protocol.md` (canonical form), RFC 8785 (JSON Canonicalization Scheme),
`tasks/phase-4/reports/P4-01.md`, `P4-03.md`, `P4-06.md`.

## Scope

In:
- A JCS canonicaliser in both languages (`app/src/lib/jcs.ts`, `hub/.../Jcs.cs`), each tested
  against the RFC's test vectors and against each other (a shared fixture file under
  `contract/examples/jcs/`).
- **App**: `appendEntry` signs with the device key before storing; entries created offline
  are signed offline. **Hub**: signs the entries it creates with its own key (its public key
  is published at `GET /.well-known/bcentral-hub.json` and synced as a device of role `hub`);
  verifies every incoming entry on `/sync/entries` and on peer sync against the device's
  public key (by `deviceId`); an entry that fails is `rejected` with reason `bad_signature`
  and audited; an unsigned entry is rejected once the association's `requireSignatures` flag
  (default on for new associations, set by the migration for existing data) is on.
- **Export**: unchanged shape (signatures are in the entries); a `bcentral verify
  <export.json>` CLI in the hub project checks every signature against the devices in the
  envelope and prints a report; the portal's Box status gets "verify journal" calling it.
- **Key rotation**: a device can re-enrol (new key, same `deviceId` kept as `previousKeys`
  on the device record) so old entries still verify; revocation keeps the public key for
  verification and only stops login.
- Tests: sign/verify round-trip app→hub and hub→app; a modified entry fails; a wrong device
  fails; an entry signed with a previous key verifies; the CLI on the walkthrough export
  (re-signed by a test key) passes and fails when one byte is changed.

Out: signing register entries and incidents (mutable; phase 5 if wanted); timestamps from a
trusted authority.

## Acceptance

- Two browsers and the hub produce entries that all verify on every hub and in the export;
  the CLI catches a tampered export; an attempt to push an entry claiming another device's id
  is rejected with `bad_signature`.
- `dotnet test`, `npm run test`, `npm run e2e` green.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd ../app && npm run test
npm run e2e
```
