"""Unit tests for the box's e-paper panel (P5-13; python3 -m unittest, run by box/check.sh in the
check container): the QR code's text and its size, every screen against a committed golden PBM
on every display (the 4.26" since P5-36), the refresh rule as a decision table, the service
against fake files and a fake panel, and the three drivers' byte sequences against a fake bus.

The pictures need Debian's python3-pil, python3-qrcode and fonts-dejavu-core (the check container
has them, and zbarimg to read a code back); without them the picture tests are skipped, and
box/check.sh fails on a skip.

UPDATE_GOLDENS=1 rewrites box/agent/display-golden/ (then look at every changed picture)."""

import json
import os
import shutil
import subprocess
import tempfile
import time
import unittest

import box_agent_config as config
import box_display as display
import box_epd
import box_epd_waveshare_4in26 as epd426
import box_epd_waveshare_5in as epd5

try:
    import box_display_screens as screens
    import box_epd_waveshare_2in9_v2 as epd29
    from PIL import Image
    PICTURES = os.path.exists(screens.FONT_BOLD)
except ImportError:
    screens = None
    PICTURES = False

HERE = os.path.dirname(os.path.abspath(__file__))
GOLDEN = os.path.join(HERE, "display-golden")
NOW = 1_765_000_000.0  # 2025-12-06T05:46:40Z, 06:46 in Copenhagen
SIZES = {"waveshare-4in26": (800, 480), "waveshare-5in": (960, 552), "waveshare-2in9-v2": (296, 128)}
EXAMPLE = {
    "association": {"name": "Grundejerforeningen Vestre Fælled", "boxName": "gvf"},
    "wifi": {"ssid": "BCentral-GVF", "passphrase": "korrekt-hest-batteri-7"},
    "uplink": {"kind": "wifi", "wifi": {"ssid": "Hjemmenet", "passphrase": "sommerhus2026"}},
    "certificate": {"provider": "desec"},
    "timezone": "Europe/Copenhagen",
    "display": {"model": "waveshare-5in", "language": "en"},
}
LANGUAGES = ("en", "da")
LETTERS_SSID = "Ærø Ålbæk Østergård"


def clock(unix: float) -> str:
    """The tests' time zone: one hour east of UTC, whatever the machine's is."""
    return time.strftime("%H:%M", time.gmtime(unix + 3600))


def status_full() -> dict:
    """The agent's golden status: an operational box on mains with its uplink up."""
    with open(os.path.join(HERE, "golden", "status-full.json"), encoding="utf-8") as f:
        return json.load(f)


def facts(status=None, cfg=EXAMPLE, pressed=None, fallback=False, now=NOW) -> dict:
    return {"status": status_full() if status is None else status, "config": cfg, "now": now,
            "pressedAt": pressed, "fallback": fallback, "domain": "bcentral.dk"}


def on_battery(status: dict, percent=63, minutes=317) -> dict:
    status["power"].update({"source": "battery", "percent": percent, "minutesLeft": minutes})
    return status


def built_in(status: dict) -> dict:
    """The staff wifi on the Pi's own radio (P5-32): no adapter in the AP port at boot."""
    status["ap"].update({"radio": "built-in", "maxClients": 8})
    return status


def in_language(cfg, language: str):
    """The configuration with `display.language` set (P5-21); None stays None."""
    if cfg is None:
        return None
    return {**cfg, "display": {**(cfg.get("display") or {}), "language": language}}


def scenarios(language: str = "en") -> dict:
    """Every screen as the facts that give it, by the golden file's name, in one language. A box
    before its wizard has no configuration, so no language but the default: that screen is in
    the Danish set only, and the Danish set has one more, the letters æ, ø and å."""
    named = {}
    for name, given in english_scenarios().items():
        if given["config"] is None and language != screens_default_language():
            continue
        named[name] = {**given, "config": in_language(given["config"], language)}
    if language == "da":
        # A wifi named with all six (25 bytes of UTF-8, the contract's SSID allows them), and the
        # words: Strøm, dage tilbage.
        letters = status_full()
        letters["cert"]["daysLeft"] = 12
        letters["ap"]["ssid"] = LETTERS_SSID
        named["letters"] = facts(letters, cfg=in_language({**EXAMPLE, "wifi": {"ssid": LETTERS_SSID, "passphrase": "korrekt-hest-batteri-7"}}, "da"))
    return named


def screens_default_language() -> str:
    return screens.DEFAULT_LANGUAGE if screens is not None else "da"


def english_scenarios() -> dict:
    """Every screen as the facts that give it, with the example's English display."""
    low = on_battery(status_full(), 9, 25)
    low["power"]["shutdown"] = {"at": "2025-12-06T05:46:40Z", "percent": 9, "reason": "battery at 9 %, below 10 %: clean power-off"}
    worried = on_battery(status_full())
    worried["uplink"]["up"] = False
    worried["cert"]["daysLeft"] = 12
    setup = status_full()
    setup["mode"] = "setup"
    fresh = {"mode": "setup", "at": "2025-12-06T05:46:40Z", "presence": {"open": False, "until": None}, "led": "setup"}
    error = status_full()
    next(i for i in error["interfaces"] if i["name"] == "eth0")["ipv4"] = "169.254.17.42"
    long_cfg = {**EXAMPLE, "wifi": {"ssid": "Grundejerforeningen Vestre Faelled", "passphrase": "k" * 63}}
    long_status = status_full()
    long_status["ap"]["ssid"] = long_cfg["wifi"]["ssid"]
    return {
        "operational": facts(),
        "operational-built-in": facts(built_in(status_full())),
        "operational-battery-cert-uplink": facts(worried),
        "setup": facts(setup),
        "setup-before-the-wizard": facts(fresh, cfg=None),
        "presence": facts(pressed=NOW - 5),
        "presence-qr-off": facts(cfg={**EXAMPLE, "display": {"model": "waveshare-5in", "showWifiQr": False}}, pressed=NOW - 5),
        "presence-longest-wifi": facts(long_status, cfg=long_cfg, pressed=NOW - 5),
        "powered-off": facts(low),
        "error": facts(error, fallback=True),
    }


# --- the refresh rule ---------------------------------------------------------------------------------


def screen(name: str, **more) -> dict:
    return {"screen": name, **more}


class RefreshRule(unittest.TestCase):
    def test_the_decision_table(self):
        a = screen("operational", title="gvf")
        b = screen("operational", title="gvf", power="battery 65 %")
        presence = screen("presence")
        off = screen("powered_off")
        minute = 60
        table = [
            # (the case, now, wanted, last drawn, when, draw?, the word)
            ("nothing drawn yet", 0, a, None, None, True, "first"),
            ("the same screen a second later", 1, a, a, 0, False, "same"),
            ("the same screen after 23 h 59 min", 24 * 3600 - 60, a, a, 0, False, "same"),
            ("the same screen after 24 h: once against ghosting", 24 * 3600, a, a, 0, True, "ghosting"),
            ("another screen after 2 min 59 s", 3 * minute - 1, b, a, 0, False, "wait"),
            ("another screen after 3 min", 3 * minute, b, a, 0, True, "changed"),
            ("the presence screen does not wait", 1, presence, a, 0, True, "urgent"),
            ("the presence screen again, unchanged", 30, presence, presence, 1, False, "same"),
            ("back from the presence screen does not wait", 61, a, presence, 1, True, "urgent"),
            ("the power-off screen does not wait", 1, off, a, 0, True, "urgent"),
            ("the power-off screen over the presence screen", 2, off, presence, 1, True, "urgent"),
            ("after the power-off screen nothing is drawn", 600, a, off, 0, False, "final"),
            ("… not against ghosting either", 48 * 3600, off, off, 0, False, "final"),
        ]
        for label, mono, wanted, last, last_mono, draw, word in table:
            self.assertEqual((draw, word), display.decide(float(mono), wanted, last, None if last_mono is None else float(last_mono)), label)

    def test_the_numbers_are_the_tasks(self):
        self.assertEqual(180, display.MIN_REFRESH_SECONDS)
        self.assertEqual(86400, display.GHOSTING_SECONDS)
        self.assertEqual(("presence", "powered_off"), display.URGENT_SCREENS)


