# P5-13 — The box's panel: e-paper status display, the panel LED, and the UPS's power-loss signal

**Depends on:** P5-05

## Goal

The enclosure (`hardware/enclosure/`, decided 2026-12-08) gives the box a small panel: a
Waveshare 5inch e-Paper HAT (960 × 552 black/white, SPI; the 2.9" module, 296 × 128, as the
supported fallback), a status LED and the presence button on the
lid or top plate, and a new UPS under the Pi (DFRobot FIT0992 = Geekworm X1202, 4 × 18650)
with a power-loss signal on a GPIO. This task makes the software follow: the display shows
what a person at the table needs without a device, the panel LED blinks what the Pi's ACT LED
blinks, and the agent knows from a pin, not from a trend, when mains is gone. A box without a
display works exactly as before.

## Read first

`hardware/enclosure/README.md` and `BOM.md` (the GPIO table), `docs/box-hardware.md`,
`box/README.md` ("The LED", "Presence"), `box/bin/box-led`, `box/agent/box_presence.py`,
`box/agent/box_agent.py` (`power_block`, `presence`, the status document),
`box/agent/box_agent_parse.py` (`power_source`, MAX17043), `box/agent/box_agent_config.py`,
`contract/sync-api.openapi.yaml` (`BoxStatus`, `box.json`), `docs/security.md` (presence, the
two passwords), `tasks/phase-5/P5-12-backups-to-a-usb-stick.md` (the kit card), Waveshare's
5inch e-Paper HAT manual and its reference driver (the controller, its init sequence and the
full-refresh waveform), and the same for the 2.9" e-Paper Module (V2), the Raspberry Pi `dtoverlay` README for `gpio-led`, and Geekworm's X1202 wiki (the
power-loss pin and its polarity, the charge-control pin).

## Scope

In:
- **Hardware facts first, recorded.** Before writing code against them, read from the real
  documentation and write into `docs/box-hardware.md`: which GPIO the X1202 drives on power
  loss and its polarity (expected GPIO6, VERIFY), which GPIO controls charging and its default
  (expected GPIO16; the box leaves it alone so the cells charge), the fuel gauge's address
  (0x36, the agent's existing reader). If a fact cannot be settled from the documentation,
  the report says so and the code reads the value from `box.json` with the documented default.
- **`config.txt`** (`box/provision.sh`, checked in `box/check.sh` and `box/verify-image.sh`):
  `dtparam=spi=on`; `dtoverlay=gpio-led,gpio=13,label=bcentral-panel` (exact parameters from
  the overlay README; active high, off at boot). No overlay for the button: it is wired to
  the Pi 5's **J2** power-button header, so it is the same KEY_POWER `box-presence` already
  reads, and it switches a box on after a battery shutdown.
- **Panel LED**: `box-led` drives every LED it finds in a fixed list (`/sys/class/leds/ACT`,
  `/sys/class/leds/bcentral-panel`) with the same pattern; a missing one is skipped silently.
  P5-05 moves the pattern's source to the agent's fields; build on that.
- **Power from a pin**: when `box.json`'s `power.lossGpio` is set (the image's default is the
  X1202's pin), the agent reads the pin each tick with `gpioget` (Debian `gpiod`, already in
  or added to the image; the chip found by its label `pinctrl-rp1`, not a number) and
  `power.source` is `mains` or `battery` from the pin alone. The SoC-trend rule in
  `parse.power_source` stays only for a box with no pin configured (the old DFRobot HAT).
  The clean power-off at `powerOffPercent` is unchanged. Tests: the decision table (pin set /
  unset, pin high / low, gauge missing).
