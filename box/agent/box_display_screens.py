"""The panel display's screens (P5-13): what the box shows on its e-paper display, each a pure
function — `content` from the facts (the status document, the applied configuration, the last
press of the button, the fallback flag) to a description of the screen, and `render` from that
description and the display's size to a 1-bit image. No hardware, no clock, no file is touched
here; box_display.py reads the facts and the driver modules put the image on the glass.

The screens, the first that holds:
  powered_off   the agent has decided the clean power-off (power.shutdown): the last picture,
                and it stays on the glass with the power gone;
  error         no AP adapter: the portal is on the Ethernet port;
  presence      the button was pressed under 60 s ago: the staff wifi as a QR code and its name;
  setup         setup mode: the setup wifi's name and the portal's address;
  operational   the box's name and address, the staff wifi, power, the uplink, the certificate
                when it has under 14 days left.

Nothing here draws a passphrase as text, the setup passphrase in any form, or a code that lets a
device in (docs/security.md): the staff wifi's passphrase is in the QR code of the presence
screen and nowhere else.

What does not fit is left out in a fixed order (each screen's `drop` list), never drawn smaller
than the layout's sizes; a line too wide for the screen continues on the next line.

The words come from one table per language (`TEXTS`, P5-21): `display.language` in the
configuration, `da` or `en`, Danish without it; test_box_display.py fails on a key missing from
either table.

Python 3 with Debian's python3-pil and python3-qrcode, fonts-dejavu-core for the letters.
"""

from PIL import Image, ImageDraw, ImageFont

import qrcode
import qrcode.constants
import qrcode.exceptions
import qrcode.util

SCREENS = ("operational", "setup", "presence", "powered_off", "error")
QR_STATES = ("shown", "off", "too-long")
# How long a press of the button keeps the wifi on the screen.
PRESENCE_SCREEN_SECONDS = 60
PRESENCE_WINDOW_MINUTES = 10
CERT_SOON_DAYS = 14
# The setup AP as box/hostapd/hostapd-setup.conf names it, and the portal's address on it.
SETUP_SSID = "BCentral-setup"
SETUP_URL = "http://192.168.4.1"

# --- the words, one table per language (P5-21) ------------------------------------------------------
# BoxConfig.display.language: the contract's two, Danish the default (the association's language;
# a box before its wizard has no configuration and speaks Danish too). `{word}` is filled in.
LANGUAGES = ("da", "en")
DEFAULT_LANGUAGE = "da"
TEXTS = {
    "en": {
        "switchedOff": "Switched off",
        "switchedOffAt": "Switched off {time}",
        "batteryEmpty": "Battery empty.",
        "connectPower": "Connect power; press the button to start.",
        "error": "Error",
        "noAdapter": "No wifi adapter.",
        "portalOnEthernet": "The portal is on the Ethernet port:",
        "plugLaptop": "plug a laptop into it.",
        "wifi": "Wifi",
        "scanCode": "Scan the code with a phone's camera.",
        "passphraseTooLong": "The passphrase is too long for a code here: it is on the kit card.",
        "passphraseOnCard": "The passphrase is on the kit card.",
        "presenceOpen": "Presence window open — {minutes} min",
        "setup": "Setup",
        "power": "Power",
        "internet": "Internet",
        "up": "up",
        "down": "down",
        "certificate": "Certificate",
        "daysLeft.one": "{n} day left",
        "daysLeft.other": "{n} days left",
        "expired": "expired",
        "mains": "mains",
        "battery": "battery",
        "batteryPercent": "battery {percent} %",
        "aboutHours": "about {h} h",
        "aboutHourMinutes": "about 1 h {m} min",
        "aboutHour": "about 1 h",
        "aboutMinutes": "about {m} min",
        "underTenMinutes": "under 10 min",
        "box": "box",
        "builtInRadio.one": "On the Pi's built-in wifi: at most {n} device, until an adapter is in the AP port.",
        "builtInRadio.other": "On the Pi's built-in wifi: at most {n} devices, until an adapter is in the AP port.",
    },
    "da": {
        "switchedOff": "Slukket",
        "switchedOffAt": "Slukket {time}",
        "batteryEmpty": "Batteriet er tomt.",
        "connectPower": "Sæt strøm til, og tryk på knappen for at starte.",
        "error": "Fejl",
        "noAdapter": "Ingen wifi-adapter.",
        "portalOnEthernet": "Portalen er på netværksporten:",
        "plugLaptop": "sæt en bærbar til den.",
        "wifi": "Wifi",
        "scanCode": "Scan koden med en telefons kamera.",
        "passphraseTooLong": "Adgangskoden er for lang til en kode her: den står på kassens kort.",
        "passphraseOnCard": "Adgangskoden står på kassens kort.",
        "presenceOpen": "Åben i {minutes} min efter knaptryk",
        "setup": "Opsætning",
        "power": "Strøm",
        "internet": "Internet",
        "up": "oppe",
        "down": "nede",
        "certificate": "Certifikat",
        "daysLeft.one": "{n} dag tilbage",
        "daysLeft.other": "{n} dage tilbage",
        "expired": "udløbet",
        "mains": "lysnet",
        "battery": "batteri",
        "batteryPercent": "batteri {percent} %",
        "aboutHours": "ca. {h} t",
        "aboutHourMinutes": "ca. 1 t {m} min",
        "aboutHour": "ca. 1 t",
        "aboutMinutes": "ca. {m} min",
        "underTenMinutes": "under 10 min",
        "box": "boks",
        "builtInRadio.one": "På Pi'ens indbyggede wifi: højst {n} enhed, indtil der sidder en adapter i AP-porten.",
        "builtInRadio.other": "På Pi'ens indbyggede wifi: højst {n} enheder, indtil der sidder en adapter i AP-porten.",
    },
}


