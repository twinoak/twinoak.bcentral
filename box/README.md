# box

The Raspberry Pi 5 in the kit, delivered as a flashable image (`bcentral-box-<version>.img.xz`,
P4-08; on Raspberry Pi OS trixie / kernel 6.18 since P4-19): Raspberry Pi OS Lite (Debian 13
"trixie", arm64) with a read-only overlay root, a writable `data`
partition, the hardware watchdog, hostapd (the staff wifi), dnsmasq (DHCP, the local name, the
captive-portal probes while the uplink is down), nftables (the firewall and NAT to whichever
uplink is up), Caddy (plain HTTP in setup mode, TLS for the box name afterwards), Docker with the
hub image preloaded, the status LED, the presence button, and the scripts that hold it together.
The box agent (`agent/`, P4-09) applies what the portal saves and reports the box's state; the
box's own certificate is issued and renewed on the box by `box-cert` (P4-11, below).

See `docs/architecture-v2.md` ("The box, as a system"), `docs/box-hardware.md` (the parts and
the settings that follow from them), `docs/security.md` ("On the box"),
`contract/sync-protocol.md` ("Box lifecycle") and `tasks/CONVENTIONS.md` (Box).

## Layout

| Path | Holds |
| --- | --- |
| `build.sh`, `build.md`, `pi-gen/` | the image build: pi-gen (the `arm64` branch — Raspberry Pi OS trixie 64-bit — pinned) in Docker, the custom stage, the post-run step that adds the `data` partition and compresses; how to build, flash, check the EEPROM and maintain a box |
| `verify-image.sh` | mounts a built image read-only and checks what a box will boot into: trixie, the 6.18 kernels with `rtw88_8821au` and `mt76x0u` and their firmware, the three partitions and the command line, the packages present and absent, the units enabled (run by the Box workflow after every build, P4-19) |
| `check.sh`, `check/` | every check that runs without a Pi (shellcheck, `hostapd` on the configurations and the agent's goldens, `dnsmasq --test`, `nft -c` on the ruleset with the agent's set file applied, `caddy validate`, `docker compose config`, `chronyd -p`, `systemd-analyze verify`, the Python unit tests, the adversarial section — `check/adversarial.py` runs P4-09's hostile `box.json` files and P4-17's through the agent's validator and its apply against a fake system, one line per case, each refused before a byte is rendered (`docs/threat-model.md`) — one line per hardware setting, the trixie base and the two supported adapters); `check/Dockerfile` is the pinned toolchain it runs in (Debian trixie) |
| `provision.sh`, `packages.txt` | the one idempotent script that turns a Pi OS Lite (trixie) root into the box — run by the pi-gen stage, or by hand on a live Pi; refuses another release; purges Raspberry Pi Connect and cloud-init, removes trixie's first-boot root resize, leaves netplan inert |
| `boot/` | `bcentral.txt` (included from `config.txt`) and the kernel command-line additions |
| `rpi/` | the `rpi-swap` drop-in: no swap on the box (trixie's replacement for dphys-swapfile) |
| `udev/` | `wlan-ap` / `wlan-up` by USB port path (never by chipset: an AWUS036ACS and an AWUS036ACHM are named alike), the built-in wifi as `wlan-builtin` by its SDIO platform path (P5-32), `/dev/meshcore` by USB vendor id, ModemManager told to leave the companion alone |
| `hostapd/` | the setup AP (`BCentral-setup`, 2.4 GHz channel 6) and the operational AP as a complete sample (5 GHz channel 36, 20 MHz) — byte for byte what the agent renders for the contract's example (`agent/golden/hostapd-5ghz.conf`); one configuration for both supported drivers (`rtw88_8821au`, `mt76x0u`), nothing driver-specific |
| `dnsmasq/` | DHCP on the AP network, local name answers from `/run/bcentral/hosts.d`, rebind protection, upstream only while the uplink is up |
| `captive/` | the connectivity-probe hosts answered locally while the uplink is down, and the body each OS expects |
| `nftables/` | the whole firewall as one `inet` table (AP in, uplinks hostile, the box's own outbound limited to DNS, NTP and HTTPS, no forwarding into private ranges); the set `uplink` holds the one interface the AP network is forwarded to and masqueraded behind, filled by the agent; the chain `apt` is empty except while `box-apt` runs (outbound port 80 for the package mirrors, P5-05; the rule belongs to the transient unit `box-apt.service`, whose `ExecStopPost` empties the chain, P5-18) |
| `caddy/` | `Caddyfile.setup` (HTTP, any host, proxy to the hub), `Caddyfile.operational` (HTTPS for the box name with the certificate under `/data/cert`), the shared captive-probe sites |
| `compose/` | the hub container, hardened (read-only, no capabilities, non-root, `/data/hub` its only writable mount, the companion device by its stable name), the image never pulled |
| `systemd/` | the units and drop-ins: first boot, data, hub image, hub, hostapd, uplink, LED, presence, the agent, the certificate service and its daily timer, the Docker forward hook, watchdog, journald, logind; `system-preset/00-bcentral.preset` (`disable *`: every boot of the overlay root is a first boot to systemd, and its preset pass must enable nothing — `build.md`) |
| `networkmanager/` | `wlan-ap` and `wlan-builtin` unmanaged, the uplink dispatcher (DNS upstream, captive answers), the Ethernet profile with link-local fallback; the agent adds the wifi, tethering or LTE uplink profile it renders |
| `agent/` | `box-agent` (below) and `box-presence` (the power button) in Python, standard library only, with unit tests; `golden/` holds one expected output per rendered file and the full `status.json` the hub's tests validate against the contract |
| `bin/` | the scripts installed under `/usr/lib/bcentral/`: `box-firstboot`, `box-data`, `box-hub-image`, `box-hub`, `box-ap-radio` (which radio is the AP, P5-32), `box-hostapd`, `box-fallback`, `box-uplink`, `box-caddy-config`, `box-led`, `box-ssh`, `box-overlay`, `box-eeprom`, `box-factory-reset`, `box-apt` (apt-get in a transient unit, with outbound port 80 open for as long as the unit lives), `box-docker-forward`, and the certificate's `box-cert`, `box-cert-hook`, `box-cert-manual` |
| `ssh/`, `sudoers/`, `sysctl/`, `tmpfiles/`, `docker/`, `chrony/`, `resolv.conf`, `fstab` | the rest of the configuration, one file per target |

## What a box does on its own

**First boot** (`box-firstboot`, `box-data`, `box-hub-image`, `box-hub`): grows the `data`
partition to the disk, pins the machine id, creates `/data/box.env` with the setup passphrase (the
one on the admin card), loads the hub image from the archive baked into the root (no internet needed),
hashes the setup passphrase for the hub and starts it in setup mode. `box-hostapd` brings up
`BCentral-setup` on `wlan-ap`; dnsmasq hands out `192.168.4.0/24`; Caddy proxies
`http://192.168.4.1` to the hub. Everything else is the portal's (P4-10) through the agent (below).

**The agent** (`box-agent`, root, `box-agent.service`) is the trust boundary between the hub container
and the host. Every 2 s it looks for the hub's flags under `/data/hub` (the hub's `/data`): an apply
flag makes it read `/data/box.json`, validate **every field against the contract's patterns itself**
(the hub validated too; the agent does not trust the container) plus its own rule that nothing it
renders may need escaping (`" # \ ;` and edge spaces in an SSID or passphrase, an SSID over 32 bytes),
refuse the whole file on the first failing field, and otherwise apply item by item — the contract's
`ApplyItem` list, each `applied`, `unchanged` or `failed` with the reason the portal shows:

| Item | What the agent does |
| --- | --- |
| `association` | hostname and `/etc/hosts` from `boxName`; the box's name answered locally by dnsmasq (`/run/bcentral/hosts.d/box`) |
| `wifi` | renders `/data/box/hostapd.conf` (an adapter) and `/data/box/hostapd-builtin.conf` (the built-in wifi, at most 8 clients) — 5 GHz channel 36 when that radio's phy lists it, else 2.4 GHz channel 6 — and restarts `box-hostapd` only when the file this boot's AP uses changed |
| `uplink` | renders the NetworkManager profile of the chosen kind (`wifi` on the wifi interface that is not the AP, `tether` on `usb*`/`eth1`/`enx*`, `lte` with the APN through ModemManager; `ethernet` is P4-08's `box-eth0`), removes the others, keeps exactly one active, and fills the firewall's `uplink` set with the active interface (`/run/bcentral/uplink.nft`) — none: an empty set, no forwarding, no NAT. dnsmasq's upstream stays `box-uplink`'s, written from the default route on every interface event |
| `passwords` | nothing: the hashes are the hub's (the item is the hub's own outcome) |
| `certificate` | the provider, lego's token variable (`DESEC_TOKEN`, `CLOUDFLARE_DNS_API_TOKEN`; `manual` keeps none) and, when the configuration names one, the ACME account's address (`BOX_ACME_EMAIL` from `certificate.email`, P5-05; without it `box-cert` registers as `box@<domain>`) into `/data/box.env`; with the uplink up, `box-cert.service` is started (the first issuance, or the 30-day renewal check). The portal's "renew now" is not an apply: the hub writes `/data/hub/cert-renew.flag` (`POST /box/certificate/renew`, P4-18), the agent starts `box-cert-force.service` (`box-cert force`) and answers with `cert-renew-result.json` naming the request |
| `timezone` | `timedatectl set-timezone` |
| `ssh` | `/data/ssh/authorized_keys` and `box-ssh enable` (`--eth0` whenever the Ethernet port is not the uplink) or `box-ssh disable` |
| `mode` | `operational` when `/data/cert` holds a certificate whose name is `<boxName>.box.<domain>`, else `setup`; a change rewrites `/data/box/mode.env`, reloads Caddy and restarts the hub |

Every program is called with an argument list, never a shell; every file is written whole and
renamed into place. The applied file is kept as `/data/box/applied.json` and re-applied at every
boot (the root is an overlay, so `/etc` is fresh each time); a saved but unapplied `box.json` waits
for the portal's apply. A changed certificate reloads Caddy and re-decides the mode. The reboot and
factory-reset flags are honoured within 2 s (`box-factory-reset --yes`).

**The uplink is reconciled every 60 s** (P5-05). The agent holds the applied configuration against
what NetworkManager has — the keyfile of the chosen kind and no other, the Ethernet port's
autoconnect, no second profile active, the chosen one active, the firewall's `uplink` set — and
puts back what is not so: a keyfile somebody deleted, a profile NetworkManager dropped and did not
bring back by itself. Every step is checked against the state first: `nmcli connection up` is
never run on a profile that is active (it would drop the link to raise it again), and it is run
with `--wait 0`, so the 2 s loop does not stand still for a network that is not there. The measure
is `/data/box/applied.json`, not a saved `box.json` nobody applied; an apply starts the minute
again. The firewall set is left alone until NetworkManager names the profile's device (a tethered
phone that is not plugged in). The set is held against the firewall itself, not against the
agent's file (P5-18): each round asks `nft -j list set inet bcentral uplink`, reads the answer as
JSON and loads the file again when the live set holds anything else — `systemctl reload
nftables` empties the set and leaves the file as it was. That round's reason starts with
`firewall set` (`firewall set: held nothing, wlan-up put back`); a set that cannot be read is a
failed round with nft's words, never taken for empty. A round that had to do something is counted — `uplink.
reconcileCount`, with `reconciledAt` and `reconcileReason`, in `status.json`, since the agent
started — and the log says a line when the outcome changes, not every minute.

**The agent's settings** are in `/data/box/agent.env` (P5-05; written once by `box-data`, mode
644): `BOX_POWER_OFF_PERCENT=10`, and since P5-13 `BOX_POWER_LOSS_GPIO=6`, the image's default
for the UPS's power-loss pin (a box set up before P5-13 has no such line and keeps the trend
rule; the configuration's `power.lossGpio` overrides the line either way). `/data/box.env` (600) is the
secrets' file — the setup passphrase, the DNS token — plus the certificate's own three values
(`BOX_DOMAIN`, `BOX_CERT_PROVIDER`, `BOX_ACME_EMAIL`), which `box-cert` and Caddy read from it; a
setting written there is not read.

**status.json** (`/data/hub/status.json`, every 10 s, each block with the time it was read, a block
omitted when its source is not there): `mode`, `presence`, `led` (the word `box-led` shows,
below), `interfaces[]` (name, role, MAC, IPv4,
state, and the kernel driver behind it — `rtw88_8821au` for an AWUS036ACS, `mt76x0u` for an
AWUS036ACHM, read off `/sys/class/net/<name>/device/driver`, P4-19), `ap` (SSID, channel, band,
clients from `hostapd_cli all_sta` and the dnsmasq leases),
`uplink` (kind, up, interface, IP, SSID and signal, gateway, DNS, since, the reconcile's counter
with its time and reason; in setup mode, and only while a client is on the box's wifi (`ap.clients`
not empty, P5-05 — a box nobody is setting up does not scan), also `scan`,
the networks the uplink adapter sees from `iw dev wlan-up scan` at most every 30 s — strongest
first, one per name, hidden ones left out — for the wizard's uplink step, P4-18), `power` (the UPS's
MAX17043-style fuel gauge on I2C 0x36: voltage, percent, and `source` — on a box with a power-loss
pin, P5-13, the pin alone: `gpioget` on the chip labelled `pinctrl-rp1`, GPIO 6 on the Geekworm
X1202, high is mains and low is battery, read every second and written to the status at once when
it changes; on a box without one, or while the pin cannot be read (one log line), the discharge
rule — the state of charge lower than a minute ago means battery — `minutesLeft` from the last hour of the 24-hour
ring buffer `/data/power.log`, and `history`, that buffer as `[{at, percent}]` one sample a minute
for the status page's sparkline, P4-18; at `BOX_POWER_OFF_PERCENT` from `/data/box/agent.env`, default 10, on battery
the agent writes `power.shutdown`, waits 20 s for the hub to journal the warning, and runs a clean
`systemctl poweroff`), `time` (chrony's tracking: gnss / ntp / rtc / none, stratum, offset; the
companion's reading, when it was last fed to chrony and the GNSS reference's offset from chrony's
sources, P4-15 below — both from one call, `chronyc -c -m sources tracking`, the last line of the
answer being tracking's, P5-18), `disk`
(`/data` used and free, the NVMe's temperature and SMART health, the newest backup), `system` (image
and hub version, uptime, SoC temperature, throttling flags, load, memory, `swapBytes` — what
`swapon --show` would list, 0 on a box, P5-05 — overlay root, watchdog),
`radio` (`/dev/meshcore` present), `cert` (name, issuer, days left, the provider, the last renewal
from `/data/cert/renewal.json`, and for the manual provider the TXT record waiting to be published,
from `/data/cert/pending-challenge.json`), `lastApply`. The hub merges its own facts in for
`GET /box/status` and the `box` event.

**The companion's clock as the time source** (P4-15, `docs/box-hardware.md` "Time without an
uplink"): the hub reads the companion radio's GNSS-disciplined clock once a minute and writes the
reading to `/data/hub/companion-clock.json` (the contract's `CompanionClock`); every 2 s the agent
takes a new reading (by its `sampledAt`) and, when it is believable, hands it to `chrony` as one
sample on the `SOCK` reference clock `/run/chrony.meshcore.sock` (`box/chrony/bcentral.conf`,
`refid GNSS`, precision a tenth, poll 6 to match the hub's period, `filter 1` so each reading
counts): the hub's time at the reading as the sample's time, the companion's offset as the
sample's offset. Believable is the firmware's word on its GNSS fix, which the hub asks for with
every reading (P5-06, `hub/README.md`): a **fix** is fed whatever the box's own clock says — a
box whose RTC battery is dead has chrony step to the companion's time (`makestep 1 3`); **no
fix** is never fed, however well the companion agrees with the box (it is then the box's own
time coming back); and when the firmware **says nothing** (an older build: the fix is `unknown`)
the reading is fed only within 2 s of a box clock `chronyc tracking` has a reference for (an NTP
server, the GNSS clock itself, or the RTC-backed orphan source; never "not synchronised"), so a
companion that lost its clock after a week without power is refused and nothing is claimed.
chrony's `SOCK` sample has no field for a fix: the fix is said by sending the sample and its
absence by sending none, after which the reference goes unreachable and chrony falls back.
Checked against chronyd 4.6.1 in the check container (`tasks/phase-5/reports/P5-06.md`): one
sample a minute an hour ahead of the box, `Selected source GNSS` 3 min 12 s after the first
sample, then `System clock wrong by 3600.400000 seconds` — the step.
`chrony` prefers NTP while the uplink is up and compares the two; without it the box runs on the
GNSS reference; the hub reads `time.source` back from `status.json` and stamps its entries `ntp`
while chrony is synchronised (`hub/README.md`). The verdict is logged when it changes.

**The certificate** (`box-cert`, P4-11) is issued and renewed on the box, so its private key never
leaves `/data/lego`: `lego` (Debian's package, 4.9.1) with `--dns desec` and the token the wizard
saved (`DESEC_TOKEN` in `/data/box.env`, written by the agent; a token that may write exactly one
TXT record), or `--dns cloudflare` with a zone-scoped token, or `--dns exec` with `box-cert-manual`
for an association without either — that hook publishes nothing and writes the TXT record to
create by hand to `/data/cert/pending-challenge.json`, which the portal's certificate card shows
while lego polls the zone's nameservers for up to a day. Keys are EC256, one ACME account per box
under `/data/lego`, and lego's own propagation check against the authoritative nameservers decides
when to proceed: there is no fixed sleep. `box-cert run` issues when there is no certificate for
the box name and otherwise runs `lego renew --days 30`; `box-cert force` renews now; `box-cert
status` prints what `/data/cert` holds. On success lego runs `box-cert-hook`: the certificate and
key go to `/data/cert/fullchain.pem` and `privkey.pem` (root:caddy, 640, renamed into place),
`renewal.json` records `{at, result: "ok"}`, Caddy is reloaded (`--force`, the Caddyfile's text
does not change), and the agent notices the new file and switches to operational mode. A failed
run leaves `{at, result: "failed: <lego's last line>"}` in `renewal.json`, so the status and the
portal say why. `box-cert.timer` runs the check daily (03:30 plus up to an hour, persistent); the
agent starts the service when the certificate item is applied with the uplink up and on every
uplink-up until a certificate for the name exists. The whole flow runs against Let's Encrypt's
Pebble in CI (`hub/dev/docker-compose.pebble.yml`): issuance, the no-op renewal, Caddy serving
the file, a forced renewal with the reload, the manual provider, a failed run, the lock.

**Which radio is the AP** (P5-32, `box-ap-radio.service`, once per boot, before `box-hostapd` and
the agent): an adapter in the AP port (`wlan-ap`, by USB port path) within 30 s is the AP, and
the Pi's built-in wifi — named `wlan-builtin` by its SDIO platform path
(`udev/72-bcentral-wifi-builtin.rules`, never a USB path, so the order the kernel finds the two
in changes nothing) — is blocked by rfkill and taken down. With no adapter there, the built-in
wifi is renamed `wlan-ap` and is the AP: same SSID, passphrase, WPA2 and band rule, at most 8
clients (`/data/box/hostapd-builtin.conf`, `hostapd/hostapd-setup-builtin.conf`). The choice is
written to `/run/bcentral/ap-radio` (`adapter`, `built-in` or `none`) and holds until the next
boot; the status's `ap.radio` and `ap.maxClients` say it, and the portal's status card and the
display say one line while it is the built-in. `wlan-builtin` is never an uplink: no
NetworkManager profile (it is unmanaged), not in the firewall's `uplink` set, never scanned; a
wifi uplink without an adapter in the uplink port is refused by the portal and the agent.

**No AP at all** (no adapter and no built-in wifi): when `wlan-ap` has not appeared within 30 s,
`box-fallback` opens the portal on the Ethernet port (link-local address, `http://169.254.x.y`)
and the LED shows the error pattern. It is not started while either radio is the AP.

**The LED** (`box-led`: the Pi 5's `ACT` LED and, since P5-13, the panel LED beside the button —
`/sys/class/leds/bcentral-panel`, GPIO13 through `dtoverlay=gpio-led` — a fixed list of two,
each driven with the same pattern when it is there) shows one word, and the agent decides it (P5-05):
`status.json`'s `led` is worked out from the same facts the status carries, and `box-led` reads
that field once a second and nothing else — it knows eight patterns and no rule. The agent looks
at the word on every 2 s tick and writes `status.json` at once when it is another (P5-18: the
button's window, the mode and the uplink are three small files; the charge and the certificate
are as the last status read them), so a press blinks within about three seconds, not twelve. The
first that holds, in this order:

| `led` | When | Pattern |
| --- | --- | --- |
| `powering_off` | the battery reached the power-off charge; the box halts in 20 s | one short flash a second |
| `presence` | the presence window is open | fast blink |
| `error` | no AP (no adapter and no built-in wifi); the portal is on the Ethernet port | three fast blinks, then a pause |
| `setup` | setup mode | slow blink, 1 s on, 1 s off |
| `on_battery` | running on the UPS | on, with a short wink every two seconds |
| `cert_soon` | the certificate has under 14 days left | double blink every two seconds |
| `no_uplink` | an uplink is configured and it is down | off |
| `operational` | none of the above | steady on |

A missing `status.json`, one without the field (an older agent) and a word `box-led` does not know
all show as `setup`. The LED follows the agent's write: up to 10 s behind a change, 2 s for an
apply.

**The display** (`box-display.service`, P5-13; `agent/box_display.py`): an optional e-paper panel
in the lid. The configuration names the model — `display.model`: `waveshare-4in26` (800 × 480,
the panel fitted since P5-36), `waveshare-5in` (960 × 552), `waveshare-2in9-v2` (296 × 128) or
`none`, the default (portal → Settings → Box) — and with
`none` the service idles: it opens no pin and no SPI device, so a box without a display is
untouched. Once a second it reads `/data/hub/status.json`, the applied configuration and
`/data/presence`, and draws one of five screens:

| Screen | When | Shows |
| --- | --- | --- |
| `powered_off` | the agent wrote `power.shutdown` | "Switched off 06:46", "Battery empty.", "Connect power; press the button to start." — the last picture, and it stays on the glass |
| `error` | no AP at all (`box-fallback`) | "No wifi adapter." and the Ethernet port's address |
| `presence` | for 60 s after a press of the button | the staff wifi as a QR code with its name beside it, "Presence window open — 10 min" |
| `setup` | setup mode | "Setup", the wifi on the air (`BCentral-setup`), `http://192.168.4.1` |
| `operational` | otherwise | the box name (14 mm letters on the 4.26" and the 5"), `https://<name>.box.<domain>`, the staff wifi's name, mains or battery (percent to the nearest 5 and "about 5 h"), the uplink up or down, the certificate's days when under 14; the time of drawing in the corner |

- **The QR code** is `WIFI:T:WPA;S:<ssid>;P:<passphrase>;;` with `\ ; , : "` escaped, one byte
  segment at error correction M, the smallest version that holds it, a 4-module quiet zone. A
  module is `min(10, (height − 32) / (modules + 8))` pixels, whole; under 2 px no code is drawn
  and the screen says the passphrase is on the kit card (`display.qr` = `too-long`). Every valid
  wifi fits the 5" at 8 px or more and the 4.26" at 6 px or more (a 63-character passphrase
  under a 32-character name: 8 px; with every character one the format escapes, 57 modules:
  6 px); on the 2.9" a 63-character passphrase does not fit.
- **Layouts**: one per display, by its height (`box_display_screens.py`): the 5" a 168 px title
  and 44 px text, the 4.26" a 160 px title and 40 px text (8.62 px a millimetre: 14 mm and
  3.4 mm letters, five rows under the title as on the 5"), the 2.9" a 30 px title and 15 px
  text. A screen with more than fits leaves rows out in its fixed order. On the 4.26" the
  operational screen with the built-in radio's line (three lines there) leaves out the address
  and the uplink (the 5" the address, in Danish the uplink too), and the presence screen of the
  longest wifi name leaves out "Scan the code…" (the 5" keeps it); every other screen is whole.
  `display.showWifiQr: false` switches the code off; the passphrase is never drawn as text.
- **Refresh**: e-paper is drawn seldom. A picture is drawn when what it says changed (the time
  in the corner alone redraws nothing; the charge is rounded so a percent does not) **and** 3
  minutes have passed since the last drawing; the presence screen, the return from it and the
  power-off screen do not wait; an unchanged screen is redrawn once every 24 h against
  ghosting; after the power-off screen nothing is drawn. Every drawing is a full refresh, and
  the panel is put to sleep after it.
- **Drivers**: one module per model (`box_epd_waveshare_4in26.py`, `box_epd_waveshare_5in.py`,
  `box_epd_waveshare_2in9_v2.py`: `size`, `init`, `show`, `sleep`) with the command sequences of
  Waveshare's reference code (`github.com/waveshareteam/e-Paper`, commit `d28b3c4`:
  `epd4in26.py`, `epd5in0.py`, `epd2in9_V2.py`), over
  `box_epd.py` — Debian's `python3-spidev` and `python3-libgpiod`, the chip found by its label,
  no pip. A panel that does not answer (BUSY high for 30 s) is said in `display.error` and
  tried again after 3 minutes.
- **Status**: the service writes `/run/bcentral/display.json`; the agent carries it as
  `status.json`'s `display` (`model`, `screen`, `lastDrawnAt`, `qr`, `error`).
- **Tests**: `agent/display-golden/` holds every screen on all three displays in both languages as a
  PBM file (`<model>-<da|en>-<screen>.pbm`, any image viewer opens them), and one Danish
  picture with æ, ø and å in the wifi's name and the words (`*-da-letters.pbm`);
  `UPDATE_GOLDENS=1` rewrites them — look at each one that changed.
  `box/check.sh` reads the wifi code back off every display's presence picture with `zbarimg`.
- **Rotation** (P5-18): `display.rotation` in the configuration is `0` (the default, the picture
  as drawn) or `180` for a panel that sits the other way up in its enclosure. The driver turns
  the finished picture half a turn just before it packs the panel's RAM (`box_epd.turned`), so
  no screen knows about it; a changed rotation is drawn at once. Settings → Box → Display has
  the choice since P5-20.
- **Language** (P5-21, `docs/open-questions.md` 4.23): `display.language` is `da` or `en`;
  without it the screens are Danish. The words come from one table per language in
  `box_display_screens.py` (`TEXTS`); the test fails on a key missing from either. The wizard
  sets the language from the browser that runs it; Settings → Box → Display changes it. The
  table above quotes the English. The picture is landscape.

**Presence** (`box-presence`): a short press on the Pi 5's power button (or the J2 button) writes
the time to `/data/presence`; the agent mirrors it into `status.json` as a 10-minute window; the
hub accepts setup login and factory reset only inside it. logind ignores the key.

**Read-only root**: `overlayroot=tmpfs:recurse=0` on the kernel command line — the same mechanism
`raspi-config nonint do_overlayfs` uses on bookworm and on trixie (read from both branches) — so
`/` is a tmpfs overlay on the read-only root partition while `/data` and `/boot/firmware` mount
normally. `box-overlay disable` turns it off for maintenance (then `box-overlay enable`),
`overlayroot-chroot` edits the lower root without a reboot. Trixie's own first-boot root growth
(`resize` on the command line, `rpi-resize.service`) is removed by `provision.sh`: the box's
root is never grown, the `data` partition behind it is (`box-firstboot`).

**SSH** is installed and off. `box-ssh enable` (the portal's toggle, run by the agent) needs a public
key in `/data/ssh/authorized_keys`, generates the host key under `/data/ssh/host`, and opens port 22
on `wlan-ap` only (`--eth0` adds the Ethernet port when it is not the uplink); never on an uplink.
No password works anywhere: the `box` user has none, `sudo` is by that key.

**Backups to a USB stick (P5-12)** (`box-backup`, `box-backup.timer`, `agent/box_backup.py`;
`docs/restore.md` is the restore, step by step). A stick with one FAT32 or exFAT partition
stays in the black USB port. The box writes to it only after an admin pressed *Use this stick for
backups*: the agent then writes `BCENTRAL-BACKUP/stick.json` (box, association, date) and keeps
the filesystem's id in `/data/box/backup-stick.json`; another box's stick, a stick with several
partitions or another filesystem is shown with the reason and never written. Nothing auto-mounts
(no udisks): the agent mounts the stick at `/run/bcentral/stick` with
`nodev,nosuid,noexec` and its own uid for the length of one run, syncs and unmounts.

`box-backup.timer` runs `box-backup run` 5 minutes after boot and every hour. A run decides in
this order and logs the decision on one line: no stick known or present → `no_stick`; no backup
key → `no_key`; the newest good copy older than 7 days → a `weekly` copy; the journal's change
marker (the hub's `backup-info`: every device's highest `deviceSeq`, the newest `updatedAt` of the
register and the incidents) different from the newest copy's → an `activity` copy; else
nothing. Between runs the agent remembers the newest copy in `/data/box/backup-state.json`, so
an idle hour mounts nothing. *Back up now* is a `manual` copy; `box-update` takes a
`before-update` copy when a stick is there (its failure does not stop the update).

One copy is `BCENTRAL-BACKUP/<box>/<UTC time>-<reason>/`:

| File | What |
| --- | --- |
| `store.sqlite.age` | the hub's store through SQLite's backup API (`bcentral backup-set`), `integrity_check` before encryption: the journal, the register, the devices and sessions, the password hashes, the peers, the hub's identity and signing key |
| `journal-export.json.age` | the association's export, the same signed envelope as the app's: `bcentral verify` checks it on any laptop |
| `box.age` | a tar of the rest a spare needs: `hub/box.json`, `box/applied.json`, `box/agent.env`, `box/backup-stick.json`, `box.env`, `cert/`, `lego/`, `ssh/authorized_keys` (the constant `BOX_FILES`; a test fails when a path under `/data` is neither there, nor in the store, nor on the `NOT_NEEDED` list with its reason) |
| `manifest.json` | not encrypted: version, box, association, time, reason, the counts, every device's `maxSeq`, the hub version and schema, each file's size and SHA-256 |
| `.done` | written last, after every file was read back from the stick (unmounted and mounted again) and its hash compared; a folder without it is an interrupted copy and is deleted by the next run |

Every file but the manifest is encrypted with `age` to `backups.recipient`, the public half of the
association's backup key; the box has no private half and cannot read its own copies. After a good
copy the old ones are thinned: every copy of the last `keepHours` (48), one a day for `keepDays`
(30), one a week for `keepWeeks` (52), a `before-update` copy for 90 days, never the newest good
one; if the next copy still does not fit, the oldest go first, and then the run says `stick_full`.
The status carries a `backup` block (the stick, the last run, the newest good copy, the next
check, the count), and `/data/hub/backups.json` is the list the portal shows.

**Takeover.** Only in setup mode, only with the presence window open. The hub writes
`takeover-offer.flag`; the agent mints a one-time `age` key pair (ten minutes), lists the stick's
copies and answers with its recipient. The browser sends the backup key encrypted to it; the
agent decrypts it into memory, then checks before it writes anything: the copy is complete and
this stick's, every hash is the manifest's, every file decrypts, the store passes
`integrity_check`, the tar holds listed paths only, and the hub (`backup-info` on the decrypted
store) can open it and names the manifest's association. Any failure is answered with the file's
name and nothing is changed. Then, at the next tick: `bcentral takeover` rotates the hub identity
in the checked store (a new `hubId` and key, the old hub device revoked, the succession kept for
the internet hub), the hub is stopped, `/data` gets the tar's files and the store, the stick
becomes this box's, the configuration is applied (hostname, wifi, uplink, certificate → operational
mode) and the hub starts. A failure after the hub was stopped can leave a spare half restored:
flash or factory-reset it and take over again (`docs/restore.md`).

**Factory reset** (`box-factory-reset --yes`): stops the hub, wipes `/data`, reboots into setup
mode. Wired to the portal: the hub writes `/data/hub/factory-reset.flag` (admin, typed confirmation,
presence window), the agent runs this.