# --- the service against fake files and a fake panel ---------------------------------------------------


class FakeFiles:
    def __init__(self):
        self.files = {}
        self.writes = []

    def read_text(self, path):
        return self.files.get(path)

    def exists(self, path):
        return path in self.files

    def write_text(self, path, text):
        self.files[path] = text
        self.writes.append(path)

    def clock(self, unix):
        return clock(unix)


class FakePanel:
    def __init__(self, size, fail=False):
        self.size = size
        self.calls = []
        self.shown = []
        self.fail = fail
        self.bus = self

    def init(self):
        self.calls.append("init")
        if self.fail:
            raise box_epd.PanelError("BUSY stayed high for 30 s (is the display connected?)")

    def show(self, image):
        self.calls.append("show")
        self.shown.append(image)

    def sleep(self):
        self.calls.append("sleep")

    def close(self):
        self.calls.append("close")


@unittest.skipUnless(PICTURES, "python3-pil, python3-qrcode and fonts-dejavu-core are needed")
class Service(unittest.TestCase):
    def setUp(self):
        self.files = FakeFiles()
        self.panels = []
        self.logs = []
        self.broken = False

        def drivers(model, rotation):
            panel = FakePanel(SIZES[model], fail=self.broken)
            panel.rotation = rotation
            self.panels.append((model, panel))
            return panel

        self.display = display.Display(files=self.files, drivers=drivers, log=self.logs.append)

    def box(self, cfg=EXAMPLE, status=None):
        self.files.files[display.APPLIED_JSON] = json.dumps(cfg)
        self.files.files[display.STATUS_JSON] = json.dumps(status_full() if status is None else status)
        # The golden status has the button pressed 100 s before NOW: the minute is over.
        self.files.files[display.PRESENCE_FILE] = f"{int(NOW) - 100}\n"

    def state(self):
        return json.loads(self.files.files[display.STATE_JSON])

    def test_without_a_model_the_service_idles_and_builds_no_driver(self):
        for cfg in (None, {k: v for k, v in EXAMPLE.items() if k != "display"}, {**EXAMPLE, "display": {"model": "none"}}, {**EXAMPLE, "display": {"model": "a-television"}}):
            self.setUp()
            if cfg is not None:
                self.box(cfg)
            for second in range(5):
                self.assertEqual("idle", self.display.tick(NOW + second, float(second)))
            self.assertEqual([], self.panels, "no driver, so no pin and no SPI device")
            self.assertEqual({"model": "none", "screen": None, "lastDrawnAt": None, "qr": "off", "error": None}, self.state())
            self.assertEqual([display.STATE_JSON], self.files.writes, "the state is written when it changes, not every second")

    def test_the_default_model_is_none(self):
        self.assertEqual("none", display.model_of({}))
        self.assertEqual("none", display.model_of(None))
        self.assertEqual(config.DISPLAY_MODELS, display.MODELS)

    def test_the_first_look_draws_then_the_same_screen_is_left_alone(self):
        self.box()
        self.assertEqual("drawn", self.display.tick(NOW, 0.0))
        model, panel = self.panels[0]
        self.assertEqual("waveshare-5in", model)
        self.assertEqual(["init", "show", "sleep"], panel.calls)
        self.assertEqual((960, 552), panel.shown[0].size)
        self.assertEqual({"model": "waveshare-5in", "screen": "operational", "lastDrawnAt": "2025-12-06T05:46:40Z", "qr": "shown", "error": None}, self.state())
        # A minute later the clock in the corner would say 06:47: that alone redraws nothing.
        for second in range(1, 600):
            self.assertEqual("same", self.display.tick(NOW + second, float(second)))
        self.assertEqual(1, len(panel.shown))
        self.assertEqual(1, len(self.panels), "one driver for the life of the service")

    def test_a_change_waits_three_minutes_and_a_day_redraws_once(self):
        self.box()
        self.display.tick(NOW, 0.0)
        self.box(status=on_battery(status_full()))
        self.assertEqual("wait", self.display.tick(NOW + 10, 10.0))
        self.assertEqual("wait", self.display.tick(NOW + 179, 179.0))
        self.assertEqual("drawn", self.display.tick(NOW + 180, 180.0))
        self.assertEqual("same", self.display.tick(NOW + 181, 181.0))
        # The charge moves from 63 % to 64 %: both are "65 %" on the glass.
        self.box(status=on_battery(status_full(), 64, 310))
        self.assertEqual("same", self.display.tick(NOW + 400, 400.0))
        self.assertEqual("same", self.display.tick(NOW + 180 + 86399, 180.0 + 86399))
        self.assertEqual("drawn", self.display.tick(NOW + 180 + 86400, 180.0 + 86400))
        self.assertEqual(3, len(self.panels[0][1].shown))

    def test_a_press_shows_the_wifi_at_once_and_a_minute_later_the_screen_is_back(self):
        self.box()
        self.display.tick(NOW, 0.0)
        self.files.files[display.PRESENCE_FILE] = f"{int(NOW) + 20}\n"
        self.assertEqual("drawn", self.display.tick(NOW + 20, 20.0))
        self.assertEqual("presence", self.state()["screen"])
        self.assertEqual("same", self.display.tick(NOW + 79, 79.0))
        self.assertEqual("drawn", self.display.tick(NOW + 80, 80.0), "60 s after the press, not 3 min after the drawing")
        self.assertEqual("operational", self.state()["screen"])

    def test_the_power_off_screen_is_the_last_one(self):
        self.box()
        self.display.tick(NOW, 0.0)
        low = on_battery(status_full(), 9, 25)
        low["power"]["shutdown"] = {"at": "2025-12-06T05:46:50Z", "percent": 9, "reason": "battery at 9 %, below 10 %: clean power-off"}
        self.box(status=low)
        self.assertEqual("drawn", self.display.tick(NOW + 11, 11.0), "at once: the box halts in 20 s")
        self.assertEqual("powered_off", self.state()["screen"])
        self.box()
        self.files.files[display.PRESENCE_FILE] = f"{int(NOW) + 12}\n"
        self.assertEqual("final", self.display.tick(NOW + 12, 12.0))
        self.assertEqual("final", self.display.tick(NOW + 90000, 90000.0))
        self.assertEqual(2, len(self.panels[0][1].shown))

    def test_a_panel_that_does_not_answer_is_said_and_tried_again_after_three_minutes(self):
        self.broken = True
        self.box()
        self.assertEqual("failed", self.display.tick(NOW, 0.0))
        panel = self.panels[0][1]
        self.assertEqual(["init", "close"], panel.calls, "what was opened is let go")
        self.assertEqual({"model": "waveshare-5in", "screen": None, "lastDrawnAt": None, "qr": "shown",
                          "error": "PanelError: BUSY stayed high for 30 s (is the display connected?)"}, self.state())
        self.assertEqual("failed", self.display.tick(NOW + 1, 1.0))
        self.assertEqual("failed", self.display.tick(NOW + 179, 179.0))
        self.assertEqual(["init", "close"], panel.calls, "not every second")
        self.assertEqual(1, len([line for line in self.logs if "did not take" in line]), "said once")
        panel.fail = False
        self.assertEqual("drawn", self.display.tick(NOW + 180, 180.0))
        self.assertIsNone(self.state()["error"])

    def test_before_the_agents_first_status_nothing_is_drawn(self):
        self.files.files[display.APPLIED_JSON] = json.dumps(EXAMPLE)
        self.assertEqual("waiting", self.display.tick(NOW, 0.0))
        self.assertEqual([], self.panels[0][1].calls)

    def test_another_model_is_another_glass(self):
        self.box()
        self.display.tick(NOW, 0.0)
        self.box({**EXAMPLE, "display": {"model": "waveshare-2in9-v2"}})
        self.assertEqual("drawn", self.display.tick(NOW + 1, 1.0), "nothing is known about what the new display shows")
        self.assertEqual(["waveshare-5in", "waveshare-2in9-v2"], [model for model, _ in self.panels])
        self.assertEqual((296, 128), self.panels[1][1].shown[0].size)

    def test_the_4_26_inch_is_a_model_of_its_own(self):
        # P5-36: the panel fitted on the box. Its own driver, its own size; the screen is the
        # same screen, laid out for 800 × 480.
        self.box({**EXAMPLE, "display": {"model": "waveshare-4in26"}})
        self.assertEqual("drawn", self.display.tick(NOW, 0.0))
        model, panel = self.panels[0]
        self.assertEqual("waveshare-4in26", model)
        self.assertEqual(["init", "show", "sleep"], panel.calls)
        self.assertEqual((800, 480), panel.shown[0].size)
        self.assertEqual({"model": "waveshare-4in26", "screen": "operational", "lastDrawnAt": "2025-12-06T05:46:40Z", "qr": "shown", "error": None}, self.state())
        self.assertEqual("waveshare-4in26", display.model_of({"display": {"model": "waveshare-4in26"}}))

    def test_the_default_rotation_is_none_and_only_half_a_turn_is_another(self):
        # P5-18. Anything that is not the contract's 180 is the picture as drawn (the agent's
        # validator refuses it long before; the service never guesses a quarter turn).
        self.assertEqual(0, display.ROTATION_NONE)
        self.assertEqual((0, 180), config.DISPLAY_ROTATIONS)
        for cfg in (None, {}, EXAMPLE, {**EXAMPLE, "display": {"model": "waveshare-5in"}}, {**EXAMPLE, "display": {"rotation": 0}},
                    {**EXAMPLE, "display": {"rotation": 90}}, {**EXAMPLE, "display": {"rotation": "180"}}, {**EXAMPLE, "display": {"rotation": True}},
                    {**EXAMPLE, "display": "waveshare-5in"}):
            self.assertEqual(0, display.rotation_of(cfg), cfg)
        self.assertEqual(180, display.rotation_of({**EXAMPLE, "display": {"model": "waveshare-5in", "rotation": 180}}))

    def test_a_changed_rotation_is_drawn_at_once_through_a_driver_that_turns(self):
        self.box()
        self.assertEqual("drawn", self.display.tick(NOW, 0.0))
        self.assertEqual(0, self.panels[0][1].rotation)
        self.assertEqual("same", self.display.tick(NOW + 1, 1.0))
        # The panel was mounted the other way up and the configuration applied again: the same
        # screen, but what is on the glass is upside down — no three minutes' wait.
        turned = {**EXAMPLE, "display": {**EXAMPLE["display"], "rotation": 180}}
        self.box(turned)
        self.assertEqual("drawn", self.display.tick(NOW + 2, 2.0))
        self.assertEqual([("waveshare-5in", 0), ("waveshare-5in", 180)], [(model, panel.rotation) for model, panel in self.panels])
        self.assertEqual(["init", "show", "sleep"], self.panels[0][1].calls, "the first driver was asleep, its bus closed")
        self.assertEqual(["init", "show", "sleep"], self.panels[1][1].calls)
        self.assertIn("display rotation 0 -> 180", "\n".join(self.logs))
        # The service draws the same picture either way: the turning is the driver's.
        self.assertEqual(screens.pbm(self.panels[0][1].shown[0]), screens.pbm(self.panels[1][1].shown[0]))
        self.assertEqual("same", self.display.tick(NOW + 3, 3.0))
        self.assertEqual(2, len(self.panels))
        # ... and back.
        self.box()
        self.assertEqual("drawn", self.display.tick(NOW + 4, 4.0))
        self.assertEqual(0, self.panels[2][1].rotation)