def language_of(cfg) -> str:
    """`display.language` of the applied configuration (P5-21), Danish without it or with a word
    the contract does not have (the agent refuses one before it is applied)."""
    shown = cfg.get("display") if isinstance(cfg, dict) else None
    language = shown.get("language") if isinstance(shown, dict) else None
    return language if language in LANGUAGES else DEFAULT_LANGUAGE


def text(language: str, key: str, **words) -> str:
    """A screen's word in the language, with `{word}` filled in."""
    return TEXTS[language][key].format(**words)


def days_left(language: str, days: int) -> str:
    """`1 day left`, `12 days left`: the two plural forms both languages have."""
    return text(language, "daysLeft.one" if days == 1 else "daysLeft.other", n=days)


def built_in_radio(status, language: str) -> str | None:
    """The one line for a staff wifi on the Pi's own radio (P5-32): for at most `ap.maxClients`
    devices, until an adapter is in the AP port. None when an adapter is the AP, or the status
    has no AP."""
    ap = (status or {}).get("ap") or {}
    if ap.get("radio") != "built-in" or not isinstance(ap.get("maxClients"), int):
        return None
    n = ap["maxClients"]
    return text(language, "builtInRadio.one" if n == 1 else "builtInRadio.other", n=n)

# --- the QR code ----------------------------------------------------------------------------------
# The rule (tasks/phase-5/P5-13): the smallest version that holds the payload at error correction
# M; the module is the largest whole number of pixels, at most 10, for which the code and its
# 4-module quiet zone fit the screen's height less 32 px; under 2 px there is no code.
QR_QUIET_MODULES = 4
QR_MAX_MODULE_PX = 10
QR_MIN_MODULE_PX = 2
QR_STRIP_PX = 32
# What the WIFI: format escapes with a backslash.
QR_ESCAPED = '\\;,:"'

FONT_REGULAR = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
FONT_BOLD = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"
WHITE = 1
BLACK = 0
ELLIPSIS = "…"


class Layout:
    """The sizes of one class of display, in pixels. `title` is the list the title is tried in,
    largest first; the rest are fixed."""

    def __init__(self, margin, gap, title, text, small, footer):
        self.margin = margin
        self.gap = gap
        self.title = title
        self.text = text
        self.small = small
        self.footer = footer


