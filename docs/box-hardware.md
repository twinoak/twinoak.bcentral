# The box — hardware

Decided 2026-12-05; the wifi adapters and the OS line revised 2026-12-07 (P4-19); the UPS, the
NVMe board, the enclosure and the panel revised 2026-12-08. What goes in the kit, why, and the
settings that follow from it. `box/` (P4-08, P4-19) builds the image against this list. The
full parts list with part numbers and prices, and the two enclosures (printed, Peli 1400), are
in [`hardware/enclosure/`](../hardware/enclosure/README.md).

## Bill of materials

| Part | Choice | Why / notes |
| --- | --- | --- |
| Computer | Raspberry Pi 5, 8 GB | Runs Docker, the hub, TLS and two radios without strain; PCIe for NVMe |
| OS | Raspberry Pi OS Lite 64-bit, **Debian 13 "trixie", kernel 6.18 LTS** (the Lite image released 2026-10-06; `box/build.sh` builds it from pi-gen's `arm64` branch) | The in-tree `rtw88_8821au` driver for the primary adapter exists from kernel 6.13 and is good from 6.14; Bookworm's 6.12 (P4-08) has none. Both wifi drivers are modules in Raspberry Pi's 6.18 kernel configuration (`CONFIG_RTW88_8821AU=m`, `CONFIG_MT76x0U=m`), checked in `box/verify-image.sh` on every built image |
| Storage | NVMe SSD (256 GB, M.2 2230/2242) on a **Geekworm X1001** board **on top** of the Pi, over the Active Cooler, on the PCIe ribbon | SD-card death on power loss is designed out. On top because the UPS is now under the Pi; the X1001 uses no GPIO |
| UPS | **DFRobot FIT0992** (= **Geekworm X1202**) under the Pi on pogo pins, **4 × 18650** unprotected cells (LG INR18650-MJ1, one batch); 5.1 V/5 A out; in: USB-C 5 V/5 A or 6–18 V DC | 4 × 3.5 Ah × 3.6 V ≈ 50 Wh: **about 8 hours** at typical load, against 6–7 h with the old 10 Ah HAT. Uses no 40-pin header pin except its signals; the fuel gauge at I2C 0x36 is what the agent already reads; power-loss detect on **GPIO6**, high while the input has power (P5-13, "The UPS's signals" below). A power bank or a 12 V LiFePO4 on the DC input carries it further |
| Staff wifi (AP) — **primary** | [ALFA AWUS036ACS](https://alfa-network.eu/awus036acs) (Realtek **RTL8811AU**, USB id **`0bda:0811`**, one RP-SMA antenna, 2.4/5 GHz, 1T1R, USB 2.0), mounted inside the enclosure, antenna connector to a bulkhead feedthrough. **2× ordered 2026-12-05.** | In-tree `rtw88_8821au` (kernel 6.14+; the box runs 6.18) with hostapd AP mode on 5 GHz; firmware `rtw88/rtw8821a_fw.bin` from `firmware-realtek`; smaller and cheaper than the ACHM; ~0.3 A |
| Staff wifi (AP) — **equal alternative** | [ALFA AWUS036ACHM](https://alfa-network.eu/awus036achm) (MediaTek **MT7610U**, USB id **`0e8d:7610`**, one RP-SMA antenna, 2.4/5 GHz, 1T1R, USB 2.0), same mounting | In-tree `mt76x0u` with full hostapd support; firmware `mediatek/mt7610u.bin` from `firmware-mediatek` (trixie split it out of `firmware-misc-nonfree`); ~0.35 A. Alternative for 2.4 GHz only: AWUS036NHA (Atheros AR9271, `ath9k_htc`) — not configured |
| Uplink wifi (STA) | A second adapter of either model, same mounting | Two of one model means one spare on the shelf; the two models may also be mixed — the udev rule names by port, not by chipset, and the AP configuration is the same for both drivers |
| Built-in wifi (CYW43455, SDIO) | **The staff AP when no adapter is in the AP port** (P5-32); otherwise kept down by rfkill. Bluetooth stays **disabled** (`dtoverlay=disable-bt`) | Not the primary AP, and the reasons stand: a poor antenna inside the enclosure, **at most 8 clients** (`max_num_sta=8`, a named constant in the agent's renderer), and the chip shares its radio with Bluetooth. It never takes an adapter's name: udev names it `wlan-builtin` by its SDIO platform path (`box/udev/72-bcentral-wifi-builtin.rules`, the path is VERIFY on the real Pi), `box-ap-radio` decides once per boot and renames it `wlan-ap` only when no adapter is there. It is never the uplink, has no NetworkManager profile and is never scanned |
| LoRa | A MeshCore **companion** on USB inside the box: **Heltec Mesh Node T096** (nRF52840 + SX1262 + GNSS, USB-C, native CDC) with companion firmware; U.FL→SMA pigtail to the 868 MHz feedthrough, GNSS patch inside; mounted so the USB-C port carries no load (TwinOak's own mount). Alternative: RAK4631 on a WisBlock base. | The hub speaks the companion protocol over USB CDC (`docs/architecture-v2.md`, P4-04). **Not** the RAK6421 + RAK13302 HAT: that is a bare SX1262 on SPI made for `meshtasticd`; MeshCore has no Linux-native node, so using it would mean porting the whole MeshCore stack. Its 1 W PA buys nothing legally in DK (869.4–869.65 MHz: 500 mW ERP; the standard is 22 dBm). |
| RTC battery | The Pi 5's RTC coin cell (ML2020 on the J5 connector) | The box must keep time through a power cut; see also the GNSS note below |
| Cooling | Active cooler for the Pi 5 | Closed enclosure, continuous load |
| GNSS antenna | External active antenna (SMA, magnetic) on the enclosure; the T096's GNSS path switched from its built-in antenna to the IPEX port (a resistor, VERIFY) | The built-in antenna sees nothing under a metal panel |
| Panel | Presence button (16 mm, on the Pi 5's **J2** header), a status LED on GPIO13, an optional e-paper display: the panel fitted is the **Waveshare 4.26inch e-Paper HAT** (800 × 480, black/white, SPI; `display.model: waveshare-4in26`, P5-36). The **Waveshare 5inch e-Paper HAT** (960 × 552, full refresh 1.8 s; `waveshare-5in`) the box was first built for, and the 2.9" module (`waveshare-2in9-v2`), keep their drivers | The display shows status and, on a button press, the staff wifi as a QR code (P5-13); it keeps its picture with the power off. The 5" was out of stock (2026-12-08); the 4.26" went in (2026-12-19, `docs/open-questions.md` 4.54) |
| Enclosure | Printed tray and lid, or a Peli 1400 with the 1400PF panel frame and an aluminium top panel (`hardware/enclosure/`): four antenna feedthroughs (wifi AP, LoRa 868, GNSS, wifi uplink), power in (USB-C and DC), Ethernet, the backup USB-A | The two wifi antennas on opposite sides of the box, never side by side |
| Power bank | USB-C PD, 20 Ah class, pass-through charging | 1–2 days of this stack; also the UPS for the UPS |

### The chipset check at delivery

ALFA has shipped other chipsets under the same model names over the years, and a wrong chipset
means no driver. Before an adapter goes into the kit, plug it into any Linux machine (or the
box over SSH) and read the USB id:

```
lsusb
  Bus 003 Device 004: ID 0bda:0811 Realtek Semiconductor Corp. 802.11ac WLAN Adapter   ← AWUS036ACS, rtw88_8821au
  Bus 003 Device 005: ID 0e8d:7610 MediaTek Inc. ...                                   ← AWUS036ACHM, mt76x0u
```

Anything else is the wrong part. On the box itself `dmesg | grep -E 'rtw88|mt76'` names the
driver that bound, the agent reports it per interface in `status.json` (`interfaces[].driver`),
and `box/check.sh` holds the two supported ids. No out-of-tree module (`8821au`, `rtl8812au`
DKMS builds) is installed or wanted: the image runs the kernel's own drivers only, which is the
reason for the 6.18 kernel requirement above.

## Settings that follow

- `config.txt`: `dtoverlay=disable-bt`, `usb_max_current_enable=1` (no `disable-wifi` since
  P5-32: the built-in wifi is the AP of last resort)
  (a UPS on the pogo pins negotiates no PD, so the Pi would otherwise cap USB at 600 mA; with the
  flag 1.6 A — two wifi adapters + the companion ≈ 0.85 A), PCIe enabled for the NVMe,
  `dtparam=watchdog=on`.
- udev: the two wifi adapters are named by **USB port path**, not by MAC, chipset or order:
  `wlan-ap` and `wlan-up`. The ports are labelled inside the enclosure accordingly; swapping
  the plugs swaps the roles, deterministically, whichever of the two models is in the port.
  The built-in wifi is on SDIO, not USB, so no USB port rule can match it and its own rule (by
  its `platform-…mmc` path) cannot match an adapter: which device the kernel finds first changes
  nothing. `box-ap-radio` waits up to 30 s for an adapter in the AP port before it gives the AP
  to the built-in wifi, and the choice holds until the next boot (an adapter plugged in later
  takes over at the next reboot).
- Ports: the two wifi adapters in the **USB 3 ports** (blue), each on a 0.2 m extension (two
  ALFA dongles do not fit the stacked ports side by side), the T096 in a **USB 2 port**
  (black), the backup stick's panel socket in the other black port (P5-12): **a USB 2 stick, or
  a USB 3 stick in that USB 2 port — never a stick in a blue port**; one FAT32 or exFAT
  partition, so a Windows or macOS laptop reads it. The known USB 3 interference in the 2.4 GHz band comes from SuperSpeed signalling,
  which only happens when a USB 3 device is active — both adapters are USB 2.0 devices, so
  nothing in this box signals SuperSpeed. The rule that follows: **never plug a USB 3 device
  (stick, SSD) into the box while it is operating.** The box holds the backup stick to that
  rule itself (P5-19): a stick whose USB device reports 5000 Mbit/s or more in sysfs (`speed`;
  a USB 3 stick in a blue port) is not mounted and not written to, its status is
  `refused: superspeed`, and the portal says to move it to a black port; the same stick in a
  black port runs at 480 and is used. The udev port paths for `wlan-ap` /
  `wlan-up` are the two blue ports (**to be confirmed on the real box**: the two `ID_PATH`
  values in `box/udev/70-bcentral-wifi.rules` are reasoned, not read — `docs/manual-acceptance.md`
  §13); `/dev/meshcore` is matched by the T096's USB vendor id alone (`239a`), not its port,
  product id or serial number, so any T096 works.
- AP on **5 GHz, channel 36** (non-DFS), **20 MHz**, `country_code=DK`, WPA2-PSK, `ieee80211ac=1`;
  2.4 GHz channel 6 as the fallback when the adapter's phy lists no channel 36. One hostapd
  configuration for both drivers: `nl80211`, nothing driver-specific, no 80 MHz, no `vht_capab`
  (`box/hostapd/`, the agent's renderer; a test holds it). The built-in wifi gets the same
  SSID, passphrase, WPA2 and band rule, with `max_num_sta=8` instead of 32; its own files are
  `hostapd-setup-builtin.conf` and `/data/box/hostapd-builtin.conf` (the renderer's list of
  options `brcmfmac` refuses is empty, with the reason, read from the driver's source). Uplink on
  whatever the existing WLAN uses; with no adapter in the uplink port the uplink is Ethernet or
  phone tethering, never wifi.
- The companion appears as `/dev/ttyACM*`; a udev rule names it `/dev/meshcore` by vendor id so
  the hub's `BCENTRAL_RADIO=serial:/dev/meshcore` never changes.
- **Presence button**: the Pi 5's power button is the "I am holding the box" proof for setup and
  factory reset (`docs/security.md`); the enclosure carries a 16 mm momentary button wired to
  the Pi 5's **J2** 2-pin header (the same signal), labelled. It also switches the box on after
  a battery shutdown.
  `logind` ignores it as a power key; what the firmware does on a second or a long press is
  verified on the real Pi (P4-08) and written into the wizard's text.
- **Panel LED** (P5-13): `dtoverlay=gpio-led,gpio=13,label=bcentral-panel` makes the LED on
  GPIO13 a kernel LED, `/sys/class/leds/bcentral-panel` (the overlay's parameters are `gpio`,
  `label`, `active_low` and `trigger`; active high and no trigger by default, which is what the
  panel's wiring wants — GPIO13 → resistor → LED → ground). `box-led` drives it and the Pi's
  ACT LED with the same pattern; a box without the panel has no such LED and nothing changes.
- **Display** (P5-13): `dtparam=spi=on` and the Waveshare HAT's pins (DC 25, RST 17, BUSY 24,
  PWR 18, CE0 on GPIO 8, MOSI 10, SCLK 11) for the e-paper display; `box-display` drives it
  with Debian's `python3-spidev` and `python3-libgpiod` and touches none of it while the box's
  configuration names no display (`display.model`, portal → Settings → Box). The GPIO table is
  in `hardware/enclosure/BOM.md`; what the display shows is in `box/README.md`, "The display".

## The UPS's signals (P5-13)

What the box relies on, and where each fact was read. The vendor's wiki could not be fetched
when this was written; the pins come from Geekworm's own scripts for the X120x boards
(`github.com/geekworm-com/x120x`, commit `f582098` of 2024-05-14: `pld.py`, `merged.py`).

| Signal | Pin | Polarity | Read from | Used |
| --- | --- | --- | --- | --- |
| Power-loss detect | **GPIO 6** (header pin 31), input | **high = the input has power, low = it is lost** | `pld.py`: `PLD_PIN = 6`; value 1 prints "AC Power OK", 0 "Power Loss" | The agent reads it with `gpioget` every second: `power.source` is `mains` while it is high and `battery` when it is low, at once |
| Fuel gauge | I2C bus 1, address **0x36** | registers 2 (cell voltage) and 4 (state of charge), MAX17043-style | `merged.py`, the same two words the agent has read since P4-09 | Percent, voltage, the history and the clean power-off |
| Charge control | GPIO 16 (header pin 36) according to `merged.py` | **not settled**: the scripts drive it, the wiki that says which level stops the charge was out of reach | — | **Not used.** The box never requests GPIO 16 and never drives it; it stays an input, and the board charges as it does with nothing connected. A storage mode ("stop charging at 80 %") is not built until the level is read from the wiki and measured |

- The pin is a setting, not a constant: the image's default is `BOX_POWER_LOSS_GPIO=6` in
  `/data/box/agent.env`, and the configuration's `power.lossGpio` overrides it — a number for
  another UPS, `null` for a UPS without the signal.
- **A box with the first build's DFRobot 10 Ah HAT** has nothing on GPIO 6. A box that was set up
  before P5-13 keeps its `agent.env` without the line and nothing changes; but such a HAT
  under a *freshly flashed* image would read a floating pin, so its configuration must say
  `"power": {"lossGpio": null}` (the portal has no control for it yet; `box.json` over SSH or
  `PUT /box/config`). Mains or battery is then told from the charge's trend, as before.
- Without the fuel gauge there is no power block at all, whatever the pin says: the pin tells
  the source, never the charge.
- Whether "DFRobot FIT0992" and "Geekworm X1202" are the same board in every respect is
  DFRobot's own statement on its product page, not something read from a schematic: the
  manual acceptance (pull the charger, watch the status) is what proves the pin on the board
  that was bought.

## Power budget (indicative)

| Load | Typical | Peak |
| --- | --- | --- |
| Pi 5 + NVMe, hub idle–light | 3.5 W | 6 W |
| 2 × AWUS036ACS (or ACHM) | 1.5 W | 3.5 W |
| Companion radio (TX bursts) | 0.3 W | 1 W |
| Active cooler | 0.3 W | 0.5 W |
| **Total** | **~5.5 W** | **~11 W** |

50 Wh (the X1202's four cells) ≈ 8 h after conversion losses; 74 Wh (20 Ah bank) ≈ 13 h; both
together ≈ 21 h at typical load. For "a night and a day", a second bank or a 12 V LiFePO4 pack
on the DC input.

## Time without an uplink

A box with no internet has no time source but its RTC. The T096's GNSS disciplines the
companion's clock, and the companion protocol exposes that clock (`CMD_GET_DEVICE_TIME`); the
hub reads it once a minute and the box agent feeds it to `chrony` as a `SOCK` reference clock
(`refid GNSS`), so the box's `clockTrust` stays `ntp`-class offline and the laptops at the table
take their clock from the box (built by P4-15: `contract/sync-protocol.md` "Time",
`box/README.md`, `hub/README.md`). The hub asks the firmware for its fix with every reading
(P5-06: the CLI line `gps fix` over the companion protocol, firmware protocol 14 or later), and a
reading with a fix is believed whatever the box's own clock says — so a box whose RTC battery is
dead steps to GNSS time once the T096 has found the satellites, and the RTC battery is what
carries the time while it has not (indoors, the first minutes after power-on). A firmware older
than that says nothing about a fix; its readings are believed only within 2 s of the RTC-backed
clock, and for such a build the RTC battery is still what makes the GNSS clock usable after a
long power cut.

Two things on the T096 itself, set once when the kit is built (the phone app's settings, or the
firmware's CLI): **GNSS on** (`gps on`; the firmware's default is off, and it keeps the setting)
and **continuous** (`gps period 0`, the default: with a period set the receiver sleeps between
acquisitions and the firmware then reports "a fix earlier", which the box does not take as a
fix). `gps fix` on the CLI says what the hub will be told.

## Open

- The X1202's power-loss pin is recorded above from the vendor's scripts and still wants its
  manual acceptance on the real board (pull the charger: `battery` within 2 s). Its
  charge-control pin (GPIO 16: which level stops the charge, and the default) is **not**
  settled and the box leaves the pin alone. Its output under the Pi 5's 5 V/5 A requirement
  with both wifi adapters transmitting is unmeasured.
- The 4.26" display's controller (Waveshare's reference code does not name it), its real
  full-refresh time, its active area (the layout takes 92.8 × 55.7 mm, from the 4.26" diagonal
  and square pixels) and which way up it sits in the lid (the service draws landscape,
  connector side as Waveshare's demo has it; `display.rotation` 180 turns the picture when the
  lid holds the panel the other way up, P5-18) are read off the real panel at its manual
  acceptance (P5-36). The same for the 5", should one be fitted.
- The 4.26" HAT's window and retainer in the printed lid and the Peli panel
  (`hardware/enclosure/`, by hand with CadQuery; the enclosure is still drawn for the 5").
- The fit checklist in `hardware/enclosure/BOM.md` before any aluminium is cut.
- Whether the companion board should be one of TwinOak's own (RAK4630 adapter) for a cleaner
  internal mount, or a stock WisBlock base for zero fabrication.
- The AWUS036ACS on 5 GHz AP mode with `rtw88_8821au` is in-tree and reported working, but
  unproven on this box until P4-19's manual acceptance (a real Pi 5, two ACS, the T096).
