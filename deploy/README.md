# deploy

How BCentral is published: the staff app on GitHub Pages (phase 0) and the hub as a container
(phase 4, P4-03). The box's image, which carries the same hub container, is P4-08.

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

`.github/workflows/hub.yml` builds and tests the hub on every push, runs
`dotnet list package --vulnerable --include-transitive` (fails on High or Critical) and the
`gitleaks` binary over the whole history, and on a `v*` tag builds the multi-arch image and pushes
it to `ghcr.io/twinoak/bcentral-hub` with the version, `major.minor` and `sha` tags. A deployment
references the image **by digest**, never `latest` (docs/security.md).

## Running a hub

The container's entry point is `dotnet bcentral.dll`; without arguments it serves on port 8080.
The CLI commands work on the store directly:

| Command | What |
| --- | --- |
| `hash-password` | reads a password from stdin and prints the `pbkdf2-sha256$600000$…` hash for the environment |
| `box add <short>` | prints a one-time hub pairing code (16 base32 characters, 24 hours) for the box named `<short>`; run on the internet hub |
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
| `BCENTRAL_ROLE` | `internet` | `box` or `internet` (the contract's `hubRole`); the radio and the box routes belong to a box |
| `BCENTRAL_MODE` | `operational` | `setup` on a box before its certificate exists (plain HTTP on `192.168.4.1`, the portal routes only, the `bcentral_setup` cookie); a box only |
| `BCENTRAL_NAME` | `hub` / `box` | the hub's name in `/.well-known/bcentral-hub.json` and `/auth/me`; a box's short name |
| `BCENTRAL_DOMAIN` | `bcentral.dk` | the domain under which boxes are `<short>.box.<domain>` and the internet hub `hub.<domain>` |
| `BCENTRAL_PUBLIC_URL` | `https://hub.<domain>` / `https://<name>.box.<domain>` | the hub's origin as the browser sees it: devices sign it at login, it is the first entry of `/auth/me`'s `hubs`. Set it to what you actually serve on (`http://localhost:8080` for a local run) |
| `BCENTRAL_DATA` | `/data` in the image | the data directory: `bcentral.sqlite`, `backups/`, and on a box the files shared with the agent (`box.json`, `status.json`, the apply and reboot flags; hub/README.md) |
| `BCENTRAL_APPLY_TIMEOUT_SECONDS` | `30` | how long `POST /box/apply` waits for the box agent's result before 504 `agent_timeout` (the contract says 30 s; the tests shorten it) |
| `BCENTRAL_CONTRACT` | `/contract` in the image | where `journal.schema.json` and `sync-api.openapi.yaml` are read from; never copied into the hub |
| `BCENTRAL_APP` | `/app` in the image | the Vite build to serve; the checkout's `app/dist` when running from source |
| `BCENTRAL_STAFF_PASSWORD_HASH` | — | the staff password's hash, **first-start bootstrap only**: after the first start the hashes live in the store and `POST /admin/password` changes them without a restart |
| `BCENTRAL_ADMIN_PASSWORD_HASH` | — | the admin password's hash, likewise |
| `BCENTRAL_SETUP_PASSWORD_HASH` | — | the kit label's setup password, checked by the setup-mode login on a box |
| `BCENTRAL_ASSOCIATION_ID` | minted on first start | the association (tenant) this hub serves in phase 4; a ULID. Set it on both hubs of one association, or let the first hub mint it and copy it |
| `BCENTRAL_TRUSTED_PROXIES` | none | comma-separated addresses or networks whose `X-Forwarded-For` / `X-Forwarded-Proto` are believed (Caddy in `docker-compose.yml`: `172.16.0.0/12`); without it the connection's own address is the client's |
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

A box runs with the companion on USB: `-e BCENTRAL_RADIO=serial:/dev/ttyACM0 --device
/dev/ttyACM0` (the compose file for the box is P4-08's). Without a radio, the fake companion
(`hub/README.md`) stands in: `BCENTRAL_RADIO=tcp:host.docker.internal:5000` from a container,
`tcp:127.0.0.1:5000` from source.

## The internet hub with docker compose

`docker-compose.yml` runs the hub behind Caddy, which terminates TLS for `BCENTRAL_HOST` with
automatic certificates and proxies to the hub (which listens on the compose network only); the
hub container is read-only, without capabilities, and keeps its store in the `hub-data` volume.

```
cd deploy
cp hub.env.example hub.env && chmod 600 hub.env     # fill in the hashes and the public URL
BCENTRAL_HOST=hub.bcentral.dk docker compose up -d
docker compose exec hub dotnet bcentral.dll box add gvf
```

Backups: `docker compose exec hub dotnet bcentral.dll backup` writes into the volume; P4-11 ships
them off the host encrypted. Restore is in `hub/README.md`.

## The app on GitHub Pages

`.github/workflows/deploy.yml` runs on every push to `main`: `npm ci`, `check`, `lint`, `test`,
`build` in `app/`, then publishes `app/dist` to GitHub Pages. The app is at

    https://twinoak.github.io/twinoak.bcentral/

and installs as a PWA from there (`app/README.md` tells the staff how). The hub serves the same
build at `/` (built with `--base=/` in the image); the Pages build keeps its base path.

One-time repository setting, done once by hand: **Settings → Pages → Build and deployment →
Source: GitHub Actions**. Until that is set the `deploy` job fails with a "Pages not enabled"
error while `build` is green.

The build carries its version: `package.json` version, the short hash of the commit the
workflow ran on, and the build time (`define` in `app/vite.config.ts`, shown under Settings →
About and in the top bar's tooltip). The version string in a running app therefore names the
commit on `main` it was built from.

A new deployment does not replace the app a staff is running. The service worker is
registered with `registerType: "prompt"`: the new build is downloaded in the background and the
app shows "A new version is available" with a Reload button; nothing changes until the operator
clicks it.

## Switching to a custom domain later

The project site lives under the repository path, so the production build has Vite's `base`
set to `/twinoak.bcentral/` (`PAGES_BASE` in `app/vite.config.ts`). With a custom domain the
site is served from `/`, so three things change, all in one commit:

1. `PAGES_BASE` in `app/vite.config.ts` becomes `"/"`.
2. A `CNAME` file with the domain name goes into `app/public/`, so every build carries it and
   Pages keeps the domain across deployments.
3. The DNS record (a `CNAME` to `twinoak.github.io`, or the Pages `A`/`AAAA` records for an
   apex domain) and **Settings → Pages → Custom domain** are set by hand; tick "Enforce HTTPS"
   once the certificate is issued.

The installed PWAs on the staff laptops are bound to the old origin; after the move each
laptop installs the app once more from the new address. Everything in the browser's storage
(journal, settings) belongs to the origin, so export the journal first.
