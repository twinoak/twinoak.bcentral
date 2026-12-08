# SPDX-License-Identifier: CERN-OHL-P-2.0
"""The BCentral box enclosures as CadQuery models.

`python build.py` (next to this file) exports every part to ../printed/ and ../peli/ as STL,
STEP and (for flat parts) DXF, and renders previews to ../renders/. Measurements live in
params.py; the layout (where each part goes) lives here.
"""
import cadquery as cq

from params import *  # noqa: F401,F403 -- one namespace of dimensions, on purpose

# ---------------------------------------------------------------------------------------------
# Peli 1400: the panel layout, centred coordinates (x along the case's 300 mm, y along 225 mm,
# +y towards the hinge). Antennas along the hinge edge, the wifi pair at opposite ends; the
# status group left; power, Ethernet and the backup stick along the front edge.
# ---------------------------------------------------------------------------------------------
PELI_LAYOUT = {
    # name: (kind, x, y, label)
    "ant_ap":   ("rpsma", -115.0, 85.0, "WIFI AP"),
    "ant_lora": ("sma",    -30.0, 85.0, "LORA 868"),
    "ant_gnss": ("sma",     30.0, 85.0, "GNSS"),
    "ant_up":   ("rpsma",  115.0, 85.0, "WIFI UPLINK"),
    "button":   ("button", -115.0, -45.0, "PRESENCE"),
    "led":      ("led",    -82.0, -45.0, "STATUS"),
    "usbc":     ("usbc",   -20.0, -80.0, "5V 5A"),
    "dc":       ("dc",      12.0, -80.0, "12V"),
    "rj45":     ("rj45",    45.0, -80.0, "ETHERNET"),
    "usba":     ("usba",    82.0, -80.0, "BACKUP"),
}
PELI_EPD_CENTRE = (-62.0, 20.0)                # the display panel, under the window
PELI_TITLE = (-68.0, -85.0)
PELI_VENTS = dict(x=70.0, y=5.0, n=7, pitch=9.0, slot_w=3.5, slot_l=42.0)
# On the chassis plate: the stack under the vents; (x, y, width) for the two wifi adapters and
# the T096 on the left half; two pass-throughs for cable bundles.
PELI_CHASSIS_CRADLES = [(-75.0, 45.0, ALFA_W), (-75.0, -5.0, ALFA_W), (-75.0, -55.0, T096_W)]
PELI_CHASSIS_PASS = [(-10.0, 60.0), (-10.0, -60.0)]


def _tie_slots(cx, cy, width):
    """Four slots for two cable ties around a cradle centred at (cx, cy) holding a part
    `width` wide: just outside the cradle's walls, under its two tie grooves."""
    dy = width / 2 + CRADLE_WALL + 1.6
    return [(cx + dx, cy + sy * dy) for dx in (-CRADLE_TIE_X, CRADLE_TIE_X) for sy in (-1, 1)]


def _rounded_plate(w, d, t, r):
    return cq.Workplane("XY").rect(w, d).extrude(t).edges("|Z").fillet(r)


def peli_panel():
    """The top plate that screws onto the 1400PF frame. Cut from 3 mm aluminium (painted or
    anodised) or 3 mm acrylic; the DXF is the cutting file."""
    p = _rounded_plate(PELI_PANEL_W, PELI_PANEL_D, PELI_PANEL_T, PELI_PANEL_R)
    top = p.faces(">Z").workplane(centerOption="CenterOfBoundBox")
    p = top.pushPoints(PELI_PANEL_HOLES).hole(PELI_PANEL_HOLE_D)
    for kind, x, y, _ in PELI_LAYOUT.values():
        p = p.faces(">Z").workplane(centerOption="CenterOfBoundBox").center(x, y).hole(HOLE[kind])
    # The display window and the module's four screws.
    ex, ey = PELI_EPD_CENTRE
    p = (p.faces(">Z").workplane(centerOption="CenterOfBoundBox")
         .center(ex + EPD_VIEW_OFFSET[0], ey + EPD_VIEW_OFFSET[1])
         .rect(EPD_VIEW_W, EPD_VIEW_D).cutThruAll())
    p = (p.faces(">Z").workplane(centerOption="CenterOfBoundBox")
         .pushPoints([(ex + hx, ey + hy) for hx, hy in EPD_HOLES]).hole(2.7))
    # Hangers for the chassis plate (M3 standoffs).
    p = p.faces(">Z").workplane(centerOption="CenterOfBoundBox").pushPoints(PELI_HANGERS).hole(3.2)
    # Vent slots over the stack's cooler (optional: set n=0 for a closed panel).
    v = PELI_VENTS
    pts = [(v["x"] + (i - (v["n"] - 1) / 2) * v["pitch"], v["y"]) for i in range(v["n"])]
    if v["n"]:
        p = (p.faces(">Z").workplane(centerOption="CenterOfBoundBox").pushPoints(pts)
             .slot2D(v["slot_l"], v["slot_w"], 90).cutThruAll())
    return p


