"""box-display (P5-13): the box's e-paper panel. Once a second it reads what the agent wrote
(status.json), the applied configuration, the last press of the button and the fallback flag,
works out the screen (box_display_screens.py) and puts it on the glass through the driver of the
configured model (box_epd_*.py) — when the refresh rule says so. A box with `display.model`
absent or `none` has no display: the service idles and touches no pin. `display.rotation` 180
(P5-18) is a panel that sits the other way up: the driver turns the finished picture half a turn
before it sends it, and a changed rotation is drawn at once, like another display.

The refresh rule (`decide`), a full refresh every time:
  - nothing drawn yet: draw;
  - the screen says what the last one drawn says: draw again only after 24 hours, against
    ghosting;
  - it says something else: draw when the last drawing is 3 minutes old; at once when the new
    screen is the presence screen or the power-off screen, and when the last one drawn was the
    presence screen (the wifi's code does not stay up for the rest of three minutes);
  - once the power-off screen is on the glass nothing more is drawn: it is the last act.
Intervals are counted on the monotonic clock, so a clock that steps (GNSS, NTP) neither holds a
drawing back nor forces one.

What it drew is left in /run/bcentral/display.json; the agent copies it into status.json as the
`display` block (the contract's BoxStatus.display).

Python 3 with Debian packages only: python3-pil and python3-qrcode for the picture,
python3-spidev and python3-libgpiod for the panel (imported only when a model is configured).
"""

import json
import os
import signal
import sys
import time

import box_agent_parse as parse

DATA = "/data"
STATUS_JSON = DATA + "/hub/status.json"
APPLIED_JSON = DATA + "/box/applied.json"
PRESENCE_FILE = DATA + "/presence"
BOX_ENV = DATA + "/box.env"
IMAGE_ENV = "/etc/bcentral/image.env"
RUN = "/run/bcentral"
FALLBACK_FLAG = RUN + "/fallback"
STATE_JSON = RUN + "/display.json"
DEFAULT_DOMAIN = "bcentral.dk"

MODEL_NONE = "none"
# The contract's BoxConfig.display.model; the driver module of each is named in `driver_for`.
MODELS = ("none", "waveshare-4in26", "waveshare-5in", "waveshare-2in9-v2")
# The contract's BoxConfig.display.rotation: 0 (the default) or 180.
ROTATION_NONE = 0
TICK_SECONDS = 1
MIN_REFRESH_SECONDS = 180
GHOSTING_SECONDS = 24 * 3600
# The screens that do not wait for the three minutes.
URGENT_SCREENS = ("presence", "powered_off")


def decide(mono: float, wanted: dict, last: dict | None, last_mono: float | None) -> tuple:
    """Whether to draw `wanted` now: (True or False, the reason in a word). `last` is the screen
    last drawn and `last_mono` when, on the same monotonic clock as `mono`."""
    if last is None or last_mono is None:
        return True, "first"
    if last["screen"] == "powered_off":
        return False, "final"
    elapsed = mono - last_mono
    if wanted == last:
        if elapsed >= GHOSTING_SECONDS:
            return True, "ghosting"
        return False, "same"
    if wanted["screen"] in URGENT_SCREENS or last["screen"] == "presence":
        return True, "urgent"
    if elapsed >= MIN_REFRESH_SECONDS:
        return True, "changed"
    return False, "wait"


def model_of(cfg) -> str:
    """The configured model, `none` for anything that is not one of the contract's words."""
    model = (cfg.get("display") or {}).get("model") if isinstance(cfg, dict) else None
    return model if model in MODELS else MODEL_NONE


def rotation_of(cfg) -> int:
    """`display.rotation` (P5-18): 180 for a panel that sits the other way up in its enclosure, 0
    for everything else — absent, or a value the agent's validation would never have applied."""
    shown = cfg.get("display") if isinstance(cfg, dict) else None
    rotation = shown.get("rotation") if isinstance(shown, dict) else None
    return 180 if type(rotation) is int and rotation == 180 else ROTATION_NONE


def driver_for(model: str, rotation: int = 0):
    """The driver of a model: an object with `size`, `init()`, `show(image)` and `sleep()`, which
    turns the finished picture by `rotation` before it sends it. The hardware modules are
    imported here, so a box without a display needs none of them."""
    import box_epd
    if model == "waveshare-4in26":
        import box_epd_waveshare_4in26 as module
    elif model == "waveshare-5in":
        import box_epd_waveshare_5in as module
    elif model == "waveshare-2in9-v2":
        import box_epd_waveshare_2in9_v2 as module
    else:
        raise ValueError(f"no driver for {model!r}")
    return module.Panel(box_epd.Bus(), rotation)


class Files:
    """The service's side effects, so the tests can replace them."""

    def read_text(self, path: str) -> str | None:
        try:
            with open(path, encoding="utf-8") as f:
                return f.read()
        except OSError:
            return None

    def exists(self, path: str) -> bool:
        return os.path.exists(path)

    def write_text(self, path: str, text: str) -> None:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        tmp = path + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            f.write(text)
        os.chmod(tmp, 0o644)
        os.replace(tmp, path)

    def clock(self, unix: float) -> str:
        """HH:MM in the box's time zone (the agent sets it with timedatectl; tzset picks a change up)."""
        time.tzset()
        return time.strftime("%H:%M", time.localtime(unix))


