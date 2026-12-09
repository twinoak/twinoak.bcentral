# Conventions

Short, because they are read before every task.

## Code

- TypeScript everywhere in `app/`; the ported radio files may stay `.js` until a task says
  otherwise, with a `.d.ts` beside them.
- Plain linear `async`/`await`. No `new Promise` wrappers, no `Promise.all`, no callback
  pyramids. A loop that awaits is fine.
- Nothing fuzzy. No heuristics, no "probably", no similarity matching. If a rule is not in
  `contract/`, it is not a rule; propose it in the report instead.
- Every write to the journal store is validated against `contract/journal.schema.json` with
  `ajv` before it is stored. A failed validation throws; it never stores a "best effort".
- Entries are immutable once stored. There is no update path for an entry. Status is derived.
- Comments and identifiers in English. User-facing strings only through `t("key")` with
  `en.json` as the reference and `da.json` complete for every key (a missing Danish key is a
  failing test). A count is `{n}`, and its key has the forms `<key>.one` and `<key>.other`
  (P5-21); no task id in a string the user reads.
- Names: the words from the contract — `incident`, `registerEntry`, `journalEntry`,
  `seqNo`, `dedupeKey`, `clockTrust`. Not synonyms.
- Dependencies: only what the stack decision lists plus what a task file names. Adding one
  is a decision for the report.

## Danish words

`da.json` uses one word for one thing, in the plain Danish the staff speak: short sentences, no
word-for-word English, a comma before every subordinate clause. The first table is the
association's vocabulary; the second is every term P5-08 found with two Danish words (or one word
for two things), settled.

| English | Danish |
| --- | --- |
| operation (`incident`) | indsats |
| point | punkt |
| staff | stab |
| box (the Pi) | boks; the *kit* it lies in is kassen |
| record (what you write by hand) | registrering |
| courier | bud |
| drill | øvelse |
| assigned / release | tilknyttet / løsn |
| given up / delivered | opgivet / leveret |

| English | Danish | Not |
| --- | --- | --- |
| journal entry | post (journalpost) | linje; a linje is what is seen on the screen or on paper |
| DNS record | DNS-record, TXT-record | post |
| let in (a device, with a code) | lukke ind, lukket ind | komme ind (the Join button alone is "Kom ind") |
| enrol (with the admin password) | tilmelde | |
| revoke, revoked | spær, spærret | tilbagekald |
| password / passphrase (wifi) | kodeord / adgangskode | one for the other |
| staff password | stabens kodeord | stabskodeord |
| uplink | internetforbindelse; "Internet" on a chip or a narrow row; oppe / nede | uplink, ikke oppe |
| tethering | internetdeling | telefondeling |
| batch (send to all) | udsendelse | sending |
| handover | vagtskifte | overdragelse |
| check (look at it) / verify (the journal) | tjek / kontrollér | se efter |
| the box or a hub reports | melder | siger, lister |
| box agent | boksen | agenten |
| companion radio | radio, boksens radio | companion |
| wifi client | enhed på wifi | klient |
| chip (top bar) | name the place: "i toplinjen" | chippen, operatørknappen |
| session expired | dit login er udløbet | sessionen er udløbet |
| last synced | senest synkroniseret | seneste synk |
| free (disk, memory) | ledig | fri |
| internet hub | internet-hub, internet-hubben | internethub |
| kit card / admin card (P5-12, P5-21) | kassens kort / administratorkortet | mærkat, kort til kassen, kassekort |
| by hand (set, given) | manuelt; "i hånden" only for writing with a pen | |
| the image (the box's system) | image, imaget | billedet |

## Tests

- Vitest. The text protocol rules in `contract/text-protocol.md` each get a test, including
  the counter-examples listed there.
- Store logic is tested against a fake IndexedDB (`fake-indexeddb`), not mocked away.
- The radio layer is tested at the frame level (bytes in, parsed objects out) with the
  fixtures the ported code already implies; no hardware in CI.

## Repo

- Branch per task. Only the implementation commit starts with the task id (`P1-01 status as
  metadata`), and its merge is `Merge task/P1-01-…`; `run-all.ps1` reads those two shapes as
  "done". A commit that writes or edits task files, roadmap or follow-ups says `tasks: …`
  and never starts with an id.
- `contract/` is changed only when a task says so, and the change is named in the report.
  A task that changes `contract/` has `npm run e2e` (at the root) in its verify list: the
  harness walks every operation of the served contract, and P5-02's contract change broke an
  e2e test that no verify line of that task ran.
- Until the first real deployment (decided 2026-11-16) there is no backward compatibility:
  no migrations, no code that tolerates earlier entry shapes or old `pending` entries. A
  contract change simply changes the contract.
- Reports and follow-ups are part of the repo; they are not cleaned up.
- No files outside `app/`, `tasks/`, `spec/` and `docs/` in phase 0, except P0-09's
  `.github/workflows/` and its note in `deploy/README.md`.

## Hub (C#) — from phase 4

- .NET 10 LTS (the workstation has SDK 10.0.4xx; `global.json` pins the major), `hub/BCentral.Hub.sln`: `BCentral.Hub` (ASP.NET Core minimal APIs),
  `BCentral.Hub.Core` (store, merge, radio — no ASP.NET reference; of `Microsoft.Extensions.*`
  it may reference `Hosting.Abstractions` and `Logging.Abstractions` only, pinned to the shared
  framework's version), `BCentral.Hub.Tests` (xunit), `BCentral.Hub.FakeCompanion` (a TCP
  companion for tests and demos).
- `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`,
  `dotnet format` clean. Plain linear `async`/`await`; no `Task.WhenAll` fan-outs, no
  `ContinueWith`, no fire-and-forget without a named background service.
- Storage: SQLite via `Microsoft.Data.Sqlite`, hand-written SQL, numbered migration scripts
  in `hub/BCentral.Hub.Core/Migrations/`, WAL mode. No ORM. Entries are rows that are never
  updated or deleted; every table that holds an entry has `device_id, device_seq` unique per
  association.
- Validation: every entry that enters the store — from a client, a peer or the radio — is
  validated against `contract/journal.schema.json` (`JsonSchema.Net`) before the insert.
  The schema file is read from `contract/`, never copied into `hub/`.
- Ids: ULID (`Ulid` package). Time: UTC everywhere, `DateTimeOffset`, the hub's own
  `clockTrust` is `ntp` when `chronyc`/the host reports sync, else `unknown` (never
  `manual`).
- Radio: `System.IO.Ports` for USB, `TcpClient` for a TCP companion; one `CompanionLink`
  abstraction over both, same as the TypeScript one was. Frame parsers are pure functions
  with the byte layouts in comments, tested with the same fixtures as `serial.test.ts`.
- HTTP: minimal APIs, one folder per area (`Sync`, `Radio`, `Auth`, `Events`, `Peers`, `Box`),
  one file per concern, DTOs are the
  contract's shapes (generated or hand-written to match `sync-api.openapi.yaml`, with a test
  that the served OpenAPI document equals the contract file).
