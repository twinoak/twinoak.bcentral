# Architecture v2 — the box owns the radio

Decided 2026-11-22 to 2026-12-05 after the first drill. Supersedes the single-laptop picture
in `docs/brainstorm-2026-10-28.md` §4–7 where the two differ.

## What the drill showed

Several PCs and iPads at the staff table, each with its own journal, and no way to see across
them. The data model was built for merging (ULIDs, append-only, union); what was missing was a
place to merge *and* a way for every device to reach it without internet.

> **Domain:** `bcentral.dk` (bought 2026-12-05, DNS at Simply.com). Boxes are
> `<short>.box.bcentral.dk`, the internet hub `hub.bcentral.dk`; `BCENTRAL_DOMAIN` keeps it
> configurable for forks.

## The shape

```
 iPad / Mac / Windows laptop          the box (Raspberry Pi, in the kit)          the internet hub
 ───────────────────────────          ──────────────────────────────────          ────────────────
 browser, PWA from the box   ─wifi──▶ hostapd AP · dnsmasq · nftables NAT          same hub container,
 https://gvf.box.bcentral.dk          Caddy (Let's Encrypt cert)                   public address,
 journal cache in IndexedDB           hub container (C#): journal of record,       no radio, peer sync
 records, points, compose             radio owner, union merge, SSE to clients  ◀─ uplink ─▶ (wifi STA /
                                      companion radio on USB                         Ethernet / LTE / tether)
```

- **The box** is a Raspberry Pi 5 in the kit, on a pass-through power bank. It is the
  staff wifi, the journal of record for the operation, and **the owner of the MeshCore
  companion radio**, which sits in its USB port.
- **Clients** are whatever browsers people have — Chrome, Edge, Safari on iPad. They load the
  app from the box over HTTPS, keep a cached copy (PWA) and a local journal cache, and talk
  to the hub over HTTPS: fetch and sync entries, receive live updates (SSE), and ask the hub to
  send radio messages. **No client touches a radio.** Web Serial is no longer needed anywhere,
  which is what makes the iPad a full client.
