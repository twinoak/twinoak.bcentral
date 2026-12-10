# contract

The source of truth both `app/` and `hub/` build against. The schema is the law: both sides
validate against it, and nothing is inferred that is not in it.

| File | What |
| --- | --- |
| `text-protocol.md` | what goes on the air and what the status chain means (v2: nothing in a message is parsed; sent → delivered | given_up) |
| `journal.schema.json` | JSON Schema (2020-12) for incidents, the register and journal entries; also the export file format and the body of `POST /sync/entries` |
| `sync-api.openapi.yaml` | OpenAPI 3.1: the hub API every peer speaks (browser ↔ box, browser ↔ internet hub, box ↔ internet hub) — auth, sync, events, radio, peers, the box portal; every journal shape a `$ref` into the schema (P4-01) |
| `sync-protocol.md` | the sync algorithm in words, the authorization model (device keys, three roles, the ownership rule, the single-writer rule, signatures), client failover, the box lifecycle, the box's time (the companion's GNSS clock through chrony, P4-15), one full round as an example |
| `examples/walkthrough.json` | a valid journal: an order, delivery, a free-text reply, a note, a courier record with a point opened and closed on it, a correction, incident closed; then (P4-14) Hans assigned to the point and a message from him tagged with it (unsigned: the schema's example; every entry a hub stores since P4-16 carries a signature) |
| `examples/jcs/vectors.json`, `examples/jcs/signed-entry.json` | RFC 8785 test vectors (the RFC's own examples among them) that the app's `lib/jcs.ts` and the hub's `Merge/Jcs.cs` both pass, and one entry signed by WebCrypto with a test key that the hub verifies — the cross-language fixture of the signatures (P4-16) |
| `fixtures/undelivered.json` | one journal and the undelivered list it gives (P5-17): the rule of `text-protocol.md`, "Undelivered", read by the hub's and the app's tests so the two derivations cannot drift apart |
| `fixtures/open-operations.json` | the cases of more than one open incident (P5-27): each a journal, the open incidents in the rule's order with the time each has been open since, and the one to pick — the rule of `sync-protocol.md`, "More than one open operation", read by the hub's and the app's tests |
| `fixtures/patterns-hostile.json` | hostile values for the contract's patterns (P5-17): schema name, value, accept or refuse — run by the hub's (.NET), the app's (JavaScript) and the box agent's (Python) tests, so a pattern means the same in every engine. No pattern of the contract ends in a bare `$` (it matches before a final line feed in .NET and Python); every one that ends at the end of the string ends `(?![\s\S])`, and a hub test fails on a `$` |
| `package.json`, `redocly.yaml` | the pinned OpenAPI validator: `npm install` once, then `npm run lint` |

Rules the schema encodes:

- every id is a ULID minted at creation, so anything can be created offline on any device
- journal entries are append-only and immutable; a correction is a new entry
- status is never stored on a message, only derived from `status_change` entries — and only mesh messages have one (sent → delivered | given_up, the radio's receipts; no human confirmation); a phone/courier/verbal message is a plain record
- every timestamp carries a clock trust (`ntp` / `manual` / `unknown`)
- a register entry is a *contact* — a person the staff talk to; `publicKey` (and with it `origin`) only when they have a radio; `phone` optional
- a `point` (da: *punkt*) is something to follow up on, opened from any entry (`refersTo`), open until a `status_change` `closed` refers to it, reopened by `reopened`; one point per origin entry
- an `assignment` puts a register entry on a point (`refersTo` the point, `counterpartyId` the contact, `assigned` true) or releases it (false); the current assignments are the latest entry per pair; a `message_in` is tagged (`pointIds`) with its sender's current assignments at arrival, a `message_out` and a `note` with the point the operator chose — set at creation, never changed (P4-14)
- one incident (da: *indsats*, the operation) is open per hub at a time; what goes on at once are points inside it. The rule is each client's own: a merged journal may hold more, none is refused, and *the* open one is the one that has been open the longest (since its latest `reopened`, else its `createdAt`; equal times by the lower id)
- a send-to-all stamps one `batchId` on every `message_out` it creates; a single send has none
- an incident and a register entry are the two mutable shapes: each carries `updatedAt`, stamped by the hub that takes the write from a client (P5-02; the client's own value is ignored), and a peer keeps the newest hub stamp (`sync-protocol.md`)
- incoming mesh messages carry a dedupe key (sender key + sender timestamp + text) so a radio retry or a sync replay never produces two entries
- every entry carries a `signature` by the device that created it (P4-16): ECDSA P-256 over the RFC 8785 canonical form of the entry without the signature field; a hub verifies it on ingest against the device's current and previous keys and refuses what does not verify — a previous key carries `validUntil` (the rotation + 7 days, P5-10), after which a client's push signed with it is `key_rotated`, while a verification after the fact takes it for ever; an export may carry `devices` (the keys) so anyone holding it can check it with `bcentral verify`