def peli_panel_engraving():
    """Labels for laser engraving or screen print, as outlines (a separate DXF layer)."""
    w = cq.Workplane("XY")
    out = None
    for kind, x, y, label in PELI_LAYOUT.values():
        dy = -(HOLE[kind] / 2 + 6.0)
        t = w.center(x, y + dy).text(label, 4.0, 0.2, halign="center", valign="center")
        out = t if out is None else out.union(t)
    title = w.center(*PELI_TITLE).text("BCentral", 10.0, 0.2, halign="center", valign="center")
    return out.union(title)


def peli_chassis():
    """The plate under the panel that carries the electronics, hung on four M3 x 80 standoffs.
    2 mm aluminium (laser) or 3 mm PETG (it fits a 250 mm bed only diagonally: print in two halves)."""
    p = _rounded_plate(PELI_CHASSIS_W, PELI_CHASSIS_D, PELI_CHASSIS_T, 6.0)
    wp = lambda: p.faces(">Z").workplane(centerOption="CenterOfBoundBox")  # noqa: E731
    p = wp().pushPoints(PELI_HANGERS).hole(3.2)
    # The stack, under the vents: the Pi's hole pattern through the X1202's corners.
    sx = PELI_VENTS["x"] - PI_W / 2
    sy = PELI_VENTS["y"] - PI_D / 2
    p = wp().pushPoints([(sx + hx, sy + hy) for hx, hy in PI_HOLES]).hole(2.8)
    # Cable-tie slot pairs: two wifi adapters (left and right of the stack), the T096.
    ties = []
    for cx, cy, w in PELI_CHASSIS_CRADLES:
        ties += _tie_slots(cx, cy, w)
    p = wp().pushPoints(ties).rect(4.5, 2.2).cutThruAll()
    # Pass-through for cable bundles.
    p = wp().pushPoints(PELI_CHASSIS_PASS).slot2D(40.0, 12.0, 0).cutThruAll()
    return p


# ---------------------------------------------------------------------------------------------
# The printed enclosure: a tray (electronics and connectors) and a lid (display, button, LED).
# Every feature is placed in TRAY coordinates: x across (-x = left seen from the front), y from
# the rear wall (-y) to the front (+y), z up from the bed. Cuts are explicit solids, so no
# workplane orientation is guessed. The lid is modelled as printed (outside face on the bed,
# z = 0) and flipped about the x axis onto the tray, so a lid feature at tray (x, y) sits at
# lid-model (x, -y).
# ---------------------------------------------------------------------------------------------
PR_OUT_W = PR_IN_W + 2 * PR_WALL
PR_OUT_D = PR_IN_D + 2 * PR_WALL
PR_STACK = (-30.0, 0.0)          # the Pi's centre on the tray floor
# Rear wall (-y): power, Ethernet and the backup stick low; LoRa and GNSS high.
# (kind, x, z above the floor)
PR_REAR_WALL = [("usbc", -70.0, 20.0), ("dc", -40.0, 20.0), ("rj45", -5.0, 20.0),
                ("usba", 35.0, 20.0), ("sma", 55.0, PR_IN_H - 12.0), ("sma", 75.0, PR_IN_H - 12.0)]
# (x, y, width of what it holds): wifi AP, wifi uplink, T096, in a column right of the stack.
PR_RADIO_CRADLES = [(60.0, 40.0, ALFA_W), (60.0, 0.0, ALFA_W), (60.0, -40.0, T096_W)]
PR_CORNER_BOSSES = [(sx * (PR_IN_W / 2 - 5.0), sy * (PR_IN_D / 2 - 5.0))
                    for sx in (-1, 1) for sy in (-1, 1)]
PR_LID_EPD = (0.0, 22.0)         # display panel centre, tray coordinates (towards the front)
PR_LID_BUTTON = (65.0, -45.0)    # rear right, over the radio column
PR_LID_LED = (35.0, -45.0)
PR_LID_NAME = (-45.0, -58.0)
PR_LID_VENTS = dict(x0=-75.0, n=11, pitch=8.0, y=-34.0, length=16.0)   # over the stack's rear half


