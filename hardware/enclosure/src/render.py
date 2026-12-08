# SPDX-License-Identifier: CERN-OHL-P-2.0
"""Preview renders for the README: `python render.py` (needs matplotlib)."""
import os
import sys

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt  # noqa: E402
import numpy as np  # noqa: E402
from mpl_toolkits.mplot3d.art3d import Poly3DCollection  # noqa: E402

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import enclosure as e  # noqa: E402

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
RENDERS = os.path.join(ROOT, "renders")
os.makedirs(RENDERS, exist_ok=True)


def tris(part):
    verts, faces = part.val().tessellate(0.2, 0.3)
    v = np.array([(p.x, p.y, p.z) for p in verts])
    return v[np.array(faces)]


def render(part, name, elev=30, azim=-60, colour="#9aa5b1", title=None):
    t = tris(part)
    n = np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0])
    n /= np.linalg.norm(n, axis=1, keepdims=True) + 1e-12
    light = np.array([0.3, -0.5, 0.8]); light /= np.linalg.norm(light)
    shade = 0.45 + 0.55 * np.clip(n @ light, 0, 1)
    base = np.array(matplotlib.colors.to_rgb(colour))
    fig = plt.figure(figsize=(8, 6), dpi=110)
    ax = fig.add_subplot(111, projection="3d")
    ax.add_collection3d(Poly3DCollection(t, facecolors=np.outer(shade, base), edgecolors="none"))
    mn, mx = t.reshape(-1, 3).min(0), t.reshape(-1, 3).max(0)
    c, r = (mn + mx) / 2, (mx - mn).max() / 2
    ax.set_xlim(c[0] - r, c[0] + r); ax.set_ylim(c[1] - r, c[1] + r); ax.set_zlim(c[2] - r, c[2] + r)
    ax.view_init(elev=elev, azim=azim); ax.set_axis_off()
    if title:
        ax.set_title(title)
    fig.tight_layout()
    fig.savefig(os.path.join(RENDERS, name + ".png")); plt.close(fig)
    print("rendered", name)


def top_view(part, name, title, extra=None):
    t = tris(part)
    up = t[np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0])[:, 2] > 1e-9]
    fig, ax = plt.subplots(figsize=(10, 7), dpi=110)
    for tri in up:
        ax.fill(tri[:, 0], tri[:, 1], color="#b8c0c8", lw=0)
    if extra:
        extra(ax)
    ax.set_aspect("equal"); ax.set_title(title); ax.grid(alpha=0.2)
    fig.tight_layout(); fig.savefig(os.path.join(RENDERS, name + ".png")); plt.close(fig)
    print("rendered", name)


def panel_labels(ax):
    for kind, x, y, label in e.PELI_LAYOUT.values():
        ax.annotate(label, (x, y), (x, y - e.HOLE[kind] / 2 - 7), ha="center", fontsize=7)
    ex, ey = e.PELI_EPD_CENTRE
    ax.annotate("e-paper 5\"", (ex, ey), (ex, ey + 38), ha="center", fontsize=7)
    ax.annotate("vents over the stack", (e.PELI_VENTS["x"], e.PELI_VENTS["y"]),
                (e.PELI_VENTS["x"], e.PELI_VENTS["y"] + 30), ha="center", fontsize=7)


if __name__ == "__main__":
    top_view(e.peli_panel(), "peli-panel-top", "Peli 1400 top panel (307 x 230 mm, outline estimated)", panel_labels)
    render(e.peli_panel(), "peli-panel-3d", elev=45, colour="#4a5560")
    top_view(e.peli_chassis(), "peli-chassis-top", "Peli 1400 chassis plate (250 x 170 mm), hung 80 mm under the panel")
    render(e.printed_tray(), "printed-tray-3d", elev=28, azim=-55, colour="#e0a040")
    render(e.printed_tray(), "printed-tray-rear", elev=12, azim=-95, colour="#e0a040")
    render(e.printed_lid(), "printed-lid-3d", elev=50, azim=-60, colour="#e0a040")
    render(e.printed_lid(), "printed-lid-outside", elev=-60, azim=-60, colour="#e0a040")
    render(e.adapter_cradle(), "wifi-adapter-cradle", elev=35, colour="#e0a040")
    render(e.epd_retainer(), "epaper-retainer", elev=-50, colour="#e0a040")
