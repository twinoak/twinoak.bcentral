# Sync protocol

Version 1, 2026-12-05 (P4-01); the first-device rule, `GET /box/presence`,
`POST /box/certificate/renew` and `name_mismatch` since 2026-12-06 (P4-18); the hub's stamp on
incidents and register entries, the invitation caps, `POST /sync/association`, pairing under
the box's own id and the association check since 2026-12-07 (P5-02); previous keys that
expire (`key_rotated`), invitations that name a device (`forDeviceId`, `code_not_for_device`),
the verifier's `signedByRevoked` and the cached `GET /box/verify-journal` since 2026-12-08
(P5-10); the box's own updates (`/box/updates*`, `BoxStatus.update`, `updates.repository`)
since 2026-12-09 (P5-11); the push answer's `stamped`, the client's rule for its own edits
and the hub list read again on a `peer` event since 2026-12-09 (P5-16). The words behind
`sync-api.openapi.yaml`: how a journal gets
from every device to every other device, who may write what, and what a client does when
the hub is away. The shapes and status codes are in the OpenAPI file; the journal's shapes
are in `journal.schema.json`. Where this document and the YAML disagree, the YAML is wrong
and is fixed.

Three pairs speak this protocol, and it is the same protocol for all three:

| Client | Hub | Over |
| --- | --- | --- |
| a browser at the table | the box | the box's wifi, HTTPS |
| a browser at home | the internet hub | the internet, HTTPS |
| the box | the internet hub | the box's uplink, HTTPS |

A **hub** is one binary in one of two roles: `box` (owns the companion radio, is the staff
wifi) or `internet` (public address, no radio). The box is a client of the internet hub; a
browser is a client of whichever hub it reaches. **The internet hub never calls anyone**: boxes
are not reachable from the internet, so every connection is opened by the side that is
further from it — the browser calls the hub, the box calls the internet hub.

## Vocabulary

- **Device** — anything that creates journal entries: a browser, a hub. A device is an
  ECDSA P-256 key pair; its `deviceId` is a ULID; its public key is enrolled on the hub. Every
  entry carries its `deviceId` and a gap-free `deviceSeq` (`journal.schema.json`).
- **Association** — the tenant. Every device, session, entry, incident, register entry and
  peer belongs to exactly one (`associationId`); the hub never shows one association anything
  of another, and a request that names another association's id answers 404.
- **Entry** — an immutable fact (`journalEntry`). Once written, never changed; a correction is a
  new entry. The union of two sets of entries is the merge; there is nothing to resolve.
- **Incident**, **register entry**, **device** — the three *mutable* shapes. Each carries
  `updatedAt`, and a peer keeps the newest version ("Incidents, the register and the
  devices" below). For an incident and a register entry the stamp is the **hub's**, set when
  the hub takes the write in; for a device it is the hub's by construction.
- **Envelope** — the export file's shape (`format`, `version`, `deviceId`, `exportedAt`,
  `incidents`, `register`, `entries`), also the body of `POST /sync/entries`.
- **Watermark** — the highest `deviceSeq` a party holds for one device; for the mutable
  shapes, the newest `updatedAt` it has seen. A client keeps a set of watermarks **per hub**.
- **Session** — a server-side record keyed by device on one hub, 30 days sliding, carried in
  the `__Host-bcentral` cookie of that hub's origin. Not transferable between hubs.

## Authorization

### Devices, not passwords

A password alone gets nobody in. A browser is let in by **enrolment**: its app generates a key
pair (WebCrypto, the private key non-extractable), and sends the public key together with one
of two proofs to `POST /auth/enroll`:

1. an **invitation code** — six digits a logged-in staff device minted with
   `POST /auth/invitations` and read out across the table (vouching; the voucher's device is
   in the audit row); valid five minutes, single use, five wrong guesses kill it, ten wrong
   guesses in the association within fifteen minutes kill every open code and pause minting
   for fifteen minutes. **Open codes are capped** (P5-02): at most three open codes minted by
   one device and ten in the association at any moment; the next mint is refused 429
   `invitations_paused` with `Retry-After` — the seconds until the first of the counting codes
   expires (the later of the two when both caps are met). A code stops counting when it is
   used, killed or expired. The audit gets **one** `invitations_paused` row when such a pause
   begins — the device that hit the cap in `deviceId` — and none for the refusals that
   follow in the same pause (P5-17). Six digits against five guesses a code is only as good as the
   number of codes open at once, and nobody at a table needs more than three. A code is for
   a **newcomer** unless the voucher minted it **for a device** (`forDeviceId`, P5-10 —
   "Signatures" below, key rotation): only such a code lets an enrolled device back in under
   its id;
2. the **admin password** — the way the association's **first** device comes in, and the
   bootstrap when no enrolled device is left (`docs/security.md`, "Enrol this device");
   audited as enrolled by admin.

There is no third proof. The setup wizard enrols nobody: it runs on `http://192.168.4.1`, where
a browser has no `SubtleCrypto` and so no key store, and a key made there would belong to the
wrong origin anyway (P4-10 found it; P4-18 dropped the "setup session" proof). The first
browser to open `https://<name>` chooses "Enrol this device" and types the admin password from
the admin card; from then on vouching takes over.

