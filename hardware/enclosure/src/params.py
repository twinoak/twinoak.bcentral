# SPDX-License-Identifier: CERN-OHL-P-2.0
"""Every dimension the BCentral box enclosures are built from, in millimetres.

One file, so a measured value changes everything that depends on it. A value marked
VERIFY is taken from a datasheet, a drawing read off a screen, or an estimate, and must be
checked against the real part before cutting metal. The checklist in ../README.md lists them.
"""

# ---------------------------------------------------------------------------------------------
# The electronics stack: Geekworm X1202 / DFRobot FIT0992 UPS (bottom, 4x 18650) +
# Raspberry Pi 5 (on pogo pins) + official Active Cooler + Geekworm X1001 NVMe board (top).
# ---------------------------------------------------------------------------------------------
PI_W, PI_D = 85.0, 56.0                 # Raspberry Pi 5 board outline
PI_HOLES = [(3.5, 3.5), (61.5, 3.5), (3.5, 52.5), (61.5, 52.5)]   # M2.5, from the Pi's corner
STACK_W, STACK_D = 97.4, 85.0           # X1202 PCB, the stack's footprint            VERIFY
STACK_H = 58.0                          # X1202 + cells + Pi + cooler + X1001 + SSD   VERIFY
# Where the Pi's hole pattern sits on the X1202 footprint (Pi corner -> X1202 corner).  VERIFY
# The X1202 is assumed (not checked) to take the Pi's own M2.5 pattern through its
# corners, which is why the floors carry only PI_HOLES.                        VERIFY
STACK_PI_OFFSET = (6.0, 14.5)
STACK_STANDOFF = 10.0                   # brass M2.5 standoff under the X1202

# ---------------------------------------------------------------------------------------------
# Radios and the display
# ---------------------------------------------------------------------------------------------
ALFA_L, ALFA_W, ALFA_H = 68.0, 21.0, 11.0      # AWUS036ACS body without antenna      VERIFY
T096_L, T096_W, T096_H = 52.0, 25.4, 10.26     # Heltec Mesh Node T096 (datasheet)
# Waveshare 5inch e-Paper HAT (960 x 552, black/white, SPI; decided 2026-12-08): a raw panel
# on a flat cable to the e-Paper Driver HAT. The raw panel has no holes, so a printed retainer
# (enclosure.epd_retainer) holds it against the window from behind, and the driver board sits
# on the retainer's back.
EPD_W, EPD_D, EPD_T = 126.38, 71.19, 0.79      # raw panel outline (Waveshare)
EPD_ACTIVE = (110.59, 62.65)                   # active area (Waveshare)
EPD_VIEW_W, EPD_VIEW_D = 112.6, 64.7           # the window: active area + 1 mm each side
EPD_VIEW_OFFSET = (0.0, 0.0)   # active area's centre vs the panel outline's; the FPC side's
                               # border is wider on most panels -- measure it        VERIFY
EPD_FPC_W = 30.0               # flat cable width where it leaves the panel, centred on a long
                               # side                                                VERIFY
EPD_DRIVER_W, EPD_DRIVER_D = 65.0, 30.5        # e-Paper Driver HAT (Waveshare)
EPD_RETAINER_W, EPD_RETAINER_D, EPD_RETAINER_T = 142.0, 87.0, 4.0
EPD_HOLES = [(sx * 63.5, sy * 38.0) for sx in (-1, 1) for sy in (-1, 1)]   # retainer screws, M2.5

# ---------------------------------------------------------------------------------------------
# Panel parts (TME) -- mounting hole diameters
# ---------------------------------------------------------------------------------------------
HOLE = {
    "sma": 6.5,        # ONTECK IPEX-SMA-200 bulkhead, 1/4"-36 thread
    "rpsma": 6.5,      # RP-SMA bulkhead (same body)
    "button": 16.2,    # EAO 92-443.600, 16 mm series
    "led": 8.1,        # SIGNAL-CONSTRUCT SML1089 holder                                VERIFY
    "usbc": 22.3,      # ONPOW USBC-02-BK, M22 thread
    "usba": 22.3,      # AMPHENOL USBAPSCC2205A                                         VERIFY
    "rj45": 22.3,      # AMPHENOL LTW RCM-5SPFFV-SCU7001, front nut                     VERIFY
    "dc": 11.2,        # NINIGI PC-GM2.1 5.5/2.1 panel socket                           VERIFY
}

# ---------------------------------------------------------------------------------------------
# Peli 1400 with the 1400PF Special Application Panel Frame (decided 2026-12-08, replacing the
# 1450). Case interior 300 x 225 mm; base 102 mm deep (4.00"), lid 30 mm (1.18").
# The panel outline, its corner radius, the frame's opening and the ten insert positions are
# ESTIMATED by scaling the 1450PF drawing to the 1400's interior. They MUST be replaced with
# the numbers from Peli's 1400PF DXF (pelican.com, CAD downloads) before anything is cut.
# ---------------------------------------------------------------------------------------------
PELI_PANEL_W, PELI_PANEL_D = 307.0, 230.0      # panel outline                         VERIFY
PELI_PANEL_R = 12.0                            # corner radius                         VERIFY
PELI_PANEL_T = 3.0                             # 3 mm aluminium 5052 or 3 mm acrylic
PELI_FRAME_OPENING = (278.0, 200.0)            # keep everything behind the panel inside VERIFY
# Ten insert positions, centred on the panel: three on each long side, two on each short side,
# 10 mm in from the outline, spaced as on the 1450PF.                                  VERIFY
_PX, _PY = PELI_PANEL_W / 2 - 10.0, PELI_PANEL_D / 2 - 10.0
PELI_PANEL_HOLES = ([(x, y) for y in (-_PY, _PY) for x in (-(_PX - 39.6), 0.0, _PX - 39.6)]
                    + [(x, y) for x in (-_PX, _PX) for y in (-(_PY - 45.2), _PY - 45.2)])
PELI_PANEL_HOLE_D = 4.0     # clearance for the kit's screw into the brass insert       VERIFY
PELI_BASE_DEPTH = 102.0     # 4.00", base interior below the rim (lid 30 mm above)
PELI_HANGER_LEN = 80.0      # panel underside to chassis plate: the stack's top ~12 mm under the vents
PELI_HANGERS = [(-115.0, -70.0), (115.0, -70.0), (-115.0, 70.0), (115.0, 70.0)]
PELI_CHASSIS_W, PELI_CHASSIS_D, PELI_CHASSIS_T = 250.0, 170.0, 2.0   # clear of the case's draft

# ---------------------------------------------------------------------------------------------
# The printed version: a tray and a lid, each within a 220 x 220 mm bed, no supports.
# ---------------------------------------------------------------------------------------------
PR_IN_W, PR_IN_D, PR_IN_H = 196.0, 136.0, 94.0  # tray inside (stack 70, the display's retainer and driver above it)
PR_WALL, PR_FLOOR, PR_R = 2.4, 2.4, 6.0
PR_LID_T, PR_LID_LIP = 2.4, 6.0
PR_SCREW_PILOT, PR_SCREW_CLEAR = 2.6, 3.4       # M3 self-tapping into a printed boss

# Cradles for the wifi adapters and the T096 (printed, both versions)
CRADLE_LEN = 44.0          # along the adapter
CRADLE_WALL = 2.4
CRADLE_TIE_X = 15.0        # the two tie grooves, +-x from the cradle centre