# --- the QR code ---------------------------------------------------------------------------------------


@unittest.skipUnless(PICTURES, "python3-pil, python3-qrcode and fonts-dejavu-core are needed")
class WifiCode(unittest.TestCase):
    def test_the_payload_and_its_escaping(self):
        self.assertEqual("WIFI:T:WPA;S:BCentral-GVF;P:korrekt-hest-batteri-7;;", screens.wifi_qr_payload("BCentral-GVF", "korrekt-hest-batteri-7"))
        # Each of the five characters the format escapes, in the name and in the passphrase. (The
        # contract refuses some of them in an SSID or a passphrase; the escaping does not rely on it.)
        cases = [
            (";", "\\;"), (",", "\\,"), (":", "\\:"), ("\\", "\\\\"), ('"', '\\"'),
        ]
        for raw, escaped in cases:
            self.assertEqual(f"WIFI:T:WPA;S:a{escaped}b;P:12345678;;", screens.wifi_qr_payload(f"a{raw}b", "12345678"), raw)
            self.assertEqual(f"WIFI:T:WPA;S:net;P:1234{escaped}5678;;", screens.wifi_qr_payload("net", f"1234{raw}5678"), raw)
        self.assertEqual('WIFI:T:WPA;S:Caf\\: 4\\,5;P:\\"a\\:b\\,c\\"x1;;', screens.wifi_qr_payload("Caf: 4,5", '"a:b,c"x1'))
        # Nothing else is touched: a space, a dash, a letter outside ASCII.
        self.assertEqual("WIFI:T:WPA;S:Vestre Fælled;P:kaffe og kage 9;;", screens.wifi_qr_payload("Vestre Fælled", "kaffe og kage 9"))

    def sized(self, ssid, passphrase, model):
        modules = screens.qr_modules(screens.wifi_qr_payload(ssid, passphrase))
        return len(modules), screens.qr_module_px(len(modules), SIZES[model][1])

    def test_the_size_table(self):
        # The staff wifi "BCentral-GVF" (12 characters) with a passphrase of 8, 24, 40 and 63:
        # (modules a side, pixels a module) — None: no code, the name alone.
        table = {
            ("waveshare-4in26", 8): (29, 10), ("waveshare-4in26", 24): (33, 10), ("waveshare-4in26", 40): (37, 9), ("waveshare-4in26", 63): (41, 9),
            ("waveshare-5in", 8): (29, 10), ("waveshare-5in", 24): (33, 10), ("waveshare-5in", 40): (37, 10), ("waveshare-5in", 63): (41, 10),
            ("waveshare-2in9-v2", 8): (29, 2), ("waveshare-2in9-v2", 24): (33, 2), ("waveshare-2in9-v2", 40): (37, 2), ("waveshare-2in9-v2", 63): (41, None),
        }
        for (model, length), expected in table.items():
            self.assertEqual(expected, self.sized("BCentral-GVF", "k" * length, model), (model, length))

    def test_the_module_rule(self):
        # At most 10 px; the code and its 4-module quiet zone in the height less 32 px.
        self.assertEqual(10, screens.qr_module_px(21, 552))
        self.assertEqual(10, screens.qr_module_px(44, 552), "52 modules with the quiet zone: 520 px")
        self.assertEqual(9, screens.qr_module_px(45, 552))
        self.assertEqual(10, screens.qr_module_px(36, 480), "44 modules with the quiet zone: 440 of the 4.26\"'s 448 px")
        self.assertEqual(9, screens.qr_module_px(37, 480))
        self.assertEqual(6, screens.qr_module_px(57, 480), "65 modules in 448 px")
        self.assertEqual(2, screens.qr_module_px(40, 128), "48 modules in 96 px")
        self.assertIsNone(screens.qr_module_px(41, 128), "49 modules in 96 px is under 2 px")

    def test_every_valid_wifi_fits_the_large_display_at_8_px_or_more(self):
        # 32 characters of name, 63 of passphrase; then the same with every character one the
        # format escapes (a name may hold `,` and `:`, a passphrase `,`, `:` and `"`).
        modules, px = self.sized("N" * 32, "k" * 63, "waveshare-5in")
        self.assertGreaterEqual(px, 8)
        modules, px = self.sized("," * 32, ":" * 63, "waveshare-5in")
        self.assertGreaterEqual(px, 8)
        self.assertLessEqual((modules + 8) * px, 520)

    def test_every_valid_wifi_fits_the_4_26_inch_at_6_px_or_more(self):
        # P5-36: the same wifis on 480 lines. A 63-character passphrase under the longest plain
        # name is version 7 (45 modules) at 8 px; with every character escaped it is version 10
        # (57 modules) at 6 px — the smallest module of any valid wifi, 390 px with its quiet zone.
        self.assertEqual((45, 8), self.sized("N" * 32, "k" * 63, "waveshare-4in26"))
        modules, px = self.sized("," * 32, ":" * 63, "waveshare-4in26")
        self.assertEqual((57, 6), (modules, px))
        self.assertLessEqual((modules + 8) * px, 480 - screens.QR_STRIP_PX)
        self.assertEqual((57, 6), self.sized('"' * 32, '"' * 63, "waveshare-4in26"))

    def test_a_press_says_shown_off_or_too_long(self):
        large, small = SIZES["waveshare-5in"], SIZES["waveshare-2in9-v2"]
        self.assertEqual("shown", screens.wifi_qr(EXAMPLE, "BCentral-GVF", large)[0])
        self.assertEqual("shown", screens.wifi_qr(EXAMPLE, "BCentral-GVF", small)[0])
        long_cfg = {**EXAMPLE, "wifi": {"ssid": "BCentral-GVF", "passphrase": "k" * 63}}
        self.assertEqual("shown", screens.wifi_qr(long_cfg, "BCentral-GVF", large)[0])
        self.assertEqual("shown", screens.wifi_qr(long_cfg, "BCentral-GVF", SIZES["waveshare-4in26"])[0])
        self.assertEqual(("too-long", None, None), screens.wifi_qr(long_cfg, "BCentral-GVF", small))
        self.assertEqual("off", screens.wifi_qr({**EXAMPLE, "display": {"showWifiQr": False}}, "BCentral-GVF", large)[0])
        self.assertEqual("off", screens.wifi_qr(None, "BCentral-setup", large)[0], "nothing applied: no staff wifi")
        self.assertEqual("off", screens.wifi_qr(EXAMPLE, "BCentral-setup", large)[0], "the setup AP is on the air, not the staff wifi")
        self.assertEqual(config.DISPLAY_QR_STATES, screens.QR_STATES)

    @unittest.skipUnless(shutil.which("zbarimg"), "zbarimg (zbar-tools) is needed")
    def test_a_phone_would_read_the_code_off_every_display(self):
        for model, size in SIZES.items():
            content = screens.content(facts(pressed=NOW - 5), size, clock)
            image = screens.render(content, size, clock(NOW))
            with tempfile.TemporaryDirectory() as tmp:
                path = os.path.join(tmp, "presence.pbm")
                with open(path, "wb") as f:
                    f.write(screens.pbm(image))
                # The 2 px modules of the small display are enlarged as a camera close to it would see them.
                if size[1] < 400:
                    Image.open(path).resize((size[0] * 4, size[1] * 4), Image.Resampling.NEAREST).save(path)
                read = subprocess.run(["zbarimg", "--quiet", "--raw", path], capture_output=True, text=True, check=False)
            self.assertEqual("WIFI:T:WPA;S:BCentral-GVF;P:korrekt-hest-batteri-7;;\n", read.stdout, model + ": " + read.stderr)


