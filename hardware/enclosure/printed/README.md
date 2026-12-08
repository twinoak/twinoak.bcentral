# Printed enclosure

A tray (200.8 × 140.8 × 96.4 mm) and a lid, each printed in one piece on a 220 × 220 mm bed
with no supports, plus three small cradles. Parts list: [`BOM.md`](BOM.md) on top of the
[core list](../BOM.md).

| File | Print |
| --- | --- |
| `printed-tray.stl` | Open side up. 0.2 mm layers, 3 walls, 20 % gyroid, PETG. The wall holes are round and print fine without supports. About 8 h. |
| `printed-lid.stl` | **Outside face down** on a smooth or textured sheet: that face is the outside of the box. 0.2 mm, 3 walls, 30 %. The name is debossed into the outside. |
| `wifi-adapter-cradle.stl` × 2, `t096-cradle.stl` × 1 | Flat side down, 0.2 mm, 100 %. |
| `epaper-5in-retainer.stl` | Back face down (pocket up), 0.2 mm, 100 %. Holds the 5" panel against the lid's window. |

PLA works for an indoor box but softens in a car in summer; PETG or ASA for a box that lives
in a kit.

## Layout

- **Rear wall**: USB-C power, DC power, Ethernet and the backup-stick USB-A low; LoRa and
  GNSS SMA high, at the right.
- **Side walls**: one wifi antenna each (RP-SMA), as far apart as the box allows, and vents low.
- **Lid**: the 5" e-paper window towards the front, the presence button and status LED at the
  rear right, vents over the rear half of the stack (the display covers the front half; the
  tray is 94 mm deep inside so the retainer and driver board clear the cooler).
- **Floor**: four countersunk holes for the stack's brass standoffs, screwed from below, and
  cable-tie slots under the three cradles in a column to the right of the stack.

## Assembly

1. Screw four M2.5 × 10 brass standoffs to the floor from below. Build the stack on them:
   X1202 with its cells, Pi 5 on the pogo pins, Active Cooler, X1001 and SSD on top (the
   X1202's and X1001's own standoffs join them).
2. Fit the panel parts into the walls, nuts inside. Lead the USB-C and DC to the X1202, the
   USB-A to a black port, the Ethernet to the Pi.
3. Each wifi adapter on its 0.2 m extension into a blue port, its RP-SMA extension to its
   side wall; the T096 on its right-angle cable into the other black port, its two IPEX
   pigtails to the rear-wall SMAs. Cradles over the slots, cable ties up through one slot,
   over the part, down the other.
4. The 5" panel face down into the lid's window, the retainer over it (pocket on the glass,
   the flat cable out through its slot), four M2.5 × 8 through lid and retainer. The Driver
   HAT on the retainer's back (VHB tape or two cable ties), its 9-pin lead to the Pi's header
   pins (`BOM.md`, GPIO table). Handle the raw panel by its edges. The button's two wires to J2 (a 2-pin header soldered into J2), the LED with its
   330 Ω to GPIO13 and GND.
5. Lid on, four M3 × 12 self-tappers into the corner bosses.
