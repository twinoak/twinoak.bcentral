# Peli 1400 enclosure

A Peli 1400 without foam (interior 300 × 225 mm, base 102 mm, lid 30 mm), the 1400PF Special
Application Panel Frame, and a custom top panel
that carries every connector, the antennas, the display, the button and the LED. The
electronics hang under the panel on a chassis plate, so the whole box lifts out of the case
in one piece. Parts list: [`BOM.md`](BOM.md) on top of the [core list](../BOM.md).

| File | What |
| --- | --- |
| `peli-1400-top-panel.dxf` | The panel's cutting outline, about 307 × 230 mm (estimated, see below), holes and slots, mm. Cut from 3 mm aluminium 5052 (laser or water jet) or 3 mm acrylic. |
| `peli-1400-top-panel-engraving.dxf` | The labels, as outlines: laser engraving, or the artwork for a screen print. |
| `peli-1400-top-panel.step` / `.stl` | The panel in 3D, for checking in CAD or printing a test panel in sections. |
| `peli-1400-chassis-plate.dxf` / `.step` / `.stl` | The chassis plate, 250 × 170 mm, 2 mm aluminium (or printed in PETG in two halves). |

![Top panel](../renders/peli-panel-top.png)

## Panel layout

All positions from the panel's centre, +y towards the hinge:

- **Antennas along the hinge edge**: wifi AP (RP-SMA) far left, LoRa 868 and GNSS (SMA) in the
  middle, wifi uplink (RP-SMA) far right — the two wifi antennas 230 mm apart.
- **Status group, left**: the 5" e-paper window, the presence button and the status LED under it.
- **I/O along the front edge, right**: USB-C 5 V/5 A, DC 12 V, Ethernet, the backup USB-A.
- **Vents** over the stack, right of centre. Set `PELI_VENTS["n"] = 0` for a closed panel.
- Everything behind the panel stays inside the frame's opening (estimated 278 × 200 mm).

## Before cutting

- **The panel's outline is estimated.** No 1400PF drawing was read yet: the outline
  (`PELI_PANEL_W`, `PELI_PANEL_D`, `PELI_PANEL_R`), the frame's opening and the ten insert
  holes (`PELI_PANEL_HOLES`, `PELI_PANEL_HOLE_D`) were scaled from the 1450PF drawing. Get
  the 1400PF DXF from Peli's CAD downloads, put its numbers into `src/params.py`, rebuild,
  and lay the result over Peli's DXF before ordering.
- Fit the panel parts' bodies behind the panel against the chassis: the M22 feed-throughs
  are deep.
- Order the cut with the hole diameters as drawn; powder coat after cutting, masking a ring
  around each bulkhead hole on the inside (see the RF notes in [`../README.md`](../README.md)).

## Assembly

1. Fit the frame into the case with its O-ring and four self-tapping screws (Peli's
   instructions), the ten brass inserts pressed into the frame.
2. On the panel: the bulkheads, button, LED holder, feed-throughs; the 5" e-paper panel face
   down on the window, the printed retainer (`../printed/epaper-5in-retainer.stl`) over it and
   four M2.5 × 10 through panel and retainer, the Driver HAT on the retainer's back. Four M3 hangers on the panel's four inner holes:
   two M3 × 40 standoffs each, 80 mm in total.
3. On the chassis plate: four M2.5 × 10 brass standoffs and the stack (X1202 + cells, Pi 5,
   Active Cooler, X1001 + SSD) under the panel's vents; the two wifi adapters and the T096 in
   their cradles, cable-tied through the plate's slots.
4. Hang the chassis on the hangers, wire everything (as for the printed box), and screw the
   panel onto the frame's inserts.
5. Antennas screw on outside. **Unscrew them before shutting the lid** — the lid has 30 mm
   of depth. Check that the button, the LED holder and the connector caps fit under it. Run the
   box with the lid open.
6. Route the wifi antenna extensions short: in the 1400, 0.3 m RP-SMA extensions are easier
   than coiling the 1 m ones from the core list.
