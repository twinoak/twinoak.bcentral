# P4-11 — Certificates and the internet hub

**Depends on:** P4-09.

## Goal

Every box has a real certificate for its real name without anyone installing anything, the
private key never leaves the box, no server holds DNS credentials, and the internet hub
exists as the peer that pairs boxes and syncs.

> **Domain:** `bcentral.dk`, bought 2026-12-05, apex DNS at Simply.com. Box names are
> `<short>.box.bcentral.dk`; the internet hub is `hub.bcentral.dk`. The subzone
> `box.bcentral.dk` is **delegated by NS records to deSEC** (free, per-record token policies),
> so the Simply.com account key — which is account-wide — is on no machine of this system.
> The domain is still read from `BCENTRAL_DOMAIN` so another association or a fork can run
> its own.

> **A previous attempt exists.** The branch
> `task/P4-11-certificates-and-internet-hub-failed-20261205-2334` holds 30 minutes of work
> from 2026-12-05 (the session ran out of credits): `box/bin/box-cert`, `box-cert-hook`,
> `box-cert-manual`, `box/systemd/box-cert.*`, `deploy/box-add.sh`, `deploy/box-remove.sh`,
> `deploy/bcentral`, `hub/dev/pebble/*`, peer/CLI tests and store changes — 43 files, none
> verified. Read its diff against `main` first (`git diff main...<branch>`), take what is
> right file by file onto your own branch, and verify everything yourself; do not merge the
> branch. Its later commits ("WIP P4-13", "WIP P4-15") are only run-log noise.

## Read first

`docs/security.md` ("On the box", "On the internet hub", the lost-box row),
`docs/architecture-v2.md` ("Certificate"), `contract/sync-api.openapi.yaml` (peers, box,
`certificate` in `/box/config`), `deploy/README.md`, `tasks/phase-4/reports/P4-03.md`,
`P4-09.md`.

## Scope

In:
- **Adding a box — `deploy/box-add.sh <short>`**, run on the **admin workstation** (bash +
  curl + jq), never on a hub. With `DESEC_MANAGE_TOKEN` in the environment it: creates
  `A <short>.box.<domain> → 192.168.4.1` (the box's AP address; harmless publicly, useful for
  a client that ignores the AP's DNS); creates a deSEC token whose default policy denies
  everything and whose one policy allows `perm_write` on `subname=_acme-challenge.<short>`,
  `type=TXT` only; then calls `ssh <hub-host> bcentral box add <short>` for a pairing code
  (P4-01: an invitation of role `hub`, 16 base32 characters, 24 h, single use). It prints
  the box's DNS token and the pairing code once, for the wizard, and writes nothing to a
  file. `deploy/box-remove.sh <short>` reverses it: deletes the token and the records,
  revokes the hub device on the internet hub (`bcentral box revoke <short>`) and revokes the
  certificate if it can (below). `--dry-run` prints every request instead of sending it;
  that is what the test runs.
- **Issuance and renewal on the box**: `lego` (preinstalled by P4-08) with `--dns desec`
  (`DESEC_TOKEN` from `/data/box.env`, written by the agent from the `certificate.token` the
  wizard saved), key type EC256, one ACME account per box under `/data/lego`, lego's own
  propagation check against the authoritative nameservers (never a fixed sleep); a
  `box-cert.service` + daily timer running `lego renew --days 30` with a run hook that copies
  the files to `/data/cert` and reloads Caddy; the first issuance is triggered by the agent
  when the wizard finishes and the uplink is up, retried on every uplink-up until it
  succeeds, with the outcome in `status.json`'s `cert` block (`daysLeft`, `lastRenewalAt`,
  `lastRenewalResult`) and on the portal's cert card ("renew now" runs it again). The
  `manual` provider (`certificate.provider: manual`) runs `lego --dns manual` and shows the
  TXT record to publish on the portal card, for an association without deSEC; `cloudflare`
  is the same code path with lego's provider name (zone-scoped token).
- **The internet hub holds no DNS code and no box key.** Its own certificate is Caddy's
  (HTTP-01 for `hub.<domain>`). `bcentral box add|revoke|list <short>` is the hub's CLI
  (`add` mints the association's hub invitation and prints the code; `revoke` is
  `DELETE /admin/devices/{hubDeviceId}` from the command line).