def _cyl(x, y, z0, d, h):
    return cq.Workplane("XY").workplane(offset=z0).center(x, y).circle(d / 2).extrude(h)


def _box(x, y, z0, w, d, h):
    return cq.Workplane("XY").workplane(offset=z0).center(x, y).rect(w, d).extrude(h)


def printed_tray():
    top = PR_FLOOR + PR_IN_H
    t = cq.Workplane("XY").rect(PR_OUT_W, PR_OUT_D).extrude(top).edges("|Z").fillet(PR_R)
    t = t.cut(cq.Workplane("XY").workplane(offset=PR_FLOOR).rect(PR_IN_W, PR_IN_D)
              .extrude(PR_IN_H + 1).edges("|Z").fillet(PR_R - PR_WALL))
    # Corner bosses for the lid screws, full height, with a pilot hole from the top.
    for x, y in PR_CORNER_BOSSES:
        t = t.union(_cyl(x, y, PR_FLOOR - 0.01, 10.0, PR_IN_H + 0.01))
        t = t.cut(_cyl(x, y, top - (PR_IN_H - 4.0), PR_SCREW_PILOT, PR_IN_H))
    # The stack: M2.5 screws up through the floor into brass standoffs, the heads in a
    # recess underneath. Nothing is threaded into plastic.
    sx, sy = PR_STACK[0] - PI_W / 2, PR_STACK[1] - PI_D / 2
    for hx, hy in PI_HOLES:
        t = t.cut(_cyl(sx + hx, sy + hy, -1.0, 2.9, PR_FLOOR + 2.0))
        t = t.cut(_cyl(sx + hx, sy + hy, -1.0, 5.6, 1.0 + 1.2))
    # Floor: cable-tie slots for the cradles.
    for cx, cy, w in PR_RADIO_CRADLES:
        for x, y in _tie_slots(cx, cy, w):
            t = t.cut(_box(x, y, -1.0, 4.5, 2.2, PR_FLOOR + 2.0))
    # Walls.
    for kind, x, z in PR_REAR_WALL:
        t = t.cut(cq.Workplane("XZ", origin=(0, -PR_OUT_D / 2 - 1, 0)).center(x, PR_FLOOR + z)
                  .circle(HOLE[kind] / 2).extrude(-(PR_WALL + 2)))
    high = PR_FLOOR + PR_IN_H - 12.0
    for side in (-1, 1):
        x0 = side * (PR_OUT_W / 2 + 1)
        # One wifi antenna each side, as far apart as the box allows.
        t = t.cut(cq.Workplane("YZ", origin=(x0, 0, 0)).center(20.0, high)
                  .circle(HOLE["rpsma"] / 2).extrude(-side * (PR_WALL + 2)))
        # Vents low on both sides.
        for y in (-30.0, -20.0, -10.0, 0.0, 10.0, 20.0, 30.0):
            t = t.cut(cq.Workplane("YZ", origin=(x0, 0, 0)).center(y, PR_FLOOR + 14.0)
                      .slot2D(18.0, 3.0, 90).extrude(-side * (PR_WALL + 2)))
    return t


