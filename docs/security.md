# Security

Written 2026-12-05, before phase 4 is built. The question it answers: how is one association's
BCentral kept to that association — its staff, its boxes, its data — on a box in a cupboard
and on a hub on the public internet.

Every control in the table below has a test that attacks it from the outside and fails to get
through, or a named reason why not: [docs/threat-model.md](threat-model.md) (P4-17) is the table of
asset, attacker, control and test id.

## What is protected

The journal (who said what, when, where, phone numbers, addresses of residents in trouble),
the register (people and radios), the ability to send on the association's radio, and the
box itself as a device on a network.

## Who gets in, and the control that stops them

| Entry point | Control |
| --- | --- |
| Anyone on the internet → `hub.bcentral.dk` | TLS; login = association + **enrolled device** + staff password; rate limiting and lockout on login; without a session nothing answers but `GET /healthz`, `GET /version`, `GET /openapi.json` (the contract), `GET /.well-known/bcentral-hub.json` (the hub's public identity), `GET /auth/challenge`, `POST /auth/enroll` and `POST /auth/login` — and, on a box in setup mode only, `GET /box/presence`, `GET /box/backups/takeover` and `POST /box/backups/takeover` (404 on every other hub and mode); every other operation is 401 `session_required` (the contract's `security: []` operations, held to this list by `OpenApiTests`); data of each association in its own tenant, every query scoped |
| Someone with the wifi passphrase → the box | WPA2-PSK with a generated passphrase; AP client isolation (clients reach the hub only, not each other); the AP network reaches the uplink's internet, never the uplink's LAN; the hub still requires enrolled device + password |
| A device with the staff password but not enrolled | Refused. Enrollment is **vouching**: any logged-in staff device can show a 6-digit invitation code (minted by the hub on request, valid 5 minutes, single use, at most 5 wrong guesses before it dies; 10 wrong guesses across the association in 15 minutes kill every open invitation and pause new ones) — the newcomer types it in their browser and is enrolled *and logged in* as staff, with the voucher's device recorded in the audit row. The device appears in the portal's device list with a name, the voucher and last-seen, and can be revoked there by an admin. Enrolled devices are synced between the association's hubs, so a device enrolled at the table is also enrolled on the internet hub |
| A lost or stolen device | Revoked in the portal; its sessions die at once (sessions are server-side, keyed by device) |
| A lost or stolen box | The box is a device of role `hub` on the internet hub: revoked there like any device (its sessions die, nothing it signs is accepted from that moment); its DNS token is deleted and its certificate revoked by the admin workstation's `box-remove.sh` (a fresh ACME account proves DNS-01 control of the name, RFC 8555 §7.6; if the CA refuses, the remaining exposure is the certificate's lifetime, at most 90 days, and the staff guide's "a box is lost" page says so); the association's staff password and wifi passphrase are rotated from the portal of the remaining box; the journal on it is readable by whoever has it — this is stated to the association, not hidden |
| Another association on the same internet hub | Tenant id on every row and every session; a request that names another tenant's id answers 404; a test suite that proves tenant A's devices cannot read, write or enumerate tenant B |
| Box ↔ internet hub | No shared secret: each hub has its own key pair and is enrolled on the other as a device of role `hub` with a one-time pairing code; peer calls use the same challenge-response as browsers; the box initiates every connection; TLS against the public CA chain |
| Someone near the box at first boot, or after a reset | Setup mode's wizard and a factory reset are accepted only while the **presence window** is open — a press on the box's button within the last 10 minutes — so the documented setup passphrase alone gets nobody in |
| A hostile value typed into the portal | The box agent runs as root and renders portal values into config files, so every value has a pattern in the contract, is validated by the hub and again by the agent, programs are called with argument lists, and a value that would need escaping is refused — proven by hostile-input golden tests |
| The internet hub itself compromised | It holds no DNS credentials and no private key of any box, only public keys, so it cannot impersonate a box or mint certificates; it does hold the association's journal, register and password hashes, so the response is: rotate both passwords, re-pair the boxes, restore from the off-host backup, tell the association |
| The build and the dependencies | Lockfiles; base images pinned by digest; the hub image on the box referenced by digest (never `latest`); both released images signed with cosign by the release workflow (`docs/release.md`); vulnerability and secret scans in CI; Dependabot. An unattended agent writes the code — a human reviews the lockfile and dependency diffs before anything is deployed, and P4-17 attacks every control from the outside |
| The mesh | Direct messages are end-to-end encrypted by MeshCore between radio keys; anyone can *send* to the staff radio — unknown senders become visible `private` register entries, never silently dropped and never trusted |
| An operator | Every write carries operator and device; auth events (login, failed login, enrollment, revocation, password change) are journal-independent audit rows on the hub, exportable |

