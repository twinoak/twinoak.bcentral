# P4-03 — Hub: HTTP, auth, sync endpoints, events, serving the app, Docker

**Depends on:** P4-02.

## Goal

A runnable hub: `docker run` it, log in with the staff password, push and pull entries per
the contract, receive live events, and load the app from it. Its served OpenAPI document is
the contract file, byte for byte in meaning.

## Read first

`contract/sync-api.openapi.yaml`, `contract/sync-protocol.md`, `tasks/CONVENTIONS.md` (Hub),
`tasks/phase-4/reports/P4-02.md`, `deploy/README.md`.

## Scope

In:
- `BCentral.Hub` (ASP.NET Core minimal APIs): `Auth` exactly as the contract and
  `docs/security.md`: tenants (`associationId` on every table from P4-02 — add the column and
  the scoping now), devices (public key as JWK, name, voucher, revoked) and invitation codes (tables),
  challenge nonces (single use, 60 s), ECDSA P-256 verification of the login signature,
  server-side sessions keyed by device **per hub**, the hub's own signing key pair minted on
  first start (for P4-16), a strict `Content-Security-Policy` (self only, no inline
  scripts) because the app holds the device's signing key, staff and admin passwords as
  PBKDF2-HMAC-SHA256 hashes (600 000 iterations, 16-byte salt, stored as the versioned string
  `pbkdf2-sha256$600000$<salt>$<hash>` so the cost can be raised later; `--hash-password`
  CLI), constant-time
  compares, per-device and per-IP rate limiting with lockout, the CSRF header check on every
  state-changing route, the audit table and `/admin/*`; **peers are devices of role `hub`** (the other hub's key
  pair enrolled with a pairing code, logging in by the same challenge-response, no password
  for that role — there are no bearer tokens anywhere); the session cookie is
  `__Host-bcentral` (Secure, Path=/, no Domain — the prefix makes the browser enforce it;
  setup mode is plain HTTP on `192.168.4.1`, where a browser refuses a `Secure` cookie, so
  the wizard's session is a separate cookie `bcentral_setup` — HttpOnly, SameSite=Strict —
  accepted only while the hub is in setup mode and only on `/auth/*` and `/box/*`, and every
  setup session is dropped when the mode switches to operational);
  security headers on every response (`Strict-Transport-Security: max-age=31536000` when the
  request came over HTTPS — setup mode is HTTP; `X-Content-Type-Options: nosniff`;
  `Referrer-Policy: no-referrer`; `Permissions-Policy` denying camera, microphone and
  geolocation; CSP `default-src 'self'`, `frame-ancestors 'none'`, `connect-src` self plus
  the peers' names for failover, no `unsafe-inline` — if the Vite build needs inline styles,
  hashes, never a blanket allowance); request limits (bodies 1 MiB on `/sync/entries`,
  16 KiB elsewhere → 413; JSON depth 32; at most 3 open SSE connections per device, the
  oldest closed); the contract's **ownership rule** on `/sync/entries`; anything cross-tenant
  answers 404, never 403; error bodies carry a code and nothing about what exists; a `hubRole`
  config `box|internet`), `Sync` (`/sync/summary`, `/sync/since` paged,
  `/sync/entries` → union from P4-02, each accepted entry fanned out to `Events`), `Events`
  (`/events` SSE with a hub-wide event sequence persisted in `meta`, `Last-Event-ID`
  resume from a bounded ring in SQLite, heartbeat 15 s — **every** change in the hub reaches
  this stream: entries, incidents, register, radio state, queue progress, peer state, box
  status; a projector board (P4-13) and every client depend on it, so nothing is updated by
  polling), `Peers` (CRUD in `meta`, no
  scheduler yet — P4-12), **CORS** with the allowlist = the configured peers' public names
  (credentials allowed, preflight cached), `/auth/me` returning the `hubs` list from the
  peers, `/healthz`, `/version`.
- **OpenAPI equality test:** the hub generates its OpenAPI document (Swashbuckle or
  `Microsoft.AspNetCore.OpenApi`) and a test compares it, semantically (paths, methods,
  parameters, request/response schemas by `$ref` name), with `contract/sync-api.openapi.yaml`.
  Any difference fails the build. This is how the contract stays the law.
