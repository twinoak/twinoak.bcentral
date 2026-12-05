#!/usr/bin/env python3
"""box-agent (P4-08 stub): writes the box's status.json every 10 seconds.

The real agent (P4-09) applies the portal's configuration and reports everything the contract's
BoxStatus names. This stub reports what P4-08 knows — the mode, the presence window, the uplink
and the versions — with every block omitted, never faked, when it is not known, so the hub and
the LED work from the first boot. The pure functions are unit-tested (test_box_agent_stub.py).

The file is written where the hub reads it: the hub's /data is the host's /data/hub.
Python 3 standard library only.
"""

import json
import os
import sys
import time
from datetime import datetime, timezone

STATUS_FILE = "/data/hub/status.json"
PRESENCE_FILE = "/data/presence"
MODE_ENV = "/data/box/mode.env"
IMAGE_ENV = "/etc/bcentral/image.env"
UPLINK_FILE = "/run/bcentral/uplink"
UPTIME_FILE = "/proc/uptime"
SOC_TEMP_FILE = "/sys/class/thermal/thermal_zone0/temp"
PRESENCE_WINDOW_SECONDS = 600
PERIOD_SECONDS = 10
UPLINK_KINDS = ("none", "wifi", "ethernet", "tether", "lte")


def iso(unix: float) -> str:
    return datetime.fromtimestamp(int(unix), tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def presence_block(now: float, pressed_at: float | None) -> dict:
    """{open, until}: open for PRESENCE_WINDOW_SECONDS after the latest press, else closed."""
    if pressed_at is None:
        return {"open": False, "until": None}
    until = pressed_at + PRESENCE_WINDOW_SECONDS
    if now < until and pressed_at <= now:
        return {"open": True, "until": iso(until)}
    return {"open": False, "until": None}


def parse_env(text: str) -> dict:
    """KEY=value lines; comments and blanks skipped; no quoting rules (the writers quote nothing)."""
    out = {}
    for line in text.splitlines():
        line = line.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, _, value = line.partition("=")
        out[key.strip()] = value.strip()
    return out


def uplink_block(uplink_line: str | None) -> dict:
    """From box-uplink's /run/bcentral/uplink ("<iface> <kind> up"); absent file = no uplink."""
    if not uplink_line:
        return {"kind": "none", "up": False}
    parts = uplink_line.split()
    if len(parts) < 3:
        return {"kind": "none", "up": False}
    iface, kind, state = parts[0], parts[1], parts[2]
    if kind not in UPLINK_KINDS:
        kind = "none"
    return {"kind": kind, "up": state == "up", "interface": iface}


def system_block(image_env: dict, uptime_seconds: float | None, soc_milli_c: int | None) -> dict | None:
    """imageVersion and hubVersion come from the image's facts; without them the block is omitted."""
    image_version = image_env.get("BOX_IMAGE_VERSION")
    hub_image = image_env.get("BCENTRAL_HUB_IMAGE", "")
    hub_version = hub_image.rsplit(":", 1)[1] if ":" in hub_image.rsplit("/", 1)[-1] else None
    if not image_version or not hub_version:
        return None
    block = {"imageVersion": image_version, "hubVersion": hub_version}
    if uptime_seconds is not None:
        block["uptimeSeconds"] = int(uptime_seconds)
    if soc_milli_c is not None:
        block["socTempC"] = round(soc_milli_c / 1000, 1)
    return block


def status(
    now: float,
    pressed_at: float | None,
    mode_env: dict,
    uplink_line: str | None,
    image_env: dict,
    uptime_seconds: float | None,
    soc_milli_c: int | None,
) -> dict:
    """The BoxStatus object (contract/sync-api.openapi.yaml) as far as P4-08 knows it."""
    mode = mode_env.get("BOX_MODE", "setup")
    if mode not in ("setup", "operational"):
        mode = "setup"
    doc = {
        "mode": mode,
        "at": iso(now),
        "presence": presence_block(now, pressed_at),
        "uplink": uplink_block(uplink_line),
    }
    system = system_block(image_env, uptime_seconds, soc_milli_c)
    if system is not None:
        doc["system"] = system
    return doc


def write_atomic(path: str, doc: dict) -> None:
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(doc, f, ensure_ascii=False, separators=(",", ":"))
        f.write("\n")
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp, path)


def read_text(path: str) -> str | None:
    try:
        with open(path, encoding="utf-8") as f:
            return f.read()
    except OSError:
        return None


def read_pressed_at() -> float | None:
    text = read_text(PRESENCE_FILE)
    if text is None:
        return None
    try:
        return float(text.strip())
    except ValueError:
        return None


def read_uptime() -> float | None:
    text = read_text(UPTIME_FILE)
    if text is None:
        return None
    try:
        return float(text.split()[0])
    except (ValueError, IndexError):
        return None


def read_soc_temp() -> int | None:
    text = read_text(SOC_TEMP_FILE)
    if text is None:
        return None
    try:
        return int(text.strip())
    except ValueError:
        return None


def tick(now: float) -> dict:
    uplink_line = read_text(UPLINK_FILE)
    doc = status(
        now,
        read_pressed_at(),
        parse_env(read_text(MODE_ENV) or ""),
        uplink_line.strip() if uplink_line else None,
        parse_env(read_text(IMAGE_ENV) or ""),
        read_uptime(),
        read_soc_temp(),
    )
    write_atomic(STATUS_FILE, doc)
    return doc


def main() -> int:
    print(f"box-agent (stub): writing {STATUS_FILE} every {PERIOD_SECONDS} s", flush=True)
    last_presence = None
    while True:
        try:
            doc = tick(time.time())
            if doc["presence"]["open"] != last_presence:
                last_presence = doc["presence"]["open"]
                print(f"box-agent (stub): presence window {'open' if last_presence else 'closed'}", flush=True)
        except OSError as e:
            print(f"box-agent (stub): {e}", flush=True)
        time.sleep(PERIOD_SECONDS)


if __name__ == "__main__":
    sys.exit(main())
