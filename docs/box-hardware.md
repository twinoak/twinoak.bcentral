# The box — hardware

Decided 2026-12-05. What goes in the kit, why, and the settings that follow from it.
`box/` (P4-08) builds the image against this list.

## Bill of materials

> 2026-12-06: the adapters ordered are **2× ALFA AWUS036ACS** (Realtek RTL8811AU, in-tree
> `rtw88_8821au` on kernel 6.14+, one RP-SMA, USB 2.0, 1T1R) rather than the AWUS036ACHM in
> the table below; this needs the image on Raspberry Pi OS Trixie / kernel 6.18 (P4-19), which
> rewrites this table. Check the chipset at delivery: `lsusb` shows `0bda:0811`.

| Part | Choice | Why / notes |
| --- | --- | --- |
| Computer | Raspberry Pi 5, 8 GB | Runs Docker, the hub, TLS and two radios without strain; PCIe for NVMe |
| Storage | NVMe SSD (256 GB) on a base **under** the Pi (Pimoroni NVMe Base or equivalent on the PCIe ribbon) | SD-card death on power loss is designed out; under the Pi so the GPIO header stays free for the UPS HAT (the official M.2 HAT+ does not pass GPIO through and three HATs cannot stack) |
| UPS | DFRobot Raspberry Pi UPS HAT + 10 Ah flat LiPo | Rides through power glitches and the switch to a power bank or generator. **10 Ah at 3.7 V is ~37 Wh: 6–8 hours for this stack, not a night.** The pass-through USB-C PD power bank (20 Ah class) or a 12 V LiFePO4 + buck is the real supply; the HAT is the bridge. Must deliver 5 V/5 A; verify. |
| Staff wifi (AP) | [ALFA AWUS036ACHM](https://alfa-network.eu/awus036achm) (MediaTek MT7610U, one RP-SMA antenna, 2.4/5 GHz, 1T1R), mounted inside the enclosure, antenna connector to a bulkhead feedthrough | In-tree `mt76x0u` driver with full hostapd support; one external antenna through the enclosure; ~0.35 A. Alternative for 2.4 GHz only: AWUS036NHA (Atheros AR9271, `ath9k_htc`). |
| Uplink wifi (STA) | A second, identical AWUS036ACHM, same mounting | One model, one driver, one spare on the shelf |
| Onboard wifi/BT | **Disabled** (`dtoverlay=disable-wifi`, `dtoverlay=disable-bt`) | Poor antenna, shares with Bluetooth, and it must never grab an interface name |
| LoRa | A MeshCore **companion** on USB inside the box: **Heltec Mesh Node T096** (nRF52840 + SX1262 + GNSS, USB-C, native CDC) with companion firmware; U.FL→SMA pigtail to the 868 MHz feedthrough, GNSS patch inside; mounted so the USB-C port carries no load (TwinOak's own mount). Alternative: RAK4631 on a WisBlock base. | The hub speaks the companion protocol over USB CDC (`docs/architecture-v2.md`, P4-04). **Not** the RAK6421 + RAK13302 HAT: that is a bare SX1262 on SPI made for `meshtasticd`; MeshCore has no Linux-native node, so using it would mean porting the whole MeshCore stack. Its 1 W PA buys nothing legally in DK (869.4–869.65 MHz: 500 mW ERP; the standard is 22 dBm). |
| RTC battery | The Pi 5's RTC coin cell (ML2020 on the J5 connector) | The box must keep time through a power cut; see also the GNSS note below |
| Cooling | Active cooler for the Pi 5 | Closed enclosure, continuous load |
| Enclosure | With three antenna feedthroughs (868 MHz, wifi AP, wifi uplink), the LED visible, ports labelled | Antennas apart; the two wifi antennas never side by side on the same band |
| Power bank | USB-C PD, 20 Ah class, pass-through charging | 1–2 days of this stack; also the UPS for the UPS |

## Settings that follow

- `config.txt`: `dtoverlay=disable-wifi`, `dtoverlay=disable-bt`, `usb_max_current_enable=1`
  (a UPS HAT on GPIO negotiates no PD, so the Pi would otherwise cap USB at 600 mA; with the
  flag 1.6 A — two wifi adapters + the companion ≈ 0.85 A), PCIe enabled for the NVMe,
  `dtparam=watchdog=on`.
- udev: the two wifi adapters are named by **USB port path**, not by MAC or order:
  `wlan-ap` and `wlan-up`. The ports are labelled inside the enclosure accordingly; swapping
  the plugs swaps the roles, deterministically.
- Ports: the two wifi adapters in the **USB 3 ports** (blue), the T096 in a **USB 2 port**
  (black). The known USB 3 interference in the 2.4 GHz band comes from SuperSpeed signalling,
  which only happens when a USB 3 device is active — the AWUS036ACHM is a USB 2.0 device, so
  nothing in this box signals SuperSpeed. The rule that follows: **never plug a USB 3 device
  (stick, SSD) into the box while it is operating.** The udev port paths for `wlan-ap` /
  `wlan-up` are the two blue ports; `/dev/meshcore` is matched by the T096's USB ids, not its
  port.
- AP on **5 GHz, channels 36–48** (non-DFS), `country_code=DK`, WPA2-PSK; 2.4 GHz only as a
  configured fallback. Uplink on whatever the existing WLAN uses.
- The companion appears as `/dev/ttyACM*`; a udev rule names it `/dev/meshcore` by vendor/
  product/serial so the hub's `BCENTRAL_RADIO=serial:/dev/meshcore` never changes.
- **Presence button**: the Pi 5's onboard power button is the "I am holding the box" proof for
  setup and factory reset (`docs/security.md`); the enclosure gets a hole over it or an
  external momentary button on the Pi 5's **J2** 2-pin header (the same signal), labelled.
  `logind` ignores it as a power key; what the firmware does on a second or a long press is
  verified on the real Pi (P4-08) and written into the wizard's text.

## Power budget (indicative)

| Load | Typical | Peak |
| --- | --- | --- |
| Pi 5 + NVMe, hub idle–light | 3.5 W | 6 W |
| 2 × AWUS036ACHM | 1.5 W | 3.5 W |
| Companion radio (TX bursts) | 0.3 W | 1 W |
| Active cooler | 0.3 W | 0.5 W |
| **Total** | **~5.5 W** | **~11 W** |

37 Wh (UPS HAT pack) ≈ 6–7 h; 74 Wh (20 Ah bank) ≈ 13 h; both together ≈ 20 h at typical
load. For "a night and a day", a second bank or a 12 V LiFePO4 pack.

## Time without an uplink

A box with no internet has no time source but its RTC. The T096's GNSS disciplines the
companion's clock, and the companion protocol exposes that clock (`CMD_GET_DEVICE_TIME`); the
hub reads it once a minute and the box agent feeds it to `chrony` as a `SOCK` reference clock
(`refid GNSS`), so the box's `clockTrust` stays `ntp`-class offline and the laptops at the table
take their clock from the box (built by P4-15: `contract/sync-protocol.md` "Time",
`box/README.md`, `hub/README.md`). The companion protocol the hub speaks reports no GNSS fix, so
a reading is believed only within 2 s of the RTC-backed clock until a firmware frame says
otherwise; the RTC battery is therefore what makes the GNSS clock usable after a long power cut.

## Open

- Verify the DFRobot HAT's real continuous output under the Pi 5's 5 V/5 A requirement.
- Whether the companion board should be one of TwinOak's own (RAK4630 adapter) for a cleaner
  internal mount, or a stock WisBlock base for zero fabrication.
