# P5-02 — Contract tightening, hub side

**Depends on:** P5-00

## Goal

The contract says what the hub does and refuses what the reports found it accepting, with
the decisions of `docs/open-questions.md` §3 written in: `updatedAt` stamped by the hub,
invitation caps, no control characters in the texts people read, `pointIds` checked, the
association checked at pairing, `requireSignatures` synced. The OpenAPI equality test keeps
the hub honest for every shape named here.

## Read first

`docs/open-questions.md` §3 (3.2, 3.11 above all), `contract/sync-api.openapi.yaml`,
`contract/journal.schema.json`, `contract/sync-protocol.md`, the *Follow-ups* of reports
P4-01, P4-02, P4-03, P4-05, P4-09, P4-10, P4-12, P4-15, P4-16, P4-17, `tasks/CONVENTIONS.md`.

## Scope

In — contract (`contract/`) and hub (`hub/`), each with its tests:
- **`updatedAt` on ingest** (3.2): the hub stamps `updatedAt` on incidents and register
  entries when it accepts them (`POST /sync/entries`, the peer round), the merge rule in
  `sync-protocol.md` becomes "the newest hub stamp wins, canonical form breaks ties", clients
  still send theirs (ignored, logged at Debug); the app's local rule is unchanged (P5-03).
- **Invitation caps** (3.11): at most 3 open codes per device and 10 per association; the
  next mint is 429 `invitations_paused` with `Retry-After`; the ten-wrong-guesses pause still
  kills every open code. The adversarial test `Two_hundred_invitations_in_a_minute…` turns
  around.
- **No control characters** in `label`, `person`, `phone`, `street`, `role`, `notes`,
  `operator` and `text` (`^[^\x00-\x08\x0B\x0C\x0E-\x1F\x7F]*$`; `\n` and `\t` allowed in
  `text` and `notes` only); `A_label_with_control_characters…` turns around; the app's
  validator gets the same pattern from the schema (no copy).
- `pointIds` on an entry must name points of the entry's incident → 400 `invalid_body` at
  `/pointIds`; the association id is checked at `POST /peers/pair` (the identity document
  carries it; mismatch → 409 `association_mismatch`); `requireSignatures` rides
  `POST /sync/passwords` as association data (renamed `POST /sync/association` if that reads
  better — decide and report), so two hubs of one association cannot differ.
- The small shapes: `GET /openapi.json` listed (public); `QueueState.gapSeconds` a number;
  `SendAllRequest`'s 409 lists `contact_not_loadable`; `POST /peers/{id}/sync-now` on the
  internet hub is 409 `not_initiator`; one `gnssFix` shape (`true | false | null`) in both
  places; 404 `not_found` declared on `GET /box/config` and `POST /box/apply` before a save;
  `certificate.email` in `/box/config` (the ACME contact; the agent writes `BOX_ACME_EMAIL`);
  `Device.sessions` (a count) for the devices table; `Ssid`/`Passphrase` patterns spell the
  agent's rule (no `" # \ ;`, no edge spaces); `BoxStatus`'s inner blocks tightened to what
  P4-09 and P4-18 write; `EventStreamMessage` compared by `$ref` names only if the generator
  cannot express the stream (P4-01's note) — report which.
- `EnrollRequest.deviceId` is P4-16's (done); P4-12's two-rows-one-key finding is checked:
  pairing enrols the box under its own `hubId`, `bcentral box list` shows it, `box revoke`
  revokes the row the entries carry. A test with two in-process hubs proves one row.

Out: the app (P5-03), the agent (P5-05).

## Acceptance

- `dotnet test` green including the two turned-around adversarial tests; the OpenAPI
  equality test green; `contract/` validates (Redocly); `npm run test -- src/store/schema`
  green with the new patterns; the walkthrough example still validates.

## Verify

```
cd contract && npx @redocly/cli lint sync-api.openapi.yaml
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
cd app && npm run test -- src/store/schema
```