- **Lost box** (`docs/security.md`): `box-remove.sh` is the procedure; certificate revocation
  is attempted with a fresh ACME account proving DNS-01 control of the name from the admin
  workstation (RFC 8555 §7.6 allows it); if the CA refuses, the remaining exposure is the
  certificate's lifetime and the staff guide's "a box is lost" page says so. The page also
  lists: rotate the staff and wifi passphrases from the remaining box, re-pair the remaining
  boxes.
- **The internet hub deployment**: `deploy/docker-compose.yml` (hub + Caddy for its own
  public TLS, the hub bound to localhost only, the same container hardening as the box's
  compose — `read_only`, `cap_drop: [ALL]`, `no-new-privileges`, non-root, image by digest),
  environment documented, host firewall (`nftables`: 22 key-only, 80, 443; nothing else),
  `unattended-upgrades`, a nightly backup (`bcentral backup` → `age`-encrypted to a public
  key whose private half is not on the host → copied off the host with `rclone` or `scp`,
  retention 30 days) and a tested restore, all in a `deploy/README.md` walkthrough from an
  empty Debian host to a running internet hub; `BCENTRAL_ROLE=internet`.
- **Peer pairing** (P4-01): on the box the wizard's "pairing code" field calls
  `POST /peers/pair {url, code}`; the box enrols its own key pair at the internet hub as a
  device of role `hub`, fetches and stores the hub's published key
  (`/.well-known/bcentral-hub.json`), and the internet hub adds the box's name to its CORS
  allowlist, receives the association's staff and admin password hashes (so the same
  passwords log in on both), and both hubs announce each other in `/auth/me`'s `hubs` — the
  client failover (P4-06) depends on this. No bearer tokens, no shared secret.
- The 60-day rule and what happens when a cert expires are written into the staff guide
  (`app/README.md`) and the drill checklist in `docs/`.
- Tests: the box-side flow end to end against **Pebble** in a compose file
  (`hub/dev/docker-compose.pebble.yml`: Pebble + `pebble-challtestsrv`; lego on the "box"
  side with `--dns exec` and a script that posts the TXT to challtestsrv — the same hook
  shape as a real provider, proving issuance, renewal and the Caddy reload without deSEC);
  `box-add.sh --dry-run` output against a golden file; the hub's `box add` / `box revoke`
  CLI; pairing between two in-process hubs (`WebApplicationFactory` ×2): the box logs in as
  role `hub` without a password, a second use of the code is 410, CORS now admits the box's
  name.

Out: per-association accounts and UI (phase 5); hub-to-hub sync scheduling (P4-12);
DNS-PERSIST-01 (a standing TXT record per name and no DNS token on the box at all — Let's
Encrypt had not shipped it to production as of 2026-11; revisit when it has).

## Acceptance

- Pebble-based test green in CI; `deploy/` brings up an internet hub on a fresh host by
  following its README (reviewer does it once, timed), and the restore walkthrough restores
  a backup into a second container.
- Manual (real box + real domain): the NS delegation of `box.bcentral.dk` to deSEC is in
  place (reviewer); `box-add.sh test` on the workstation; the wizard takes the code and the
  token; the box obtains a Let's Encrypt certificate for `test.box.bcentral.dk` by itself
  (serial and expiry in the report); `https://<name>` is green on a laptop and an iPad on
  the box's wifi with no uplink (DNS answered locally); the status shows days left;
  `/data/lego` on the box holds the key, the internet hub holds nothing but the box's public
  key; `box-remove.sh test` cleans up.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
docker compose -f hub/dev/docker-compose.pebble.yml up --abort-on-container-exit
box/check.sh
shellcheck deploy/*.sh
```

## Left open (decide and report)

- **Why deSEC and not Simply.com in the runtime path**: Simply.com's API key is account-wide
  (every zone and service of the maintainer's account); deSEC tokens can be restricted to
  one TXT record. Delegation is one set of NS records at Simply for `box`. Cloudflare
  (zone-scoped tokens) is the swap if deSEC is unwanted — keep lego's provider name in
  `certificate.provider` so the wizard offers `desec | cloudflare | manual` and the box
  image needs no change.
- lego from the Debian package vs. a pinned static binary from the GitHub release (checksum
  in the image build): pick the one whose `--dns desec` supports token authentication and
  record which, with its version.