def printed_lid():
    """Printed outside face down: the bed gives the smooth outside, no supports."""
    f = lambda x, y: (x, -y)  # noqa: E731 -- tray coordinates to lid-model coordinates
    lid = cq.Workplane("XY").rect(PR_OUT_W, PR_OUT_D).extrude(PR_LID_T).edges("|Z").fillet(PR_R)
    lw, ld = PR_IN_W - 0.6, PR_IN_D - 0.6
    lip = (cq.Workplane("XY").workplane(offset=PR_LID_T).rect(lw, ld).rect(lw - 3.2, ld - 3.2)
           .extrude(PR_LID_LIP))
    lid = lid.union(lip)
    for x, y in PR_CORNER_BOSSES:
        lx, ly = f(x, y)
        lid = lid.cut(_cyl(lx, ly, PR_LID_T, 11.2, PR_LID_LIP + 1))       # clear the boss
        lid = lid.cut(_cyl(lx, ly, -1.0, PR_SCREW_CLEAR, PR_LID_T + 2))
        lid = lid.cut(cq.Workplane("XY").workplane(offset=-0.01).center(lx, ly)
                      .circle(3.3).workplane(offset=1.6).circle(PR_SCREW_CLEAR / 2).loft())
    # Display window and the module's four screws.
    ex, ey = PR_LID_EPD
    wx, wy = f(ex + EPD_VIEW_OFFSET[0], ey + EPD_VIEW_OFFSET[1])
    lid = lid.cut(_box(wx, wy, -1.0, EPD_VIEW_W, EPD_VIEW_D, PR_LID_T + 2))
    for hx, hy in EPD_HOLES:
        lx, ly = f(ex + hx, ey + hy)
        lid = lid.cut(_cyl(lx, ly, -1.0, 2.7, PR_LID_T + 2))
    for (x, y), kind in ((PR_LID_BUTTON, "button"), (PR_LID_LED, "led")):
        lx, ly = f(x, y)
        lid = lid.cut(_cyl(lx, ly, -1.0, HOLE[kind], PR_LID_T + 2))
    # Vents over the part of the stack the display does not cover.
    v = PR_LID_VENTS
    for i in range(v["n"]):
        lx, ly = f(v["x0"] + i * v["pitch"], v["y"])
        lid = lid.cut(cq.Workplane("XY").workplane(offset=-1.0).center(lx, ly)
                      .slot2D(v["length"], 3.0, 90).extrude(PR_LID_T + 2))
    # The name, debossed 0.6 mm into the outside, mirrored so it reads right on the closed box.
    nx, ny = PR_LID_NAME
    name = (cq.Workplane("XY").workplane(offset=-0.01)
            .text("BCentral", 11.0, 0.61, halign="center", valign="center", kind="bold")
            .mirror("XZ").translate((nx, -ny, 0)))
    return lid.cut(name)


# ---------------------------------------------------------------------------------------------
# Small printed parts, shared by both versions.
# ---------------------------------------------------------------------------------------------
def adapter_cradle(width=ALFA_W, height=ALFA_H):
    """A U-saddle for one wifi adapter (or the T096). A cable tie goes up through one floor
    slot, over the adapter, down through the other; the grooves underneath keep the cradle
    from sliding. No supports: print it standing on its base."""
    outer = width + 2 * CRADLE_WALL
    c = cq.Workplane("XY").box(CRADLE_LEN, outer, 2.0 + height * 0.6, centered=(True, True, False))
    c = c.cut(cq.Workplane("XY").workplane(offset=2.0).box(CRADLE_LEN + 1, width + 0.6, height,
                                                          centered=(True, True, False)))
    for x in (-CRADLE_TIE_X, CRADLE_TIE_X):
        c = c.cut(cq.Workplane("XY").center(x, 0).box(5.0, outer + 1, 1.2, centered=(True, True, False)))
        # a notch in each wall top so the tie lies flat over the adapter
        c = c.cut(cq.Workplane("XY").workplane(offset=2.0 + height * 0.6 - 1.2).center(x, 0)
                  .box(5.0, outer + 1, 2.0, centered=(True, True, False)))
    return c


def epd_retainer():
    """Holds the raw 5" e-paper panel against its window from behind; four M2.5 screws through
    the panel or lid. The pocket (front, towards the window) takes the glass; a slot lets the
    flat cable out on one long side; the driver board is fixed to the back with VHB tape or two
    cable ties through the slots. Print back face down (pocket up), no supports."""
    r = cq.Workplane("XY").rect(EPD_RETAINER_W, EPD_RETAINER_D).extrude(EPD_RETAINER_T).edges("|Z").fillet(3.0)
    r = r.cut(_box(0, 0, -0.01, EPD_W + 0.6, EPD_D + 0.6, EPD_T + 0.25))          # the glass
    r = r.cut(_box(0, 0, -0.01, EPD_ACTIVE[0] - 6.0, EPD_ACTIVE[1] - 6.0, EPD_RETAINER_T - 1.6))  # relief
    r = r.cut(_box(0, -(EPD_D / 2 + 2.0), -0.01, EPD_FPC_W + 2.0, 8.0, EPD_RETAINER_T + 1))  # cable out
    for hx, hy in EPD_HOLES:
        r = r.cut(_cyl(hx, hy, -1.0, 2.9, EPD_RETAINER_T + 2))
    for x in (-EPD_DRIVER_W / 2 - 3.0, EPD_DRIVER_W / 2 + 3.0):                     # tie slots
        r = r.cut(_box(x, 10.0, -1.0, 2.2, 4.5, EPD_RETAINER_T + 2))
    return r


def t096_cradle():
    return adapter_cradle(T096_W, T096_H)