class Display:
    def __init__(self, files=None, drivers=driver_for, log=None):
        import box_display_screens as screens
        self.screens = screens
        self.files = files or Files()
        self.drivers = drivers
        self.log = log or (lambda text: print(f"box-display: {text}", flush=True))
        self.model = None
        self.rotation = ROTATION_NONE
        self.panel = None
        self.last = None
        self.last_mono = None
        self.last_drawn_at = None
        self.error = None
        self.failed_mono = None
        self.state_text = None

    def read_json(self, path: str):
        text = self.files.read_text(path)
        if text is None:
            return None
        try:
            return json.loads(text)
        except ValueError:
            return None

    def facts(self, now: float, cfg) -> dict | None:
        status = self.read_json(STATUS_JSON)
        if not isinstance(status, dict):
            return None
        pressed = self.files.read_text(PRESENCE_FILE)
        try:
            pressed_at = float(pressed.strip()) if pressed else None
        except ValueError:
            pressed_at = None
        domain = (parse.parse_env(self.files.read_text(BOX_ENV) or "").get("BOX_DOMAIN")
                  or parse.parse_env(self.files.read_text(IMAGE_ENV) or "").get("BOX_DOMAIN") or DEFAULT_DOMAIN)
        return {"status": status, "config": cfg, "now": now, "pressedAt": pressed_at,
                "fallback": self.files.exists(FALLBACK_FLAG), "domain": domain}

    def write_state(self, now: float, screen, qr: str) -> None:
        """What the agent reports as BoxStatus.display; written when it changes."""
        state = {"model": self.model or MODEL_NONE, "screen": screen,
                 "lastDrawnAt": parse.iso(self.last_drawn_at) if self.last_drawn_at is not None else None,
                 "qr": qr, "error": self.error}
        text = json.dumps(state, separators=(",", ":")) + "\n"
        if text != self.state_text:
            self.files.write_text(STATE_JSON, text)
            self.state_text = text

    def tick(self, now: float, mono: float) -> str:
        """One look at the box; returns what was done: idle, waiting, drawn, failed or the rule's
        word for not drawing."""
        cfg = self.read_json(APPLIED_JSON)
        model = model_of(cfg)
        rotation = rotation_of(cfg)
        if model != self.model or rotation != self.rotation:
            # Another display (or none) is another glass: nothing is known about what it shows.
            # The same glass turned round (P5-18) shows its picture upside down: drawn again at once.
            if model != self.model:
                self.log(f"display model {self.model or MODEL_NONE} -> {model}")
            if rotation != self.rotation:
                self.log(f"display rotation {self.rotation} -> {rotation}")
            self.model = model
            self.rotation = rotation
            self.panel = None
            self.last = None
            self.last_mono = None
            self.last_drawn_at = None
            self.error = None
            self.failed_mono = None
        if model == MODEL_NONE:
            self.write_state(now, None, "off")
            return "idle"
        if self.panel is None:
            self.panel = self.drivers(model, rotation)
        facts = self.facts(now, cfg)
        if facts is None:
            # No status yet (the agent has not written one since the boot): the glass keeps its picture.
            self.write_state(now, self.last["screen"] if self.last else None, "off")
            return "waiting"
        wanted = self.screens.content(facts, self.panel.size, self.files.clock)
        draw, reason = decide(mono, wanted, self.last, self.last_mono)
        if draw and self.failed_mono is not None and mono - self.failed_mono < MIN_REFRESH_SECONDS:
            # A panel that did not answer is tried again after three minutes, not every second.
            draw, reason = False, "failed"
        if draw:
            image = self.screens.render(wanted, self.panel.size, self.files.clock(now))
            try:
                self.panel.init()
                self.panel.show(image)
                self.panel.sleep()
            except Exception as error:  # a panel that is not there, or does not answer: said, tried again
                failure = f"{type(error).__name__}: {error}"
                if failure != self.error:
                    self.log(f"the display did not take the {wanted['screen']} screen: {failure}")
                self.error = failure
                self.failed_mono = mono
                try:
                    # Whatever was opened is let go: the HAT's supply does not stay on.
                    self.panel.bus.close()
                except Exception:  # the bus never opened
                    pass
                self.write_state(now, self.last["screen"] if self.last else None, wanted["qrState"])
                return "failed"
            self.error = None
            self.failed_mono = None
            self.last = wanted
            self.last_mono = mono
            self.last_drawn_at = now
            self.log(f"drew the {wanted['screen']} screen ({reason})")
        self.write_state(now, self.last["screen"] if self.last else None, wanted["qrState"])
        return "drawn" if draw else reason

    def run(self) -> int:
        self.log("starting")
        signal.signal(signal.SIGTERM, lambda number, frame: sys.exit(0))
        said = None
        while True:
            try:
                self.tick(time.time(), time.monotonic())
                said = None
            except Exception as error:  # the service outlives one bad look
                if str(error) != said:
                    said = str(error)
                    self.log(f"tick failed: {error}")
            time.sleep(TICK_SECONDS)


def main(argv: list) -> int:
    return Display().run()


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