A hub is enrolled on another hub the same way, with a **pairing code** (16 base32 characters,
24 hours, single use) minted by the internet hub's CLI for one box name (`bcentral box add
<short>`) and nothing else; a box of another name is refused `name_mismatch` and the code is
kept. The role of the new device comes from the code — `staff` for an invitation, `hub` for a
pairing code — never from the body: an enrol body that names a role is refused.

A hub is enrolled **under its own `hubId`** (P5-02): the box sends its `hubId` as the enrol
body's `deviceId`, so the device row the internet hub makes is the row the box's entries
carry — one key, one row, on every hub of the association (P4-12 had the internet hub mint a
second id for the same key). `bcentral box list` shows that row and `bcentral box revoke`
revokes it, and with it every entry the box signs from that moment. A box that pairs again
with the same id and the same key (a new code after its peer row was removed) is taken as the
same device; a revoked one is refused `device_revoked`.

### Pairing

Every hub mints its own association id at its first start (or is given one:
`BCENTRAL_ASSOCIATION_ID` chooses the id before the first start and nothing after it), so a
fresh box and the internet hub it is to pair with begin as two associations. Nobody copies an
id from one machine to the other (P5-15; before it somebody did, by hand):

> **The internet hub's association is the one that stays.** Before it spends the code, the box
> compares the association id in the peer's identity document
> (`GET /.well-known/bcentral-hub.json` → `associationId`) with its own. When they differ, the
> box **adopts** the peer's id if, and only if, its own store holds **no journal entry, no
> incident and no register row**. Otherwise it answers 409 `association_mismatch`, with
> nothing sent and the code unspent.

Nothing else decides: there is no setting and no override. The rule is what keeps two
journals from being merged by a typed code — a box that has been used is somebody's journal.

- **Adoption** is one transaction on the box: the three counts are taken under the write lock;
  every row keyed by the old id is re-keyed — the devices (the id is in the `Device` shape
  too), their sessions, the peers, the audit rows, the association's own row with the password
  hashes and `requireSignatures`, the event ring, the used invitation codes — the unused
  invitation codes are deleted, the hub's own identity row names the new id, and an audit row
  `association_adopted` with the detail `from <old id> to <new id>` is written under the new
  id. A fault anywhere leaves the old id and an unspent code. The running hub holds the id in
  one place, so every part of it — sessions, the radio's journal, the peer rounds, the box
  routes — uses the new id before `POST /peers/pair` is answered; no restart. The open event
  streams are closed, and the answer carries `associationAdopted: true`.
- **The devices enrolled before the pairing keep their ids, keys and sessions.** The first
  device comes in right after the wizard, and the pairing may happen later under Settings →
  Box. A session cookie names the id it was made under; the box maps an id it has left to
  the one it took, so nobody is logged out.
- **A client is a cache of the hub.** A client that meets the same `hubId` under another
  `associationId` (`GET /auth/me`) drops what it keeps about that hub — its watermarks, the
  last event id, the device list — and reads the hub again from nothing. What it wrote while
  the box had its old id and never pushed belongs to the association the box has left: the
  client does not offer those incidents and register entries to the hub, so the entries
  written in them are refused `unknown_incident`, as any object of another association is
  ("The ownership rule"). They stay on the device, as every rejected object does, and are in
  its export. That is why the portal says **pair before the box is taken into use**.
- **The internet hub checks nothing new.** After an adoption the ids are equal and the
  enrolment goes on as before. Its own id never changes: nothing a box sends can change it.
- **The refusal** (`association_mismatch`) carries `details`: `reason` (`box_not_empty`), `ours`,
  `theirs` and `adoptable: false`. The way out for a box that already has a journal is by
  hand and on the internet hub's side, before *its* first start — `docs/manual-acceptance.md`,
  section 4. `POST /peers/pair/preview {url}` answers the same two ids and `adoptable` before
  a code is typed, changing nothing; the portal's pairing card shows them when they differ.
- A code the internet hub then refuses (`bad_code`, `name_mismatch`, expired) leaves the box
  under the id it took — it still holds no journal, and the next pairing finds the ids equal.
  An adoption needs an admin session on the box (or the wizard's setup session, which needs
  the button on the box); it can never touch a box that holds a journal, and never the
  internet hub.

(P4-12 let a pairing of two associations through and every later round failed with
`unknown_incident`; P5-02 refused it at `POST /peers/pair`.)

Enrolment answers with the `deviceId` **and**, for a staff device, a session in the same step,
so the newcomer is journaling the moment the code is accepted.

### Login is challenge-response

Every later login proves the key: `GET /auth/challenge` gives a nonce (60 s, single use, this
hub's); the device signs `nonce + "|" + origin + "|" + unixTime` and posts the signature with
`POST /auth/login`. No secret crosses the wire, and a copied hub database logs nobody in.

The **staff password** is asked for once per device per hub — the first time a device meets a
hub, and again whenever its session has expired — and never within a live session. The hub
says when it wants it (401 `password_required`). The password is the same on every hub of an
association: the box pushes the **association data** — the two hashes, never a password, and
the `requireSignatures` flag — with `POST /sync/association` right after pairing and in every
round. The newest `updatedAt` wins; the route answers with the version the receiver holds
after the merge and the box applies that answer by the same rule, so a change by
`POST /admin/password` on either hub is on both after one round (a hub that takes a changed
hash logs that role out). On equal `updatedAt` each side keeps its own hashes, and
`requireSignatures` is on if either has it on — a peer can turn the requirement on but never
off without being the newer version. A hub that holds no hash for a role (an internet hub
started without one) has no version of its own and takes the peer's whatever the stamps. (The
route was `POST /sync/passwords` before P5-02 and
carried the hashes one way only.) So one login per hub origin is all a device ever does. Role
`hub` has no password: a peer logs in by signature alone.

### Three roles

| Role | Who | May |
| --- | --- | --- |
| `staff` | every enrolled browser | read everything of the association; push its **own** entries; create incidents, register entries, points; use the radio routes; mint invitations |
| `admin` | the people who run the box | everything staff may, plus the portal: devices, revocation, passwords, peers, box configuration, factory reset |
| `hub` | a paired peer hub | read everything; push entries of **any** device of the association; push devices; nothing of the portal, no radio |

There are **no bearer tokens anywhere**: not for peers, not for the CLI, not for scripts. A
peer is a device of role `hub` with a session like any browser. The CLI acts on the hub's own
store and has no network identity.

### The ownership rule

What `POST /sync/entries` accepts from whom (every case is a test in P4-03 and an attack in
P4-17):

- a `staff` session may push only entries whose `deviceId` is **its own device** — anything
  else is rejected `not_your_device`, entry by entry, never the whole batch;
- a `hub` session may push entries of any enrolled device of the same association; an entry
  of a device the hub does not know is `unknown_device`;
- an entry whose `incidentId` is not an incident of the tenant is `unknown_incident`;
- an entry whose `(deviceId, deviceSeq)` is already held under a different id is
  `device_seq_conflict` — a device that forked; the first version stays, the second is
  refused, and the operator is told to export and re-enrol;
- an entry from a **revoked** device is `device_revoked`, whatever its timestamp: the unsynced
  tail of a lost box is lost by design;
- one exception (P5-12): a hub that was **taken over** — revoked, and named in `enrolledBy`
  (`kind: takeover`) by a hub device that is not itself revoked — keeps its entries
  acceptable from a `hub` session, signature verified against its revoked row as always. That
  is how the journal in a backup copy reaches a hub that lacked part of it, and how what the
  dead box synced after the copy reaches its successor. From a client they stay refused, and a
  hub revoked without a successor (a lost box) is covered by the line above;
- the **single-writer rule** below: `hub_only`.

Another association's incident id, device id or entry id is simply unknown to this tenant:
the answer is the same `unknown_*` reason or a 404, and nothing says whether it exists.

### The single-writer rule for radio facts

Every fact that comes from the companion radio is written by **the hub that owns the radio**,
with the hub's own `deviceId`, and by nobody else:

| Fact | Writer |
| --- | --- |
| `message_out` on transport `mesh` | the hub, on a client's `POST /radio/send` or `/radio/send-all` — one writer, so two operators' sends are ordered and never duplicated |
| `status_change` `sent` / `delivered` / `given_up` on a mesh message | the hub (the companion's receipts, the retry rule, or `POST /radio/give-up` by hand) |
| `message_in` on transport `mesh`, with its `dedupeKey` | the hub, as the companion hands it over |
| `pointIds` on an incoming radio message | the hub, from the sender's assignments at arrival |

A `message_in`, or a `status_change` that refers to a mesh `message_out`, pushed under any
device that is not a hub is rejected `hub_only`. A client never writes these, online or
offline; it asks the hub to. What a client does write — notes, records by phone / courier /
verbal, points, corrections, assignments, incidents, register entries — it writes locally
first and pushes.

### Signatures

Every entry carries a `signature` (`journal.schema.json`; optional in the schema since
2026-12-05, verified and required by every hub since 2026-12-06, P4-16). The rules, so that
every implementation signs the same bytes:

- **Canonical form**: RFC 8785 (JSON Canonicalization Scheme) over the entry object **without
  the `signature` property** — members sorted by their UTF-16 code units, no whitespace, the
  number and string serialisation of the RFC (ES6 `JSON.stringify`'s) — as UTF-8. Nothing is
  normalised first: the entry is signed as it will be stored. The app's `lib/jcs.ts` and the
  hub's `Merge/Jcs.cs` are the same function; `examples/jcs/vectors.json` holds the RFC's test
  vectors both pass, and `examples/jcs/signed-entry.json` one entry signed by WebCrypto with a
  test key that the hub verifies (and the other way round).
- **Algorithm**: ECDSA with P-256 and SHA-256; the signature is `r || s` (64 bytes) as
  base64url without padding (86 characters) — the same encoding as the login signature.
- **Key**: the enrolment key of the device named in `deviceId` — the browser's key for
  everything it creates (signed when the entry is stored, online or offline alike), the
  **hub's own key** for the radio facts the hub writes (signed in the transaction that stores
  them; the key is the one `GET /.well-known/bcentral-hub.json` publishes and the hub's own
  device row of role `hub` carries, so every peer verifies them). **Key rotation**: a device
  whose key store is lost re-enrols and keeps its id; the hub moves the old key to the device
  row's `previousKeys`, so the entries it signed still verify, and the new key signs from now
  on. Revocation keeps the key: what a revoked device signed before still verifies; only its
  logins and new entries are refused.
- **Who may rotate a key** (P5-10; P4-16 took any invitation code with the id in the body):
  the proof must **name the device**. A staff invitation does when the voucher minted it for
  that device — `POST /auth/invitations {forDeviceId}`, a pick from the devices list on the
  "Let someone in" card — and such a code decides the id: the newcomer becomes that device
  whether its enrol body carries `deviceId` (a browser that kept its id) or not (one that lost
  it with the key). A code minted for nobody keeps no id: an enrol body that names a known
  device with it is refused 403 `code_not_for_device`, the code stays open, and the same code
  without `deviceId` enrols a new device. The audit names both devices twice: the voucher and
  the device on the mint (`invitation_minted`, detail `for device <id>`), and again on the
  enrolment (`enrolled`, `deviceId` and `voucherDeviceId`, detail `invitation re-enrolled`).
  The admin password re-enrols an admin device without a voucher, as it enrols the first one.
- **A previous key expires for writing, never for reading** (P5-10): each entry of
  `previousKeys` carries `validUntil` = the rotation's time + **7 days**, set by the hub that
  took the re-enrolment and synced with the device row. Until then a client may still push
  what that key signed — the browser that wrote offline before its key was moved elsewhere
  has a week to reach a hub. After it, an entry a **client** (a `staff` or `admin` session)
  pushes that verifies only against that key is rejected `key_rotated` (audited, like every
  rejection): a stolen key does not write for ever. `validUntil` is an ingest rule for a
  client's push and nothing else: a **hub's** push and a peer's `GET /sync/since` page are not
  held to it (the hub that took the entry from its client was, and a box that was without
  uplink for a month must still be able to hand its journal over), and every verification
  after the fact — `bcentral verify`, the box's check — takes a previous key for what it
  signed, for ever.
- **Verification on ingest** — `POST /sync/entries` and a peer's `GET /sync/since` page alike,
  through the same rule: once the device is known (else `unknown_device`), an entry whose
  signature does not verify against the device's current or previous keys is rejected
  `bad_signature` (and a client's push that verifies only against an expired previous key
  `key_rotated`, above), and an unsigned entry `signature_required` while the association's
  `requireSignatures` flag is on — which it is for every association (the migration turned it
  on; a new association starts with it on). The signature is judged **before** the questions
  of who pushes (`not_your_device`, `device_revoked`, `hub_only`): an entry that claims another
  device's id and carries a signature that device never made is `bad_signature`, whoever
  pushes it; a relayed entry with the right device's own signature is still `not_your_device`
  from a staff session. **`known` comes before all of it** (P5-17): an entry the hub already
  holds — the same `id` and the same content, signature included — is counted `known` and
  judged no further, whatever has happened to the key since. A device that pushes its whole
  journal again after a key's `validUntil` has passed gets `known`, not a list of
  `key_rotated`; an entry with a held id and other content is a new version and is judged
  like any other. The flag is switched by the hub's CLI and by nothing else —
  `bcentral signatures off` (and `on`), P5-10; there is no route — and off lets unsigned
  entries through; a signature that is there must verify whatever the flag says. The flag is
  association data and travels with the password hashes (`POST /sync/association`), so a box
  paired to an internet hub cannot be the one hub of the association that takes unsigned
  entries: the command on either hub is the association's switch after the next round, and
  is audited (`signatures_changed`).
- **Verification after the fact**: the export envelope may carry `devices` — the devices the
  app last pulled from `GET /sync/devices`, in the schema's smaller `device` shape (id, name,
  role, current key, previous keys, revoked) — so anyone holding the file checks it with
  `bcentral verify <export.json>` (the hub project's CLI; `--data` adds the hub's own devices,
  `verify --store` checks the hub's own journal). A box also offers the check on its status
  page (the same verifier): `POST /box/verify-journal` runs it — on request only, it reads the
  whole journal — and `GET /box/verify-journal` answers the last report with the time it was
  made (P5-10). The report counts verified, failed, unsigned and unknown-device entries, names
  each failing entry by id, device and `deviceSeq` (never a text or a signature), and lists the
  gaps in each device's `deviceSeq` run — what the gap-free numbering was for. Beside those it
  counts the entries **signed by a since-revoked device** (`signedByRevoked`, P5-10): they
  verify and stay among the verified — the key is kept — and the count tells a reader how
  much of the journal a device that was later revoked wrote. The CLI says **scoped export**
  when every incident in the file is a drill (the app's export of a drill): the devices'
  entries in other incidents are not in the file, so a gap there is not a missing entry. A
  push ignores an envelope's `devices`.

Incidents, register entries and devices are not signed (they are mutable; phase 5 if wanted).

## Sync

### One round, client to hub

A **round** is what a client does on start, on every reconnect, and after every local write:

1. `GET /sync/summary` → for every device the hub holds, its `maxSeq`; the newest `updatedAt`
   of incidents, register and devices; the hub's `eventSeq`.
2. **Pull the mutable shapes first** — `GET /sync/register?since=`, `GET /sync/incidents?since=`,
   `GET /sync/devices?since=` with the client's watermark for this hub — and apply them by
   the newest-wins rule. A browser that has just joined has the association's radios and
   contacts before it has a single entry.
3. **Pull entries**: for every device in the summary whose `maxSeq` is above the client's
   watermark for `(hub, device)`, `GET /sync/since?device=&seq=` page by page until `nextSeq`
   is null; store each entry (validated, union: an id already held is skipped), move the
   watermark.
4. **Push**: `POST /sync/entries` with the envelope of the client's **own** device's entries
   above the hub's `maxSeq` for it (the summary said), plus every incident and register entry
   it has written since its last push. Read `accepted`, `known`, `rejected` and `stamped`; a
   rejection is shown to the operator and the entry stays local (it is never deleted — the
   export has it). A rejected entry is not offered again by itself and does not count as
   waiting to be sent: the client keeps the list of what was rejected, with the time, in its
   own database, and offers one entry once more when the operator asks for it (P5-24); an
   incident or a register entry the same way (P5-28). A rejection whose `id` is empty (the
   hub could not read one) names the `list` and the `index` the object stood at in the push,
   and the client puts the object it sent there on the list under its own id — once, however
   many rounds there are (P5-28). Each
   incident and register entry named in `stamped` takes that `updatedAt`
   on the client ("Incidents, the register and the devices" below).
5. Open or keep `GET /events` from the summary's `eventSeq` (or the last event id seen), and
   apply what arrives as it arrives.

The client **initiates** every step. The hub keeps no state about clients beyond their
sessions and the entries it holds: a client can be wiped and start again from step 1.

### Idempotency

Nothing in a round harms a repeat of it. Ids are ULIDs minted at creation; `(deviceId,
deviceSeq)` is unique; an entry pushed twice is `known` the second time; a mesh `message_in`
whose `dedupeKey` is already held is `known` under its new id (the companion's retry and a
replay look the same); an incident or register entry a client pushes whose content equals the
held one (everything but `updatedAt`) is `known` and the held stamp stays, so a repeated push
never makes a version look newer than it is; between hubs, one with an `updatedAt` not newer
than the held one is `known`. A round that dies halfway leaves both stores valid, and the next round
finishes it, because watermarks are per device, not per round.

### Incidents, the register and the devices

These are the three mutable shapes, and the rule is the same for all three:

> The version with the newest **hub stamp** wins. On equal stamps, the version whose RFC 8785
> canonical form sorts higher (by code point) wins. The loser is replaced, not merged.

The stamp is `updatedAt`, and **a hub sets it** (P5-02; before, the writer did, and a laptop
whose clock was an hour ahead won every edit for an hour):

- A **client** (a `staff` or `admin` session) still sends `updatedAt` in what it pushes — the
  schema requires the field and the client's own store orders by it until its next pull — but
  the hub **ignores the value** (and logs it at Debug). A pushed incident or register entry
  whose content differs from the held version, or that the hub does not hold, is taken as the
  association's newest: the hub stamps it with its own clock, never at or before the stamp of
  the version it replaces (one millisecond after it when the hub's clock is not ahead), stores
  it, and sends it out with that stamp (`incident` / `register` event, the next pull). One
  whose content is the same is `known` and nothing changes. Between two clients of one hub the
  last write to **arrive** wins, which is what two people at one table expect; a client that
  was offline for an hour and pushes an old edit overwrites a newer one made meanwhile — the
  price of having no trustworthy client clock.
- A client **follows the hub's stamp** (P5-16). The push answer's `stamped` carries
  `{id, kind, updatedAt}` for every incident and register entry of the push that the hub now
  holds, accepted or known, and the client's copy takes that `updatedAt` — unless it was
  edited again while the push was under way, which the next push carries. Until that answer an
  edit made on the client is **not yet pushed**, and locally it wins over anything pulled or
  heard on the stream, whatever the stamps: the hub will take it as the newest when it
  arrives, so the client never shows an older version in between. Between versions that came
  from a hub the rule above decides, by the hubs' stamps. A rejected incident or register
  entry stays on the client as it is and is not offered again by itself (the operator's "Try
  again" offers it once); the next version a hub sends
  replaces it by the rule above. The client tells the operator "updated on another device"
  only when a version from a hub replaces what this device last wrote **and reads differently**
  (`updatedAt` aside): its own edit coming back under the hub's stamp is no news.
- **Between hubs** (a `hub` session's push, and what a hub pulls from its peer) the stamp is
  kept as it is and the rule decides: a hub never re-stamps another hub's version, or two hubs
  would hand one edit back and forth for ever. Two hubs that each took a different edit of one
  contact while apart keep the one stamped last; hub clocks are disciplined (NTP or the GNSS
  reference, "Time" below), which is why the stamp is theirs.
- **Devices** were always stamped by the hub that changed the row (enrolment, rename, revoke,
  key rotation) and follow the same rule.

Equal stamps to the millisecond from two hubs are a rare accident; the canonical-form rule
exists so that every peer, given the same two versions, keeps the same one and the association
never diverges. (The task wording "higher device ULID wins" was not used: a row carries no
writer-device field and the envelope's `deviceId` changes as a row is relayed, so it would not
be deterministic.)

Two things are not covered by newest-wins, on purpose:

- an incident's `drill` flag is fixed at creation; a version that flips it is `invalid_schema`
  on the hub, as it is in the app's store;
- a device's `revoked: true` is **sticky**: it never loses to a later rename, whatever the
  timestamps.

Nothing is deleted. A contact that must go is emptied by an edit (`docs/security.md`,
"Personal data"); an incident is closed by a `status_change`, never removed.

The register is **master data** (`docs/architecture-v2.md`): it belongs to the association,
not to an operation, and it lives before, between and after incidents. Devices are tenant data
in the same sense: enrolled once, known on every hub of the association after the next peer
round, revoked everywhere the same way.

### What a client does offline

A client that cannot reach any hub keeps working on its local store:

- it **writes** notes, records (phone / courier / verbal), points, corrections, assignments,
  incidents and register edits locally, with its own `deviceId` and the next `deviceSeq`; the
  push happens on the next round — nothing is lost, nothing is renumbered;
- it **cannot** send a radio message, retry one, cancel one or give one up — there is no radio
  to ask — and the MeshCore tab says so ("Not connected to the box");
- it **shows** the journal as it last synced it, with a line that says so and when;
- it keeps its **watermarks**: on reconnect it pulls only what it missed.

A client is a cache of the hub, never the copy that matters: the hub's data partition and its
backups are. A client may lose its store (an iPad that evicts storage) and come back with a
new device key; it re-enrols with a code and pulls everything again. Entries it created and
never pushed are gone with it — the staff guide says to keep the box reachable.

### More than one open operation

One incident is open at a time (`journal.schema.json`), but that rule is each client's own: a
client refuses to create or reopen one while its own store holds an open one. Two clients that
press within one round, or while they are apart, each make one, and the merged journal holds
two. **Nothing is refused and nothing is merged**: a hub takes a second open incident as it
takes any other (a device that was apart must be able to deliver what was written), and no
entry moves between incidents. One rule says which is *the* open one, the same in every
client and every hub: an open incident has been open since its latest `reopened`
`status_change` (latest as for every status: timestamp as an instant, then `deviceSeq`, then
id), or since its own `createdAt` when it was never closed; **the open incident is the one
that has been open the longest**, equal times (as instants) decided by the lower incident id.
Every other open incident is *also open*. The hub files the radio's incoming messages under
the open one ("The single-writer rule"), the board shows it, and a client names it when it
refuses a create or a reopen — so the operation in use at the table keeps the board and the
radio's records when a second one arrives. While more than one is open a client lists them
all as open and says so, each with the time it has been open since (two of one name are told
apart by it), until someone closes the one that should not be open; "is any incident open"
(the update's confirmation, the low-battery note) stays *any*.
`fixtures/open-operations.json` holds the cases — two never closed, one reopened after the
other was created, equal times, three open, one, none — each a journal with the open incidents
in order and the one to pick; the hub's and the app's tests both read it (P5-27).

### Live events

`GET /events` carries every change: an `entry` event per entry, `incident`, `register`,
`device`, `radio` (the whole radio state, queue included), `peer`, `box`, and a `heartbeat`:
one when the stream opens (after the replay, below), then every 15 s, whatever else the stream
carries (P5-29: a busy stream keeps its beat). A client that misses two heartbeats closes and reopens the stream with
`Last-Event-ID`; the hub replays from a bounded ring. When the id is older than the ring
holds, the first message is `reset`, and the client runs a full round (summary → since) before
it trusts the stream again. Entries arriving over the stream are applied exactly like pulled
ones (validated, union), so the stream can never make a client's store differ from a pull.

### Two clients send to the same recipient at the same second

Two operators, two laptops, both press Send to Hans within the same second.

1. Each laptop does `POST /radio/send {incidentId, counterpartyId: Hans, text, operator}` to
   the box. Neither writes a `message_out` itself: a radio message is the hub's to write.
2. The box accepts the two requests **in the order it received them** and serialises its radio
   writes: it creates `message_out` A then `message_out` B, both with the box's `deviceId`, with
   consecutive `deviceSeq` values, and answers each request 201 with its own entry. The two
   timestamps may be equal to the second; the sequence numbers are not.
3. Both messages go into the one send queue in that order. The outbox transmits A; the queue
   waits the configured gap; then B. Each gets its own `sent`, then `delivered` or, after the
   configured attempts without a receipt, `given_up` — one `status_change` per transition,
   written by the box.
4. Every client of the box — the two laptops and anyone else at the table — learns the
   outcome the same way: `entry` events on `/events`, one per entry, as the box writes them;
   the laptop that sent A also sees B appear, and the other way round. A client that was
   offline sees the same entries in its next round from `GET /sync/since?device=<box>`.
5. Both journals order the two messages the same way, because the order is read off the data
   and not off arrival: timestamp, then `deviceSeq`, then id (the app's `status.ts` ordering).
   Hans receives two messages, A first, with the gap between them.

Nothing is merged, resolved or deduplicated here: two sends are two messages. The one thing
the single writer buys is that there is one queue, so the mesh sees one transmission at a
time, and one `deviceSeq` run, so the order is the same on every screen.

### Client failover

A client knows **several hubs** in priority order: the origin it was loaded from first, then
the list that hub announces in `GET /auth/me` → `hubs` (a box announces its internet hub; the
internet hub announces the association's boxes). A field "additional hubs" in Settings goes
below the announced list, never above it. The list is read at every round, and **at once on a
`peer` event that names a hub the client does not have in its list** (P5-16): one
`GET /auth/me`, no round — so a client that only listens, the projector's board or a laptop
nobody types on, knows the internet hub right after the pairing.

- The client talks to **one hub at a time**: the highest-priority one that is reachable.
- A hub is **unreachable** after **3 failed attempts within 30 seconds**. A failed attempt is a
  network error, a timeout (10 s for a request, two missed heartbeats for the stream) or a
  5xx; a 4xx is an answer, not a failure (a 401 means log in again, once).
- While on a fallback hub the client **probes the higher-priority hubs every 30 seconds**
  (`GET /healthz`), and **returns to the first one that answers** as soon as it does: it
  finishes the request in flight, runs a round against the better hub and switches its stream.
- **Watermarks are kept per hub**: the `(device → maxSeq)` map, the `since` cursors of the
  mutable shapes and the last SSE event id all belong to one hub origin. Switching hubs never
  reuses them; the first round on a fallback hub pulls what that hub holds, and the entries
  written while on the fallback reach the primary later through the hubs' peer sync.
- **Login is per hub origin** with the same staff password. A fallback hub that has never seen
  this device asks for the password once (401 `password_required`); a hub that does not know
  the device at all (no peer round since the enrolment) answers 403 `device_not_enrolled`, and
  the client shows the enrol card for that hub with a line saying why.
- **What the client shows**: the "Last synced" chip says which hub — "via box" / "via internet
  hub" — and the popover explains; on a hub without a radio the MeshCore tab is disabled with
  the 503's reason ("the radio is on the box; you are connected through the internet hub")
  while records, points and notes keep working and syncing.

A device key belongs to the **origin** the app was loaded from. The laptop taken home keeps
running the app cached from the box's origin and fails over to the internet hub over CORS with
the same key; opening `hub.bcentral.dk` directly in a fresh tab is a different origin and a
new device that needs vouching.

### Cross-origin

A client served by one hub may call another hub in its `hubs` list. The hub states the rules:

- **Allowed origins** = the public names of its paired hubs (added at pairing, removed with
  the peer); nothing else, never `*`.
- **Credentials allowed**: `Access-Control-Allow-Credentials: true`, the `X-BCentral-Request`
  header allowed, preflights cached; `EventSource` is opened with `withCredentials: true`.
- Cookies stay per origin (`__Host-`): a session on the box is not a session on the internet
  hub; the login above makes one.
- The CSP's `connect-src` of the served app names the paired hubs, for the same reason. A page
  keeps the header it was loaded with: one loaded before a pairing is refused the new hub by
  its own browser until it is loaded again. A client therefore asks its browser about each hub
  that enters its list — one request for the hub's public identity document, whose answer is
  not read; a `securitypolicyviolation` of `connect-src` is the refusal — and when a hub of the
  list is refused it asks for a reload (P5-16): the projector's board reloads by itself, every
  other page shows a notice with a Reload button and is never reloaded under someone's typing.
  It fetches the app's document afresh first, so the copy its service worker serves carries the
  new header too.

### One round between hubs

Peer sync is the client round, run by the **box** against the internet hub, both ways, with
the box's hub-role session:

1. `GET /sync/summary` on the peer.
2. Pull register, devices, incidents (`since` per shape, per peer), then entries per device
   above the box's watermark for `(peer, device)`.
3. Push: devices with `POST /sync/devices`, the association data (password hashes and
   `requireSignatures`) with `POST /sync/association` (the peer keeps the newest `updatedAt`
   and answers with what it holds; the box applies the answer), then one envelope per batch
   of up to 1000 entries with `POST /sync/entries` — every device the box holds that the peer's
   summary lacks or is behind on, in `deviceSeq` order, plus the incidents and register entries
   newer than the peer's watermark. A `hub` session may push any device's entries, so the
   internet hub ends up with the table's browsers' entries without those browsers ever reaching
   it.
4. Record the outcome on the peer row (`GET /peers`, the `peer` event).

The internet hub does not initiate; it syncs back to a box only when that box calls (step 2
of the box's round is the internet hub's push). Two boxes of one association meet through the
internet hub.

The round runs **every 60 seconds while the box's uplink is up**, at once when the uplink
comes up, and never while it is down (`status.json`, P4-09); `POST /peers/{id}/sync-now` runs
one now on the box, and on the internet hub answers 409 `not_initiator` (it never calls
anyone). A round interrupted after a pull and before the push leaves both stores valid, and
the next round finishes it. Entries from a hub whose device the other side has revoked are
refused from the moment of revocation (`device_revoked`), whatever their timestamps.

**Succession (P5-12).** A box restored from a backup copy runs under a new hub identity (see
*Backups and takeover* below) and holds the dead box's key for one purpose. Before its first
round with each internet hub it logs in **as the old hub device** and calls
`POST /peers/succession {deviceId, deviceName, publicKey, backupAt}`: the internet hub enrols
the successor as a hub device (`enrolledBy: {kind: takeover, deviceId: <old hub>}`), moves the
box's peer row to it, revokes the old device, drops its sessions and writes the audit row
`hub_taken_over` (`taken over by <new hubId> from backup <time>`). The answer is the
`EnrollResponse` of any enrolment. The call is the old hub's alone (403 `hub_role_required`
otherwise) and is safe to repeat: a successor that lost the answer logs in as itself and finds
it done. When every internet hub has answered, the successor deletes the old key. From then on
the old box's key is refused there (`device_revoked` at login), so a dead box that comes back
cannot sync.

## Box lifecycle

What a box serves, and to whom, in each state:

| State | Reached by | Network | Hub serves | Session |
| --- | --- | --- | --- | --- |
| **flashed** | the image written to the NVMe | — | — | — |
| **first boot / setup** | power on with no configuration | AP `BCentral-setup` (passphrase on the admin card), plain HTTP on `192.168.4.1` | `/auth/*`, `/box/*`, `POST /peers/pair`, `/healthz`, `/version`, `/.well-known/bcentral-hub.json`; `GET /box/presence` **without a session** (the window alone, so the wizard shows "the button was pressed" before the password is typed; 404 in every other state); every other route 503 `setup_mode`; no PWA, no sync, no radio | `bcentral_setup` (HttpOnly, SameSite=Strict, no `Secure` — impossible over HTTP), set by `POST /auth/login {setupPassword}` **only while the presence window is open** (a press on the box's button within the last 10 minutes); accepted only on those routes, never as an enrolment proof; every setup session is dropped when the mode switches |
| **configured** | the wizard's `PUT /box/config` + `POST /box/apply` | staff AP up with the chosen SSID; uplink coming up | as setup, plus the agent's apply results in `/box/status` | setup |
| **certificate fetched** | `lego` on the box, over the uplink, DNS-01 with the box's own token | as configured | as setup | setup |
| **operational** | the agent sees a certificate for `boxName` under `/data/cert` and switches Caddy and the SSID | staff AP, HTTPS under `<boxName>.box.<domain>`, local DNS answers the name | **everything**: the PWA, sync, events, radio, peers, the portal under Settings → Box (with `POST /box/certificate/renew`, admin) | `__Host-bcentral` (Secure, HttpOnly, SameSite=Strict); **the wizard enrolled nobody**: the first browser on `https://<boxName>.box.<domain>` enrols with the admin password ("Enrol this device"), then vouches the rest in with codes |
| **factory reset** | `POST /box/factory-reset` with the typed confirmation **and** the presence window open (else 403 `presence_required`) | back to the setup AP | back to setup | every session gone; `/data` wiped — journal, keys, certificate, configuration |

Rules that follow from the table:

- The documented setup passphrase alone gets nobody in: setup login needs the button. A box
  found in a cupboard cannot be reconfigured or reset by someone who has not touched it. The
  window itself is public on the setup wifi (`GET /box/presence`): it says only that a button
  was pressed, to someone who already holds the setup passphrase.
- **The first device.** The wizard configures the box and enrols no device: a browser on
  `http://192.168.4.1` has no key store, and the key would belong to the wrong origin. Once the
  box is operational, the first browser to open `https://<boxName>.box.<domain>` enrols with
  the admin password from the admin card ("Enrol this device"), is an admin, and lets the rest
  in with codes; the same bootstrap is the way back in when every enrolled device is gone. The
  devices list shows that device as let in by the admin password.
- The certificate is the box's own; it is renewed whenever the box has an uplink (the daily
  check, and `POST /box/certificate/renew` from the portal's certificate card for a renewal
  now), and the drill checklist carries "the box has been online within 60 days". An expired
  certificate means browsers refuse the box until it has been online again — the one
  operational rule this design adds.
- A box in setup mode is not a peer and holds no journal: pairing (`POST /peers/pair`) may be
  done from the wizard, but the first round runs when the box is operational and the uplink
  is up. Pairing itself already logs the box in on the internet hub once and exchanges the
  association data (`POST /sync/association`), so the same passwords log in on both from that
  moment. The two hubs must be of one association: a box that holds no journal — every box in
  the wizard — takes the internet hub's id in that call, any other is refused 409
  `association_mismatch` ("Pairing" above).
- **Updates (P5-11).** A box updates itself from the releases its repository publishes on
  GitHub (`BoxConfig.updates.repository`, default `twinoak/twinoak.bcentral`). The agent reads
  the list at most once an hour while the uplink is up, and when `POST /box/updates/check` asks;
  `GET /box/updates` is that list as the box judges it — `installed`, `newer`, `older`, or
  `cannot_install` with a reason (`schema_older`: the release knows an older store schema than
  the data on the box; `min_from_version`; `manifest_invalid`) — with the running version and
  slot, the last outcome and `operationOpen`. Every refusal and every failed step has a code
  beside its English sentence (P5-19; `UpdateReasonCode`, one enum, the same list as the
  agent's one table): in the list (`reasonCode`), in `BoxStatus.update` and `BoxUpdates.last`
  on a failure, and as `details.reasonCode` of the agent's own 409. Sigstore's root of trust is
  fetched, not shipped: when it cannot be, the code is `trust_root_unreachable` and the sentence
  names the host. `POST /box/updates/install {tag}` hands the tag
  to the agent, which answers within the apply window (202 when it has started; its own refusal
  is the route's 409). While any operation of the association is open the body must carry
  `confirmOpenOperation`, the sentence `Indsatsen er åben — opdatér alligevel` exactly, else
  409 `operation_open`. The agent downloads the bundle, verifies its keyless signature against
  the repository's release workflow on that tag, writes the slot the box is not running from,
  backs the store up and reboots on trial; `BoxStatus.update` (`state`, `tag`, `progress`)
  follows it over the `box` event: `downloading`, `verifying`, `writing`, `rebooting`, then
  `trial` until the new slot has proved healthy, and `idle` or `failed`. A box never installs
  unasked; only the check is automatic. All three routes are the admin's, on the box's home
  association, and 501 on a hub that is not a box. A hub never opens a store with a migration
  it does not know: it exits with one line and changes nothing, which is what ends the trial of
  an older version on newer data.
  **An update is in the audit log (P5-19)**, not in the journal — the journal is the staff's
  communication. The agent keeps one record per update (its id, the tag, from and to version,
  the admin's device as the hub named it in the request, `started` → `committed`, or
  `rolled_back` or `failed` with the reason code) on `/data`, where both slots find it, and
  publishes it beside the list (`update-record.json`, not served). The hub writes
  `box_update_started`, then `box_update_committed`, `box_update_rolled_back` or
  `box_update_failed`, each once per record id, whenever the record shows it — so the row that
  ends an update is written by the slot that came up. `rolled_back` is a trial boot that was
  undone; an update that never reached the trial boot (refused at a step, a failed download, a
  bad signature, no room, cut off) is `failed` (P5-24). The record changes only as a whole file
  renamed into place, an end with its time and its reason code in that one write, and the hub
  writes a row only from a record that is whole: an end without them writes nothing until the
  file changes. Audit rows stand in the order they were written, also within one millisecond.
- **Backups and takeover (P5-12).** A box copies its data to a USB stick an admin has told it
  to use: the store, the journal export and the box's own configuration, each encrypted with
  `age` to the association's backup key, whose public half is `BoxConfig.backups.recipient`
  and whose private half exists only on the printed admin card — the box cannot read its own
  copies. `GET /box/backups` is what the agent last saw (the stick, the copies, the last
  outcome, the next check); `POST /box/backups/now` asks for a copy now (202; 409 `no_stick`,
  `no_backup_key` or `backup_running`); `POST /box/backups/stick {action: use|forget}` adopts
  the stick in the port or forgets it, and the agent's refusal is the route's 409
  (`stick_refused`, `no_stick`). The agent decides hourly: no stick, nothing; newest good copy
  older than 7 days, a `weekly` copy; the journal changed since the newest copy, an `activity`
  copy; and a `before-update` copy precedes every update. `BoxStatus.backup` follows it over
  the `box` event. All three routes are the admin's, 501 on a hub that is not a box.
  A stick that runs at **SuperSpeed** is refused (P5-19): the agent reads the USB device's
  `speed` in sysfs, and at 5000 Mbit/s or more — a blue port, whose signalling disturbs the
  radios — the stick is `refused` with reason `superspeed`: not mounted, not adopted, not
  written, and `BoxStatus.backup.stick.refused` says so. In a black port it runs at 480 and is
  used.
  **Takeover** is offered only by a box **in setup mode with the presence window open**, and
  to nobody else (404 in every other state, 403 `presence_required` while the window is
  closed): `GET /box/backups/takeover` lists the copies on the stick in the port and hands out
  a one-time `age` recipient the agent has just made; `POST /box/backups/takeover {copy,
  boxName, encryptedKey}` carries the backup key encrypted **in the browser** to that
  recipient (base64 of the `age` file), because the setup wifi is plain HTTP and its
  passphrase is printed on a card. The hub passes the ciphertext to the agent unread and
  never logs or stores it. The agent verifies everything before it changes anything — the key
  decrypts every file, every SHA-256 is the manifest's, the store passes its integrity check
  and this hub version can open it — and answers 409 `takeover_refused` naming the file when
  one does not; then it restores `/data` — staged whole beside the old content and switched by a
  numbered list of renames under a marker (P5-19), so a power cut leaves the box as it was or,
  finished at the next boot, fully restored, never between — has the hub rotate its identity (a new `hubId` and
  key numbered from 1; the dead box's hub device revoked locally, with the successor's row
  naming it), and becomes operational. No client device is revoked: every enrolled device,
  session and key in the copy is recognised at once. `BoxStatus.takeover` says from which copy
  the box was restored, whether every internet hub knows the successor (`announced`), and
  `oldBoxSeenAt` when an entry of the old box written after the takeover has arrived — the
  old box is running somewhere and must be switched off — or when the agent, which scans the
  wifi every five minutes for 14 days after a takeover, saw the old box's access point sending
  the box's own network name (`oldBoxBssid`; P5-19): that needs no uplink. The old box is known
  by its address (P5-24): a copy's `manifest.json` carries the address of the box's own access
  point (`apBssid`), the takeover keeps it, and the watch raises `oldBoxSeenAt` for that address
  only — the network name alone raises nothing, a neighbour's network may share it. A copy
  whose manifest carries no address is not watched for, and the status says so
  (`oldBoxWatched: false`).
- Lost box: on the internet hub, `bcentral box revoke <short>` or `DELETE /admin/devices/{id}`
  of the box's hub device — the row with the box's own `hubId`, the one its entries carry —
  revokes it like any device — its sessions die, nothing it signs is accepted from that moment, the
  remaining boxes see it revoked in their next round; its certificate and DNS token are
  revoked by `box-remove.sh` (P4-11); the staff and wifi passphrases are rotated from the
  remaining box's portal.

## Time (P4-15)

A box with no uplink has no time source but its RTC. The companion radio in the box (a board
with GNSS) disciplines its own clock from the satellites, and the companion protocol exposes
that clock (`CMD_GET_DEVICE_TIME`, whole seconds). The chain from there:

- The **hub** reads the companion's clock on connect and every 60 s against its own, and shows
  the latest reading as `RadioState.companionClock` (`epochSeconds`, `sampledAt`, `offsetMs`,
  `gnssFix`, `gnssFixReason`). `gnssFix` is `true`, `false` or `null` (not known) — the same
  three values in `RadioState.companionClock` and in `BoxStatus.time` (P5-02; the first said
  the word `unknown` before). On a box it also writes the reading to the file the agent reads
  (`/data/hub/companion-clock.json`): the same object, `"gnssFix": null` when the fix is not
  known (P5-17 — the hub writes the word `unknown` nowhere any more, and since P5-18 the agent
  refuses a file that says it, as it refuses any other word there). The hub sets the companion's clock from
  the box only while the companion reports no GNSS fix **and** the box's own clock is
  NTP-synchronised; a companion with a fix is left alone.
- **`gnssFix` is the firmware's word (P5-06).** Before each reading of the clock the hub asks
  the companion `gps fix` — the firmware's CLI line, sent with `CMD_RUN_CLI_COMMAND` (66) and
  answered with `RESP_CODE_CLI_REPLY` (29), companion protocol 14 and later. "Fix" now is
  `true` once it has been reported for 10 s (the firmware writes GNSS time into its clock
  three seconds after the fix; before that the clock that was read may not be GNSS time);
  "no fix", "a fix earlier" and "no receiver" are `false`; a firmware that does not answer —
  an older build, or one without the gps commands — leaves it `null`, and is not asked again
  on that link. The earlier-fix line is read in both spellings, `> Fix <age> ago` (what the
  firmware prints) and `> Last fix <age> ago` (what its documentation says).
- **`gnssFixReason` says why (P5-17)**, in `RadioState.companionClock` and, put there by the
  hub, in `BoxStatus.time`: `fix` (a fix now, settled or not), `searching` (no fix, the
  receiver is running — the reply carries `acq`), `receiver_off` (no fix, the receiver is not
  running: off, the firmware's default, or asleep between periodic acquisitions),
  `no_receiver`, `not_reported` (a firmware that does not answer). **The hub changes no
  setting on a radio and does not send `gps on`** (`docs/open-questions.md` 4.11): a radio
  whose receiver is off is switched on by whoever builds the kit, and until then the box
  says `receiver_off` instead of an unexplained "no fix".
- The **box agent** hands every new reading to `chrony` through a `SOCK` reference clock
  (`refid GNSS`) when `gnssFix` is `true` — whatever the box's own clock says, so a box whose
  RTC battery is dead steps to the companion's time (`makestep`) — and never when it is
  `false`. When it is `null` the reading is fed only if the box's clock has a reference and
  the reading agrees with it within 2 s: the rule for a firmware that says nothing, and only
  for that. `chrony` prefers an NTP server while the uplink is up and compares the two;
  without one it disciplines the box's clock from the GNSS reference; with neither it serves
  the RTC-backed clock as its orphan local source. `BoxStatus.time` reports the outcome.
- The **hub's own `clockTrust`** is `ntp` while `chrony` reports a synchronised source (NTP or
  the GNSS reference clock), read off `status.json`'s `time` block, else `unknown`; it stamps
  every entry the hub writes and is announced in `GET /auth/me` → `clockTrust`.
- A client reads the hub's time in two places, for two purposes, and both stay (P5-01):
  - **The journal's clock** — the one that stamps entries. A client whose hub says `ntp` takes
    its clock from the hub: this PC's clock plus the offset read off the `Date` header of
    `/auth/me` (the request's midpoint against the header's second at its middle), measured
    again every ten minutes. Its entries then carry `ntp` for the rest of the session, with
    nothing for the operator to confirm. A hub that says `unknown` changes nothing: the client
    keeps the operator's confirmation rule.
  - **The board's clock** — shown on the wall, stamping nothing. The projector board takes the
    hub's time from the `at` of each `heartbeat` on the event stream (one when the stream opens,
    then every 15 s; one way, no round-trip correction), and says "this PC's clock" until the
    first heartbeat has arrived. It
    reads no `Date` header.

## Errors and limits

One error body: `{code, message, details?}`. `code` is stable and listed per route in the
YAML; `message` is English for logs; `details` carries the facts (`bytes` and `max` on
`text_too_long`, `radioHubUrl` on `no_radio_here`, `pointer` on `invalid_body`,
`retryAfterSeconds` on 429). Nothing in an error says what exists in another tenant.

| Code | When |
| --- | --- |
| 400 | the body does not validate (`invalid_body`, `invalid_field`) — a control character in a text field, or a `pointIds` id that is not a point of the message's incident (`pointer` `/pointIds`), included — or the text is too long |
| 401 | no session, expired session, revoked device; login failures (`password_required`, `bad_signature`, `bad_nonce`, `stale_time`, `bad_password`) |
| 403 | the role may not (`admin_role_required`, `hub_role_required`), the CSRF header is missing, the device is not enrolled or is revoked at login, the presence window is closed, a wrong code, a pairing code minted for another box name (`name_mismatch`), a re-enrolment with an invitation not minted for that device (`code_not_for_device`) |
| 404 | no such id **in this tenant**; `GET /box/config` and `POST /box/apply` on a fresh box with nothing saved; `GET /box/presence` anywhere but a box in setup mode; `GET /box/verify-journal` before the first run since the hub started; `GET /box/updates` before the box has read its releases, and an install of a tag the list does not have; `GET /box/backups` before the agent has published its first look at the USB port; the takeover routes anywhere but a box in setup mode |
| 409 | the state does not allow it (`transmitting`, `delivered_is_final`, `wrong_status`, `already_queued`, `not_queued`, `recipient_has_no_radio`, `contact_not_loadable`, `incident_closed`, `already_paired`, `association_mismatch`, `not_initiator`, `sync_running`, `apply_running`, `renewal_running`, `update_running`, `operation_open`, `cannot_install`, `no_stick`, `no_backup_key`, `backup_running`, `stick_refused`, `takeover_refused`) |
| 410 | a code that was used or has expired |
| 413 | the body is too large: 1 MiB on `/sync/entries`, 16 KiB elsewhere |
| 429 | a rate limit, with `Retry-After`: `rate_limited` (per IP, and per device: 1200 requests a minute for one device session, P5-17), `locked_out` (failed logins), `invitations_paused` (ten wrong guesses, or the cap on open codes: three per device, ten per association) |
| 501 | a box route on a hub that is not a box (`not_a_box`) |
| 502 | the peer did not answer or answered nonsense (`peer_unreachable`) |
| 503 | the route is not served in setup mode (`setup_mode`); no radio on this hub (`no_radio_here`, with the url of the hub that has one — relaying is phase 5); the box has no uplink for its releases (`no_uplink`); the store is unavailable (`store_unavailable`, with `Retry-After`: a hub's writers take turns in the order they asked, and a write that has waited the store's 10 s for its turn — or met a store another process held that long — is refused and stores nothing; the client sends the same request again, and a sync client leaves what it offered waiting for its next round, P5-26) |
| 504 | the box agent gave no result within 30 s (`agent_timeout`: an apply, or a renewal or update request it did not take) |

The 160-byte rule is the hub's: the text with the drill prefix is counted as UTF-8 at
`/radio/send` and `/radio/send-all`, and refused with the count. A client may count too, for
feedback; the hub is the judge.

## Example: one full round between a client and a box

The walkthrough's device `01JB8ZK3QX9V2M4N6P8R0T2W4Y` (Thomas' laptop) joins the box
`01JEJ00000000000000000B0X1` after an evening offline. It holds `walkthrough.json`'s thirteen
entries; the box holds two of its own (a `message_in` from Hans's radio and the `sent` of a
message another laptop asked it to send). The laptop's watermarks for this hub are empty.

**1. Summary**

```http
GET /sync/summary
Cookie: __Host-bcentral=…
```

```json
{
  "hubId": "01JEJ00000000000000000B0X1",
  "devices": [{ "deviceId": "01JEJ00000000000000000B0X1", "maxSeq": 2 }],
  "incidentsUpdatedAt": "2026-10-28T18:00:00Z",
  "registerUpdatedAt": "2026-10-28T18:05:00Z",
  "devicesUpdatedAt": "2026-10-28T17:55:00Z",
  "eventSeq": 1042
}
```

The box has never heard of the laptop's device: it is not in `devices`, so everything the
laptop holds is new to the box.

**2. The mutable shapes**

```http
GET /sync/register
GET /sync/incidents
GET /sync/devices
```

Each answers a page (`{"register": [...], "next": null}` and so on). The laptop applies every
object by newest `updatedAt`: Hans's register entry on the box, `updatedAt`
`2026-10-28T18:05:00Z`, replaces the laptop's older copy (`18:00:00Z`) — someone at the
table added his street while the laptop was away. The laptop remembers `18:05:00Z` as its
register watermark for this hub.

**3. Entries the box holds**

```http
GET /sync/since?device=01JEJ00000000000000000B0X1&seq=0
```

```json
{
  "hubId": "01JEJ00000000000000000B0X1",
  "deviceId": "01JEJ00000000000000000B0X1",
  "entries": [
    { "id": "01JEJ0000000000000000000E1", "deviceId": "01JEJ00000000000000000B0X1", "deviceSeq": 1,
      "incidentId": "01JB8ZK3QX9V2M4N6P8R0T2W4Z", "timestamp": "2026-10-28T19:20:00Z",
      "clockTrust": "ntp", "operator": "hub", "type": "message_in", "transport": "mesh",
      "counterpartyId": "01JB8ZK3QX9V2M4N6P8R0T2W50", "text": "Nr 4 tørt nu",
      "dedupeKey": "0c6f7e2d3b1a4958e7f6d5c4b3a2918877665544332211ffeeddccbbaa998877" },
    { "id": "01JEJ0000000000000000000E2", "deviceId": "01JEJ00000000000000000B0X1", "deviceSeq": 2,
      "incidentId": "01JB8ZK3QX9V2M4N6P8R0T2W4Z", "timestamp": "2026-10-28T19:21:00Z",
      "clockTrust": "ntp", "operator": "Anne", "type": "status_change",
      "refersTo": "01JEJ0000000000000000000M1", "newStatus": "sent" }
  ],
  "nextSeq": null
}
```

Both are stored (validated against the schema, neither id known); the laptop's watermark for
`(box, box)` is now 2. The `sent` refers to a `message_out` the laptop does not hold yet
(`…M1`, another device's — or a page the box has not sent); the laptop shows what it has and
the row completes when the message arrives.

**4. Push**

```http
POST /sync/entries
X-BCentral-Request: 1
Content-Type: application/json

{ "format": "bcentral-journal", "version": 1, "deviceId": "01JB8ZK3QX9V2M4N6P8R0T2W4Y",
  "exportedAt": "2026-10-28T19:30:00Z",
  "incidents": [ …the walkthrough's incident… ],
  "register": [ …Hans as the laptop now holds him, updatedAt 18:05:00Z… ],
  "entries": [ …the walkthrough's thirteen entries… ] }
```

```json
{
  "accepted": 13,
  "known": 2,
  "rejected": [],
  "stamped": [
    { "id": "01JB8ZK3QX9V2M4N6P8R0T2W4Z", "kind": "incident", "updatedAt": "2026-10-28T18:00:00Z" },
    { "id": "01JB8ZK3QX9V2M4N6P8R0T2W50", "kind": "register", "updatedAt": "2026-10-28T18:05:00Z" }
  ]
}
```

Thirteen entries accepted (the box had none of this device). The incident and Hans are `known`:
their content is what the box already holds (the `updatedAt` the laptop sends is not asked),
and `stamped` says under which stamp the box holds each. Had the laptop edited Hans, the box
would have stamped the edit with its own clock, and that stamp would be the one in `stamped`
— the laptop's copy takes it. Had the laptop pushed
the walkthrough's `message_in` entries from Hans under its own `deviceId` while claiming
`transport: mesh`, each would have come back as
`{"id": "01JB8ZK3QX9V2M4N6P8R0T2W57", "kind": "entry", "reason": "hub_only"}` and the other
eleven would still have been stored — in version 2 of the text protocol the laptop never creates
one, so the list is empty. (The walkthrough's assignment of Hans to the point, and the
`pointIds` the tagged message carries, travel like any other field: a tag is set at creation
and never changed, so there is nothing to merge.)

**5. Live**

```http
GET /events
Last-Event-ID: 1042
```

```
id: 1043
event: entry
data: {"id":"01JB8ZK3QX9V2M4N6P8R0T2W51", …}

id: 1054
event: entry
data: {"id":"01JB8ZK3QX9V2M4N6P8R0T2W63", …}

id: 1055
event: heartbeat
data: {"at":"2026-10-28T19:30:15Z"}
```

The laptop's own thirteen entries come back as events 1043–1055 (every client at the table gets
them, the laptop included; it already holds them and skips them by id). From here on, every
entry the box writes — the receipts of the radio, the other laptops' notes — reaches the
screen within a second, and the next round is a formality.
