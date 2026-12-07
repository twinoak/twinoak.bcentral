"""box-presence: the power button as the "I am holding this box" proof (docs/security.md). A module
like the agent's (mode 644, no shebang): box-presence.service runs it with python3.

The Pi 5's onboard power button (and a momentary button on the J2 header, the same signal) is a
gpio-keys input device that emits KEY_POWER. logind is told to ignore it; this service reads the
event device directly and writes the unix time of the latest press to /data/presence. The agent
turns that into a 10-minute window in status.json, the hub accepts setup login and factory reset
only inside it, and the LED fast-blinks while it is open.

Python 3 standard library only (nothing is installed with pip on the box).
"""

import glob
import os
import struct
import sys
import time

EV_KEY = 1
KEY_POWER = 116
# struct input_event: struct timeval (two longs), __u16 type, __u16 code, __s32 value — 24 bytes
# on arm64 and x86-64 alike.
EVENT_FORMAT = "llHHi"
EVENT_SIZE = struct.calcsize(EVENT_FORMAT)
PRESENCE_FILE = "/data/presence"


def has_key(capabilities_hex: str, code: int) -> bool:
    """True when the hex bitmask words from /sys/class/input/*/device/capabilities/key hold `code`.

    The sysfs file prints the bitmask as space-separated words, most significant first, so the
    words joined in order form one big number.
    """
    words = capabilities_hex.split()
    if not words:
        return False
    # Each word is one 64-bit long, printed without leading zeros, most significant first.
    value = 0
    for word in words:
        value = (value << 64) | int(word, 16)
    return (value >> code) & 1 == 1


def find_power_button() -> str | None:
    """The /dev/input/eventN whose device can emit KEY_POWER; the one named pwr_button first."""
    candidates = []
    for sys_path in sorted(glob.glob("/sys/class/input/event*")):
        try:
            with open(os.path.join(sys_path, "device", "capabilities", "key"), encoding="ascii") as f:
                caps = f.read()
            with open(os.path.join(sys_path, "device", "name"), encoding="utf-8") as f:
                name = f.read().strip()
        except OSError:
            continue
        if has_key(caps, KEY_POWER):
            dev = "/dev/input/" + os.path.basename(sys_path)
            candidates.append((0 if name == "pwr_button" else 1, dev, name))
    if not candidates:
        return None
    candidates.sort()
    return candidates[0][1]


def record_press(now: float, path: str = PRESENCE_FILE) -> None:
    """Write the press time atomically (the hub may be reading the agent's copy at any moment)."""
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="ascii") as f:
        f.write(f"{int(now)}\n")
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp, path)


def main() -> int:
    device = None
    while device is None:
        device = find_power_button()
        if device is None:
            print("box-presence: no input device with KEY_POWER yet; retrying", flush=True)
            time.sleep(5)
    print(f"box-presence: reading {device}", flush=True)
    with open(device, "rb", buffering=0) as f:
        while True:
            data = f.read(EVENT_SIZE)
            if len(data) != EVENT_SIZE:
                print("box-presence: short read; device gone", flush=True)
                return 1
            _sec, _usec, ev_type, code, value = struct.unpack(EVENT_FORMAT, data)
            if ev_type == EV_KEY and code == KEY_POWER and value == 1:
                now = time.time()
                record_press(now)
                print(f"box-presence: press at {int(now)}; window open for 10 minutes", flush=True)


if __name__ == "__main__":
    sys.exit(main())
