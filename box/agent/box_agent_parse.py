"""Pure parsers of what the box's tools and hardware report, for status.json. Each takes text (or
register values) and returns plain data; the agent decides what to run. Tested with samples of
the real outputs in test_box_agent.py.
"""

import json
import re
from datetime import datetime, timezone

# --- time ---------------------------------------------------------------------------------------


def iso(unix: float) -> str:
    return datetime.fromtimestamp(int(unix), tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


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


# --- the AP ------------------------------------------------------------------------------------


def hostapd_status(text: str) -> dict:
    """`hostapd_cli -i wlan-ap status`: the SSID, channel and band on the air."""
    values = parse_env(text)
    out = {}
    if "ssid[0]" in values:
        out["ssid"] = values["ssid[0]"]
    if values.get("channel", "").isdigit():
        out["channel"] = int(values["channel"])
    if values.get("freq", "").isdigit():
        out["band"] = "5 GHz" if int(values["freq"]) >= 4900 else "2.4 GHz"
    if "state" in values:
        out["state"] = values["state"]
    return out


def hostapd_stations(text: str, now: float) -> list:
    """`hostapd_cli -i wlan-ap all_sta`: one block per station, a MAC line then key=value lines."""
    stations = []
    current = None
    for line in text.splitlines():
        line = line.strip()
        if re.fullmatch(r"[0-9a-f]{2}(:[0-9a-f]{2}){5}", line):
            current = {"mac": line, "signal": None, "since": None}
            stations.append(current)
        elif current is not None and "=" in line:
            key, _, value = line.partition("=")
            if key == "signal" and re.fullmatch(r"-?\d+", value):
                current["signal"] = int(value)
            elif key == "connected_time" and value.isdigit():
                current["since"] = iso(now - int(value))
    return stations


def dnsmasq_leases(text: str) -> dict:
    """/run/bcentral/dnsmasq.leases: `<expiry> <mac> <ip> <hostname|*> <client id>` → by MAC."""
    leases = {}
    for line in text.splitlines():
        parts = line.split()
        if len(parts) < 4:
            continue
        leases[parts[1].lower()] = {"ip": parts[2], "hostname": None if parts[3] == "*" else parts[3]}
    return leases


def ap_clients(stations: list, leases: dict) -> list:
    out = []
    for station in stations:
        lease = leases.get(station["mac"], {})
        out.append(
            {
                "mac": station["mac"],
                "ip": lease.get("ip"),
                "hostname": lease.get("hostname"),
                "signal": station["signal"],
                "since": station["since"],
            }
        )
    return out


def phy_has_5ghz(iw_phy_info: str) -> bool:
    """`iw phy <phy> info`: channel 36 listed and not disabled → the adapter does 5 GHz here."""
    for line in iw_phy_info.splitlines():
        if re.search(r"\*\s+5180(\.0)?\s+MHz\s+\[36\]", line) and "disabled" not in line:
            return True
    return False


# --- the uplink --------------------------------------------------------------------------------


def iw_link(text: str) -> dict:
    """`iw dev <iface> link`: the SSID and signal of a wifi client, or {} when not connected."""
    out = {}
    for line in text.splitlines():
        line = line.strip()
        if line.startswith("SSID: "):
            out["ssid"] = line[len("SSID: "):]
        elif line.startswith("signal: "):
            match = re.match(r"signal:\s+(-?\d+)\s+dBm", line)
            if match:
                out["signal"] = int(match.group(1))
    return out


def iw_scan(text: str) -> list:
    """`iw dev <iface> scan` (P4-18): one entry per network name — {ssid, signal (dBm), band} —
    strongest first; of two access points with one name the stronger one; hidden networks (an
    empty or NUL-filled SSID) left out, as the wizard cannot offer them."""
    networks = {}
    current = None
    for raw in text.splitlines():
        line = raw.strip()
        if raw.startswith("BSS "):
            current = {"ssid": None, "signal": None, "band": None}
            continue
        if current is None:
            continue
        if line.startswith("freq: "):
            match = re.match(r"freq:\s+(\d+)", line)
            if match:
                current["band"] = "5 GHz" if int(match.group(1)) >= 4900 else "2.4 GHz"
        elif line.startswith("signal: "):
            match = re.match(r"signal:\s+(-?\d+(?:\.\d+)?)\s+dBm", line)
            if match:
                current["signal"] = int(round(float(match.group(1))))
        elif line.startswith("SSID: "):
            ssid = line[len("SSID: "):]
            if ssid and "\\x00" not in ssid:
                current["ssid"] = ssid
                held = networks.get(ssid)
                if held is None or (current["signal"] or -1000) > (held["signal"] or -1000):
                    networks[ssid] = dict(current)
    return sorted(networks.values(), key=lambda n: (-(n["signal"] if n["signal"] is not None else -1000), n["ssid"]))


def ip_addr(json_text: str) -> list:
    """`ip -j addr show`: every interface with its MAC, operstate and IPv4 addresses."""
    out = []
    for entry in json.loads(json_text or "[]"):
        addresses = [a["local"] for a in entry.get("addr_info", []) if a.get("family") == "inet" and "local" in a]
        out.append(
            {
                "name": entry.get("ifname", ""),
                "mac": entry.get("address"),
                "state": (entry.get("operstate") or "UNKNOWN").lower(),
                "ipv4": addresses[0] if addresses else None,
            }
        )
    return out


def ip_default_route(json_text: str) -> dict | None:
    """`ip -j -4 route show default`: the interface and gateway of the default route, if any."""
    routes = json.loads(json_text or "[]")
    if not routes:
        return None
    route = routes[0]
    return {"interface": route.get("dev"), "gateway": route.get("gateway")}


def nameservers(resolv_conf: str) -> list:
    return [line.split()[1] for line in resolv_conf.splitlines() if line.startswith("nameserver ") and len(line.split()) > 1]


def uplink_line(text: str | None) -> dict | None:
    """box-uplink's /run/bcentral/uplink: `<iface> <kind> up`; absent file = no default route."""
    if not text:
        return None
    parts = text.split()
    if len(parts) < 3:
        return None
    return {"interface": parts[0], "kind": parts[1], "up": parts[2] == "up"}


def nft_set_elements(json_text: str, family: str, table: str, name: str) -> list | None:
    """`nft -j list set <family> <table> <name>` (P5-18): the elements the live set holds, sorted;
    [] for an empty set — nft then leaves the `elem` key out. The answer is one object,
    `{"nftables": [{"metainfo": …}, {"set": {"family", "table", "name", "type", "handle",
    "elem": ["wlan-up"]}}]}`. None for anything else: text that is not JSON, an answer without
    this set, an element that is not a plain string (the box's set has no timeouts or counters,
    which nft would write as objects) — a set that cannot be read is not known, never guessed."""
    try:
        doc = json.loads(json_text)
    except ValueError:
        return None
    items = doc.get("nftables") if isinstance(doc, dict) else None
    if not isinstance(items, list):
        return None
    for item in items:
        held = item.get("set") if isinstance(item, dict) else None
        if not isinstance(held, dict) or (held.get("family"), held.get("table"), held.get("name")) != (family, table, name):
            continue
        elements = held.get("elem", [])
        if not isinstance(elements, list) or not all(isinstance(element, str) for element in elements):
            return None
        return sorted(elements)
    return None


def interface_role(name: str, ap: str, uplink: str | None) -> str | None:
    """The role of a network interface by its name (the box names them deterministically); None
    for the ones not reported (loopback, virtual ethernet)."""
    if name == "lo" or name.startswith("veth"):
        return None
    if name == ap:
        return "ap"
    if uplink is not None and name == uplink:
        return "uplink"
    if name in ("bcentral0", "docker0"):
        return "container"
    if name == "eth0":
        return "ethernet"
    if name.startswith("wlan"):
        return "wifi"
    if name.startswith(("usb", "enx")) or name == "eth1":
        return "tether"
    if name.startswith(("wwan", "ppp")):
        return "lte"
    return "other"


# --- time source -------------------------------------------------------------------------------


def chrony_answer(text: str) -> tuple:
    """`chronyc -c -m sources tracking` (P5-18): one call, two commands, their answers one after
    the other with nothing between them — the sources, a line each (none on a box without a
    source), then tracking's one line. Split by that order: the last line is tracking's, every
    line before it a source's. Returns (the sources' text, tracking's line); chronyc without `-m`
    would drop the second command without a word (P5-04), and tracking's parser then refuses the
    source line it is handed. A daemon that does not answer says `506 Cannot talk to daemon` once
    and chronyc exits 1; the agent does not parse that."""
    lines = [line for line in text.splitlines() if line.strip()]
    if not lines:
        return "", ""
    return "".join(line + "\n" for line in lines[:-1]), lines[-1]


def chrony_tracking(csv_line: str) -> dict | None:
    """`chronyc -c tracking`: reference id, name, stratum, …, system time offset (s), …, leap status.
    source: gnss (the GNSS refclock, P4-15), ntp (a server), rtc (chrony's orphan local source,
    stratum 10 from the RTC-backed clock), none (not synchronised)."""
    parts = csv_line.strip().split(",")
    if len(parts) < 14:
        return None
    ref_id, ref_name, stratum_text, offset_text, leap = parts[0], parts[1], parts[2], parts[4], parts[13]
    try:
        stratum = int(stratum_text)
        offset_ms = round(float(offset_text) * 1000, 3)
    except ValueError:
        return None
    if leap == "Not synchronised" or stratum == 0:
        source = "none"
    elif ref_name == "GNSS" or ref_id == "GNSS":
        source = "gnss"
    elif ref_name.startswith("127.127.") or stratum >= 10:
        source = "rtc"
    else:
        source = "ntp"
    return {"source": source, "stratum": stratum if source != "none" else None, "offsetMs": offset_ms if source != "none" else None, "gnssFix": None}


def chrony_sources_gnss(csv_text: str) -> float | None:
    """`chronyc -c sources`: one line per source — mode, state, name, stratum, poll, reach, last rx,
    last sample offset (s), adjusted offset, error. The GNSS reference clock's last sample offset in
    ms (the companion's clock against the box's as chrony measured it, P4-15); None without the line.

    The sign is the status's, not chrony's (P5-24; docs/open-questions.md 4.30): positive when the
    companion's clock is ahead of the box's, as `companionOffsetSeconds` is. chronyc prints the
    opposite — in `sources` a positive offset is the local clock ahead of the source, and a
    companion 0.4 s ahead reads -0.400 — so the number is turned here, once."""
    for line in csv_text.splitlines():
        parts = line.strip().split(",")
        if len(parts) < 8 or parts[0] != "#" or parts[2] != "GNSS":
            continue
        try:
            # `+ 0.0`: a source exactly on the box's clock is 0.0, never -0.0.
            return round(-float(parts[7]) * 1000, 3) + 0.0
        except ValueError:
            return None
    return None


def parse_iso(text: str) -> float | None:
    """An RFC 3339 instant (the hub writes `…Z` with milliseconds) as Unix seconds; None otherwise."""
    if not isinstance(text, str) or not text:
        return None
    try:
        value = datetime.fromisoformat(text.replace("Z", "+00:00"))
    except ValueError:
        return None
    if value.tzinfo is None:
        return None
    return value.timestamp()


# --- the companion's clock (P4-15) --------------------------------------------------------------

# The hub's companion-clock.json: the contract's CompanionClock — the companion's whole seconds
# (CMD_GET_DEVICE_TIME), the hub's time at the answer, companion minus hub in ms with the
# companion's second taken at its middle, and whether the companion's GNSS has a fix: True,
# False, or not known — the contract's null (P5-02). The word "unknown" the hub once wrote into
# this file is refused like any other word since P5-18: the hub writes null (P5-17). Since P5-06
# the fix is what the companion's firmware answers to `gps fix` (hub: GnssFixReply,
# CompanionClockRules.FixOf): True once it has reported a fix for ten seconds, False for no fix or
# no receiver, not known for a firmware that does not answer.


def companion_clock(text: str | None) -> dict | None:
    """The hub's file validated field by field; None for anything that is not the contract's shape."""
    if text is None:
        return None
    try:
        raw = json.loads(text)
    except ValueError:
        return None
    if not isinstance(raw, dict):
        return None
    epoch = raw.get("epochSeconds")
    offset = raw.get("offsetMs")
    sampled_at = parse_iso(raw.get("sampledAt"))
    fix = raw.get("gnssFix")
    if not isinstance(epoch, int) or isinstance(epoch, bool) or epoch < 0:
        return None
    if not isinstance(offset, (int, float)) or isinstance(offset, bool):
        return None
    if sampled_at is None:
        return None
    if "gnssFix" not in raw or not (fix is None or isinstance(fix, bool)):
        return None
    return {"epochSeconds": epoch, "sampledAt": raw["sampledAt"], "sampledAtUnix": sampled_at, "offsetMs": float(offset), "gnssFix": fix}


def gnss_verdict(sample: dict, tracking: dict | None, agreement_seconds: float) -> tuple:
    """Whether a reading goes to chrony, and why not. The fix is the flag: chrony's SOCK sample has
    no field for it (struct below), so a fix is said by sending the sample and no fix by sending
    none — the reference clock then goes unreachable and chrony falls back by itself, as it does
    for gpsd. A fix is believed whatever the box's clock says (a box whose RTC battery is dead has
    no clock to compare with, and chrony's makestep takes it to the companion's time); no fix is
    never fed; a fix that is not known (a firmware that does not report one) only when the box's
    clock was synchronised before (chrony has a reference: NTP, the GNSS clock, or the RTC-backed
    orphan source — never "not synchronised") and the reading agrees with it within
    `agreement_seconds`."""
    fix = sample["gnssFix"]
    if fix is True:
        return True, "gnss fix"
    if fix is False:
        return False, "no gnss fix"
    if tracking is None or tracking["source"] == "none":
        return False, "fix unknown and the box's clock is not synchronised"
    if abs(sample["offsetMs"]) >= agreement_seconds * 1000:
        return False, f"fix unknown and the companion is {sample['offsetMs'] / 1000:+.3f} s from the box's clock (limit {agreement_seconds:g} s)"
    return True, f"fix unknown, within {agreement_seconds:g} s of the box's clock (source {tracking['source']})"


# chrony's SOCK reference clock takes one datagram per sample (refclock_sock.c):
#   struct timeval tv;   system time of the sample      (int64 sec, int64 usec on 64-bit Linux)
#   double offset;       reference time minus system time, seconds
#   int pulse;           0: a time sample, not a PPS pulse
#   int leap;            0: no leap second pending
#   int _pad;
#   int magic;           0x534f434b ("SOCK")
# 40 bytes on arm64 (the box); `<` pins the little-endian 8-byte longs, so the test packs the same
# on a Windows workstation where a native `long` is 4 bytes.
SOCK_SAMPLE_FORMAT = "<qqdiiii"
SOCK_MAGIC = 0x534F434B
SOCK_SAMPLE_SIZE = 40


def sock_sample(sampled_at_unix: float, offset_seconds: float) -> bytes:
    import struct
    seconds = int(sampled_at_unix // 1)
    micros = int(round((sampled_at_unix - seconds) * 1_000_000))
    if micros >= 1_000_000:
        seconds += 1
        micros -= 1_000_000
    return struct.pack(SOCK_SAMPLE_FORMAT, seconds, micros, offset_seconds, 0, 0, 0, SOCK_MAGIC)


# --- certificate -------------------------------------------------------------------------------


def x509_summary(openssl_text: str, now: float) -> dict | None:
    """`openssl x509 -noout -subject -issuer -enddate -ext subjectAltName`: the name the
    certificate is for (first DNS name of the SAN, else the subject CN), the issuer, notAfter."""
    subject = issuer = not_after = None
    dns_names = []
    for line in openssl_text.splitlines():
        stripped = line.strip()
        if stripped.startswith("subject="):
            subject = stripped[len("subject="):]
        elif stripped.startswith("issuer="):
            issuer = stripped[len("issuer="):]
        elif stripped.startswith("notAfter="):
            not_after = stripped[len("notAfter="):]
        elif stripped.startswith("DNS:"):
            dns_names.extend(part.strip()[len("DNS:"):] for part in stripped.split(",") if part.strip().startswith("DNS:"))
    if not_after is None:
        return None
    try:
        expires = datetime.strptime(not_after, "%b %d %H:%M:%S %Y %Z").replace(tzinfo=timezone.utc)
    except ValueError:
        return None
    name = dns_names[0] if dns_names else None
    if name is None and subject:
        match = re.search(r"CN\s*=\s*([^,]+)", subject)
        name = match.group(1).strip() if match else None
    seconds_left = expires.timestamp() - now
    return {
        "name": name,
        "issuer": issuer,
        "notAfter": expires.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "daysLeft": int(seconds_left // 86400) if seconds_left >= 0 else -int((-seconds_left) // 86400) - 1,
        "names": dns_names,
    }


# --- system ------------------------------------------------------------------------------------


def throttled(vcgencmd_text: str) -> dict | None:
    """`vcgencmd get_throttled` → throttled=0x50000: the Pi's power and thermal flags."""
    match = re.search(r"throttled=0x([0-9a-fA-F]+)", vcgencmd_text)
    if not match:
        return None
    value = int(match.group(1), 16)
    return {
        "raw": "0x" + match.group(1).lower(),
        "underVoltageNow": bool(value & 0x1),
        "frequencyCappedNow": bool(value & 0x2),
        "throttledNow": bool(value & 0x4),
        "underVoltageOccurred": bool(value & 0x10000),
        "throttledOccurred": bool(value & 0x40000),
    }


def meminfo(text: str) -> dict:
    """/proc/meminfo: MemTotal and MemAvailable in bytes."""
    out = {}
    for line in text.splitlines():
        key, _, rest = line.partition(":")
        parts = rest.split()
        if key in ("MemTotal", "MemAvailable") and parts and parts[0].isdigit():
            out[key] = int(parts[0]) * 1024
    return out


def swap_bytes(proc_swaps: str) -> int:
    """/proc/swaps — what `swapon --show` prints: a header line, then one line per swap area,
    `<name> <type> <size in KiB> <used> <priority>`. The total size in bytes; 0 with no area."""
    total = 0
    for line in proc_swaps.splitlines()[1:]:
        parts = line.split()
        if len(parts) >= 3 and parts[2].isdigit():
            total += int(parts[2]) * 1024
    return total


def nvme_smart_log(json_text: str) -> dict:
    """`nvme smart-log -o json /dev/nvme0`: critical_warning (0 = healthy) and the temperature
    (Kelvin in the log)."""
    data = json.loads(json_text)
    out = {}
    if "critical_warning" in data:
        out["smartHealthy"] = int(data["critical_warning"]) == 0
    if "temperature" in data:
        out["nvmeTempC"] = round(int(data["temperature"]) - 273.15, 1)
    return out


# --- the UPS HAT's fuel gauge ------------------------------------------------------------------

# DFRobot Raspberry Pi UPS HAT (DFR0494): a MAX17043 fuel gauge on I2C address 0x36 (its wiki's
# sample reads registers 2 and 4 the same way). Registers (MAX17043 datasheet, "Register
# descriptions"): VCELL 0x02 — a 12-bit ADC reading in the upper 12 bits of the big-endian word,
# 1.25 mV per LSB; SOC 0x04 — state of charge, high byte in percent, low byte in 1/256 %;
# VERSION 0x08 — the IC version, nonzero when the chip answers.
MAX17043_ADDRESS = 0x36
MAX17043_VCELL = 0x02
MAX17043_SOC = 0x04
MAX17043_VERSION = 0x08


def max17043_voltage(vcell_word: int) -> float:
    return round((vcell_word >> 4) * 1.25 / 1000, 3)


def max17043_percent(soc_word: int) -> float:
    return round(min(100.0, (soc_word >> 8) + (soc_word & 0xFF) / 256), 2)


def power_source(samples: list, now: float) -> str:
    """mains or battery from the ring buffer, by one rule: the cell is discharging — the state of
    charge is lower than it was a minute ago — means battery; anything else (rising, steady, or
    less than a minute of samples) means mains. The fuel gauge reports no charger state. Since
    P5-13 this is the rule of a box with no power-loss pin configured (the old DFRobot HAT); a
    box with one reads the pin (`power_source_from_pin`)."""
    if not samples:
        return "mains"
    latest = samples[-1]
    older = [s for s in samples if s["at"] <= latest["at"] - 60]
    if not older:
        return "mains"
    reference = older[-1]
    return "battery" if latest["soc"] < reference["soc"] else "mains"


def gpiochip_by_label(text: str, label: str) -> str | None:
    """`gpiodetect` (libgpiod 2): one chip a line, `gpiochip0 [pinctrl-rp1] (54 lines)`. The name
    of the chip with this label — the number is the kernel's and has moved between releases — or
    None when no chip carries it."""
    for line in text.splitlines():
        match = re.fullmatch(r"(gpiochip\d+) \[(.*)\] \(\d+ lines\)", line.strip())
        if match and match.group(2) == label:
            return match.group(1)
    return None


def gpio_value(text: str) -> int | None:
    """`gpioget --numeric` for one line: `1` or `0`; None for anything else."""
    value = text.strip()
    return int(value) if value in ("0", "1") else None


def power_source_from_pin(value: int) -> str:
    """mains or battery from the UPS's power-loss signal (P5-13; docs/box-hardware.md): the
    Geekworm X1202 holds the pin high while its input has power and low when it is lost."""
    return "mains" if value == 1 else "battery"


def minutes_left(samples: list) -> int | None:
    """From the discharge over the last hour of the ring buffer; None without an hour of data or
    without a fall."""
    if not samples:
        return None
    latest = samples[-1]
    older = [s for s in samples if s["at"] <= latest["at"] - 3600]
    if not older:
        return None
    reference = older[-1]
    fallen = reference["percent"] - latest["percent"]
    minutes = (latest["at"] - reference["at"]) / 60
    if fallen <= 0 or minutes <= 0:
        return None
    return int(latest["percent"] / (fallen / minutes))


def power_log_lines(samples: list) -> str:
    """/data/power.log: one sample per line, `<unix> <voltage> <percent> <soc word>`."""
    return "".join(f"{int(s['at'])} {s['voltage']:.3f} {s['percent']:.2f} {s['soc']}\n" for s in samples)


def power_history(samples: list, step_seconds: float) -> list:
    """The charge over time for the status page's sparkline (P4-18, contract BoxStatus.power.history):
    one sample per `step_seconds` of the log, oldest first, as {at, percent}."""
    out = []
    last = None
    for sample in sorted(samples, key=lambda s: s["at"]):
        if last is not None and sample["at"] < last + step_seconds:
            continue
        last = sample["at"]
        out.append({"at": iso(sample["at"]), "percent": int(round(sample["percent"]))})
    return out


def power_log_parse(text: str, keep_since: float) -> list:
    samples = []
    for line in text.splitlines():
        parts = line.split()
        if len(parts) != 4:
            continue
        try:
            sample = {"at": float(parts[0]), "voltage": float(parts[1]), "percent": float(parts[2]), "soc": int(parts[3])}
        except ValueError:
            continue
        if sample["at"] >= keep_since:
            samples.append(sample)
    return samples