- **`box-display`**, a new systemd service, only active when `box.json` has
  `display.model` set: `"waveshare-5in"` (the enclosure's display) or `"waveshare-2in9-v2"`
  (the fallback); default `"none"`; the portal's Settings → Box gets the choice. One driver
  module per model behind one interface (`size`, `init`, `show(image)`, `sleep`), taken from
  Waveshare's reference code for that exact model and rewritten to the box's conventions. Python 3 with Debian packages only, no pip: `python3-spidev`,
  `python3-libgpiod`, `python3-pil`, `python3-qrcode`, `fonts-dejavu-core`, pinned in the
  image like every other package. GPIOs from the enclosure's table (DC 25, RST 17, BUSY 24,
  PWR 18, SPI0 CE0; the 5" Driver HAT is wired with its 9-pin lead, it cannot sit on the
  header). It reads `status.json` and draws one of these screens, each a pure function from
  the status document and the model's size to a 1-bit image (960 × 552, or 296 × 128 with a
  reduced layout: what does not fit is left out in a fixed order, never shrunk below a
  readable size). On the 5" the text is sized to be read from across a table (the box's
  name at least 14 mm high):
  - **Operational**: the box's name and `https://<name>`; the staff wifi SSID; power
    (`mains` / `battery 63 %, about 5 h`); the uplink (up / down); the certificate if under
    14 days; the time of drawing, `HH:MM`, so a stale screen is visible as stale.
  - **Setup mode**: "Setup", the setup wifi's SSID and `http://192.168.4.1`. Never the setup
    passphrase (it is on the admin card).
  - **Presence pressed** (the presence window just opened): for 60 seconds, the staff wifi
    as a QR code on the left half of the screen (`WIFI:T:WPA;S:<ssid>;P:<passphrase>;;`, escaped per the format) with the
    SSID in text beside it, and "Presence window open — 10 min". Then back to the normal
    screen. `display.showWifiQr` (default true) turns the QR off; then the SSID alone.
  - **Powered off by the battery rule**: drawn as the last act before the clean power-off,
    and it stays on the glass with the power gone: "Switched off HH:MM — battery empty.
    Connect power; press the button to start."
  - **Error** (no AP adapter, the fallback portal): the error and the Ethernet fallback
    address.
- **The QR's size, deterministically**: the smallest QR version that holds the payload at
  error correction M; module size = the largest whole number of pixels, at most 10, for
  which the code plus a 4-module quiet zone fits in the screen's height minus 32 px (520 px on
  the 5", 96 px on the 2.9"); if that is under 2 px, no QR, the SSID only, and the status says
  why. On the 5" every valid WPA2 passphrase (8–63 characters) with a 32-character SSID fits
  at 8 px or more per module (about 0.9 mm); on the 2.9" long passphrases fall back to text.
- **Refresh rule**: a full refresh only when the drawn image differs from the last one drawn,
  at most once per 3 minutes (the presence screen and the power-off screen skip the wait),
  and one full refresh every 24 hours against ghosting. Values that would change the image
  constantly are rounded first: battery to 5 %, minutes-left to the hour above 2 h.
  Nothing on the screen updates more often than that.
- **Security**: the display shows nothing that is not already on the kit card, and the wifi
  passphrase only to someone pressing the button on the box (the same physical presence that
  opens setup). `docs/security.md` gets the line. No vouching code or any other enrolment
  credential is ever drawn (open question 3.27).
- **Contract**: `BoxStatus.display` (`model`, `lastDrawnAt`, `screen`, `qr`: `shown` |
  `off` | `too-long`), `box.json` `display` and `power.lossGpio`, both in
  `contract/sync-api.openapi.yaml` with the agent's config validation.
- **Tests**: each screen rendered from fixture status documents and compared with committed
  golden PBM files (reviewed once by eye, in the report); the QR payload escaping (`;`, `,`,
  `:`, `\`, `"` in SSID and passphrase); the QR sizing table for passphrase lengths 8, 24, 40
  and 63 on both models; the refresh rule as a decision table with a fake clock; the service idle with
  `display.model: none`; a decoded QR in CI with `zbarimg` (`zbar-tools`, CI only).

Out: an invite or vouching code on the display (3.27); touch or more buttons; partial
refresh; a colour display; any change to the presence window's length or meaning.

## Acceptance

- `box/check.sh`, agent tests and hub/app contract tests green; the image verifies the new
  `config.txt` lines and packages.
- Manual (a real box with the display, LED and button on the panel): the operational screen
  after boot; a press shows the wifi QR, an iPhone and an Android phone join from it, back to
  normal after 60 s; the panel LED follows the ACT LED through setup, presence and
  operational; mains pulled → `power.source: battery` within one tick, mains back → `mains`;
  the battery rule's power-off leaves its screen on the glass, and a press on the button
  starts the box again once power is back. Photographs of each screen into the report.

## Verify

```
box/check.sh
cd hub && dotnet build -warnaserror && dotnet test
cd app && npm run check && npm run test
```
