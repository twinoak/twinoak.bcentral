# deploy

How BCentral is published: the hub as a container (phase 4, P4-03) on the **internet hub** — a
small Debian host, walked through below from empty to running with backups (P4-11) — which serves
the staff app itself (the GitHub Pages copy of phases 0–3 is retired, P4-20). The box's image,
which carries the same hub container, is `box/` (P4-08); adding a box to the association is
`box-add.sh` here (P4-11).

## The hub image

One multi-arch image (`linux/amd64` for the internet hub, `linux/arm64` for the box), built by
`hub/Dockerfile` from the repository root in three stages: `node` builds `app/` at base `/`,
the .NET SDK publishes the hub, and `mcr.microsoft.com/dotnet/aspnet:10.0` runs it as a non-root
user with the Vite build in `/app`, the contract in `/contract` and the store under the `/data`
volume. Base images are pinned by digest, with the tag in a comment; Dependabot proposes moves.

```
docker build -t bcentral-hub:dev -f hub/Dockerfile .                       # amd64, local
docker buildx build --platform linux/amd64,linux/arm64 -f hub/Dockerfile .   # both
```

`.github/workflows/hub.yml` builds and tests the hub on every push, runs the box's certificate
flow against Pebble (`hub/dev/docker-compose.pebble.yml`), runs
`dotnet list package --vulnerable --include-transitive` (fails on High or Critical);
`.github/workflows/secrets.yml` runs the `gitleaks` binary over the whole history on every push
(P5-22). On a `v*` tag `.github/workflows/release.yml` runs all of that and then pushes the multi-arch image to `ghcr.io/twinoak/bcentral-hub` with the version and
`sha` tags (and `major.minor` when it is not a pre-release; there is no `latest`), signs it and
builds the box image around it: `docs/release.md`. A deployment references the image **by digest**
(docs/security.md); the line for `.env` is in the GitHub release's notes and in `env.example`.

### Verifying the signature