- **The internet hub** is the same container on a public address, radio disabled. It is a
  peer of the box: when the box has an uplink, the two exchange entries both ways. People
  away from the staff table (and other associations' boxes) sync with it.

## Who writes what

Every device still has a `deviceId` and its gap-free `deviceSeq`; entries are still immutable
ULID-keyed facts; merge is still union. What changes is *who creates radio facts*:

| Entry | Created by |
| --- | --- |
| `message_out` on `mesh` | **the hub**, on a client's send request — one writer, so two operators' sends are ordered and never duplicated |
| `status_change` sent / delivered / given_up from the radio | the hub |
| `message_in` on `mesh`, dedupe key | the hub |
| notes, records (phone/courier/verbal), points, corrections | the client that typed them (written locally first, synced to the hub) |
| incident open / close, register entries, assignments of contacts to points | any client; the hub merges |
| `pointIds` on an incoming radio message (the sender's current assignments) | the hub, at arrival |

A client that loses the box keeps working on its cache: records, points, corrections. It cannot
send radio messages — there is no radio to send from — and it says so. When the box is back,
the union catches up both ways.

## The register is master data

Radios, people and external contacts are the association's, not an operation's: 50–100
radios and 30–50 contacts are entered long before anything happens, on the internet hub or on
the box, and every client has them a few seconds after joining. The hub also decides what the
companion radio knows: it loads the register's keys into the companion's contact table (which
has a firmware limit the hub reads from device info) and never relies on what the companion
learned on its own.

## Sync

`contract/sync-api.openapi.yaml` (phase 4) defines one peer protocol used by all three pairs
(client ↔ box, client ↔ internet hub, box ↔ internet hub):

- `GET /sync/since?device=<id>&seq=<n>` per known device, and a summary endpoint listing the
  peer's devices with their highest `deviceSeq`, so a sync is "give me everything I have not
  seen", deterministic and resumable.
- `GET /sync/register`, `/sync/devices` and `/sync/incidents`: what can change is pulled by
  `updatedAt`, page by page, before the entries; the summary names the newest `updatedAt` of
  each. Enrolled devices are the association's data like the register, so a device let in at the
  table is known on the internet hub; only a hub pushes them (`POST /sync/devices`).
- `POST /sync/entries` with an envelope (the export format); the peer unions, validates
  every entry against the schema, and answers with what it already had.
- `GET /events` (SSE): new entries as they land, so every screen at the table shows the same
  journal within a second.
- A client knows **several hubs** in priority order (its own origin, then what that hub
  announces: a box announces its internet hub). It talks to one at a time — the highest
  reachable — with watermarks per hub, and comes back up the list when a better one
  answers. A laptop taken home keeps journaling through the internet hub; radio actions
  are only possible on the hub that has the radio.
- Radio: `POST /radio/send` (recipient, text) → the hub creates the `message_out` and queues
  it; `POST /radio/send-all`; `GET /radio/state` (connected / blind / last heard / self info /
  contacts); the queue and outbox move into the hub unchanged in behaviour.

## Security

Superseded the same day by `docs/security.md` (enrolled devices as key pairs, vouching, two
passwords, tenants, peers as hub key pairs, the presence button, certificates issued on the
box). The short version: the wifi has a WPA2 passphrase (printed in the kit); a browser must
be an enrolled device and know the staff password; the operator name stays what it is — who
typed it, not authentication. Per-association accounts on the internet hub are phase 5.

## The box, as a system

**Delivered as a flashable image** for the Raspberry Pi 5 (`bcentral-box-<version>.img.xz`,
built by CI with pi-gen, written with Raspberry Pi Imager). First boot brings up a setup wifi
(`BCentral-setup`, passphrase on the admin card) and a **portal** at `http://192.168.4.1` — the
same web app in setup mode — where the association's name, the staff wifi, the uplink, the
staff password and the internet-hub pairing are set. The wizard watches the box's button live
(a press within ten minutes is the proof of holding the box) and **enrols no device**: a
browser on `http://192.168.4.1` has no key store. The box then obtains its certificate and
switches to operational mode: HTTPS under its name, PWA served, portal reachable under
Settings → Box for later changes (uplink, peers, certificate renewal, reboot, factory reset).
The **first device** is the first browser to open `https://<name>`: it chooses "Enrol this
device" and types the admin password from the admin card; every later device is vouched in
with a code (`docs/security.md`, "Two passwords"). A host-side **box agent** applies what the
portal saves (hostapd, dnsmasq, NetworkManager, Caddy) and writes `/data/status.json`; the hub
container itself never touches the host.

- Raspberry Pi OS Lite 64-bit (Debian 13 "trixie", arm64, kernel 6.18 LTS — since P4-19; P4-08
  built on Bookworm/6.12); **root filesystem read-only (overlay)**; the journal, certs and
  hub data on a separate partition or a small USB SSD; hardware watchdog on. SD-card death on
  power loss is the classic failure and is designed out, not hoped away.
- `hostapd` (AP on `wlan-ap`, a USB adapter, or the Pi's built-in wifi when no adapter is in
  the AP port), `dnsmasq` (DHCP; answers the box name locally,
  forwards the rest when an uplink exists), `nftables` NAT from the AP to whichever uplink is
  up, `Caddy` terminating TLS for the box name and reverse-proxying the hub container, the
  hub in Docker (compose), a small status page on the box (uplink, cert expiry, radio,
  clients, disk) and a status LED.
- **Radios**: two identical single-antenna USB wifi adapters (AP and uplink, named by USB port path), the built-in wifi as the AP only when no adapter is in the AP port (never the uplink, P5-32), and a MeshCore companion on USB — the exact parts in `docs/box-hardware.md`.
- **Uplink** is whatever is there: a USB wifi dongle as a client on an existing WLAN, Ethernet,
  a phone on USB tethering, an LTE modem. The AP radio is never also the uplink.
- **Certificate**: a real name per association (`gvf.box.bcentral.dk`) resolving publicly to
  the box's private address; Let's Encrypt via DNS-01, **issued and renewed on the box itself**
  (`lego`; the private key never leaves the box) with a DNS token that can write exactly one
  TXT record — the box's own `_acme-challenge` — in a zone (`box.bcentral.dk`) delegated to a
  provider with per-record tokens (deSEC); renewal whenever the box has an uplink. The
  internet hub holds no DNS credentials. The box's status page and LED show days to expiry;
  "the box has been online within 60 days" is a line on the drill checklist. **If it expires,
  browsers refuse the box** — that is the one operational rule this design adds.
- Captive-portal behaviour: while the uplink is down the box answers the operating systems'
  connectivity probes itself (an exact, short host list), so phones and iPads stay on the
  staff wifi instead of dropping it for "no internet"; with an uplink the probes pass through.
- Power: Pi 5 draws 3–6 W at this load; a 20 Ah USB-C PD power bank with pass-through is 1–2 days and doubles as a UPS (the Pi 5 needs PD or 5 V/5 A).

## What this retires

- The browser radio layer (`app/src/radio/`: Web Serial, Web Bluetooth, outbox, inbox, send
  queue — ~6,800 lines) is replaced by a thin client of the hub's radio API. It is kept on a
  branch, not in `main`, and not maintained. The laptop-with-a-radio "solo mode" is gone: the
  fallback for a dead box is a second box, or paper — not a second radio stack.
- The journal mirror to a local folder (P1-04) is removed from the clients (decided
  2026-12-05): the hub's data partition and its backups are the copy that matters; a client
  keeps only its IndexedDB cache so it can journal while the box is away.
- The "local agent per laptop" idea (considered 2026-11-22): rejected — mixed OS and iPads.
- The ESP32 box (considered 2026-11-22): rejected in favour of a generic Linux box running the
  same hub container; no firmware.

## Open

- Two boxes at one table (redundancy): both run the hub; one owns the radio; peer sync between
  them. Not before one box has survived two drills.
- Other associations: one internet hub, one box name and account per association; data
  separated by association on the internet hub. Phase 5.
- The MeshCore companion on the Pi over USB serial (CDC) versus a TCP companion on the LAN:
  USB first — the radio is in the kit next to the box.
