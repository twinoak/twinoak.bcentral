# The box's enclosure

Two ways to house the same electronics:

- **Printed** ([`printed/`](printed/)): a tray and a lid that print on any 220 × 220 mm
  single-colour printer, no supports, PETG. About €630 all in, almost all of it electronics.
- **Peli 1400** ([`peli/`](peli/)): a Peli 1400 without foam, Peli's 1400PF panel frame, and a
  custom 3 mm aluminium (or acrylic) top panel carrying every connector; the electronics hang
  under it on a chassis plate. About €885. (The 1450 was the first choice; the 1400 has nearly
  the same base depth, 102 against 108 mm, and the parts fit its smaller footprint. A 1450
  is still the case to move to if more hardware goes in, an LTE modem for instance.) Waterproof with the lid shut, crush-proof, and the
  connectors and antennas are on the panel.

The list of parts is [`BOM.md`](BOM.md) (common to both) plus one list per enclosure. All
dimensions are parametric: [`src/params.py`](src/params.py) holds the measurements,
[`src/enclosure.py`](src/enclosure.py) the layout. The files to print and cut are generated
and committed next to each version (STL to print, STEP for CAD, DXF to laser-cut).

| | |
| --- | --- |
| ![Printed tray](renders/printed-tray-3d.png) | ![Printed lid, inside](renders/printed-lid-3d.png) |
| ![Display retainer](renders/epaper-retainer.png) | |
| ![Peli 1400 top panel](renders/peli-panel-top.png) | ![Peli chassis plate](renders/peli-chassis-top.png) |

**First pass, not yet fitted.** Several dimensions come from datasheets or estimates and are
marked `VERIFY` in `params.py`; [`BOM.md`](BOM.md) has the checklist. Print a lid and tray,
or cut the panel in MDF or cardboard, and fit the real parts before ordering aluminium.

## What goes in, and where

```
                  wifi AP antenna              LoRa 868     GNSS                wifi uplink antenna
                        │                         │          │                         │
  ┌─────────────────────┴─────────────────────────┴──────────┴─────────────────────────┴───┐
  │  ALFA (wlan-ap) ── 0.2 m USB ─┐                                ┌─ 0.2 m USB ── ALFA (wlan-up)
  │                               │   ┌────────────────────────┐   │                       │
  │                               └──►│ X1001 NVMe   (top)     │◄──┘                       │
  │   T096 companion ── USB ─────────►│ Pi 5 + Active Cooler   │◄── USB-A panel (backup)   │
  │   e-paper 5" ── SPI ─────────────►│ X1202 UPS, 4 × 18650   │◄── USB-C / DC panel (power)
  │   button ── J2,  LED ── GPIO13 ──►│        (bottom)        │◄── RJ45 panel             │
  │                                   └────────────────────────┘                           │
  └────────────────────────────────────────────────────────────────────────────────────────┘
```

The stack is four boards high: the X1202 UPS with its cells at the bottom, the Pi on its pogo
pins, the Active Cooler, and the X1001 NVMe board over the cooler. It needs nothing from the
40-pin header except what the display and the LED use.

Which way up the e-paper panel sits in the lid is the lid's decision, not the software's: the
box draws the picture as Waveshare's demo has it, and `display.rotation` 180 in the box's
configuration turns it half a turn (P5-18, `box/README.md`). Whichever lid is built, write the
value it needs here.

## RF

- **Two wifi antennas as far apart as the box allows**, on opposite walls (printed) or
  opposite ends of the panel (Peli): the AP and the uplink can share a band, and 200–230 mm
  of separation plus the box between them is the cheap part of isolation. The AP runs on
  5 GHz channel 36 and the uplink on whatever the existing network uses.
- **LoRa and GNSS** antennas sit between the two wifi antennas, LoRa nearest the middle.
  868 MHz is far from both wifi bands; the GNSS antenna is active and wants sky.
- **No antenna inside a metal box.** On the Peli panel all four antennas are external,
  screwed onto bulkhead connectors; the T096's built-in GNSS antenna is switched off in
  favour of the external one (BOM C14). In the printed box the internal GNSS antenna works if
  the box sees sky through plastic, and the external one is optional.
- **An aluminium panel is a ground plane**, which is good for the bulkheads: each connector's
  body bonds to it, so the cable shields are grounded at the wall. Powder coat or anodising
  insulates, so mask a ring around every bulkhead hole on the inside before coating (the
  engrave DXF does not; tell the coater), or scrape it. Acrylic panels work too, with no
  shielding and no ground for the bulkheads.
- **USB 3 noise**: both wifi adapters and the T096 are USB 2 devices, so nothing signals
  SuperSpeed next to the 2.4 GHz radios. The backup stick goes in a **black** port.

## Heat

The box runs at about 5.5 W typical, 11 W peak. The printed box has slots low on both sides
and over the cooler in the lid, so air comes in low and goes out the top. The Peli box is
sealed when the lid is shut: it is meant to run with the lid open (antennas on the panel make
that the normal state), with the panel's vent slots over the stack; with the lid shut the box
survives storage and transport, not a long session in the sun. For a box that must run
shut, set the vent count to 0, cut the panel without slots, and fit a Peli pressure valve
— it still will not shed 11 W for long in summer.

## Rebuilding the files

```
pip install cadquery==2.8.0 matplotlib ezdxf    # on any desktop; not on the box
cd hardware/enclosure/src
python build.py      # STL, STEP, DXF into ../printed and ../peli
python render.py     # the PNGs in ../renders
python bom.py        # the tables in the BOM files, from the CSVs
```

The STL/STEP/DXF files are committed so nobody needs CadQuery to print or cut one.

## Licence

The enclosure design (this directory) is licensed under the **CERN Open Hardware Licence
Version 2 – Permissive** ([`LICENSE`](LICENSE), SPDX `CERN-OHL-P-2.0`); the software in the
rest of the repository stays MIT. Peli, Raspberry Pi, ALFA, Heltec, Waveshare, Geekworm and
DFRobot are trademarks of their owners; their products are referred to, not included.