# --- the screens ------------------------------------------------------------------------------------------


def golden(name: str, actual: bytes) -> bytes:
    path = os.path.join(GOLDEN, name)
    if os.environ.get("UPDATE_GOLDENS") == "1":
        os.makedirs(GOLDEN, exist_ok=True)
        with open(path, "wb") as f:
            f.write(actual)
    with open(path, "rb") as f:
        return f.read()


@unittest.skipUnless(PICTURES, "python3-pil, python3-qrcode and fonts-dejavu-core are needed")
class Screens(unittest.TestCase):
    def test_every_screen_on_both_displays_in_both_languages_is_its_golden_picture(self):
        written = set()
        for model, size in SIZES.items():
            for language in LANGUAGES:
                for name, given in scenarios(language).items():
                    content = screens.content(given, size, clock)
                    image = screens.render(content, size, clock(NOW))
                    self.assertEqual(size, image.size)
                    self.assertEqual("1", image.mode)
                    actual = screens.pbm(image)
                    file = f"{model}-{language}-{name}.pbm"
                    written.add(file)
                    self.assertTrue(golden(file, actual) == actual, f"{file} differs (UPDATE_GOLDENS=1 writes it; look at it)")
        # Every golden file is a picture of today's screens: none is left over from a renamed one.
        self.assertEqual(sorted(written), sorted(name for name in os.listdir(GOLDEN) if name.endswith(".pbm")))
        self.assertEqual(60, len(written))  # 20 a display: the 4.26" since P5-36

    def test_the_screens_speak_the_configured_language_and_danish_without_one(self):
        # P5-21: the two tables hold the same words, each filled in the same way.
        self.assertEqual(("da", "en"), screens.LANGUAGES)
        self.assertEqual(config.DISPLAY_LANGUAGES, screens.LANGUAGES)
        self.assertEqual("da", screens.DEFAULT_LANGUAGE)
        self.assertEqual(set(screens.LANGUAGES), set(screens.TEXTS))
        self.assertEqual(sorted(screens.TEXTS["en"]), sorted(screens.TEXTS["da"]), "a key missing from one table")
        import string
        for key in screens.TEXTS["en"]:
            fields = {language: sorted(f for _, f, _, _ in string.Formatter().parse(screens.TEXTS[language][key]) if f) for language in screens.LANGUAGES}
            self.assertEqual(fields["en"], fields["da"], key)
            for language in screens.LANGUAGES:
                self.assertTrue(screens.TEXTS[language][key].strip(), f"{language}: {key} is empty")
                self.assertNotRegex(screens.TEXTS[language][key], r"\bP\d+-\d+", f"{language}: {key} holds a task id")
        # The configuration's word picks the table; none, or a word the contract lacks, is Danish.
        for cfg, language in ((None, "da"), ({}, "da"), (EXAMPLE, "en"), ({**EXAMPLE, "display": {"model": "waveshare-5in"}}, "da"),
                              ({**EXAMPLE, "display": {"language": "da"}}, "da"), ({**EXAMPLE, "display": {"language": "de"}}, "da"),
                              ({**EXAMPLE, "display": {"language": ["en"]}}, "da")):
            self.assertEqual(language, screens.language_of(cfg), cfg)
        size = SIZES["waveshare-5in"]
        danish = screens.content(scenarios("da")["operational-battery-cert-uplink"], size, clock)
        self.assertEqual([["pair", "power", "Strøm", "batteri 65 %, ca. 5 t"], ["pair", "uplink", "Internet", "nede"], ["pair", "cert", "Certifikat", "12 dage tilbage"]], danish["rows"][2:])
        self.assertEqual("Opsætning", screens.content(scenarios("da")["setup-before-the-wizard"], size, clock)["title"])
        self.assertEqual("Åben i 10 min efter knaptryk", screens.content(scenarios("da")["presence"], size, clock)["note"])
        off = screens.content(scenarios("da")["powered-off"], size, clock)
        self.assertEqual("Slukket 06:46", off["title"])
        self.assertEqual(["Batteriet er tomt.", "Sæt strøm til, og tryk på knappen for at starte."], [row[2] for row in off["rows"]])
        # One day is a day, in both languages; under one the certificate has run out.
        self.assertEqual(["1 day left", "2 days left", "1 dag tilbage", "2 dage tilbage"],
                         [screens.days_left(language, days) for language in ("en", "da") for days in (1, 2)])
        self.assertEqual(["ca. 5 t", "ca. 1 t 50 min", "ca. 1 t", "ca. 50 min", "under 10 min"],
                         [screens.about_left(minutes, "da") for minutes in (317, 119, 60, 59, 9)])

    def test_the_note_at_the_foot_is_never_cut_in_either_language(self):
        # The strip's note shares the line with the time; a Danish note longer than the English
        # one would end in an ellipsis on the 2.9" display (P5-21 shortened it).
        from PIL import ImageDraw
        for model, size in SIZES.items():
            lay = screens.layout_for(size)
            draw = ImageDraw.Draw(Image.new("1", size, 1))
            small = screens.font(False, lay.small)
            room = size[0] - 2 * lay.margin - screens._width(draw, clock(NOW), small) - lay.gap
            for language in LANGUAGES:
                for name, given in scenarios(language).items():
                    note = screens.content(given, size, clock)["note"]
                    if note is not None:
                        self.assertLessEqual(screens._width(draw, note, small), room, f"{model} {language} {name}: {note}")

    def test_the_danish_letters_are_drawn_with_the_font_the_image_carries(self):
        # The image installs fonts-dejavu-core (box/packages.txt); its DejaVu Sans has the three
        # letters, each its own shape — not an empty box, not the a or the o it is built on.
        self.assertEqual("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", screens.FONT_REGULAR)
        for bold in (False, True):
            face = screens.font(bold, 44)
            masks = {letter: bytes(face.getmask(letter)) for letter in "æøåÆØÅaoAOe"}
            for letter in "æøåÆØÅ":
                self.assertTrue(any(masks[letter]), f"{letter} is drawn as nothing")
            self.assertEqual(11, len(set(masks.values())), "two letters share a shape")
            notdef = bytes(face.getmask(chr(0xE000)))  # a private-use code point: no font has it
            for letter in "æøåÆØÅ":
                self.assertNotEqual(notdef, masks[letter], f"{letter} is the font's missing-letter box")
        # The letters screen holds all three, in the wifi's name and in the words.
        content = screens.content(scenarios("da")["letters"], SIZES["waveshare-5in"], clock)
        words = json.dumps(content["rows"], ensure_ascii=False)
        for letter in "æøåÆØÅ":
            self.assertIn(letter, words)

    def test_the_built_in_radio_is_one_line_in_both_languages(self):
        # P5-32: the staff wifi on the Pi's own radio says so, with the client limit from the
        # status, on the operational and the setup screen; an adapter says nothing.
        size = SIZES["waveshare-5in"]
        lines = {"en": "On the Pi's built-in wifi: at most 8 devices, until an adapter is in the AP port.",
                 "da": "På Pi'ens indbyggede wifi: højst 8 enheder, indtil der sidder en adapter i AP-porten."}
        for language, line in lines.items():
            operational = screens.content(scenarios(language)["operational-built-in"], size, clock)
            self.assertEqual([["text", "builtin", line]], [row for row in operational["rows"] if row[1] == "builtin"])
            setup = status_full()
            setup["mode"] = "setup"
            shown = screens.content(facts(built_in(setup), cfg=in_language(EXAMPLE, language)), size, clock)
            self.assertEqual("setup", shown["screen"])
            self.assertIn(["text", "builtin", line], shown["rows"])
            for adapter in (scenarios(language)["operational"], scenarios(language)["setup"]):
                self.assertFalse(any(row[1] == "builtin" for row in screens.content(adapter, size, clock)["rows"]))
        one = built_in(status_full())
        one["ap"]["maxClients"] = 1
        self.assertEqual("On the Pi's built-in wifi: at most 1 device, until an adapter is in the AP port.", screens.built_in_radio(one, "en"))
        self.assertIsNone(screens.built_in_radio({"ap": {"radio": "built-in"}}, "en"), "no limit in the status: no line")
        self.assertIsNone(screens.built_in_radio({}, "da"))
        # The small display leaves it out before the wifi's name.
        self.assertLess(screens.content(scenarios("en")["operational-built-in"], SIZES["waveshare-2in9-v2"], clock)["drop"].index("builtin"),
                        screens.content(scenarios("en")["operational-built-in"], SIZES["waveshare-2in9-v2"], clock)["drop"].index("wifi"))

    def test_the_screen_the_facts_ask_for(self):
        chosen = {name: screens.choose(given) for name, given in english_scenarios().items()}
        self.assertEqual({
            "operational": "operational", "operational-built-in": "operational", "operational-battery-cert-uplink": "operational", "setup": "setup", "setup-before-the-wizard": "setup",
            "presence": "presence", "presence-qr-off": "presence", "presence-longest-wifi": "presence", "powered-off": "powered_off", "error": "error",
        }, chosen)
        self.assertEqual(set(screens.SCREENS), set(chosen.values()))
        self.assertEqual(config.DISPLAY_SCREENS, screens.SCREENS)
        # The order: the power-off over everything; the error over a press; a press over the mode.
        low = english_scenarios()["powered-off"]
        self.assertEqual("powered_off", screens.choose({**low, "fallback": True, "pressedAt": NOW - 1}))
        self.assertEqual("error", screens.choose(facts(fallback=True, pressed=NOW - 1)))
        self.assertEqual("presence", screens.choose({**english_scenarios()["setup"], "pressedAt": NOW - 1}))
        # The press shows for 60 s; the golden status's press was 100 s ago.
        self.assertEqual("presence", screens.choose(facts(pressed=NOW - 59)))
        self.assertEqual("operational", screens.choose(facts(pressed=NOW - 60)))
        self.assertEqual("operational", screens.choose(facts(pressed=NOW + 5)), "a press in the future (the clock stepped back) shows nothing")

    def test_what_the_operational_screen_says(self):
        size = SIZES["waveshare-5in"]
        plain = screens.content(english_scenarios()["operational"], size, clock)
        self.assertEqual("gvf", plain["title"])
        self.assertEqual([["text", "url", "https://gvf.box.bcentral.dk"], ["pair", "wifi", "Wifi", "BCentral-GVF"], ["pair", "power", "Power", "mains"], ["pair", "uplink", "Internet", "up"]], plain["rows"])
        worried = screens.content(english_scenarios()["operational-battery-cert-uplink"], size, clock)
        self.assertEqual([["pair", "power", "Power", "battery 65 %, about 5 h"], ["pair", "uplink", "Internet", "down"], ["pair", "cert", "Certificate", "12 days left"]], worried["rows"][2:])
        # 14 days left is not under 14; a box with no uplink configured has no uplink line.
        calm = status_full()
        calm["cert"]["daysLeft"] = 14
        calm["uplink"]["kind"] = "none"
        self.assertEqual(["url", "wifi", "power"], [row[1] for row in screens.content(facts(calm), size, clock)["rows"]])

    def test_the_rounding_keeps_the_screen_still(self):
        self.assertEqual([60, 65, 65, 65, 65, 65, 70], [screens.round_percent(p) for p in (62.4, 62.5, 63, 65, 66.9, 67.4, 67.5)])
        self.assertEqual("about 5 h", screens.about_left(317, "en"))
        self.assertEqual("about 5 h", screens.about_left(359, "en"))
        self.assertEqual("about 2 h", screens.about_left(120, "en"))
        self.assertEqual("about 1 h 50 min", screens.about_left(119, "en"))
        self.assertEqual("about 1 h", screens.about_left(60, "en"))
        self.assertEqual("about 50 min", screens.about_left(59, "en"))
        self.assertEqual("under 10 min", screens.about_left(9, "en"))
        self.assertIsNone(screens.about_left(None, "en"))
        size = SIZES["waveshare-5in"]
        # On mains the charge is not on the screen at all: a charging battery redraws nothing.
        a = status_full()
        b = status_full()
        b["power"]["percent"] = 40
        self.assertEqual(screens.content(facts(a), size, clock), screens.content(facts(b), size, clock))
        # On the battery 67 % and 63 %, 5 h 17 min and 5 h 10 min are one screen; a minute later too.
        first = screens.content(facts(on_battery(status_full(), 67, 317)), size, clock)
        second = screens.content(facts(on_battery(status_full(), 63, 310), now=NOW + 60), size, clock)
        self.assertEqual(first, second)

    def test_no_screen_spells_a_passphrase(self):
        secrets = ("korrekt-hest-batteri-7", "k" * 63, "sommerhus2026", "bcentral-setup")
        for model, size in SIZES.items():
            for name, given in english_scenarios().items():
                content = screens.content(given, size, clock)
                words = json.dumps({key: value for key, value in content.items() if key != "qr"}, ensure_ascii=False)
                for secret in secrets:
                    self.assertNotIn(secret, words, f"{model} {name}")
                if content["qr"] is not None:
                    self.assertEqual("presence", content["screen"], "the code is on the presence screen only")
        self.assertIsNone(screens.content(english_scenarios()["presence-qr-off"], SIZES["waveshare-5in"], clock)["qr"])
        self.assertIsNone(screens.content(english_scenarios()["setup-before-the-wizard"] | {"pressedAt": NOW - 1}, SIZES["waveshare-5in"], clock)["qr"], "the setup passphrase is never a code")

    def test_the_power_off_screen_says_when_and_what_to_do(self):
        content = screens.content(english_scenarios()["powered-off"], SIZES["waveshare-5in"], clock)
        self.assertEqual("Switched off 06:46", content["title"])
        self.assertEqual(["Battery empty.", "Connect power; press the button to start."], [row[2] for row in content["rows"]])
        self.assertFalse(content["clock"], "its time is the time it was switched off")

    def test_the_name_is_14_mm_high_on_the_large_display(self):
        # 960 px over 110.6 mm of glass; the tall letters of the title at its largest size.
        px_per_mm = 960 / 110.6
        left, top, right, bottom = screens.font(True, screens.LARGE.title[0]).getbbox("b")
        self.assertGreaterEqual((bottom - top) / px_per_mm, 14.0)
        # "gvf" is drawn at that size; a name too wide for it steps down, never under the smallest.
        image = screens.render(screens.content(english_scenarios()["operational"], (960, 552), clock), (960, 552), "06:46")
        rows = [y for y in range(552) if any(image.getpixel((x, y)) == 0 for x in range(16, 400))]
        self.assertGreaterEqual(rows[0], 16)
        self.assertEqual(4, len(screens.LARGE.title))
        self.assertEqual(72, screens.LARGE.title[-1])

    def test_the_name_is_14_mm_high_on_the_4_26_inch_too(self):
        # P5-36: 800 × 480 on a 4.26" diagonal of square pixels, 8.62 px a millimetre.
        import math
        px_per_mm = math.hypot(800, 480) / (4.26 * 25.4)
        self.assertAlmostEqual(8.622, px_per_mm, places=3)
        self.assertIs(screens.MEDIUM, screens.layout_for((800, 480)))
        self.assertIs(screens.LARGE, screens.layout_for((960, 552)))
        self.assertIs(screens.SMALL, screens.layout_for((296, 128)))
        left, top, right, bottom = screens.font(True, screens.MEDIUM.title[0]).getbbox("b")
        self.assertGreaterEqual((bottom - top) / px_per_mm, 14.0)
        image = screens.render(screens.content(english_scenarios()["operational"], (800, 480), clock), (800, 480), "06:46")
        rows = [y for y in range(480) if any(image.getpixel((x, y)) == 0 for x in range(16, 400))]
        self.assertGreaterEqual(rows[0], 16)
        self.assertEqual(72, screens.MEDIUM.title[-1])
        # The title and five lines of text fill the body to the pixel: 480 less the strip and the margin.
        lay = screens.MEDIUM
        self.assertEqual(480 - lay.footer - lay.margin, screens._line_height(lay.title[0]) + 5 * screens._line_height(lay.text))

    def test_what_the_4_26_inch_leaves_out(self):
        # P5-36: the operational screen with every row (address, wifi, power, uplink, certificate)
        # keeps them all, as on the 5". The built-in radio's line takes three lines, so the
        # address and the uplink go (the screen's order); the presence screen of the longest
        # wifi name keeps the name and leaves out how to scan. Nothing else leaves anything out.
        size = SIZES["waveshare-4in26"]
        cut = {"operational-built-in": ["url", "uplink"], "presence-longest-wifi": ["how"]}
        for language in LANGUAGES:
            for name, given in scenarios(language).items():
                content = screens.content(given, size, clock)
                whole = screens.pbm(screens.render(content, size, "06:46"))
                kept = dict(content, rows=[row for row in content["rows"] if row[1] not in cut.get(name, [])], drop=[])
                self.assertTrue(whole == screens.pbm(screens.render(kept, size, "06:46")), f"{language} {name}: leaves out {cut.get(name, [])}")
                for key in cut.get(name, []):
                    self.assertIn(key, [row[1] for row in content["rows"]], f"{language} {name}: {key} is on the screen's list")

    def test_what_does_not_fit_the_small_display_is_left_out_in_order(self):
        size = SIZES["waveshare-2in9-v2"]
        content = screens.content(english_scenarios()["operational-battery-cert-uplink"], size, clock)
        self.assertEqual(["url", "wifi", "power", "uplink", "cert"], [row[1] for row in content["rows"]])
        self.assertEqual(["url", "uplink", "builtin", "wifi"], content["drop"])
        # Five rows of 18 px under a 36 px title do not fit 128 px less the 16 px strip: the
        # address goes first, and the picture without it is the golden one.
        without = dict(content, rows=[row for row in content["rows"] if row[1] != "url"])
        self.assertEqual(screens.pbm(screens.render(content, size, "06:46")), screens.pbm(screens.render(without, size, "06:46")))
        with_all = dict(content, drop=[])
        self.assertNotEqual(screens.pbm(screens.render(content, size, "06:46")), screens.pbm(screens.render(with_all, size, "06:46")))