The image is signed with [cosign](https://docs.sigstore.dev), keyless: there is no key to keep, the
certificate says which workflow on which tag made the signature, and it is in Sigstore's public log.
Check it before a digest goes into `.env`, wherever Docker runs (with cosign 3 installed, `cosign`
instead of the `docker run …`; Debian 13's own package is cosign 2, which is not tested here):

```
TAG=v1.0.0-rc.1
DIGEST=sha256:…                              # from the release's notes
docker run --rm ghcr.io/sigstore/cosign/cosign:v3.1.5@sha256:191099139868a6cd02abae63f2919e0915dcaa7bcc22bda6fbd11fd0dd5599e7 verify \
  --certificate-identity "https://github.com/twinoak/twinoak.bcentral/.github/workflows/release.yml@refs/tags/$TAG" \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  "ghcr.io/twinoak/bcentral-hub@$DIGEST"
```

It prints the checks it made and exits 0; anything else means the image is not the release's, and it
is not run.

## Running a hub

The container's entry point is `dotnet bcentral.dll`; without arguments it serves on port 8080.
The CLI commands work on the store directly:

| Command | What |
| --- | --- |
| `hash-password` | reads a password from stdin and prints the `pbkdf2-sha256$600000$…` hash for the environment |
| `box add <short>` | prints a one-time hub pairing code (16 base32 characters, 24 hours) for the box named `<short>`; run on the internet hub (`box-add.sh` calls it) |
| `box revoke <short>` | revokes the lost box's hub device (its sessions die, nothing it signs is accepted) and forgets it as a peer; run on the internet hub (`box-remove.sh` calls it) |
| `box list` | the paired boxes with their state and last-seen, the pending pairing codes, the revoked boxes |
| `identity` | prints this hub's `hubId` (its `deviceId`, minted on first start) |
| `backup` | a consistent copy of the store under `/data/backups/` (hub/README.md: restore) |

A first run by hand, the acceptance of P4-03:

```
STAFF=$(echo 'stab-kaffe-lygte-9-nord' | docker run --rm -i bcentral-hub:dev hash-password)
ADMIN=$(echo 'admin-regn-kort-4-vest' | docker run --rm -i bcentral-hub:dev hash-password)
docker run -d --name bcentral -p 8080:8080 -v bcentral-data:/data \
  -e BCENTRAL_PUBLIC_URL=http://localhost:8080 \
  -e BCENTRAL_STAFF_PASSWORD_HASH="$STAFF" -e BCENTRAL_ADMIN_PASSWORD_HASH="$ADMIN" \
  bcentral-hub:dev
curl http://localhost:8080/healthz          # {"ok":true}
open http://localhost:8080/                 # the app
docker exec bcentral dotnet bcentral.dll box add gvf   # a pairing code for the box "gvf"
```

The first device enrols with the admin password (`POST /auth/enroll {adminPassword, deviceName,
publicKey}`) and is an admin; it mints invitation codes for the staff devices
(`contract/sync-protocol.md`, "Authorization").

### Every environment variable

| Variable | Default | What |
| --- | --- | --- |
| `BCENTRAL_ROLE` | `internet` | `box` or `internet` (the contract's `hubRole`); the radio and the box routes belong to a box. `docker-compose.yml` sets `internet` |
| `BCENTRAL_MODE` | `operational` | `setup` on a box before its certificate exists (plain HTTP on `192.168.4.1`, the portal routes only, the `bcentral_setup` cookie); a box only |
| `BCENTRAL_NAME` | `hub` / `box` | the hub's name in `/.well-known/bcentral-hub.json` and `/auth/me`; a box's short name |
| `BCENTRAL_DOMAIN` | `bcentral.dk` | the domain under which boxes are `<short>.box.<domain>` and the internet hub `hub.<domain>` |
| `BCENTRAL_PUBLIC_URL` | `https://hub.<domain>` / `https://<name>.box.<domain>` | the hub's origin as the browser sees it: devices sign it at login, it is the first entry of `/auth/me`'s `hubs`, and a box pairing with this hub must use exactly this url. Set it to what you actually serve on (`http://localhost:8080` for a local run) |
| `BCENTRAL_DATA` | `/data` in the image | the data directory: `bcentral.sqlite`, `backups/`, and on a box the files shared with the agent (`box.json`, `status.json`, the apply and reboot flags; hub/README.md) |
| `BCENTRAL_APPLY_TIMEOUT_SECONDS` | `30` | how long `POST /box/apply` waits for the box agent's result before 504 `agent_timeout` (the contract says 30 s; the tests shorten it) |
| `BCENTRAL_INVITATION_LIFETIME_SECONDS` | `300` | how long a staff invitation code lives; the contract's five minutes can be **shortened** here (1–300), never lengthened — the e2e harness sets 20 on a hub of its own to prove a code dies when its time is up (P4-17). Leave it unset on a real hub |
| `BCENTRAL_EVENT_RING` | `10000` | how many events the ring behind `GET /events` keeps; the contract's 10 000 can be **shortened** here (1–10000), never lengthened — a test knob (P5-04): the hub's tests set 5 to see the `reset` message of a stream that resumes from before the ring. Leave it unset on a real hub |
| `BCENTRAL_CONTRACT` | `/contract` in the image | where `journal.schema.json` and `sync-api.openapi.yaml` are read from; never copied into the hub |
| `BCENTRAL_APP` | `/app` in the image | the Vite build to serve; the checkout's `app/dist` when running from source |
| `BCENTRAL_STAFF_PASSWORD_HASH` | — | the staff password's hash, **first-start bootstrap only**: after the first start the hashes live in the store, `POST /admin/password` changes them without a restart, and a box that pairs pushes the association's hashes (P4-11), so the passwords set in the wizard log in here too |
| `BCENTRAL_ADMIN_PASSWORD_HASH` | — | the admin password's hash, likewise |
| `BCENTRAL_SETUP_PASSWORD_HASH` | — | the admin card's setup password, checked by the setup-mode login on a box |
| `BCENTRAL_ASSOCIATION_ID` | minted on first start | the association (tenant) this hub serves; a ULID. It is the way to **choose an id before a hub's first start**, on either role, and it decides nothing after that: the id is in the store from then on. Nobody needs to set it — a box takes its internet hub's id when it is paired (P5-15, below) — and a hub whose store holds another id than the variable names refuses to start, except a box that was started with an id and has since taken its internet hub's |
| `BCENTRAL_TRUSTED_PROXIES` | none | comma-separated addresses or networks whose `X-Forwarded-For` / `X-Forwarded-Proto` are believed (Caddy on the compose network in `docker-compose.yml`: `172.31.0.0/24`); without it the connection's own address is the client's |
| `BCENTRAL_IMAGE_VERSION` | — | the box image's version, shown in `GET /version` (P4-08 sets it) |
| `BCENTRAL_RADIO` | `none` | the companion radio: `serial:/dev/ttyACM0` on the box, `tcp:<host>:<port>` for the fake companion, `none` on the internet hub; with `none` the radio routes answer 503 `no_radio_here` |
| `BCENTRAL_RADIO_BLIND_MINUTES` | `15` | connected but nothing heard from the companion for this long is `blind` |
| `BCENTRAL_RADIO_ATTEMPTS` | `3` | transmissions of one message (same timestamp) before it is given up, 1–10 |
| `BCENTRAL_RADIO_GAP_SECONDS` | `10` | the send queue's gap between two transmissions; decimals allowed |
| `BCENTRAL_RADIO_ACK_MIN_SECONDS` | `5` | the least receipt window after `RESP_CODE_SENT` (the companion's estimate plus 2 s, clamped between min and max) |
| `BCENTRAL_RADIO_ACK_MAX_SECONDS` | `20` | the longest receipt window |
| `BCENTRAL_RADIO_CONTACT_POLICY` | `assigned-first` | which register radios the hub loads into a companion table smaller than the register: `assigned-first` (assigned to open points, then recently heard, then register order) or `sync-all` (register order) |
| `BCENTRAL_CHECK_RESPONSES` | — | `1` makes the hub validate every JSON response against the contract and answer 500 `contract_violation` on a mismatch; the tests run with it, a deployment does not |
| `ASPNETCORE_HTTP_PORTS` | `8080` | the listening port (the aspnet image's) |

There is no peer token and no bearer token anywhere: peers are devices of role `hub`, paired with
a one-time code (`contract/sync-protocol.md`). Nothing in the environment is read after the first
start except the role, mode, names, paths, proxies and the radio settings.

The box syncs with this hub by itself (P4-12, `hub/README.md` "Peer sync"): a round every 60 s
while the box's agent reports the uplink up, at once when it comes up, never while it is down;
the internet hub initiates nothing.

**The association id travels with the pairing (P5-15).** Each hub mints its own id at its first
start, so a fresh box and this hub begin as two associations, and nobody copies an id from one
machine to the other: when the box is paired (`bcentral box add <short>` here, the code typed in
the box's wizard or under Settings → Box), the box reads this hub's id from
`/.well-known/bcentral-hub.json` and **takes it as its own** — if, and only if, the box holds no
journal entry, no operation and no register entry. A box that has been used keeps its id and
refuses the pairing (409 `association_mismatch`, both ids shown in the portal, the code not
spent); that is why the portal says to pair before the box is taken into use. This hub's id never
changes, and nothing a box sends can change it. Both hubs then print the same id:

    sudo docker compose logs hub | grep 'for association'

`BCENTRAL_ASSOCIATION_ID` in `hub.env` is for the one case the pairing does not cover: an
internet hub that is to serve the id of a box that already has a journal. It has to be set
before this hub's **first** start — `docs/manual-acceptance.md`, section 4, has the procedure,
which deletes this hub's store.

The internet hub's own `clockTrust` (`GET /auth/me`, and what the hub itself writes) follows its
host's NTP state (P5-04, no variable): the hub reads the kernel's clock status — the fact
`timedatectl show -p NTPSynchronized` prints on the host — and says `ntp` while the host's clock
is synchronised, `unknown` otherwise. Keep the host's time service (systemd-timesyncd or chrony)
running; the hub's log says `host clock: synchronised` or `not synchronised` when it changes.

A box runs with the companion on USB: `-e BCENTRAL_RADIO=serial:/dev/ttyACM0 --device
/dev/ttyACM0` (the compose file for the box is `box/compose/`). Without a radio, the fake
companion (`hub/README.md`) stands in: `BCENTRAL_RADIO=tcp:host.docker.internal:5000` from a
container, `tcp:127.0.0.1:5000` from source.

## The internet hub, from an empty host (P4-11)

What the internet hub is (docs/security.md, "On the internet hub"): Caddy with automatic TLS
for its own name, the hub behind it on the compose network only, the host firewall open on
22, 80 and 443, unattended security updates, nightly backups encrypted to a key that is not on
the host and copied off it, and **no DNS credential and no box's private key anywhere on it**.
The files here are the whole deployment: `docker-compose.yml`, `Caddyfile`, `env.example`,
`hub.env.example`, `nftables.conf`, `apt/`, `backup.sh`, `restore.sh`,
`bcentral-backup.service` and `.timer`, `bcentral` (the CLI wrapper). The reviewer does this once
on a fresh host and times it; nothing below needs more than the shell.

### 1. The host and its name

A Debian 13 (trixie) host with a public IPv4 address (a small VPS is plenty: the hub is one
process and a SQLite file), and at the registrar (Simply.com for `bcentral.dk`) an `A` record
`hub.<domain>` → that address. The `box.<domain>` subzone is **not** here: it is delegated to
deSEC ("Adding a box", below), so the registrar's account key — which is account-wide — is used
once, by hand, for these two records, and is on no machine of this system.

### 2. SSH, key-only

As root on the fresh host (a minimal Debian 13 may lack every package on the first line):

```
apt-get update && apt-get install -y sudo git curl gnupg ca-certificates
adduser --disabled-password --comment "" admin
install -d -m 700 -o admin -g admin /home/admin/.ssh
echo 'ssh-ed25519 AAAA… admin@workstation' > /home/admin/.ssh/authorized_keys
chown admin:admin /home/admin/.ssh/authorized_keys && chmod 600 /home/admin/.ssh/authorized_keys
printf 'PasswordAuthentication no\nPermitRootLogin no\nKbdInteractiveAuthentication no\n' > /etc/ssh/sshd_config.d/bcentral.conf
sshd -t && systemctl reload ssh
echo 'admin ALL=(root) NOPASSWD: ALL' > /etc/sudoers.d/admin && chmod 440 /etc/sudoers.d/admin
```

Log in as `admin` with the key before closing the root session. Everything below runs as
`admin` with `sudo`.

### 3. Firewall and updates

```
git clone https://github.com/twinoak/twinoak.bcentral.git ~/bcentral   # or copy deploy/ over
cd ~/bcentral/deploy
sudo apt-get install -y nftables unattended-upgrades
sudo install -m 755 nftables.conf /etc/nftables.conf
sudo systemctl enable --now nftables && sudo nft list table inet bcentral_host
sudo install -m 644 apt/20auto-upgrades apt/50unattended-upgrades /etc/apt/apt.conf.d/
sudo unattended-upgrade --dry-run --debug 2>&1 | tail -3
```

`nftables.conf` opens 22 (rate-limited), 80 and 443 (TCP, and UDP 443 for HTTP/3) and drops the
rest; it never flushes the whole ruleset, so Docker's own tables stay. `50unattended-upgrades`
takes Debian's security updates nightly and reboots at 04:30 when a kernel asks; Docker's packages
are left to a human (an upgrade restarts the containers — do it after a backup).

### 4. Docker

Docker Engine and the compose plugin from Docker's repository, the way `box/provision.sh` does
it, with the key's fingerprint checked:

```
sudo install -d -m 755 /etc/apt/keyrings
sudo curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc
gpg --show-keys --with-colons /etc/apt/keyrings/docker.asc | grep '^fpr' | grep 9DC858229FC7DD38854AE2D88D81803C0EBFCD88
echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/debian trixie stable" | sudo tee /etc/apt/sources.list.d/docker.list
sudo apt-get update && sudo apt-get install -y docker-ce docker-ce-cli containerd.io docker-compose-plugin
```

### 5. The hub

```
sudo install -d -m 750 -o admin -g admin /opt/bcentral
cp docker-compose.yml Caddyfile /opt/bcentral/
cp env.example /opt/bcentral/.env && cp hub.env.example /opt/bcentral/hub.env && chmod 600 /opt/bcentral/hub.env
cd /opt/bcentral
$EDITOR .env        # BCENTRAL_HOST=hub.<domain>; BCENTRAL_HUB_IMAGE=ghcr.io/twinoak/bcentral-hub@sha256:<digest of the release, verified as above>
sudo docker compose pull
echo 'stab-kaffe-lygte-9-nord' | sudo docker compose run --rm --no-deps -T hub hash-password    # → hub.env BCENTRAL_STAFF_PASSWORD_HASH
echo 'admin-regn-kort-4-vest'  | sudo docker compose run --rm --no-deps -T hub hash-password    # → hub.env BCENTRAL_ADMIN_PASSWORD_HASH
$EDITOR hub.env     # the two hashes, BCENTRAL_PUBLIC_URL=https://hub.<domain>, BCENTRAL_DOMAIN
sudo docker compose up -d
curl -fsS https://hub.<domain>/healthz           # {"ok":true} once Caddy has its certificate (a minute)
curl -fsS https://hub.<domain>/.well-known/bcentral-hub.json
sudo docker compose exec hub dotnet bcentral.dll identity
```

The compose file publishes nothing but Caddy's 80 and 443; the hub has no port on the host, not
even on loopback — the CLI goes through `docker compose exec`. Both containers run with a
read-only root, `cap_drop: [ALL]` (Caddy keeps `NET_BIND_SERVICE`), `no-new-privileges`, the hub
as the image's user 10001, and both images by digest. `box/check.sh` renders the file with the
example variables and asserts every one of those lines.

The CLI wrapper, for `box-add.sh` and `box-remove.sh` over ssh:

```
sudo install -m 755 ~/bcentral/deploy/bcentral /usr/local/bin/bcentral
echo 'admin ALL=(root) NOPASSWD: /usr/local/bin/bcentral box add *, /usr/local/bin/bcentral box revoke *, /usr/local/bin/bcentral box list' | sudo tee /etc/sudoers.d/bcentral-cli
sudo chmod 440 /etc/sudoers.d/bcentral-cli
sudo bcentral box list                          # "no box is paired with this hub"
```

(If step 2 gave `admin` unrestricted sudo, this line is what to narrow it to once the host is set
up.)

The first device enrols on `https://hub.<domain>` with the admin password ("Enrol this device")
and lets the others in with codes; the box's pairing (below) brings the association's passwords
over, so after the first box has paired the hashes in `hub.env` are history.

Signed entries are required from the first start. To take in an old journal whose entries carry
no signatures, `sudo bcentral signatures off` lets them in and `sudo bcentral signatures on`
refuses them again; the flag reaches the boxes with their next sync round and each change is a
row in the audit log (`docs/security.md`, "The flag").

### 6. Backups

`bcentral backup` takes a consistent copy of the store inside the container (hub/README.md);
`backup.sh` runs it nightly, encrypts the file with [age](https://age-encryption.org) to the
association's **backup key** and ships it off the host, keeping 30 days. The private half of the
key is made on the admin workstation and kept with the kit's paper, never on the host; the host
gets the public half only.

On the workstation:

```
age-keygen -o bcentral-backup-key.txt        # prints "Public key: age1…"; the file is the secret — print it, keep it offline
```

On the host:

```
sudo apt-get install -y age rclone                     # rclone only for a cloud destination
sudo install -m 755 ~/bcentral/deploy/backup.sh /usr/local/bin/bcentral-backup
sudo install -m 755 ~/bcentral/deploy/restore.sh /usr/local/bin/bcentral-restore
sudo install -d -m 700 /etc/bcentral
sudo tee /etc/bcentral/backup.env > /dev/null << 'EOF'
BCENTRAL_DEPLOY_DIR=/opt/bcentral
AGE_RECIPIENT=age1…                          # the public key from age-keygen
BACKUP_DIR=/var/backups/bcentral
BACKUP_REMOTE=offsite:bcentral-backups       # an rclone remote (sudo rclone config), or instead:
# BACKUP_SCP=backup@other-host:/srv/bcentral  # an scp target reachable with root's ssh key
RETENTION_DAYS=30
EOF
sudo chmod 600 /etc/bcentral/backup.env
sudo install -m 644 ~/bcentral/deploy/bcentral-backup.service ~/bcentral/deploy/bcentral-backup.timer /etc/systemd/system/
sudo systemctl daemon-reload && sudo systemctl enable --now bcentral-backup.timer
sudo bcentral-backup                                   # once by hand: "took …", "encrypted to …", "copied to …"
sudo systemctl list-timers bcentral-backup.timer
```

What is kept where: 7 days of plain copies inside the hub's volume (`/data/backups`, for a quick
restore without the key), 30 days of `.age` files under `/var/backups/bcentral` and at the
destination. The backup holds the hub's private key and the association's password hashes: the
encryption is what makes it safe to leave on someone else's storage. `bcentral-backup --dry-run`
prints every command without running one.

### 7. Restore — and the drill

Restoring is `restore.sh` with the backup key brought to the host for the occasion and removed
afterwards (`shred -u`). **The drill, into a second container** — do it once after setting up and
once a year, so the day it matters is not the first time:

```
scp -p bcentral-backup-key.txt admin@hub.<domain>:/tmp/key.txt      # from the workstation; -p keeps the file's mode 600
sudo ls /var/backups/bcentral                                       # on the host from here on; pick the newest <stamp>
sudo bcentral-restore /var/backups/bcentral/bcentral-<stamp>.sqlite.age --identity /tmp/key.txt --volume bcentral-restore-drill
sudo docker run --rm -v bcentral-restore-drill:/data "$(sed -n 's/^BCENTRAL_HUB_IMAGE=//p' /opt/bcentral/.env)" identity
sudo docker compose -f /opt/bcentral/docker-compose.yml exec hub dotnet bcentral.dll identity    # the same id: the backup is whole
sudo docker volume rm bcentral-restore-drill
shred -u /tmp/key.txt
```

**For real**, into the running deployment: the same command without `--volume`, and `shred -u` the
key afterwards here too. It stops the hub, copies the backup into the volume, moves
`bcentral.sqlite` and its `-wal`/`-shm` aside as `*.before-restore-<stamp>`, puts the backup in their
place, starts the hub and prints its identity. If the copy fails the old store has not been touched:
`sudo docker compose -f /opt/bcentral/docker-compose.yml start hub` brings the hub back on it. The
file is decrypted under `/tmp`, which on Debian 13 is memory (half the RAM at most), and removed when
the script ends; for a store larger than that, `sudo TMPDIR=/var/tmp bcentral-restore …`. Sessions are in the file, so the devices
stay logged in; nonces and rate-limit windows start afresh (hub/README.md, "Backup and restore").

### 8. Adding a box — `box-add.sh`, on the admin workstation

A box needs three things from outside itself: a public name, a DNS token that may write exactly
one TXT record (for its certificate), and a pairing code from the internet hub. `box-add.sh`
makes all three and prints them once, for the wizard; it runs on the admin workstation (bash,
curl, jq, ssh) and **never on a hub** — the deSEC management token stays on the workstation.

Once, by hand:

1. A [deSEC](https://desec.io) account; create the domain `box.<domain>` there.
2. At the registrar, delegate it: `NS` records for `box` → `ns1.desec.io` and `ns2.desec.org`
   (the two nameservers deSEC shows for the domain). This is the one thing done with the
   registrar's key, and it is done in the registrar's web console.
3. In deSEC, a token with `perm_manage_tokens` and the domain permissions ("the management
   token"); put it in the workstation's shell as `DESEC_MANAGE_TOKEN` (a password manager, not a
   file in the repository).

Then, per box:

```
export DESEC_MANAGE_TOKEN=…
deploy/box-add.sh gvf                    # BCENTRAL_DOMAIN and BCENTRAL_HUB_HOST default to bcentral.dk and hub.bcentral.dk
```

It creates `A gvf.box.<domain> → 192.168.4.1` (the box's own address on its wifi — harmless
publicly, and what a client that ignores the box's DNS resolves), a deSEC token `box-gvf` whose
default policy denies every write and whose one policy allows writing `_acme-challenge.gvf TXT`,
and asks the internet hub for a pairing code over ssh (`sudo bcentral box add gvf`). The token and
the code go into the wizard's last step (provider deSEC); nothing is written to a file.
`--dry-run` prints every request instead of sending it (`box/check.sh` compares that with
`deploy/golden/`).

**A box set up before the internet hub exists** (P5-37, `docs/open-questions.md` 4.55):

```
deploy/box-add.sh gvf --no-pairing
```

does the deSEC part alone — the A record and the token — and asks no hub for anything (no ssh).
It says so, and prints the name and the token for the wizard; the wizard's pairing field is left
empty and the box runs on its own. Once the internet hub is up, mint the box's code there with
`ssh hub.<domain> sudo bcentral box add gvf` and type it under Settings → Box. Do not run
`box-add.sh` a second time for that: it would make a second token.

On the box, `lego` then obtains the certificate for `gvf.box.<domain>` with DNS-01 through that
token, and renews it whenever the box has an uplink (`box/README.md`, "The certificate"). The
internet hub never sees the token or the key.

### 9. A lost box — `box-remove.sh`

`deploy/box-remove.sh gvf` is docs/security.md's lost-box procedure, on the workstation: it
deletes the token and the records at deSEC, revokes the box's hub device on the internet hub
(`sudo bcentral box revoke gvf`: its sessions die, nothing it signs is accepted, it is no longer a
peer, its name leaves the CORS allowlist), and tries to revoke the box's certificates — a fresh
ACME account on the workstation proves DNS-01 control of the name with the management token
(RFC 8555 §7.6), the unexpired certificates for the name are fetched from the CT logs
(crt.sh), and `lego … revoke` is run for each. That step needs `lego` on the workstation; if it is
missing or the CA refuses, the script says so and exits 1, and the remaining exposure is the
certificate's lifetime, at most 90 days. Then, from the remaining box's portal: the staff and
admin passwords and the wifi passphrase are changed, and the remaining boxes are paired again
(`app/README.md`, "A box is lost").

### 10. After a deployment — `check-headers.sh`

`deploy/check-headers.sh https://hub.<domain>` is the check from the outside (P4-17,
`docs/threat-model.md`): with nothing but curl it reads the security headers off the app, an
API route, a 401 and a 404 (nosniff, no-referrer, the permissions policy, the CSP without
`unsafe-*`, HSTS over https), checks that plain http redirects to https and that the chain
verifies, walks `/admin/*`, `/box/*`, `/sync/*`, `/events`, `/radio/*` and `/peers` without a
session (401 `session_required`, no cookie set, a forged cookie refused, a POST without
`X-BCentral-Request` 403, an unknown origin without a CORS allowance, a 2 MiB body 413). With
`--code <6 digits>` — a fresh invitation read off a logged-in device — it also enrols a throwaway
device to read the session cookie's flags off the wire (`__Host-bcentral`, `Secure`, `HttpOnly`,
`SameSite=Strict`, `Path=/`), checks the cookie is a session and that the logout kills it, and
prints the device's id: revoke it in the portal afterwards (Settings → Box → Devices). Run it
against the internet hub from anywhere, and against a box from the box's wifi
(`https://<short>.box.<domain>`). One line per check, exit 1 when anything failed; the output
goes into the task's report.

### Upgrading

A new hub release is a new digest, verified ("Verifying the signature") and put in `.env`, then `sudo bcentral-backup && sudo docker compose
pull && sudo docker compose up -d`. A migration newer than the store runs on the way up.

## The app

The app is served by the hubs — the box at `https://<short>.box.<domain>`, the internet hub at
`https://hub.<domain>` — from the build inside the hub image (`hub/Dockerfile`, base `/`), and
installs as a PWA from there (`app/README.md` tells the staff how). There is no other copy: the
GitHub Pages site of phases 0–3 (`https://twinoak.github.io/twinoak.bcentral/`) is retired since
P4-20, because a hub client without a hub has nothing to talk to. Its workflow is now
`.github/workflows/app.yml`: `check`, `lint`, `test`, `build` and the screenshot set as an
artefact on every push and pull request, deploying nothing. One repository setting goes with it,
by hand: **Settings → Pages → Build and deployment → Source: None**, and the `github-pages`
environment under **Settings → Environments** is deleted.

The build carries its version: `package.json` version, the short hash of the commit it was built
from and the build time (`define` in `app/vite.config.ts`, shown under Settings → About and in the
top bar's tooltip). A new hub image does not replace the app a staff is running: the service worker
is registered with `registerType: "prompt"`, the new build is downloaded in the background and the
app shows "A new version is available" with a Reload button; nothing changes until the operator
clicks it.

## The repository's own settings — `check-repo-settings.sh`

The third layer of `SECURITY.md` is six GitHub settings, read back from the outside:
`deploy/check-repo-settings.sh` (P4-20) asks the API with `gh api` under the admin's own login
whether secret scanning, push protection, Dependabot alerts, private vulnerability reporting,
the dependency graph (P5-22; without it Dependabot alerts are on and never raised) and code
scanning's default setup (P5-38) are on for
`twinoak/twinoak.bcentral`, one line each, exit 1 when any is off. The API has no field for the
dependency graph; the script asks for the graph's SBOM export
(`GET /repos/{owner}/{repo}/dependency-graph/sbom`), which answers only when the graph is on. For
code scanning it reads `GET /repos/{owner}/{repo}/code-scanning/default-setup`: `state` must be
`configured`, and the languages CodeQL covers are printed under the line (the alerts that are
dismissed, and why, are in `docs/security.md`, "Code scanning"). Run it after changing a
repository setting and once per review; the output goes into the task's report. The hooks and
their CI test are in `README.md` ("Working on this repository").