- Docker: one multi-arch image (`linux/amd64`, `linux/arm64`), non-root user, data under
  `/data`, config by environment variables documented in `deploy/README.md`.
- Logging: `ILogger`, structured, one line per event; no secrets in logs.
- Security invariants, each with a test that fails the build: `association_id` in every
  statement on a tenant table (a test lists the tables and greps the SQL); the contract's
  ownership rule on ingest; the `__Host-` session cookie; the security headers on every
  response; no secret (password, code, nonce, cookie, signature, key) in any log line;
  constant-time comparison of anything secret; no bearer tokens — peers are devices of
  role `hub`; anything cross-tenant is 404.
- Nothing fuzzy: no retries with guessed backoff that are not in the contract; no "best
  effort" parsing of radio frames — a frame that does not parse is logged and dropped.

## Box (Linux) — from phase 4

- Plain bash + systemd units + config files under `box/`, applied by one idempotent
  `box/provision.sh` on Pi OS Lite 64-bit. No Ansible. `shellcheck` clean.
- Every config file has a syntax check that runs in CI without a Pi (`hostapd -t`,
  `dnsmasq --test`, `nft -c`, `caddy validate`, `docker compose config`).
- Secrets (wifi passphrases, the certificate's DNS token) live in `/data/box.env`, mode 600,
  created by provisioning, never in the repo; passwords are the hub's (hashes in its store),
  the agent never sees one.
- The agent is root and is the trust boundary: every user-supplied value is validated
  against the contract's pattern before it is rendered; every external program is called
  with an argument list, never a shell string; config files are written whole and renamed
  into place; golden tests include hostile inputs that must render nothing.

## Secrets — every phase

- No real credential, ever, anywhere in the tree: not in code, tests, fixtures, examples,
  screenshots, reports or logs. Real values live only where they are used (`/data/box.env`
  on a box, the internet hub's environment file, the administrator's shell for
  `box-add.sh`), and those paths are in `.gitignore` (`*.env`, keys, `.lego/`, `/data/`).
- A fake token or key in a test, fixture or example **contains the words `not-real`**
  (`test-desec-token-not-real-0001`); gitleaks allows exactly that shape and nothing else,
  with no path exceptions, so a value that merely looks random fails the hook. Fake
  passphrases are diceware words (`korrekt-hest-batteri-7`) and come only from the seed data.
- No password hash literal in the tree; hashes are computed where they are used (the e2e stack's
  by `e2e/run.mjs` at start, with the hub's `hash-password`). A diceware fixture password may
  stay in a fixture; its hash may not: `.gitleaks.toml`'s `bcentral-password-hash` rule and
  `FixtureSecretsTests` refuse one, documentation's `pbkdf2-sha256$600000$…` excepted.
- Three layers, all deterministic: `.githooks/pre-commit` (staged changes) and
  `.githooks/pre-push` (every commit leaving the machine, `--no-verify` included) run
  gitleaks with `.gitleaks.toml`; CI runs gitleaks over the whole history and fails the
  build; GitHub secret scanning with push protection is on for the repository.
  `run-all.ps1` sets `core.hooksPath` and refuses to start without `gitleaks` on the PATH
  (`winget install Gitleaks.Gitleaks`); a fresh clone runs
  `git config core.hooksPath .githooks` once (README).
- Screenshots and example data come from the seeded fake data only, never from a real box
  or a real register.
- If a real credential lands anyway: rotate it first, then purge (`git filter-repo`), force
  push, and write it in `docs/decisions.md`. A rewrite is hygiene, not a remedy.