## Two passwords, two roles

- **Staff password**: use the system — journal, radio, points. One per association, generated
  (not chosen), shown once, printed on the **kit card** (P5-12: the card that stays in the kit), changeable from the portal (which logs
  everyone out).
- **Admin password**: the portal — box configuration, revocation, password changes, peers,
  factory reset. Held by the people who run the box, not by every operator. Also generated,
  and printed on the **admin card**, which is kept in a sealed envelope and never in the kit.
  Letting a new person in needs no admin: any staff device can vouch with a code. The admin
  password is also how the **first** device comes in — the setup wizard runs on
  `http://192.168.4.1`, where a browser has no key store (`SubtleCrypto` needs a secure
  context), so the wizard enrols nobody; the first browser to open `https://<name>` uses
  "Enrol this device" with the admin password — and the way back in when every enrolled
  device is gone, so the chain can always be restarted from the admin card.

Both passwords work on every hub of the association because their hashes, never the passwords,
travel between the hubs: the box pushes them with `POST /sync/association` (hub role only, the
newest change wins; P5-02 renamed it from `/sync/passwords`, since it also carries
`requireSignatures`, and the answer brings the receiver's version home) when it pairs and in
every sync round, and a changed password logs that role out on the receiving hub too.

Per-person accounts are not needed for a staff of ten at a table; the operator name on each
entry is who typed it, the enrolled device is where. If an association later wants
individual logins, the device model stays and accounts come in front of it (phase 5).

## The association id and the pairing

Each hub mints its own association id at its first start, and a box **takes its internet hub's
id when it is paired** (P5-15; `contract/sync-protocol.md`, "Pairing"), so that nobody copies an
id between machines. An adoption changes which association a box's devices, sessions, audit rows
and password hashes belong to, so who can cause one is narrow, and what it can do is narrower:

- **Who can cause it.** Only `POST /peers/pair` on the box does it, and that call needs an
  **admin session on the box** — or, in setup mode, the wizard's session, which exists only
  **inside the presence window** (a press on the box's button within the last ten minutes) —
  together with a **pairing code minted on the internet hub's host** (`bcentral box add`, root on
  that host; 24 hours, single use, bound to the box's name). The box reads the id from the
  internet hub's identity document over TLS against the public CA chain, at the address the
  admin typed. Someone with an admin session on the box who names a hub of their own can make an
  empty box join it; an admin session already owns everything on that box, and the box holds
  nothing yet.
- **What it can never do.** It cannot touch a box that has a journal: one journal entry, one
  operation or one register entry, counted in the same transaction as the change, and the box
  keeps its id and answers `association_mismatch` with the code unspent — there is no setting and
  no override, so two journals are never merged by a typed code. It cannot change the internet
  hub: that hub checks what it always checked, and nothing a box sends changes its id. It
  cannot log a device in or out: the devices keep their ids, keys and sessions, and the unused
  invitation codes of the old id are deleted.
- **What is left behind.** An audit row `association_adopted` with both ids, under the new id; the
  box remembers the id it left (a session cookie names the id it was made under) and treats it as
  its own former name, nothing more. What a device wrote while the box had its old id and had not
  sent is not offered to the box afterwards; it stays on that device and in its export — which is
  why the portal says to pair before the box is taken into use.

## Device keys, sessions and cookies

A device is a **key pair**, not a token: at enrolment the app generates an ECDSA P-256 pair
with WebCrypto, the private key non-extractable in IndexedDB (usable by the app, never
readable, not even by a script), and sends the public key with the invitation code. The hubs
store the public key only — name, voucher, time, revoked — and sync it across the
association, which is why the same laptop is the same device at the box and at the internet
hub. Login is challenge-response: the hub issues a nonce, the app signs nonce + hub origin +
time, the hub verifies; no secret crosses the network and a leaked hub database holds nothing
that logs in. Not TLS client certificates: those live in the OS certificate store and need
installation and prompts on every device, which this design rules out.

Session cookies (HttpOnly, Secure, SameSite=Strict) per hub origin, bound to the device; a
device's first contact with another hub costs the staff password once; a custom request header
on every state-changing call (CSRF); session lifetime 30 days, sliding; sessions listed and
revocable per device; SSE carries the same cookie. The app serves no third-party script and
runs under a strict CSP.

### The page's Content-Security-Policy

The app holds the device's signing key, so the page it runs in may load and reach nothing but
its own hub — and, for failover, the hubs its hub is paired with. Every response of a hub
carries the header, built in one place (`hub/BCentral.Hub/Http/Middleware.cs`, `SecurityHeaders`):

| Served by | `Content-Security-Policy` |
| --- | --- |
| a hub in operation — a box on `https://<name>.box.bcentral.dk`, the internet hub | `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; connect-src 'self' <the https origin of each paired hub>; manifest-src 'self'; worker-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'` |
| a box in setup mode — the setup portal on `http://192.168.4.1`, plain HTTP | the same header with `connect-src 'self'` alone: a box that is not set up has no peer to name. No HSTS (it would be wrong over HTTP) |

The front does not touch it: `box/caddy/Caddyfile.setup`, `box/caddy/Caddyfile.operational` and
`deploy/Caddyfile` proxy everything to the hub and add or remove no header. The one thing a box
answers without the hub is the captive-portal probes (`box/caddy/captive.caddy`): five fixed
bodies of a few words for the probe hosts of the operating systems, no script, no link, and no
policy — they are not the portal.

There is no `unsafe-inline`, no `unsafe-eval`, no `data:` and no `blob:` in it, for scripts or
for styles, and what that asks of the app is held by tests rather than by the header giving way:
the contract's validators are compiled when the app is built, not in the browser (P5-16); no
component carries a `style` attribute — a class, or a property set through the element's style
object, which the policy allows (`app/src/policy.test.ts`, P5-23); the QR codes on the cards are
an SVG path, not an image.

A page keeps the policy it was loaded with: one loaded before its box was paired is refused the
internet hub by its own browser until it is loaded again, which the app says and — on the
board — does (P5-16, `app/src/lib/hubReload.svelte.ts`; a board still refused after its one
reload says so in a line, P5-23).

What holds it (P5-23): the adversarial hub tests read the header on every route, in operation
and in setup mode (`HeadersAndCookiesTests`); and no context of the end-to-end harness sets the
policy aside — every one records what its browser refuses, and a refusal a step did not name
fails the run with the directive, the blocked address and the source line (`e2e/support.ts`; a
check beside the lint refuses the bypass option by name). Every screen of the app is opened
under the header there, the setup wizard with its takeover step included, and one smoke spec
runs in WebKit — the engine of the iPads' Safari — and in Firefox.

**Signed entries** (P4-16, since 2026-12-06). The same key signs every journal entry the device
creates (the `signature` field in the contract, over the RFC 8785 canonical form of the entry
without it), offline or online alike. The hub verifies on ingest — on a push and on a peer's
page — and refuses an entry whose signature does not verify against the claimed device's key
(`bad_signature`) and an unsigned one (`signature_required`); the check comes before the
question of who pushes, so an entry claiming another device's id is refused whoever offers it.
Entries the hub itself creates (radio facts) are signed by the hub's key, the one it publishes
and syncs as its own device. The export carries the signatures and the devices' keys, so a
journal can be shown afterwards to be the work of those devices and nothing else: `bcentral
verify <export.json>` on any machine with the hub binary, or "Verify journal" on the box status
page for the box's own store. A revoked device's key is kept, so what it signed still verifies;
the verifier counts those entries on their own ("signed by a since-revoked device") beside ok,
failed, unsigned and unknown, in the CLI and on the page, and says "scoped export" when every
incident in the file is a drill, so a partial file is not read as the whole journal. The box
keeps its last report with its time and checks again only when asked. What this does not prove:
who sat at the keyboard (the operator name is typed), or when (the timestamp is the device's
clock, `clockTrust` says how far to trust it).

**A lost key** (P5-10). A device whose key store is lost (a cleared browser) re-enrols under its
old id with a new key only with a code that was **minted for it**: on "Let someone in" the voucher
picks the device under "For this device", and the audit row names both the voucher and the device.
A code minted for nobody lets a new device in and cannot take over an id, whatever id the newcomer
claims (`code_not_for_device`; the app then joins as a new device). The old key stays on the
device row as a previous key with a `validUntil` seven days after the rotation: a browser that
wrote offline before its key moved has a week to push what it wrote, after which a client's push
signed with that key is refused (`key_rotated`, audited), so a stolen key does not write for
ever. Reading is not limited: an export verifies against a previous key for good. The seven days
bind what a browser pushes; what a hub offers its peer was accepted by a hub already and is not
judged again.

**The flag.** Whether unsigned entries are refused is the association's `requireSignatures`, on
by default and synced between the hubs. `bcentral signatures off` on a hub turns it off for an
operator who must take in an old, unsigned journal, `bcentral signatures on` turns it back on;
each is an audit row (`signatures_changed`).

## The hub's log

The hub logs to its console (on the box and on the internet hub: Docker's `json-file`, 3 × 10 MB),
and no log line holds a secret — no password, code, nonce, cookie, signature or key
(`Adversarial.LogTests`). What a line does hold is text the hub did not write: a request's path, the
text of a radio message it drops or holds, a peer's name and reasons, the agent's reasons, an
exception's message. Anybody in radio range can send the box a message, and a journal text may
hold line feeds, so that text must not be able to shape the log.

**One record, one line** (P5-38). The console is written by the hub's own formatter
(`hub/BCentral.Hub/Http/OneLineConsoleFormatter.cs`; no configuration key brings the default one
back): time in UTC, level, category and message on one line —

```
2026-12-20T08:58:39.893Z info BCentral.Hub.Peers.PeerSyncService: association 01JEJ… left for 01JEJ…: this box holds no journal …
```

— and in the message, in scope values, in the category and in an exception's type and message
every control character (U+0000–U+001F, U+007F–U+009F, U+2028, U+2029) is written as a visible
escape (`\n`, `\r`, `\t`, otherwise `\uXXXX`) and a backslash as `\\`, so an escape the hub wrote
can be told from the same characters typed by a sender. An exception's type and message follow
the record's message on the same line (` | Type: message`, an inner one after ` ---> `); its stack
frames are continuation lines that begin with four spaces. So a line that begins with a time is
the start of a record the hub wrote, every other line continues the one above, and nothing from
outside can begin either kind: a line feed in a radio message is the two characters `\n` in the
middle of the record that reports it. The terminal escapes (U+001B) go the same way, so a log
read with `docker logs` on a terminal cannot be made to repaint it.

The escaping is one function (`hub/BCentral.Hub.Core/Log/LogText.cs`) called in one place, the
formatter, for every record of every category, the hub's and ASP.NET's alike. No call site cleans
its own arguments, and a test holds that none starts to
(`ConsoleLogTests.The_formatter_is_the_only_place_in_the_hub_that_calls_LogText`): a rule kept
call by call is a rule the next log line forgets. The tests read the console's output as lines —
a record with CR, LF, an ANSI escape, U+2028 and a backslash in an argument; a request whose path
holds `%0A` and text shaped like a record, answered `503 store_unavailable`; a radio message from an
unknown sender with a line feed in its text; an exception whose message holds one
(`hub/BCentral.Hub.Tests/Http/ConsoleLogTests.cs`, `LogTextTests.cs`). The fake companion, a
development tool, writes its own console lines through the same function.

What this does not do: the journal, the audit rows and the API carry text as it was written (a
journal text keeps its line feeds; they are data there, shown by the app as text); and the
agent's log on the box (journald) is the agent's own and is not written by this formatter.

## On the box

`/data/box.env` holds the secrets (wifi passphrases, the certificate's DNS token), mode 600,
root only; the hub container runs read-only, without capabilities, as a non-root user with
`/data/hub` as its only writable mount and `/dev/meshcore` as its only device; SSH off by
default (a portal toggle; key-only, on the AP and Ethernet interfaces only, never an uplink).
What answers on the AP network is exactly what the input chain of `box/nftables/bcentral.nft`
accepts on `wlan-ap`: the portal and the hub behind it through **Caddy** (TCP 80 and 443),
**DNS** and **DHCP** from **dnsmasq** (UDP and TCP 53, UDP 67), and **NTP** from **chrony** (UDP
123 — the box is the table's time server); besides those the kernel answers ping (rate-limited)
and SSH answers only while the portal has turned it on. The hub's own port is published on the
box's loopback only (`127.0.0.1:8080`), so it is not reachable from the AP network. `nftables` drops everything else inbound on `wlan-ap`, drops everything inbound on an uplink but established
traffic, limits the box's own outbound to DNS, NTP and HTTPS (plain HTTP for the package
mirrors only while an admin's `box-apt` runs, P5-05; the rule lives and dies with a transient
systemd unit, so a killed `box-apt` closes the port too, P5-18), and never forwards between the
AP network and the uplink's private ranges. The Pi's built-in wifi (P5-32) is the AP only when
no adapter is in the AP port, under the name `wlan-ap` and so under the same rules; otherwise it
is soft-blocked by rfkill and down. It is never an uplink: NetworkManager leaves it unmanaged,
no profile names it, the firewall's `uplink` set never holds it, and Bluetooth stays off. The certificate's private key is generated on the
box and never leaves it (`lego` on the box, DNS-01 with a token that can write exactly one
TXT record). The hub image is the one baked into the box image, referenced by digest. Setup mode and
factory reset require the presence button.

**The display (P5-13).** The e-paper panel in the lid shows **nothing that is not on the kit
card**: the box's name and address, the staff wifi's name, mains or battery, whether the uplink
is up, the certificate's days when they run low. The staff wifi's passphrase is never spelled
out; it is shown **only as a QR code, only for 60 seconds after a press of the box's button** —
to whoever stands at the box with a finger on it, which is who the kit card is for — and an
admin can switch the code off (`display.showWifiQr`). The display **never shows a vouching code,
an enrolment code, a password or the setup passphrase**: those go from one person to another,
and a screen on a table is not a person. The display service reads the agent's status and the
applied configuration and nothing else — the hub's database and its codes are out of its reach
by construction — and `box/check.sh` holds that
its source names none of those codes. The picture stays on the glass with the power off, which
is why the rule is about what may be drawn at all, not about when it is cleared.

**Updates (P5-11).** A box updates itself from a release on GitHub, and accepts one thing only:
an update bundle with a valid keyless signature (cosign, Sigstore) made by **this repository's
release workflow on that tag**. The agent runs a cosign binary that is in the image (pinned by
version and SHA-256 at image build) with the identity
`https://github.com/<repository>/.github/workflows/release.yml@refs/tags/<tag>` and the issuer
`https://token.actions.githubusercontent.com`; the workflow's file name and the issuer are
constants in the agent, the repository is `box.json`'s `updates.repository` (an admin's
setting on the box, default this repository), and the tag is the one the admin picked — so a
valid signature on another tag's bundle, on another workflow's output or from a fork is refused,
as is a bundle with a changed byte or without its signature. The signature bundle carries the
transparency log's inclusion proof, which cosign checks against Sigstore's trust root. Nothing
that decides is read from the network: the release list only says what is on offer, and the
download addresses are followed only to GitHub's own hosts over HTTPS. After the signature come
the manifest's SHA-256 of each part, the write to the slot the box is not running from, and a
read-back of what was written. No private key exists anywhere; there is nothing to steal from
the box or the maintainer's machine that signs an update.

What this does not stop: **whoever can push a `v*` tag to the repository can publish an
update**, because the release workflow signs whatever the tag holds. The controls are GitHub's:
the maintainer's account (two-factor), and a tag protection rule for `v*` so only the
maintainer creates such a tag — the reviewer's step, in `docs/release.md`. A box also never
installs unasked: an admin picks the release in the portal, and types a sentence first while an
operation is open. A new version runs on trial and is kept only when the hub, the agent and
(when one is plugged in) the radio have come up; `/data` is not written by an update, the
store is backed up right before the reboot, and a hub refuses a store newer than it knows
without changing it.

**Backups to a USB stick (P5-12).** The box keeps copies of its data on a stick in its black
USB port: the store, the signed journal export, and everything else a spare box needs to take
over — `box.json`, `box.env` (the wifi passphrases, the DNS token), the certificate with its
private key, the lego account, the SSH keys; the hub's signing key is in the store. That is
every secret the box has, so every file but the manifest is encrypted with `age` to the
association's **backup key**. The key pair is made in the admin's browser (the setup wizard, or
Settings → Box → Backups); the box gets the public half and can write copies it cannot read;
the private half is shown once and printed on the **admin card**, as text and as a QR code. The
admin card is kept in a sealed envelope by the people who run the box and never in the kit: the
kit holds the stick, and the card opens it. The **kit card** carries nothing that reaches the
portal or a backup. The box writes only to a stick an admin told it to use, mounts it
`nodev,nosuid,noexec` for the length of one run, and reads every copy back before marking it
done.

A **takeover** — a spare box becoming the association's box from a copy — is offered only in
setup mode and only with the presence button: it replaces the journal, so it is a reset, not a
menu item. The proof is presence plus the backup key. The agent checks everything before it
writes anything (every hash, every decryption, the store's integrity, the hub's own word that
it can open the store) and restores only the paths on its list. The spare then **rotates the
hub's identity**: a new `hubId` and key, the old one revoked on the spare at once and on the
internet hub at the first round, proved once with the old key (`contract/sync-protocol.md`,
"Succession"). The dead box cannot come back as itself where the internet hub is concerned; at
the table it would still be a second box with the same wifi and certificate until it is
factory-reset, which the kit card says.

**What a power cut during a takeover leaves (P5-19).** The copy is decrypted, checked and
rotated in a staging directory on the box's own disk, `/data/.takeover-<stamp>/` (mode 0700,
root), and switched into place by a list of renames noted in a marker, `/data/.takeover.json`,
that `box-data` finishes at boot before any other unit reads `/data`. A cut before the marker
leaves the box as it was, with the staging deleted at the agent's next start; a cut after it
leaves the restored box. Neither leaves a box that is half one and half the other, and neither
leaves plaintext anywhere new: the staging and the old content, `/data/.before-takeover-<stamp>/`
(also 0700), are on the same disk as `/data` itself, hold nothing `/data` did not or will not
hold, are in no backup (the copy's list names what it takes), and are deleted
after the restored box's first healthy start. The marker is read as data, not trusted: it may
name only the paths the switch itself moves, inside `/data`, and anything else in it is
refused with `/data` left alone — whoever can write that file is root on the box already.
The backup key is in none of these: the agent holds it in memory for the checks and forgets
it.

**A stick in a blue port is refused (P5-19).** A stick that runs at SuperSpeed (sysfs `speed`
5000 or more) is not mounted, not adopted, not written to and not taken over from; the status
says `refused: superspeed` and the portal says to move it to a black port. The reason is
availability, not secrecy: USB 3 signalling raises the noise floor at 2.4 GHz where the box's
fallback wifi and its neighbours live, and a backup must not cost the radio.

**The old box at the table (P5-19).** For 14 days after a takeover the spare scans on its
uplink adapter every five minutes for an access point with its own network name and another
address, and warns when it sees one. This is a convenience against a mistake — the dead box
switched on again — and no defence: an access point with the same name is anyone's to put up,
so the warning is a reason to look, and it revokes and blocks nothing.

The setup wifi is plain HTTP behind a passphrase that is printed and documented, so the backup
key does not cross it in the clear: the browser encrypts it with `age` (typage, which needs no
`SubtleCrypto`) to a one-time recipient the agent mints for that takeover; the agent decrypts
it, uses it and forgets both, and the hub in between sees and logs ciphertext only. **The
remaining risk**: an *active* attacker on the setup wifi during the minutes of a takeover, who
also holds the box (the button), can show the browser a recipient of their own and read the
key. Whoever is in that position has the stick too. If a takeover happened where that is
thinkable, make a new backup key afterwards and print the admin card again.

## On the internet hub

Caddy with automatic TLS (HTTP-01 for its own name) and HSTS; the hub behind it publishes no
port at all, not even on loopback — Caddy's 80 and 443 (443 also over UDP, for HTTP/3) are the
only ports `deploy/docker-compose.yml` publishes, Caddy reaches the hub on the compose network, and the CLI goes through
`docker compose exec` (P4-11) — in the same hardened container as on the box; `fail2ban`-style lockout implemented in
the hub itself (per device, per IP, per association); host firewall with 80, 443 and key-only
SSH; unattended security updates; nightly backups encrypted with `age` to a key that is not
on the host, copied off the host, with a documented restore. It holds **no DNS credentials and
no box's private key**: the zone for boxes (`box.bcentral.dk`, delegated to deSEC) is managed
from the admin workstation with a management token that never touches a server, and each
box gets a token restricted to its own `_acme-challenge` TXT record. The Simply.com account
key (account-wide) is on no machine of this system.

## Personal data

The register and the journal are personal data about the association's residents (names,
phone numbers, addresses, what happened to whom), processed by the association for its
preparedness work. The design keeps it to what the work needs: the register holds a label, a
phone number and a radio key, nothing more; a contact can be corrected or emptied by a
register update (`updatedAt`, last wins) while the journal lines that mention it keep only
the id; operations are closed, not deleted, and the retention of closed operations and of the
audit rows is the association's written rule, not a default in the code. An export contains
all of it, signed but not encrypted — it is handled like the paper journal it replaces, and
the staff guide says so; the internet hub's backups are encrypted, and so are the box's
copies on its USB stick (P5-12, "On the box"): a lost stick holds nothing readable but the
manifests — the box's name, the times of the copies and how many entries each holds.

## The laptop taken home

Enrolled at the table, synced to the internet hub in the next peer round, recognised there
by its public key, asked for the staff password once, journaling within a minute of
reaching the internet. If the box never had an uplink since that enrolment, the internet
hub does not know the device: a colleague already on the internet hub reads an invitation
code over the phone, or the admin bootstrap is used. Radio actions are not possible from
home (the radio is on the box) until relaying exists (phase 5).

## The repository

The repository is public and holds no credential: [SECURITY.md](../SECURITY.md) states it, and
three layers keep it so, each enough alone (P4-20). The hooks — `.githooks/pre-commit` over the
staged changes, `.githooks/pre-push` over every commit leaving the machine — run gitleaks with
`.gitleaks.toml`, whose one allowance is a value that says `not-real`; CI runs the same binary,
pinned by version and digest and checked against the release's checksums, over the whole history,
and tests the hooks on every push by committing and pushing a token-shaped value against them
(`.github/scripts/test-hooks.sh`); GitHub's secret scanning with push protection is on for the
repository, with Dependabot alerts, the dependency graph they need (P5-22), private
vulnerability reporting and code scanning's default setup (P5-38, below), which
`deploy/check-repo-settings.sh` reads back with `gh api`. A fourth check is a test, not a scanner:
`FixtureSecretsTests` reads every value assigned to a `token`, `apiKey`, `secret`, `*_TOKEN` or
`*_KEY` in the fixture and example folders and fails on one that does not say `not-real`, and
fails on a password hash literal (`pbkdf2-sha256$600000$…`) anywhere in the tree but the
documentation (P4-21): a hash is a credential-shaped string whatever it hashes, so the e2e stack
computes its hashes from its fixture passwords when it starts, and `.gitleaks.toml`'s
`bcentral-password-hash` rule refuses the next one at the commit. The supply chain of the build is
pinned the same way: every GitHub action by commit, every base image by digest, with Dependabot
proposing the moves.

### Code scanning

GitHub's code scanning runs CodeQL in its default setup over the repository (a repository
setting, not a workflow of ours; `deploy/check-repo-settings.sh` says whether it is configured and
prints the languages it covers — the hub's C#, the app's TypeScript and the agent's Python are
where the alerts below were). An alert is either fixed, so that
it closes by itself, or dismissed on GitHub by the maintainer — and a dismissed alert is a
decision, so each one is written down here with its reason. Read on 2026-12-20 at `c1cf5b3`,
18 alerts were open (P5-38):

| Alert | Rule | Where | What was done |
| --- | --- | --- | --- |
| 19 | Log entries created from user input | `hub/BCentral.Hub/Http/Middleware.cs`, the `503 store_unavailable` line | **Fixed, for every log line**: "The hub's log" above. The call still passes the request's path as it is, on purpose; if CodeQL goes on listing it (it reads the call, not the formatter), it is dismissed as *won't fix* with `ConsoleLogTests.A_path_with_a_line_feed_and_a_record_s_shape_answered_503_adds_exactly_one_record` as the reason |
| 8 | Log entries created from user input | `hub/BCentral.Hub.FakeCompanion/ControlPort.cs`, the control line | **Fixed** the same way: the tool's console logger escapes through `LogText`. If still listed: *won't fix*, with `ConsoleLogTests.The_fake_companion_s_control_line_is_logged_as_one_line_with_its_control_characters_escaped`; the tool is for development and the e2e harness and is in no image a box or a server runs |
| 20 | Clear text storage of sensitive information | `hub/BCentral.Hub/Box/BoxRoutes.cs`, "box configuration applied" | **Dismissed, false positive.** The line logs each apply item's name and its result word (`applied`, `unchanged`, `failed`); the variable CodeQL follows is named `passwords` and holds the result word of the item of that name. `BoxTests.The_apply_s_log_line_holds_item_names_and_result_words_and_no_reason` pins what the line holds: no reason text and no password or token of the configuration |
| 9 | Cookie 'Secure' attribute is not set to true | `hub/BCentral.Hub/Auth/Session.cs`, `CreateSetup` | **Dismissed, by design.** The setup session's cookie on `http://192.168.4.1`: a box in setup mode has no certificate yet, and a `Secure` cookie would never come back over plain HTTP. It is `HttpOnly` and `SameSite=Strict`, lives in memory for the setup session's lifetime, needs the press on the box's button, and dies with the switch to operation; the device session's cookie is `__Host-`, `Secure` ("Device keys, sessions and cookies") |
| 7 | Clear-text storage of sensitive information | `box/agent/test_box_agent.py`, the golden writer | **Dismissed, used in tests.** Under `UPDATE_GOLDENS=1` the agent's tests write their golden files: what the agent rendered from the tests' fixture configuration, written into the tree by a developer. The values in it are fixtures, never a real credential ("The repository" above) |
| 1–6, 11, 12, 14–18 | Incomplete multi-character sanitization; Bad HTML filtering regexp | `app/src/{policy,board,screens,shell,portal,print}.test.ts` | **Fixed by removing the pattern.** These were not sanitizers: tests that read the repository's own `.svelte` files and cut `<script>`, `<style>` and comments out with a regular expression before asserting on the markup; nothing they produce is rendered. One reader replaces the copies (`app/src/test-support/svelteSource.ts`): it finds the blocks by scanning for the tags' positions and throws on a block or a comment that is not closed |

New alerts are read the same way: against the code, then fixed or written into this table before
they are dismissed.

## What this does not do

It does not protect against a trusted operator misusing their access, against a device that
is unlocked and unattended, or against someone reading the journal of a box they physically
hold. Those are procedures (the kit stays with the staff; a lost box is reported), and the
staff guide says so in plain words.