# --- the drivers against a fake bus -----------------------------------------------------------------------


class FakeBus:
    """What a driver does to the wires, in order."""

    def __init__(self):
        self.log = []

    def open(self):
        self.log.append(("open",))

    def close(self):
        self.log.append(("close",))

    def reset(self, high_ms, low_ms, after_ms):
        self.log.append(("reset", high_ms, low_ms, after_ms))

    def command(self, byte):
        self.log.append(("command", byte))

    def data(self, values):
        self.log.append(("data", bytes(values)))

    def wait_idle(self):
        self.log.append(("wait",))

    def sleep_ms(self, ms):
        self.log.append(("sleep", ms))

    def frames(self):
        """The log as (command, its data bytes) pairs, the waits and the rest between them."""
        out = []
        for entry in self.log:
            if entry[0] == "command":
                out.append([entry[1], b""])
            elif entry[0] == "data":
                out[-1][1] += entry[1]
            else:
                out.append(entry)
        return [tuple(e) if isinstance(e, list) else e for e in out]


class Drivers(unittest.TestCase):
    def test_the_wires_are_the_enclosures(self):
        self.assertEqual((17, 25, 24, 18), (box_epd.PIN_RST, box_epd.PIN_DC, box_epd.PIN_BUSY, box_epd.PIN_PWR))
        self.assertEqual((0, 0), (box_epd.SPI_BUS, box_epd.SPI_DEVICE))
        self.assertEqual("pinctrl-rp1", box_epd.GPIO_CHIP_LABEL)
        for pin in (box_epd.PIN_RST, box_epd.PIN_DC, box_epd.PIN_BUSY, box_epd.PIN_PWR, 8, 10, 11, 13):
            self.assertIn(pin, config.GPIO_RESERVED, "never offered as the power-loss pin")

    def test_the_5_inch_init_is_the_reference_sequence(self):
        bus = FakeBus()
        panel = epd5.Panel(bus)
        self.assertEqual((960, 552), panel.size)
        panel.init()
        self.assertEqual([
            ("open",), ("reset", 20, 2, 20), ("wait",),
            (0x12, b""), ("wait",),
            (0x18, bytes([0x80])),
            (0x0C, bytes([0xAE, 0xC7, 0xC3, 0xC0, 0x80])),
            (0x01, bytes([0x27, 0x02, 0x02])),
            (0x11, bytes([0x01])),
            (0x44, bytes([0x00, 0x00, 0xBF, 0x03])),
            (0x45, bytes([0x27, 0x02, 0x00, 0x00])),
            (0x4E, bytes([0x00, 0x00])),
            (0x4F, bytes([0x00, 0x00])),
            ("wait",),
            (0x3C, bytes([0x01])),
        ], bus.frames())
        # Each parameter is a transfer of its own, as the reference sends them.
        self.assertIn(("data", bytes([0xAE])), bus.log)

    @unittest.skipUnless(PICTURES, "python3-pil is needed")
    def test_the_5_inch_shows_one_bit_a_pixel_and_sleeps(self):
        bus = FakeBus()
        panel = epd5.Panel(bus)
        image = Image.new("1", (960, 552), 1)
        image.putpixel((0, 0), 0)
        image.putpixel((959, 551), 0)
        panel.show(image)
        frames = bus.frames()
        self.assertEqual(0x24, frames[0][0])
        ram = frames[0][1]
        self.assertEqual(960 * 552 // 8, len(ram))
        self.assertEqual((0x7F, 0xFE), (ram[0], ram[-1]), "black is a 0 bit; the first pixel is the top bit of the first byte")
        self.assertEqual(ram.count(0xFF), len(ram) - 2)
        self.assertEqual([(0x22, bytes([0xF7])), (0x20, b""), ("wait",)], frames[1:])
        self.assertEqual(1, len([e for e in bus.log if e[0] == "data" and len(e[1]) > 1]), "the picture is one transfer")
        bus.log.clear()
        panel.sleep()
        self.assertEqual([(0x10, bytes([0x01])), ("sleep", 2000), ("close",)], bus.frames())
        with self.assertRaises(ValueError):
            panel.show(Image.new("1", (296, 128), 1))

    def test_the_4_26_inch_init_is_the_reference_sequence(self):
        # P5-36: epd4in26.py's init at d28b3c4 — the 5"'s commands for 800 × 480, the border
        # waveform before the data entry mode.
        bus = FakeBus()
        panel = epd426.Panel(bus)
        self.assertEqual((800, 480), panel.size)
        panel.init()
        self.assertEqual([
            ("open",), ("reset", 20, 2, 20), ("wait",),
            (0x12, b""), ("wait",),
            (0x18, bytes([0x80])),
            (0x0C, bytes([0xAE, 0xC7, 0xC3, 0xC0, 0x80])),
            (0x01, bytes([0xDF, 0x01, 0x02])),
            (0x3C, bytes([0x01])),
            (0x11, bytes([0x01])),
            (0x44, bytes([0x00, 0x00, 0x1F, 0x03])),
            (0x45, bytes([0xDF, 0x01, 0x00, 0x00])),
            (0x4E, bytes([0x00, 0x00])),
            (0x4F, bytes([0x00, 0x00])),
            ("wait",),
        ], bus.frames())
        self.assertIn(("data", bytes([0xAE])), bus.log)

    @unittest.skipUnless(PICTURES, "python3-pil is needed")
    def test_the_4_26_inch_shows_one_bit_a_pixel_and_sleeps(self):
        bus = FakeBus()
        panel = epd426.Panel(bus)
        image = Image.new("1", (800, 480), 1)
        image.putpixel((0, 0), 0)
        image.putpixel((799, 479), 0)
        image.putpixel((9, 1), 0)  # the second row starts at byte 100: bit 1 of byte 101
        panel.show(image)
        frames = bus.frames()
        self.assertEqual(0x24, frames[0][0])
        ram = frames[0][1]
        self.assertEqual(800 * 480 // 8, len(ram))
        self.assertEqual((0x7F, 0xFE, 0xBF), (ram[0], ram[-1], ram[101]))
        self.assertEqual(ram.count(0xFF), len(ram) - 3)
        self.assertEqual([(0x22, bytes([0xF7])), (0x20, b""), ("wait",)], frames[1:])
        self.assertEqual(1, len([e for e in bus.log if e[0] == "data" and len(e[1]) > 1]), "the picture is one transfer")
        bus.log.clear()
        panel.sleep()
        self.assertEqual([(0x10, bytes([0x01])), ("sleep", 2000), ("close",)], bus.frames())
        for wrong in ((960, 552), (480, 800)):
            with self.assertRaises(ValueError):
                panel.show(Image.new("1", wrong, 1))

    @unittest.skipUnless(PICTURES, "python3-pil is needed")
    def test_the_2_9_inch_init_is_the_reference_sequence_with_its_waveform(self):
        bus = FakeBus()
        panel = epd29.Panel(bus)
        self.assertEqual((296, 128), panel.size)
        panel.init()
        lut = bytes(epd29.WS_20_30)
        self.assertEqual(159, len(lut))
        self.assertEqual([
            ("open",), ("reset", 50, 2, 50), ("wait",),
            (0x12, b""), ("wait",),
            (0x01, bytes([0x27, 0x01, 0x00])),
            (0x11, bytes([0x03])),
            (0x44, bytes([0x00, 0x0F])),
            (0x45, bytes([0x00, 0x00, 0x27, 0x01])),
            (0x21, bytes([0x00, 0x80])),
            (0x4E, bytes([0x00])),
            (0x4F, bytes([0x00, 0x00])),
            ("wait",),
            (0x32, lut[:153]), ("wait",),
            (0x3F, bytes([0x22])),
            (0x03, bytes([0x17])),
            (0x04, bytes([0x41, 0x00, 0x32])),
            (0x2C, bytes([0x36])),
        ], bus.frames())
        # The table as the reference file has it (its SHA-256, taken when it was copied).
        import hashlib
        self.assertEqual("4c4da91aa687006729d01d0fc2289c5d4767bf8608c40d3ce9befba42d9f5d53", hashlib.sha256(lut).hexdigest())

    @unittest.skipUnless(PICTURES, "python3-pil is needed")
    def test_the_2_9_inch_turns_the_lying_picture_upright(self):
        bus = FakeBus()
        panel = epd29.Panel(bus)
        image = Image.new("1", (296, 128), 1)
        # The reference getbuffer: a pixel at x, y of the lying picture is at y, 295 − x upright.
        image.putpixel((0, 0), 0)      # → (0, 295): the last row, the first bit
        image.putpixel((295, 127), 0)  # → (127, 0): the first row, the last bit
        image.putpixel((10, 3), 0)     # → (3, 285)
        panel.show(image)
        frames = bus.frames()
        ram = frames[0][1]
        self.assertEqual((0x24, 128 * 296 // 8), (frames[0][0], len(ram)))
        row = 128 // 8
        self.assertEqual(0x7F, ram[295 * row])
        self.assertEqual(0xFE, ram[row - 1])
        self.assertEqual(0xEF, ram[285 * row])
        self.assertEqual(ram.count(0xFF), len(ram) - 3)
        self.assertEqual([(0x22, bytes([0xC7])), (0x20, b""), ("wait",)], frames[1:])
        bus.log.clear()
        panel.sleep()
        self.assertEqual([(0x10, bytes([0x01])), ("sleep", 2000), ("close",)], bus.frames())

    # --- the rotation (P5-18) ---

    def ram(self, driver, image, rotation=None):
        bus = FakeBus()
        panel = driver.Panel(bus) if rotation is None else driver.Panel(bus, rotation)
        panel.show(image)
        frames = bus.frames()
        self.assertEqual(0x24, frames[0][0])
        return frames[0][1]

    @unittest.skipUnless(PICTURES, "python3-pil is needed")
    def test_every_picture_turned_180_is_its_golden_rotated_pixel_for_pixel(self):
        # The goldens are the pictures as drawn (rotation 0). What a driver with rotation 180
        # sends is the same glass read from the far corner backwards: every pixel of the 0
        # picture's RAM at (x, y) is at (width − 1 − x, height − 1 − y).
        import io
        glass = {"waveshare-4in26": (epd426, (800, 480)), "waveshare-5in": (epd5, (960, 552)), "waveshare-2in9-v2": (epd29, (128, 296))}
        names = sorted(name for name in os.listdir(GOLDEN) if name.endswith(".pbm"))
        self.assertEqual(60, len(names))  # both languages since P5-21; the built-in radio's screen since P5-32; the 4.26" since P5-36
        seen = {model: 0 for model in glass}
        for name in names:
            model = next(m for m in glass if name.startswith(m + "-"))
            driver, ram_size = glass[model]
            with open(os.path.join(GOLDEN, name), "rb") as f:
                image = Image.open(io.BytesIO(f.read()))
                image.load()
            self.assertEqual(SIZES[model], image.size, name)
            upright = self.ram(driver, image)
            self.assertEqual(upright, self.ram(driver, image, 0), f"{name}: 0 is no rotation")
            turned = self.ram(driver, image, 180)
            self.assertEqual(len(upright), len(turned))
            self.assertNotEqual(upright, turned, f"{name}: no picture is its own half turn")
            a = Image.frombytes("1", ram_size, upright)
            b = Image.frombytes("1", ram_size, turned)
            pixels = list(a.getdata())
            self.assertEqual(ram_size[0] * ram_size[1], len(pixels))
            self.assertTrue(pixels[::-1] == list(b.getdata()), f"{name}: turned 180 is not the golden rotated")
            # The same said in bytes (both widths are whole bytes): the bytes backwards, each
            # byte's bits backwards.
            self.assertTrue(bytes(int(f"{byte:08b}"[::-1], 2) for byte in reversed(upright)) == turned, name)
            # A corner by hand: the 0 picture's first pixel is the 180 picture's last.
            self.assertEqual(a.getpixel((0, 0)), b.getpixel((ram_size[0] - 1, ram_size[1] - 1)))
            self.assertEqual(a.getpixel((ram_size[0] - 1, 0)), b.getpixel((0, ram_size[1] - 1)))
            seen[model] += 1
        self.assertEqual({"waveshare-4in26": 20, "waveshare-5in": 20, "waveshare-2in9-v2": 20}, seen)

    @unittest.skipUnless(PICTURES, "python3-pil is needed")
    def test_a_turned_panel_takes_the_same_sizes_and_nothing_but_half_a_turn(self):
        image = Image.new("1", (960, 552), 1)
        image.putpixel((0, 0), 0)
        ram = self.ram(epd5, image, 180)
        self.assertEqual((0xFF, 0xFE), (ram[0], ram[-1]), "the top left pixel is the last bit sent")
        self.assertEqual(ram.count(0xFF), len(ram) - 1)
        lying = Image.new("1", (296, 128), 1)
        lying.putpixel((0, 0), 0)  # upright (0, 295) as drawn; turned: (127, 0)
        ram = self.ram(epd29, lying, 180)
        self.assertEqual(0xFE, ram[128 // 8 - 1])
        self.assertEqual(ram.count(0xFF), len(ram) - 1)
        self.assertIs(image, box_epd.turned(image, 0))
        self.assertEqual((960, 552), box_epd.turned(image, 180).size)
        for bad in (90, 270, -180, 360, "180", None):
            with self.assertRaises(ValueError):
                box_epd.turned(image, bad)
        with self.assertRaises(ValueError):
            epd5.Panel(FakeBus(), 180).show(Image.new("1", (296, 128), 1))
        # The service's own table of drivers hands the rotation on.
        self.assertEqual(180, display.driver_for("waveshare-5in", 180).rotation)
        self.assertEqual(180, display.driver_for("waveshare-4in26", 180).rotation)
        self.assertEqual((800, 480), display.driver_for("waveshare-4in26").size)
        self.assertEqual(0, display.driver_for("waveshare-2in9-v2").rotation)


if __name__ == "__main__":
    unittest.main()