- **Serves the app:** static files from `/app` in the image (the Vite build), SPA fallback,
  `Cache-Control` for hashed assets, the service worker at the root; `GET /` in setup mode
  on a box returns the portal (P4-10 decides how; here: the same build with a server-set
  `<meta name="bcentral-mode">`). Not in this task: building the app into the image is the
  Dockerfile's job below.
- **Dockerfile** (multi-stage: `node` builds `app/`, `dotnet/sdk` builds the hub, runtime
  on `mcr.microsoft.com/dotnet/aspnet:10.0`, non-root, `/data` volume, `/contract` copied
  in, `/app` copied in), `docker buildx` for `linux/amd64,linux/arm64`, GitHub Actions
  workflow building and pushing to GHCR on tags (base images pinned by digest with the tag in
  a comment; the workflow also runs `dotnet list package --vulnerable --include-transitive`
  and fails on High or Critical, and runs the `gitleaks` binary over the repository — not the
  licensed GitHub action — on every push; a `.github/dependabot.yml` for nuget, npm, docker
  and github-actions, weekly); `deploy/docker-compose.yml` for the
  internet hub and `deploy/README.md` with every environment variable.
- Config by environment: `BCENTRAL_ROLE`, `BCENTRAL_STAFF_PASSWORD_HASH` (and a one-shot
  `--hash-password` CLI to make one), `BCENTRAL_DATA=/data`, `BCENTRAL_CONTRACT=/contract`,
  `BCENTRAL_APP=/app`, `BCENTRAL_PUBLIC_URL`. No peer token: peers are paired, not configured
  (P4-01). The password hashes in the environment are the first-start bootstrap only; after
  that they live in the store and `POST /admin/password` changes them without a restart.
- Tests: invitation → enrol with the code and a public key → device + session in one step,
  audit names the voucher; challenge → signed login with a test key → session; wrong key,
  replayed nonce, stale time → 401; a used code → 410; the 6th wrong guess kills the code; 10 wrong guesses in the
  association → every open code dead and minting paused with `Retry-After`; expired code →
  410; login without enrollment → 403; devices appear in `/sync` as tenant data (public key, never anything secret) and an
  enrolled device logs in on the second hub after a sync round; a hub enrolled with a pairing
  code logs in as role `hub` without a password and a browser device cannot claim that role;
  **ownership**: a staff session pushing an entry with another `deviceId` → rejected
  `not_your_device`, a `message_in` from a staff session → rejected, an entry with an unknown
  or foreign `incidentId` → rejected; cross-tenant ids → 404; the cookie is `__Host-bcentral`
  with HttpOnly, Secure, SameSite=Strict; the headers above are present on `/`, on an API
  route and on a 404; a 2 MiB body → 413; a fourth SSE connection closes the first; **no
  secrets in logs** (a test log sink: after enrol, login, a wrong password and a wrong code,
  no code, password, nonce, cookie value, signature or private key appears at any level); revoked device →
  401 on the next call and SSE closed; lockout after N failures and `Retry-After`; CSRF
  header missing → 403; **tenant isolation**: two associations' tokens cannot read, write or
  enumerate each other's entries, register, devices or peers (one test per route family);
  audit rows for every auth event; login/cookie/401 paths; CORS: an allowed origin gets credentials headers, an
  unknown one gets none; `/auth/me` lists the peers in priority order; a full sync round from the protocol's example (client A
  pushes, client B summary → since → has it); SSE delivers an entry pushed after subscribe
  and resumes with `Last-Event-ID`; the OpenAPI equality test; a `WebApplicationFactory`
  smoke that the app's `index.html` is served.

Out: radio (P4-04/05); the box API behaviour (P4-09; the routes exist and return 501 on a
non-box hub); peer scheduler (P4-12).

## Acceptance

- `docker build` succeeds for amd64 locally; `docker run -p 8080:8080 -e …` serves the app
  at `http://localhost:8080/`, `/healthz` is 200, login works, the walkthrough envelope
  syncs in and comes back out of `/sync/since`.
- OpenAPI equality test green; `dotnet test` green; `dotnet format` clean.

## Verify

```
cd hub && dotnet format --verify-no-changes && dotnet build -warnaserror && dotnet test
docker build -t bcentral-hub:dev -f hub/Dockerfile .
```
