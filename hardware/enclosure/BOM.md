# BCentral box — bill of materials

Everything that goes into a box, whichever enclosure it goes in. Each enclosure adds its own
list: [`printed/BOM.md`](printed/BOM.md) and [`peli/BOM.md`](peli/BOM.md) (Peli 1400).

Prices are in **EUR excluding VAT**, as of **2026-12-08**. TME prices are TME's net prices for
Denmark at the quantity shown; Berrybase lists prices with German VAT (19 %), divided out
here; everything marked *est.* is an estimate for a part with no single obvious source.
Shipping is not included. The CSV files are the source of truth for every number; the tables
below are generated from them by `python src/bom.py`.

## Totals

<!-- GENERATED from the three CSVs by src/bom.py; edit the CSV -->

| Build | Core | Enclosure | Total |
| --- | ---: | ---: | ---: |
| Printed | 614.46 | 12.30 | **626.76** |
| Peli 1400 | 614.46 | 270.88 | **885.34** |

<!-- END GENERATED -->

The core includes the PSU, a backup stick and the power bank that lives in the kit, about
€60 of the total. The two wifi adapters were already ordered on 2026-12-05.

## Core parts (both enclosures)

<!-- GENERATED from bom-core.csv by src/bom.py; edit the CSV -->

| Ref | Qty | Item | Part | Where | € each | € line | Price basis | Notes |
| --- | ---: | --- | --- | --- | ---: | ---: | --- | --- |
| C1 | 1 | Raspberry Pi 5 8 GB | SC1432 | [TME SC1432](https://www.tme.eu/dk/en/katalog/?queryPhrase=SC1432) | 161.07 | 161.07 | TME DK net 2026-12-08 |  |
| C2 | 1 | Raspberry Pi 5 Active Cooler | SC1148 | [TME SC1148](https://www.tme.eu/dk/en/katalog/?queryPhrase=SC1148) | 4.51 | 4.51 | TME DK net 2026-12-08 |  |
| C3 | 1 | RTC battery ML2020 with J5 lead | SC1163 | [TME SC1163](https://www.tme.eu/dk/en/katalog/?queryPhrase=SC1163) | 4.60 | 4.60 | TME DK net 2026-12-08 |  |
| C4 | 1 | UPS board under the Pi: DFRobot FIT0992 (= Geekworm X1202) 4x18650 5.1 V/5 A pogo-pin | FIT0992 | [TME DF-FIT0992](https://www.tme.eu/dk/en/katalog/?queryPhrase=DF-FIT0992) | 69.03 | 69.03 | TME DK net 2026-12-08 | Fuel gauge MAX17043-class at I2C 0x36 (the agent's existing reader); power-loss signal on GPIO6 (high = power present; from the vendor's scripts and read by the agent since P5-13); charge control GPIO16 level VERIFY |
| C5 | 4 | 18650 cell unprotected flat-top 3500 mAh (one batch) | LG INR18650-MJ1 | [TME ACCU-INR18650-MJ1](https://www.tme.eu/dk/en/katalog/?queryPhrase=ACCU-INR18650-MJ1) | 6.91 | 27.64 | TME DK net 2026-12-08 (2+) | Buy 4 from one batch; unprotected cells are what the X1202 expects |
| C6 | 1 | NVMe board on top of the Pi: Geekworm X1001 (PCIe FFC; fits under the Active Cooler) | X1001 | geekworm.com | 14.00 | 14.00 | est. | Replaces the Pimoroni NVMe Base (it sits under the Pi where the UPS now is) |
| C7 | 1 | NVMe SSD 256 GB M.2 2230/2242 |  | any | 30.00 | 30.00 | est. |  |
| C8 | 2 | Wifi adapter ALFA AWUS036ACS (RTL8811AU 0bda:0811) | AWUS036ACS | alfa-network.eu | 21.00 | 42.00 | est. net | Listed 24.95 incl. VAT; two are already ordered |
| C9 | 2 | USB 2.0 A-male/A-female extension 0.2 m (wifi adapters off the Pi's ports) | Delock 87967 | [TME DELOCK-87967](https://www.tme.eu/dk/en/katalog/?queryPhrase=DELOCK-87967) | 17.62 | 35.24 | TME DK net 2026-12-08 | Any short shielded USB 2.0 extension does (about 3 EUR) |
| C10 | 1 | MeshCore companion Heltec Mesh Node T096 868 MHz (nRF52840 + SX1262 + GNSS) | T096 | heltec.org | 14.00 | 14.00 | est. (USD 15.90) |  |
| C11 | 1 | USB-A to right-angle USB-C cable 0.3 m (T096) | CU0137 | [TME CU0137](https://www.tme.eu/dk/en/katalog/?queryPhrase=CU0137) | 2.77 | 2.77 | TME DK net 2026-12-08 |  |
| C12 | 1 | Waveshare 5inch e-Paper HAT: 960x552 black/white raw panel + e-Paper Driver HAT, SPI | 5inch e-Paper HAT | Waveshare | 30.00 | 30.00 | est. (US 25.99-34.99 USD) | Out of stock at Waveshare on 2026-12-08: check Berrybase, Botland and other EU resellers. Optional (the box works without it); the 2.9inch e-Paper Module (296x128, Berrybase EINKM-29, about 14 EUR) remains a supported fallback |
| C13 | 1 | 868 MHz antenna SMA (external) | Linx ANT-868-CW-RCS-SMA | [TME ANT-868-CW-RCS-SMA](https://www.tme.eu/dk/en/katalog/?queryPhrase=ANT-868-CW-RCS-SMA) | 8.12 | 8.12 | TME DK net 2026-12-08 | Or ANT-868-CW-HWR-SMA; keep the T096 at 22 dBm (DK 500 mW ERP) |
| C14 | 1 | GNSS antenna active SMA magnetic 2 m | ESOL | [TME ANT.GPS.SMA-A/2M](https://www.tme.eu/dk/en/katalog/?queryPhrase=ANT.GPS.SMA-A%2F2M) | 10.50 | 10.50 | TME DK net 2026-12-08 | External GNSS needs the T096's resistor moved from the LDS antenna to the IPEX path VERIFY; active-antenna bias VERIFY |
| C15 | 2 | IPEX(U.FL) to SMA-female bulkhead pigtail 0.2 m (LoRa and GNSS) | ONTECK | [TME IPEX-SMA-200](https://www.tme.eu/dk/en/katalog/?queryPhrase=IPEX-SMA-200) | 1.60 | 3.20 | TME DK net 2026-12-08 |  |
| C16 | 2 | RP-SMA male to RP-SMA female bulkhead extension 1 m (wifi adapters to the wall) | Delock 90443 | [TME DELOCK-90443](https://www.tme.eu/dk/en/katalog/?queryPhrase=DELOCK-90443) | 11.60 | 23.20 | TME DK net 2026-12-08 | The ALFA antennas screw on outside; bulkhead nut and thread length VERIFY. In the Peli 1400 a 0.3 m extension is easier to route (coil the 1 m otherwise) |
| C17 | 1 | Presence pushbutton 16 mm IP67 momentary (to the Pi 5's J2 power-button header) | EAO 92-443.600 | [TME 92-443.600](https://www.tme.eu/dk/en/katalog/?queryPhrase=92-443.600) | 6.62 | 6.62 | TME DK net 2026-12-08 |  |
| C18 | 1 | Panel LED holder 5 mm IP67 | SIGNAL-CONSTRUCT SML1089 | [TME SML1089](https://www.tme.eu/dk/en/katalog/?queryPhrase=SML1089) | 5.14 | 5.14 | TME DK net 2026-12-08 |  |
| C19 | 1 | LED 5 mm green | HLMP-3507-D00B2 | [TME HLMP-3507-D00B2](https://www.tme.eu/dk/en/katalog/?queryPhrase=HLMP-3507-D00B2) | 1.30 | 1.30 | TME DK net 2026-12-08 | 330 ohm in series from GPIO13 |
| C20 | 1 | USB-C panel feed-through M22 (power in) | ONPOW USBC-02-BK | [TME USBC-02-BK](https://www.tme.eu/dk/en/katalog/?queryPhrase=USBC-02-BK) | 16.41 | 16.41 | TME DK net 2026-12-08 | 5 V/5 A rating VERIFY; a short USB-C cable inside to the X1202 |
| C21 | 1 | DC 5.5/2.1 panel socket (6-18 V in) | NINIGI PC-GM2.1 | [TME PC-GM2.1](https://www.tme.eu/dk/en/katalog/?queryPhrase=PC-GM2.1) | 3.13 | 3.13 | TME DK net 2026-12-08 | Wire to a DC5521 plug into the X1202 |
| C22 | 1 | USB-A panel feed-through (backup stick) | Amphenol USBAPSCC2205A | [TME USBAPSCC2205A](https://www.tme.eu/dk/en/katalog/?queryPhrase=USBAPSCC2205A) | 17.78 | 17.78 | TME DK net 2026-12-08 | To the Pi's free black USB 2 port; never a blue port |
| C23 | 1 | RJ45 panel feed-through IP67 | Amphenol LTW RCM-5SPFFV-SCU7001 | [TME RCM-5SPFFV-SCU7001](https://www.tme.eu/dk/en/katalog/?queryPhrase=RCM-5SPFFV-SCU7001) | 13.71 | 13.71 | TME DK net 2026-12-08 | Cheaper: RCP-5SPFFH-SSM7001 7.61 |
| C24 | 1 | Raspberry Pi 27 W USB-C PSU EU | SC1408 | [TME SC1408](https://www.tme.eu/dk/en/katalog/?queryPhrase=SC1408) | 10.58 | 10.58 | TME DK net 2026-12-08 |  |
| C25 | 8 | Brass standoff M2.5 x 10 female-female | DREMEC TFF-M2.5X10/DR112 | [TME TFF-M2.5X10/DR112](https://www.tme.eu/dk/en/katalog/?queryPhrase=TFF-M2.5X10%2FDR112) | 0.24 | 1.91 | TME DK net 2026-12-08 (10+) | Plus M2.5 x 6 screws |
| C26 | 1 | USB stick 32-64 GB USB 2.0 (backups) |  | any | 6.00 | 6.00 | est. |  |
| C27 | 1 | Wire, heat-shrink, cable ties, J2 2-pin header, 330 ohm, Dupont leads, USB-C 5 A cable 0.3 m |  | any | 12.00 | 12.00 | est. |  |
| C28 | 1 | Power bank USB-C PD 20 Ah class with pass-through charging (in the kit outside the box) |  | any | 40.00 | 40.00 | est. |  |
| | | **Total** | | | | **614.46** | of which estimated: 188.00 | |

<!-- END GENERATED -->

## Choices behind the list

- **UPS under the Pi, NVMe on top.** The DFRobot FIT0992 is Geekworm's X1202 sold by DFRobot:
  four unprotected 18650 cells under the Pi on pogo pins, 5.1 V/5 A out, USB-C (5 V/5 A) or
  6–18 V DC in. It does not use the 40-pin header, so the e-paper display and the LED still
  have their GPIOs, and the Pi's own USB-C stays free. Its fuel gauge sits at I2C 0x36, the
  address the box agent already reads. The X1001 NVMe board goes on top (it fits under the
  Active Cooler with the 30 mm FFC); the Pimoroni NVMe Base from the earlier list sat under
  the Pi, where the UPS is now. 4 × 3500 mAh × 3.6 V ≈ 50 Wh, about **8 hours** at the box's
  typical 5.5 W after conversion losses, against 6–7 h with the old 10 Ah LiPo, and a power bank on the DC or USB-C
  input carries it further.
- **Wifi adapters on 0.2 m extensions.** The two ALFA dongles do not fit side by side in the
  Pi's stacked USB ports, and a cable gets them away from the Pi and from each other. Their
  antennas go to the case wall on 1 m RP-SMA extensions, **on opposite sides** of the box.
- **External GNSS.** Under a metal panel the T096's built-in GNSS antenna sees nothing; the
  board's GNSS path is switched to its IPEX connector by moving a resistor (Heltec's
  documentation for the T096, VERIFY on the board) and an active magnetic antenna goes on the
  panel. In the printed box the internal antenna works through plastic if the box sits by a
  window, so the external one is optional there.
- **LoRa power.** The T096 can do 28 dBm; in Denmark 869.4–869.65 MHz allows 500 mW ERP, and
  MeshCore's standard 22 dBm is what the box runs.
- **The presence button is the Pi 5's own power button**, wired to the J2 header: a short
  press is the "I am holding the box" proof (`box/agent/box_presence.py` reads KEY_POWER and
  needs no change), and the same button switches a box on after a battery shutdown.
- **The panel LED** on GPIO13 (`dtoverlay=gpio-led`), driven by `box-led` next to the Pi's own
  ACT LED (P5-13).
- **The e-paper display** is optional, about €30: the **Waveshare 5inch e-Paper HAT**
  (960 × 552 black/white, active area 110.6 × 62.7 mm, full refresh 1.8 s, SPI), readable
  from across the table, with room for a wifi QR code several centimetres wide. It is a raw
  panel on a flat cable to Waveshare's e-Paper Driver HAT; the HAT cannot sit on the Pi's
  header (the X1001 is there), so it is wired with its 9-pin lead and fixed to the back of
  the printed retainer that holds the panel against its window. It keeps its picture with the
  power off. P5-13 drives it. **It was out of stock at Waveshare on 2026-12-08**; the 2.9"
  module (296 × 128, about €14) fits the same pins and stays supported as a fallback.

## GPIO and header use

| Signal | Pi 5 pin | Used by |
| --- | --- | --- |
| Presence button | J2 header (PWR_BUT) | box-presence (KEY_POWER) |
| Panel LED (+330 Ω) | GPIO13 (pin 33) | box-led via `dtoverlay=gpio-led` |
| e-paper SPI MOSI / SCLK / CS (Driver HAT's 9-pin lead) | GPIO10 / 11 / 8 (pins 19 / 23 / 24) | box-display, `dtparam=spi=on` |
| e-paper DC / RST / BUSY / PWR | GPIO25 / 17 / 24 / 18 (pins 22 / 11 / 18 / 12) | box-display (Waveshare's defaults) |
| UPS fuel gauge | I2C1 SDA/SCL (GPIO2/3) via pogo pins, 0x36 | box agent (exists) |
| UPS power-loss detect | GPIO6 (pin 31), high = input power present, low = lost (from Geekworm's `pld.py`; `docs/box-hardware.md`) | box agent (P5-13); confirm on the board |
| UPS charge control | GPIO16 (pin 36) | left alone (charging on) VERIFY |

GPIO5, 12, 19–23, 26 and 27 stay free.

## USB use

| Port | What |
| --- | --- |
| A blue USB 3 port | `wlan-ap` adapter on its 0.2 m extension |
| The other blue USB 3 port | `wlan-up` adapter on its 0.2 m extension |
| A black USB 2 port | T096 companion |
| The other black USB 2 port | panel USB-A for the backup stick (P5-12) |

Which blue port is `wlan-ap` is fixed by `box/udev/70-bcentral-wifi.rules` (by port path);
find it once on the real box and label both extensions.

## Fitting checklist (before cutting metal)

Values in [`src/params.py`](src/params.py) marked `VERIFY` are taken from datasheets, a
drawing read off a screen, or estimated. Check them on the real parts:

1. X1202 footprint, its stack height with the Pi, cooler, X1001 and SSD, and where the Pi's
   hole pattern sits on it (`STACK_*`).
2. ALFA AWUS036ACS body size (`ALFA_*`); the 5" panel's active area offset within its
   outline and where its flat cable leaves (`EPD_VIEW_OFFSET`, `EPD_FPC_W`).
3. Panel hole diameters for the LED holder, the USB-A, RJ45 and DC feed-throughs (`HOLE`),
   and the depth each body needs behind the panel.
4. Peli 1400PF: the panel outline, corner radius, frame opening, the ten insert positions and
   the insert screw size — all estimated so far — from Peli's 1400PF DXF (CAD downloads).
5. The X1202's power-loss pin on the real board (GPIO6, high = power present, is from the
   vendor's scripts), the level of its charge-control pin, and whether a 5 A rating holds
   through the USB-C panel feed-through.
6. The T096 GNSS resistor and whether the IPEX GNSS port feeds an active antenna.
