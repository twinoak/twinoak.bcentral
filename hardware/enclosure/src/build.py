# SPDX-License-Identifier: CERN-OHL-P-2.0
"""Export every enclosure part and render previews: `python build.py` (CadQuery 2.x)."""
import os
import sys

import cadquery as cq
from cadquery import exporters

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import enclosure as e  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)


def out(sub, name):
    d = os.path.join(ROOT, sub)
    os.makedirs(d, exist_ok=True)
    return os.path.join(d, name)


def export_solid(part, sub, name, dxf=False):
    exporters.export(part, out(sub, name + ".stl"), tolerance=0.05, angularTolerance=0.1)
    exporters.export(part, out(sub, name + ".step"))
    if dxf:
        # The cutting outline is the bottom face (z = 0), taken directly, not a section.
        face = cq.Workplane("XY").add(part.faces("<Z").vals())
        exporters.export(face, out(sub, name + ".dxf"))
    print("exported", sub, name)


def main():
    export_solid(e.peli_panel(), "peli", "peli-1400-top-panel", dxf=True)
    engraving = cq.Workplane("XY").add(e.peli_panel_engraving().faces("<Z").vals())
    exporters.export(engraving, out("peli", "peli-1400-top-panel-engraving.dxf"))
    export_solid(e.peli_chassis(), "peli", "peli-1400-chassis-plate", dxf=True)
    export_solid(e.printed_tray(), "printed", "printed-tray")
    export_solid(e.printed_lid(), "printed", "printed-lid")
    export_solid(e.adapter_cradle(), "printed", "wifi-adapter-cradle")
    export_solid(e.t096_cradle(), "printed", "t096-cradle")
    export_solid(e.epd_retainer(), "printed", "epaper-5in-retainer")


if __name__ == "__main__":
    main()