# The 5" display: 960 × 552 over 110.6 × 62.7 mm is 8.68 px a millimetre, so the 168 px title has
# letters 14 mm high (DejaVu Sans Bold's capitals and ascenders are 0.729 of the size: 122 px) and
# the 44 px text 3.7 mm — read from across a table. The 2.9": 296 × 128 over 66.9 × 29.1 mm is
# 4.42 px a millimetre; 15 px text is 2.5 mm high, the size of the print on the kit card.
LARGE = Layout(margin=16, gap=24, title=(168, 128, 96, 72), text=44, small=28, footer=40)
# The 4.26" (P5-36): 800 × 480 on a 4.26" diagonal of square pixels is 8.62 px a millimetre
# (92.8 × 55.7 mm), the 5"'s density on 72 fewer lines. Its body is 480 less the 32 px strip and
# the 16 px margin, 432 px: a 160 px title (192 px with its line spacing) and five 40 px lines
# (48 px each), as many rows as the 5" holds. The title's tall letters are 123 px, 14 mm as on
# the 5"; the text 3.4 mm.
MEDIUM = Layout(margin=16, gap=20, title=(160, 128, 96, 72), text=40, small=26, footer=32)
SMALL = Layout(margin=2, gap=6, title=(30, 24, 18), text=15, small=12, footer=16)


def layout_for(size: tuple) -> Layout:
    """The layout of a display by its height: the 5" (552), the 4.26" (480), the 2.9" (128)."""
    if size[1] >= 540:
        return LARGE
    if size[1] >= 400:
        return MEDIUM
    return SMALL


def wifi_qr_payload(ssid: str, passphrase: str) -> str:
    """The text a phone's camera joins a WPA network from: WIFI:T:WPA;S:<ssid>;P:<passphrase>;;
    with `\\`, `;`, `,`, `:` and `"` escaped by a backslash in both values."""
    return f"WIFI:T:WPA;S:{_qr_escape(ssid)};P:{_qr_escape(passphrase)};;"


def _qr_escape(text: str) -> str:
    return "".join("\\" + c if c in QR_ESCAPED else c for c in text)


def qr_modules(payload: str) -> list | None:
    """The code as rows of booleans (True is a dark module), without a quiet zone: the smallest
    version that holds the payload as one byte-mode segment at error correction M. None when no
    version holds it."""
    code = qrcode.QRCode(version=None, error_correction=qrcode.constants.ERROR_CORRECT_M, box_size=1, border=0)
    code.add_data(qrcode.util.QRData(payload.encode("utf-8"), mode=qrcode.util.MODE_8BIT_BYTE))
    try:
        code.make(fit=True)
    except (qrcode.exceptions.DataOverflowError, ValueError):
        return None
    return [[bool(cell) for cell in row] for row in code.modules]


def qr_module_px(modules: int, height: int) -> int | None:
    """The pixels of one module on a screen of this height, or None when the code does not fit
    at 2 px a module."""
    px = min(QR_MAX_MODULE_PX, (height - QR_STRIP_PX) // (modules + 2 * QR_QUIET_MODULES))
    return px if px >= QR_MIN_MODULE_PX else None


def wifi_qr(cfg, ap_ssid, size: tuple) -> tuple:
    """What a press shows of the staff wifi on a display of this size: (state, modules, px). The
    state is the contract's BoxStatus.display.qr — `shown`, `off` (switched off in the
    configuration, or there is no staff wifi on the air to show: nothing applied yet, or the AP
    is the setup AP) or `too-long` (the code would need modules under 2 px)."""
    if not isinstance(cfg, dict) or not (cfg.get("display") or {}).get("showWifiQr", True):
        return "off", None, None
    wifi = cfg.get("wifi") or {}
    if not wifi.get("ssid") or not wifi.get("passphrase") or (ap_ssid is not None and ap_ssid != wifi["ssid"]):
        return "off", None, None
    modules = qr_modules(wifi_qr_payload(wifi["ssid"], wifi["passphrase"]))
    px = qr_module_px(len(modules), size[1]) if modules is not None else None
    if px is None:
        return "too-long", None, None
    return "shown", modules, px


# --- the facts as a screen --------------------------------------------------------------------------


def round_percent(percent) -> int:
    """The charge to the nearest 5 %, so a discharging battery redraws the screen a few times an
    hour and not every minute."""
    return int((float(percent) + 2.5) // 5) * 5


def about_left(minutes, language: str = DEFAULT_LANGUAGE) -> str | None:
    """`about 5 h` above two hours (whole hours), `about 1 h 40 min` under it (ten minutes)."""
    if minutes is None:
        return None
    minutes = int(minutes)
    if minutes >= 120:
        return text(language, "aboutHours", h=minutes // 60)
    tens = (minutes // 10) * 10
    if tens >= 60:
        rest = tens - 60
        return text(language, "aboutHourMinutes", m=rest) if rest else text(language, "aboutHour")
    return text(language, "aboutMinutes", m=tens) if tens > 0 else text(language, "underTenMinutes")


def power_text(power, language: str = DEFAULT_LANGUAGE) -> str | None:
    if not isinstance(power, dict) or power.get("source") not in ("mains", "battery"):
        return None
    if power["source"] == "mains":
        return text(language, "mains")
    if power.get("percent") is None:
        return text(language, "battery")
    charge = text(language, "batteryPercent", percent=round_percent(power["percent"]))
    left = about_left(power.get("minutesLeft"), language)
    return charge + (f", {left}" if left else "")


def choose(facts: dict) -> str:
    """The screen the facts ask for, the first that holds."""
    status = facts.get("status") or {}
    if "shutdown" in (status.get("power") or {}):
        return "powered_off"
    if facts.get("fallback"):
        return "error"
    if presence_showing(facts):
        return "presence"
    if status.get("mode") != "operational":
        return "setup"
    return "operational"


def presence_showing(facts: dict) -> bool:
    pressed = facts.get("pressedAt")
    return pressed is not None and 0 <= facts["now"] - pressed < PRESENCE_SCREEN_SECONDS


def content(facts: dict, size: tuple, clock) -> dict:
    """The screen as data: what is compared with the last screen drawn, and what `render` draws.
    `facts` holds `status` (status.json), `config` (the applied box.json, or None), `now` (unix),
    `pressedAt` (the last press, unix or None), `fallback` (the portal is on the Ethernet port)
    and `domain`; `clock` turns a unix time into the HH:MM of the box's time zone. The time of
    drawing is not part of the content — `render` takes it — so a screen that says the same is
    the same screen a minute later."""
    status = facts.get("status") or {}
    cfg = facts.get("config") if isinstance(facts.get("config"), dict) else None
    name = choose(facts)
    ap_ssid = (status.get("ap") or {}).get("ssid")
    qr_state, modules, px = wifi_qr(cfg, ap_ssid, size)
    lang = language_of(cfg)
    screen = {"screen": name, "qrState": qr_state, "title": "", "rows": [], "drop": [], "qr": None, "note": None, "clock": True}
    presence_note = text(lang, "presenceOpen", minutes=PRESENCE_WINDOW_MINUTES)
    if name == "powered_off":
        at = _unix((status["power"]["shutdown"] or {}).get("at"))
        screen["title"] = text(lang, "switchedOffAt", time=clock(at)) if at is not None else text(lang, "switchedOff")
        screen["rows"] = [["text", "why", text(lang, "batteryEmpty")], ["text", "how", text(lang, "connectPower")]]
        screen["clock"] = False
    elif name == "error":
        address = next((i.get("ipv4") for i in status.get("interfaces") or [] if i.get("name") == "eth0" and i.get("ipv4")), None)
        screen["title"] = text(lang, "error")
        screen["rows"] = [["text", "what", text(lang, "noAdapter")],
                          ["text", "where", text(lang, "portalOnEthernet")],
                          ["text", "address", f"http://{address}" if address else text(lang, "plugLaptop")]]
        if presence_showing(facts):
            screen["note"] = presence_note
    elif name == "presence":
        ssid = ap_ssid or ((cfg or {}).get("wifi") or {}).get("ssid") or SETUP_SSID
        screen["title"] = text(lang, "wifi")
        screen["rows"] = [["text", "ssid", ssid]]
        if qr_state == "shown":
            screen["qr"] = {"modules": modules, "px": px}
            screen["rows"].append(["text", "how", text(lang, "scanCode")])
        elif qr_state == "too-long":
            screen["rows"].append(["text", "how", text(lang, "passphraseTooLong")])
        else:
            screen["rows"].append(["text", "how", text(lang, "passphraseOnCard")])
        screen["drop"] = ["how"]
        screen["note"] = presence_note
    elif name == "setup":
        screen["title"] = text(lang, "setup")
        screen["rows"] = [["pair", "wifi", text(lang, "wifi"), ap_ssid or SETUP_SSID], ["text", "url", SETUP_URL]]
        builtin = built_in_radio(status, lang)
        if builtin is not None:
            screen["rows"].append(["text", "builtin", builtin])
        if (status.get("power") or {}).get("source") == "battery":
            screen["rows"].append(["pair", "power", text(lang, "power"), power_text(status["power"], lang)])
        screen["drop"] = ["power", "builtin"]
    else:
        box_name = ((cfg or {}).get("association") or {}).get("boxName") or (status.get("system") or {}).get("hostname") or text(lang, "box")
        host = (status.get("cert") or {}).get("name") or f"{box_name}.box.{facts.get('domain') or 'bcentral.dk'}"
        screen["title"] = box_name
        rows = [["text", "url", f"https://{host}"]]
        ssid = ap_ssid or ((cfg or {}).get("wifi") or {}).get("ssid")
        if ssid:
            rows.append(["pair", "wifi", text(lang, "wifi"), ssid])
        builtin = built_in_radio(status, lang)
        if builtin is not None:
            rows.append(["text", "builtin", builtin])
        power = power_text(status.get("power"), lang)
        if power is not None:
            rows.append(["pair", "power", text(lang, "power"), power])
        uplink = status.get("uplink") or {}
        if uplink.get("kind", "none") != "none":
            rows.append(["pair", "uplink", text(lang, "internet"), text(lang, "up" if uplink.get("up") else "down")])
        days = (status.get("cert") or {}).get("daysLeft")
        if days is not None and days < CERT_SOON_DAYS:
            rows.append(["pair", "cert", text(lang, "certificate"), days_left(lang, days) if days >= 1 else text(lang, "expired")])
        screen["rows"] = rows
        # What a small display leaves out first: the address (the name says it), then the uplink,
        # then the built-in radio's line (P5-32) before the wifi's name.
        screen["drop"] = ["url", "uplink", "builtin", "wifi"]
    return screen


def _unix(iso) -> float | None:
    """An ISO time as the agent writes it (2025-12-06T05:46:40Z) as unix seconds."""
    import calendar
    import time
    if not isinstance(iso, str):
        return None
    try:
        return float(calendar.timegm(time.strptime(iso[:19], "%Y-%m-%dT%H:%M:%S")))
    except ValueError:
        return None


# --- the screen as an image -------------------------------------------------------------------------

_fonts = {}


def font(bold: bool, px: int):
    key = (bold, px)
    if key not in _fonts:
        _fonts[key] = ImageFont.truetype(FONT_BOLD if bold else FONT_REGULAR, px)
    return _fonts[key]


def _width(draw, text: str, face) -> int:
    return int(draw.textlength(text, font=face) + 0.999)


def _line_height(px: int) -> int:
    """One line of text of this size: the size and a fifth, whole pixels."""
    return px + (px + 4) // 5


def wrap(draw, text: str, face, width: int) -> list:
    """The text as lines no wider than `width`: broken at spaces, and inside a word only when the
    word alone is wider than a line (an address, a long network name)."""
    lines = []
    current = ""
    for word in text.split(" "):
        candidate = word if not current else current + " " + word
        if _width(draw, candidate, face) <= width:
            current = candidate
            continue
        if current:
            lines.append(current)
            current = ""
        while _width(draw, word, face) > width and len(word) > 1:
            cut = len(word) - 1
            while cut > 1 and _width(draw, word[:cut], face) > width:
                cut -= 1
            lines.append(word[:cut])
            word = word[cut:]
        current = word
    if current:
        lines.append(current)
    return lines


def _fit(draw, text: str, face, width: int) -> str:
    """The text, cut with an ellipsis when it is wider than `width`."""
    if _width(draw, text, face) <= width:
        return text
    while len(text) > 1 and _width(draw, text + ELLIPSIS, face) > width:
        text = text[:-1]
    return text + ELLIPSIS


def _row_lines(draw, row: list, lay: Layout, width: int) -> list:
    """One row as drawn lines: [(x offset, text, bold)]. A pair is its label and its value on one
    line when they fit, else the label and the value under it."""
    regular = font(False, lay.text)
    bold = font(True, lay.text)
    if row[0] == "text":
        return [[(0, line, row[1] in ("ssid", "address"))] for line in wrap(draw, row[2], bold if row[1] in ("ssid", "address") else regular, width)]
    label, value = row[2], row[3]
    offset = _width(draw, label + "  ", regular)
    if offset + _width(draw, value, bold) <= width:
        return [[(0, label, False), (offset, value, True)]]
    return [[(0, label, False)]] + [[(0, line, True)] for line in wrap(draw, value, bold, width)]


def render(screen: dict, size: tuple, clock_text: str | None):
    """The screen as a 1-bit image of the display's size (white 1, black 0). `clock_text` is the
    HH:MM of the drawing, put in the corner of every screen but the last one, so a screen that
    stopped changing is seen to be old."""
    width, height = size
    lay = layout_for(size)
    image = Image.new("1", size, WHITE)
    draw = ImageDraw.Draw(image)
    draw.fontmode = "1"
    left = lay.margin
    strip = lay.footer
    qr = screen.get("qr")
    if qr is not None:
        px = qr["px"]
        modules = qr["modules"]
        quiet = QR_QUIET_MODULES * px
        for y, row in enumerate(modules):
            for x, dark in enumerate(row):
                if dark:
                    draw.rectangle([quiet + x * px, quiet + y * px, quiet + (x + 1) * px - 1, quiet + (y + 1) * px - 1], fill=BLACK)
        left = (len(modules) + 2 * QR_QUIET_MODULES) * px + lay.gap
        strip = QR_STRIP_PX
    text_width = width - left - lay.margin
    body_height = height - strip - lay.margin

    # The title: the largest of the layout's sizes it fits at; at the smallest, cut.
    title = screen.get("title") or ""
    title_px = lay.title[-1]
    for px in lay.title:
        if _width(draw, title, font(True, px)) <= text_width:
            title_px = px
            break
    title = _fit(draw, title, font(True, title_px), text_width)

    # The rows that fit under it; what does not is left out in the screen's order, then from the end.
    rows = [list(row) for row in screen.get("rows") or []]
    drop = list(screen.get("drop") or [])
    line = _line_height(lay.text)
    while True:
        drawn = [_row_lines(draw, row, lay, text_width) for row in rows]
        needed = (_line_height(title_px) if title else 0) + sum(len(lines) for lines in drawn) * line
        if needed <= body_height or not rows:
            break
        key = next((k for k in drop if any(row[1] == k for row in rows)), None)
        if key is None:
            rows.pop()
        else:
            rows = [row for row in rows if row[1] != key]
            drop.remove(key)

    y = lay.margin
    if title:
        draw.text((left, y), title, font=font(True, title_px), fill=BLACK)
        y += _line_height(title_px)
    for lines in drawn:
        for parts in lines:
            for offset, text, bold in parts:
                draw.text((left + offset, y), text, font=font(bold, lay.text), fill=BLACK)
            y += line

    # The strip at the foot: the note at the left, the time of drawing at the right.
    small = font(False, lay.small)
    strip_y = height - strip + (strip - _line_height(lay.small)) // 2
    clock_width = 0
    if clock_text and screen.get("clock", True):
        clock_width = _width(draw, clock_text, small)
        draw.text((width - lay.margin - clock_width, strip_y), clock_text, font=small, fill=BLACK)
    if screen.get("note"):
        note = _fit(draw, screen["note"], small, width - 2 * lay.margin - clock_width - (lay.gap if clock_width else 0))
        draw.text((lay.margin, strip_y), note, font=small, fill=BLACK)
    return image


def pbm(image) -> bytes:
    """The image as a binary PBM (P4): what the golden files hold, and what any viewer opens."""
    width, height = image.size
    # PBM's 1 is black; PIL's mode "1" packs white as 1, most significant bit first.
    return f"P4\n{width} {height}\n".encode("ascii") + bytes(b ^ 0xFF for b in image.tobytes())
