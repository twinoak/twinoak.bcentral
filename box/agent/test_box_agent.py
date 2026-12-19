"""Unit tests for the box agent (python3 -m unittest, run by box/check.sh): the contract's
patterns, the hostile inputs that must render nothing, the renderers against their golden files,
the parsers against samples of the real outputs, apply and status against a fake system, and the
presence reader.

UPDATE_GOLDENS=1 rewrites box/agent/golden/ from the renderers (then read the diff)."""

import fnmatch
import json
import os
import re
import tempfile
import types
import unittest

import box_agent as agent
import box_agent_config as config
import box_agent_parse as parse
import box_agent_render as render
import box_backup as backup
import box_presence as presence
import box_update as update

HERE = os.path.dirname(os.path.abspath(__file__))
GOLDEN = os.path.join(HERE, "golden")
REPO = os.path.dirname(os.path.dirname(HERE))
CONTRACT = os.path.join(REPO, "contract", "sync-api.openapi.yaml")
NOW = 1_765_000_000.0  # 2025-12-06T05:46:40Z

# The contract's boxConfig example (sync-api.openapi.yaml, examples/boxConfig) as the hub writes it:
# the passwords hashed away, the token kept for the agent.
EXAMPLE = {
    "association": {"name": "Grundejerforeningen Vestre Fælled", "boxName": "gvf"},
    "wifi": {"ssid": "BCentral-GVF", "passphrase": "korrekt-hest-batteri-7"},
    "uplink": {"kind": "wifi", "wifi": {"ssid": "Hjemmenet", "passphrase": "sommerhus2026"}},
    "certificate": {"provider": "desec", "token": "test-desec-token-not-real-0001"},
    "timezone": "Europe/Copenhagen",
    "ssh": {"enabled": False},
}

IW_PHY_5GHZ = """Wiphy phy1
	Band 1:
		Frequencies:
			* 2412 MHz [1] (20.0 dBm)
			* 2437 MHz [6] (20.0 dBm)
	Band 2:
		Frequencies:
			* 5180 MHz [36] (20.0 dBm)
			* 5200 MHz [40] (20.0 dBm)
			* 5260 MHz [52] (20.0 dBm) (radar detection)
"""
IW_PHY_2GHZ_ONLY = """Wiphy phy1
	Band 1:
		Frequencies:
			* 2412 MHz [1] (20.0 dBm)
			* 2437 MHz [6] (20.0 dBm)
"""
IW_PHY_5GHZ_DISABLED = "\t\t\t* 5180 MHz [36] (disabled)\n"
HOSTAPD_STATUS = "state=ENABLED\nphy=phy1\nfreq=5180\nnum_sta_non_erp=0\nchannel=36\nssid[0]=BCentral-GVF\nbssid[0]=00:c0:ca:11:22:33\n"
HOSTAPD_ALL_STA = (
    "aa:bb:cc:dd:ee:01\nflags=[AUTH][ASSOC][AUTHORIZED]\naid=1\nsignal=-48\nconnected_time=125\n"
    "aa:bb:cc:dd:ee:02\nflags=[AUTH][ASSOC][AUTHORIZED]\naid=2\nsignal=-71\nconnected_time=7\n"
)
LEASES = "1765010000 aa:bb:cc:dd:ee:01 192.168.4.23 thomas-laptop 01:aa:bb:cc:dd:ee:01\n1765010000 aa:bb:cc:dd:ee:02 192.168.4.24 * *\n"
IW_LINK = "Connected to 11:22:33:44:55:66 (on wlan-up)\n\tSSID: Hjemmenet\n\tfreq: 5500\n\tsignal: -58 dBm\n\ttx bitrate: 433.3 MBit/s\n"
# `iw dev wlan-up scan` (P4-18): the house's network on both bands, a neighbour, a hidden one.
IW_SCAN = (
    "BSS 11:22:33:44:55:66(on wlan-up)\n\tTSF: 1 usec\n\tfreq: 5500\n\tsignal: -58.00 dBm\n\tSSID: Hjemmenet\n"
    "BSS 11:22:33:44:55:67(on wlan-up)\n\tfreq: 2437\n\tsignal: -49.50 dBm\n\tSSID: Hjemmenet\n"
    "BSS aa:bb:cc:dd:ee:ff(on wlan-up)\n\tfreq: 2412\n\tsignal: -80.00 dBm\n\tSSID: Nabo\n"
    "BSS 00:11:22:33:44:55(on wlan-up)\n\tfreq: 5180\n\tsignal: -70.00 dBm\n\tSSID: \n"
    "BSS 00:11:22:33:44:56(on wlan-up)\n\tfreq: 5180\n\tsignal: -71.00 dBm\n\tSSID: \\x00\\x00\\x00\n"
)
IP_ADDR = json.dumps([
    {"ifname": "lo", "operstate": "UNKNOWN", "address": "00:00:00:00:00:00", "addr_info": [{"family": "inet", "local": "127.0.0.1"}]},
    {"ifname": "eth0", "operstate": "DOWN", "address": "d8:3a:dd:00:00:01", "addr_info": []},
    {"ifname": "wlan-ap", "operstate": "UP", "address": "00:c0:ca:11:22:33", "addr_info": [{"family": "inet", "local": "192.168.4.1", "prefixlen": 24}]},
    {"ifname": "wlan-up", "operstate": "UP", "address": "00:c0:ca:44:55:66", "addr_info": [{"family": "inet", "local": "10.0.0.17", "prefixlen": 24}]},
    {"ifname": "bcentral0", "operstate": "UP", "address": "02:42:ac:1e:00:01", "addr_info": [{"family": "inet", "local": "172.30.0.1", "prefixlen": 24}]},
    {"ifname": "veth1a2b", "operstate": "UP", "address": "aa:aa:aa:aa:aa:aa", "addr_info": []},
])
IP_ADDR_UPLINK = json.dumps([{"ifname": "wlan-up", "operstate": "UP", "address": "00:c0:ca:44:55:66", "addr_info": [{"family": "inet", "local": "10.0.0.17", "prefixlen": 24}]}])
IP_ROUTE = json.dumps([{"dst": "default", "gateway": "10.0.0.1", "dev": "wlan-up", "protocol": "dhcp", "metric": 600}])
CHRONY_NTP = "A9FEA97B,169.254.169.123,3,1765000000.123456789,-0.000012345,0.000020000,0.000050000,1.234,0.010,0.500,0.001000,0.002000,64.5,Normal\n"
CHRONY_RTC = "7F7F0101,127.127.1.1,10,1765000000.000000000,0.000000000,0.000000000,0.000000000,0.000,0.000,0.000,0.000000,0.000000,0.0,Normal\n"
CHRONY_GNSS = "474E5353,GNSS,1,1765000000.000000000,0.000500000,0.000400000,0.000100000,0.100,0.010,0.100,0.000000,0.000100,16.0,Normal\n"
CHRONY_NONE = "00000000,,0,0.000000000,0.000000000,0.000000000,0.000000000,0.000,0.000,0.000,0.000000,0.000000,0.0,Not synchronised\n"
# The GNSS line is the companion of COMPANION_CLOCK below, 0.4 s ahead of the box, as chrony
# prints it: a negative offset (the local clock is behind the source), a third of a millisecond
# off the hub's own reading (P5-24: the line said +0.000312 before, which is no companion that
# is 0.4 s ahead).
CHRONY_SOURCES = (
    "#,-,GNSS,0,6,377,41,-0.400312000,-0.400305000,0.050000000\n"
    "^,*,169.254.169.123,2,6,377,35,-0.000012345,-0.000011000,0.000500000\n"
)
CHRONY_SOURCES_NO_GNSS = "^,*,169.254.169.123,2,6,377,35,-0.000012345,-0.000011000,0.000500000\n"
# `chronyc -c -m sources tracking` (P5-18), a real answer: chrony 4.6.1 in the check container
# (Debian trixie), chronyd started with box/chrony/bcentral.conf and `-x` (the container's clock
# is not chronyd's to set), the agent's own SOCK samples fed to it for 80 s with the companion
# 0.4 s ahead — taken 2026-12-09. Two lines with nothing between them: the one source, then
# tracking (the orphan local reference, stratum 10: no name, the reference id 7F7F0101).
CHRONY_REAL = (
    "#,?,GNSS,0,6,1,17,-0.400000006,-0.400000006,0.100000001\n"
    "7F7F0101,,10,1796835165.973607590,0.000000000,0.000000000,0.000000000,0.000,0.000,0.000,0.000000000,0.000000000,0.0,Normal\n"
)
# What the same call says with no chronyd to talk to (exit 1): one line, although two were asked for.
CHRONY_NO_DAEMON = "506 Cannot talk to daemon\n"
# `nft -j list set inet bcentral uplink` (P5-18), real answers: nftables 1.1.3 in the check
# container with box/nftables/bcentral.nft loaded — the set as the file leaves it (and as
# `systemctl reload nftables` leaves it), after the agent's uplink-wifi.nft, and with a second
# interface added by hand. An empty set has no `elem` key at all.
NFT_SET_EMPTY = '{"nftables": [{"metainfo": {"version": "1.1.3", "release_name": "Commodore Bullmoose #4", "json_schema_version": 1}}, {"set": {"family": "inet", "name": "uplink", "table": "bcentral", "type": "ifname", "handle": 8}}]}\n'
NFT_SET_WIFI = '{"nftables": [{"metainfo": {"version": "1.1.3", "release_name": "Commodore Bullmoose #4", "json_schema_version": 1}}, {"set": {"family": "inet", "name": "uplink", "table": "bcentral", "type": "ifname", "handle": 8, "elem": ["wlan-up"]}}]}\n'
NFT_SET_TWO = '{"nftables": [{"metainfo": {"version": "1.1.3", "release_name": "Commodore Bullmoose #4", "json_schema_version": 1}}, {"set": {"family": "inet", "name": "uplink", "table": "bcentral", "type": "ifname", "handle": 8, "elem": ["eth0", "wlan-up"]}}]}\n'
NFT_NO_TABLE = "Error: No such file or directory\nlist set inet bcentral uplink\n              ^^^^^^^^\n"
# The hub's companion-clock.json (contract: CompanionClock): the companion 0.4 s ahead of the box,
# the fix not known (a firmware that reports none): the contract's null.
COMPANION_CLOCK = json.dumps({"epochSeconds": 1765000000, "sampledAt": "2025-12-06T05:46:40.100Z", "offsetMs": 400.0, "gnssFix": None})
OPENSSL_X509 = (
    "subject=CN = gvf.box.bcentral.dk\n"
    "issuer=C = US, O = Let's Encrypt, CN = R11\n"
    "notAfter=Mar  5 10:00:00 2026 GMT\n"
    "X509v3 Subject Alternative Name: \n"
    "    DNS:gvf.box.bcentral.dk\n"
)
NVME_SMART = json.dumps({"critical_warning": 0, "temperature": 311, "avail_spare": 100})
# /proc/swaps on a box: the header and no swap area.
PROC_SWAPS_NONE = "Filename\t\t\t\tType\t\tSize\t\tUsed\t\tPriority\n"
AGENT_ENV_DEFAULT = "# The box agent's settings (box/agent).\nBOX_POWER_OFF_PERCENT=10\n"
IMAGE_ENV = "BOX_IMAGE_VERSION=0.5.0\nBCENTRAL_HUB_IMAGE=ghcr.io/twinoak/bcentral-hub:0.5.0\nBCENTRAL_HUB_IMAGE_DIGEST=sha256:" + "0" * 64 + "\nBOX_DOMAIN=bcentral.dk\n"
BOX_ENV_SETUP = "# Created by box-data on first boot. Mode 600, root only.\nBOX_SETUP_PASSPHRASE=bcentral-setup\nBOX_DOMAIN=bcentral.dk\n"
MODE_ENV_SETUP = "# The box's mode\nBOX_MODE=setup\nBOX_NAME=box\nBOX_PUBLIC_URL=http://192.168.4.1\n"
ETC_HOSTS = "127.0.0.1\tlocalhost\n::1\t\tlocalhost ip6-localhost ip6-loopback\n127.0.1.1\tbcentral-box\n"


class FakeSystem:
    """The agent's side effects as dictionaries: files by path, commands as argument lists."""

    def __init__(self):
        self.files = {}
        self.modes = {}
        self.mtimes = {}
        # Symbolic links by path (sysfs driver links), as readlink reports them.
        self.links = {}
        self.writes = []
        self.commands = []
        self.responses = []
        self.hostname_value = "bcentral-box"
        self.time = NOW
        self.slept = 0.0
        self.i2c = None
        self.statvfs_result = None
        self.load = None
        # Every datagram sent to a Unix socket, as (path, bytes); `socket_open` is what sendto says.
        self.datagrams = []
        self.socket_open = True
        # The firewall's live uplink set (P5-18): what `nft -f <the agent's file>` last loaded.
        # `nft -j list set inet bcentral uplink` is answered from it in nft's own shape unless a
        # test gave the command another answer; a test empties it to play `systemctl reload
        # nftables`, which leaves the agent's file as it was.
        self.nft_set = []

    def nft_answer(self) -> str:
        held = {"family": "inet", "name": "uplink", "table": "bcentral", "type": "ifname", "handle": 8}
        if self.nft_set:
            held["elem"] = sorted(self.nft_set)
        return json.dumps({"nftables": [{"metainfo": {"version": "1.1.3", "release_name": "Commodore Bullmoose #4", "json_schema_version": 1}}, {"set": held}]}) + "\n"

    def respond(self, prefix, out="", code=0, err=""):
        self.responses.append((tuple(prefix), agent.Result(code, out, err)))

    def now(self):
        return self.time

    def sleep(self, seconds):
        self.slept += seconds
        self.time += seconds

    def hostname(self):
        return self.hostname_value

    def read_text(self, path):
        return self.files.get(path)

    def write_text(self, path, text, mode):
        self.files[path] = text
        self.modes[path] = mode
        self.mtimes[path] = self.time
        self.writes.append(path)

    def append_text(self, path, text, mode):
        self.files[path] = self.files.get(path, "") + text
        self.modes.setdefault(path, mode)

    def remove(self, path):
        return self.files.pop(path, None) is not None

    def exists(self, path):
        return path in self.files or any(k.startswith(path + "/") for k in self.files)

    def readlink(self, path):
        return self.links.get(path)

    def mtime(self, path):
        return self.mtimes.get(path, NOW - 3600 if path in self.files else None)

    def size(self, path):
        return len(self.files[path].encode("utf-8")) if path in self.files else None

    def listdir(self, path):
        names = {k[len(path) + 1:].split("/")[0] for k in self.files if k.startswith(path + "/")}
        return sorted(names)

    def glob(self, pattern):
        return sorted(k for k in self.files if fnmatch.fnmatch(k, pattern))

    def statvfs(self, path):
        return self.statvfs_result

    def loadavg(self):
        return self.load

    def run(self, argv, timeout=20):
        self.commands.append(list(argv))
        if argv[:2] == ["hostnamectl", "set-hostname"]:
            self.hostname_value = argv[2]
        # The longest matching prefix wins; among equals the latest `respond` call (a test overrides).
        best = None
        for prefix, result in self.responses:
            if tuple(argv[:len(prefix)]) == prefix and (best is None or len(prefix) >= len(best[0])):
                best = (prefix, result)
        if best is None and list(argv) == ["nft", "-f", agent.UPLINK_NFT]:
            self.nft_set = re.findall(r'^add element inet bcentral uplink \{ "([^"]+)" \}$', self.files.get(agent.UPLINK_NFT, ""), re.MULTILINE)
        if best is None and list(argv) == agent.NFT_LIST_UPLINK_SET:
            return agent.Result(0, self.nft_answer(), "")
        return best[1] if best else agent.Result(0, "", "")

    def i2c_read_words(self, bus, address, registers):
        return self.i2c(registers) if callable(self.i2c) else self.i2c

    def send_datagram(self, path, data):
        if not self.socket_open:
            return False
        self.datagrams.append((path, data))
        return True


def golden(name: str, actual: str) -> str:
    """The golden file's text (written from `actual` when UPDATE_GOLDENS=1)."""
    path = os.path.join(GOLDEN, name)
    if os.environ.get("UPDATE_GOLDENS") == "1":
        os.makedirs(GOLDEN, exist_ok=True)
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(actual)
    with open(path, encoding="utf-8", newline="") as f:
        return f.read()


def box_with_setup_files(system: FakeSystem) -> None:
    system.files[agent.BOX_ENV] = BOX_ENV_SETUP
    system.files[agent.MODE_ENV] = MODE_ENV_SETUP
    system.files[agent.ETC_HOSTS] = ETC_HOSTS
    system.files[agent.IMAGE_ENV] = IMAGE_ENV
    system.files["/sys/class/net/wlan-ap/phy80211/name"] = "phy1\n"
    system.files["/sys/class/net/wlan-up/phy80211/name"] = "phy2\n"
    system.files["/sys/class/net/eth0/address"] = "d8:3a:dd:00:00:01\n"
    # The drivers behind the interfaces (P4-19): an AWUS036ACS as the AP, an AWUS036ACHM as the
    # uplink, the Pi 5's own Ethernet; the bridge has no device.
    system.links["/sys/class/net/wlan-ap/device/driver"] = "../../../../../../../bus/usb/drivers/rtw88_8821au"
    system.links["/sys/class/net/wlan-up/device/driver"] = "../../../../../../../bus/usb/drivers/mt76x0u"
    system.links["/sys/class/net/eth0/device/driver"] = "../../../../bus/platform/drivers/macb"
    system.respond(["iw", "phy", "phy1", "info"], IW_PHY_5GHZ)
    system.respond(["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"], "yes\n")
    system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "box-eth0\n")
    system.respond(["nmcli", "-g", "GENERAL.DEVICES", "connection", "show", "box-uplink-wifi"], "wlan-up\n")
    system.respond(["timedatectl", "show", "-p", "Timezone", "--value"], "Etc/UTC\n")
    system.respond(["systemctl", "is-active", "--quiet", "ssh.service"], "", code=3)


# --- the contract's patterns ----------------------------------------------------------------------


class ContractPatterns(unittest.TestCase):
    def read_contract(self) -> str:
        with open(CONTRACT, encoding="utf-8") as f:
            return f.read()

    def pattern_of_schema(self, yaml: str, name: str) -> str:
        block = re.search(rf"\n    {re.escape(name)}:\n((?:      .*\n)+)", yaml)
        self.assertIsNotNone(block, name)
        match = re.search(r'pattern: ("(?:[^"\\]|\\.)*")', block.group(1))
        self.assertIsNotNone(match, name)
        return json.loads(match.group(1))

    def pattern_of_property(self, yaml: str, parent: str, prop: str) -> str:
        block = re.search(rf"\n        {re.escape(parent)}:\n((?:          .*\n)+)", yaml)
        self.assertIsNotNone(block, parent)
        inner = re.search(rf"\n            {re.escape(prop)}:\n((?:              .*\n)+)", block.group(0))
        self.assertIsNotNone(inner, f"{parent}.{prop}")
        match = re.search(r'pattern: ("(?:[^"\\]|\\.)*")', inner.group(1))
        self.assertIsNotNone(match, f"{parent}.{prop}")
        return json.loads(match.group(1))

    def test_the_agent_carries_the_contract_patterns_verbatim(self):
        yaml = self.read_contract()
        for name in ("BoxName", "Ssid", "Passphrase", "Apn", "Timezone"):
            self.assertEqual(self.pattern_of_schema(yaml, name), config.PATTERNS[name], name)
        self.assertEqual(self.pattern_of_property(yaml, "association", "name"), config.PATTERNS["association.name"])
        self.assertEqual(self.pattern_of_property(yaml, "certificate", "token"), config.PATTERNS["certificate.token"])
        self.assertEqual(self.pattern_of_property(yaml, "certificate", "email"), config.PATTERNS["certificate.email"])
        self.assertEqual(self.pattern_of_property(yaml, "ssh", "authorizedKey"), config.PATTERNS["ssh.authorizedKey"])

    def test_the_patterns_end_at_the_end_of_the_string(self):
        # The contract's `(?![\s\S])` is its end of string (P5-02); the agent matches the whole
        # value, so a final line feed fails either way.
        for name, good in (("Ssid", "BCentral-GVF"), ("Passphrase", "korrekt-hest-batteri-7"), ("certificate.email", "vagt@gvf.example")):
            self.assertIsNotNone(re.fullmatch(config.PATTERNS[name], good), name)
            self.assertIsNone(re.fullmatch(config.PATTERNS[name], good + "\n"), name)

    # --- contract/fixtures/patterns-hostile.json (P5-17) ----------------------------------------

    def api_pattern(self, lines: list, name: str) -> str:
        """`BoxName` or `BoxConfig.association.name`: a component schema, then its properties by
        name; the pattern is the first one inside. The same walk as the app's test does."""

        def indent(line: str) -> int:
            return len(line) - len(line.lstrip())

        start, end, above = lines.index("  schemas:"), len(lines), 2
        for segment in name.split("."):
            found = None
            for i in range(start + 1, end):
                if lines[i].strip() == segment + ":" and indent(lines[i]) > above:
                    found = i
                    break
            self.assertIsNotNone(found, name)
            above = indent(lines[found])
            stop = found + 1
            while stop < end and (lines[stop].strip() == "" or indent(lines[stop]) > above):
                stop += 1
            start, end = found, stop
        for line in lines[start + 1 : end]:
            match = re.fullmatch(r'\s+pattern: ("(?:[^"\\]|\\.)*")', line)
            if match:
                return json.loads(match.group(1))
        self.fail(f"{name} has no pattern in the contract")

    def journal_pattern(self, defs: dict, name: str) -> str:
        first, *rest = name.split(".")
        node = defs.get(first)
        for segment in rest:
            node = (node or {}).get("properties", {}).get(segment)
        for _ in range(4):
            if not isinstance(node, dict):
                break
            if "pattern" in node:
                return node["pattern"]
            if "$ref" not in node:
                break
            node = defs.get(node["$ref"].replace("#/$defs/", ""))
        self.fail(f"journal:{name} has no pattern in the contract")

    def hostile_cases(self):
        with open(os.path.join(REPO, "contract", "fixtures", "patterns-hostile.json"), encoding="utf-8") as f:
            cases = json.load(f)["cases"]
        self.assertGreaterEqual(len(cases), 150)
        return cases

    def test_the_hostile_values_are_judged_as_the_fixture_says(self):
        # Every pattern of the contract, as Python's engine reads it: searched, as JSON Schema
        # says a pattern is. A `$` would accept the value with a final line feed here.
        lines = self.read_contract().replace("\r\n", "\n").split("\n")
        with open(os.path.join(REPO, "contract", "journal.schema.json"), encoding="utf-8") as f:
            defs = json.load(f)["$defs"]
        patterns = {}
        wrong = []
        for case in self.hostile_cases():
            name = case["schema"]
            if name not in patterns:
                patterns[name] = self.journal_pattern(defs, name[len("journal:") :]) if name.startswith("journal:") else self.api_pattern(lines, name)
            self.assertIn(case["expect"], ("accept", "refuse"))
            accepted = re.search(patterns[name], case["value"]) is not None
            if accepted != (case["expect"] == "accept"):
                wrong.append(f"{name} {case['value']!r}: expected {case['expect']}")
        self.assertEqual([], wrong)
        self.assertEqual(backup.ULID_PATTERN, patterns["journal:ulid"])
        self.assertEqual(backup.COPY_ID_PATTERN, patterns["BackupCopyId"])

    def test_the_agents_own_copies_judge_the_hostile_values_the_same_way(self):
        # The patterns the agent carries, matched the way the agent matches them (the whole value).
        # The agent's keys are the schema's name, or a property of BoxConfig by its path.
        carried = {("BoxConfig." + name if "." in name else name): name for name in config.PATTERNS}
        seen = set()
        wrong = []
        for case in self.hostile_cases():
            key = carried.get(case["schema"])
            if key is None:
                continue
            seen.add(key)
            accepted = re.fullmatch(config.PATTERNS[key], case["value"]) is not None
            if accepted != (case["expect"] == "accept"):
                wrong.append(f"{key} {case['value']!r}: expected {case['expect']}")
        self.assertEqual([], wrong)
        self.assertEqual(sorted(config.PATTERNS), sorted(seen))

    def test_no_pattern_the_agent_carries_ends_in_a_bare_dollar(self):
        for name, pattern in config.PATTERNS.items():
            self.assertTrue(pattern.endswith(r"(?![\s\S])"), name)
        for pattern in (backup.ULID_PATTERN, backup.COPY_ID_PATTERN, update.SHA256_PATTERN):
            self.assertTrue(pattern.endswith(r"(?![\s\S])"), pattern)

    def test_the_led_words_are_the_contracts(self):
        yaml = self.read_contract()
        match = re.search(r"\n        led:\n(?:          .*\n)*?          enum: \[([a-z_, ]+)\]\n", yaml)
        self.assertIsNotNone(match, "BoxStatus.led")
        self.assertEqual(sorted(match.group(1).split(", ")), sorted(agent.LED_STATES))
        # box-led has a pattern for every word and reads that one field of the status.
        with open(os.path.join(REPO, "box", "bin", "box-led"), encoding="utf-8") as f:
            script = f.read()
        for word in agent.LED_STATES:
            self.assertRegex(script, rf"\n\t{word}\) echo \"[01]+\" ;;\n", word)
        self.assertEqual(["jq -r '.led // \"setup\"' \"$STATUS\""], re.findall(r"jq [^|\n]*?\"\$STATUS\"", script))

    def test_the_enums_match_the_contract(self):
        yaml = self.read_contract()
        self.assertIn("enum: [none, wifi, ethernet, tether, lte]", yaml)
        self.assertEqual(("none", "wifi", "ethernet", "tether", "lte"), config.UPLINK_KINDS)
        self.assertIn("enum: [desec, cloudflare, manual]", yaml)
        self.assertIn("enum: [association, wifi, uplink, passwords, certificate, timezone, ssh, mode]", yaml)
        self.assertEqual(("association", "wifi", "uplink", "passwords", "certificate", "timezone", "ssh", "mode"), config.ITEMS)

    def test_the_example_validates(self):
        self.assertEqual(EXAMPLE, config.validate(json.loads(json.dumps(EXAMPLE))))

    def test_the_display_and_the_power_pin_are_the_contracts(self):
        # P5-13: the models (the 4.26" since P5-36), the three words of the QR code, the header's
        # GPIO numbers.
        with open(CONTRACT, encoding="utf-8") as f:
            yaml = f.read()
        self.assertIn("enum: [none, waveshare-4in26, waveshare-5in, waveshare-2in9-v2]", yaml)
        self.assertEqual(("none", "waveshare-4in26", "waveshare-5in", "waveshare-2in9-v2"), config.DISPLAY_MODELS)
        self.assertIn("enum: [shown, off, too-long]", yaml)
        self.assertEqual(("shown", "off", "too-long"), config.DISPLAY_QR_STATES)
        self.assertIn("enum: [operational, setup, presence, powered_off, error, null]", yaml)
        self.assertEqual(("operational", "setup", "presence", "powered_off", "error"), config.DISPLAY_SCREENS)
        self.assertIn('lossGpio:\n              type: ["integer", "null"]\n              minimum: 0\n              maximum: 27\n', yaml.replace("\r\n", "\n"))
        self.assertEqual((0, 27), (config.GPIO_MIN, config.GPIO_MAX))
        for display in ({}, {"model": "none"}, {"model": "waveshare-4in26"}, {"model": "waveshare-5in"}, {"model": "waveshare-2in9-v2", "showWifiQr": False}, {"showWifiQr": True},
                        {"rotation": 0}, {"rotation": 180}, {"model": "waveshare-5in", "showWifiQr": True, "rotation": 180},
                        {"language": "da"}, {"language": "en"}, {"model": "waveshare-2in9-v2", "showWifiQr": True, "language": "en", "rotation": 180}):
            self.assertEqual(display, config.validate({**EXAMPLE, "display": display})["display"])
        # P5-18: the panel the right way up or turned half a turn, nothing between.
        self.assertIn("            rotation:\n              type: integer\n              enum: [0, 180]\n              default: 0\n", yaml.replace("\r\n", "\n"))
        self.assertEqual((0, 180), config.DISPLAY_ROTATIONS)
        # P5-21: the screens' language, Danish without the field.
        self.assertIn("            language:\n              type: string\n              enum: [da, en]\n              default: da\n", yaml.replace("\r\n", "\n"))
        self.assertEqual(("da", "en"), config.DISPLAY_LANGUAGES)
        for power in ({}, {"lossGpio": None}, {"lossGpio": 6}, {"lossGpio": 0}, {"lossGpio": 27}):
            self.assertEqual(power, config.validate({**EXAMPLE, "power": power})["power"])
        self.assertEqual([0, 1, 4, 5, 6, 12, 14, 15, 16, 19, 20, 21, 22, 23, 26, 27], [pin for pin in range(-2, 40) if config.usable_gpio(pin)])


# --- hostile inputs: rejected, nothing rendered ----------------------------------------------------


def with_(path: str, value):
    """The example with one value replaced (path like /wifi/ssid)."""
    doc = json.loads(json.dumps(EXAMPLE))
    parts = path.strip("/").split("/")
    target = doc
    for part in parts[:-1]:
        target = target.setdefault(part, {})
    target[parts[-1]] = value
    return doc


HOSTILE = [
    ("an SSID with a newline", with_("/wifi/ssid", "BCentral\nGVF"), "wifi", "/wifi/ssid"),
    ("an SSID with #", with_("/wifi/ssid", "BCentral#GVF"), "wifi", "/wifi/ssid"),
    ("an SSID with a quote", with_("/wifi/ssid", 'BCentral"GVF'), "wifi", "/wifi/ssid"),
    ("an SSID of 33 bytes in 17 characters", with_("/wifi/ssid", "æ" * 16 + "a"), "wifi", "/wifi/ssid"),
    ("an SSID of 33 characters", with_("/wifi/ssid", "a" * 33), "wifi", "/wifi/ssid"),
    ("an SSID with a trailing space", with_("/uplink/wifi/ssid", "Hjemmenet "), "uplink", "/uplink/wifi/ssid"),
    ("a passphrase of 7 characters", with_("/wifi/passphrase", "kort-77"), "wifi", "/wifi/passphrase"),
    ("a passphrase of 64 characters", with_("/wifi/passphrase", "k" * 64), "wifi", "/wifi/passphrase"),
    ("a passphrase with a backslash", with_("/uplink/wifi/passphrase", "sommer\\shus2026"), "uplink", "/uplink/wifi/passphrase"),
    ("a passphrase with a non-ASCII letter", with_("/wifi/passphrase", "korrekt-hæst-batteri"), "wifi", "/wifi/passphrase"),
    ("a boxName with a dot", with_("/association/boxName", "gvf.evil"), "association", "/association/boxName"),
    ("a boxName with an uppercase letter", with_("/association/boxName", "GVF"), "association", "/association/boxName"),
    ("an APN with a space", {**with_("/uplink/kind", "lte"), "uplink": {"kind": "lte", "lte": {"apn": "internet; rm -rf /"}}}, "uplink", "/uplink/lte/apn"),
    ("a url field with http://", {**EXAMPLE, "url": "http://evil.example"}, "association", "/url"),
    ("a password in the file", {**EXAMPLE, "staffPassword": "stab-kaffe-lygte-9-nord"}, "passwords", "/staffPassword"),
    ("a token with a quote", with_("/certificate/token", 'test-token-not-real"-0001'), "certificate", "/certificate/token"),
    ("an e-mail address with a line feed and a second variable", with_("/certificate/email", "vagt@gvf.example\nDESEC_TOKEN=evil"), "certificate", "/certificate/email"),
    ("an e-mail address without an @", with_("/certificate/email", "vagt uden snabel-a"), "certificate", "/certificate/email"),
    ("an e-mail address of 255 characters", with_("/certificate/email", "v@" + "a" * 253), "certificate", "/certificate/email"),
    ("a time zone with ..", with_("/timezone", "Europe/../../etc/passwd"), "timezone", "/timezone"),
    ("an SSH key with a newline in the comment", {**EXAMPLE, "ssh": {"enabled": True, "authorizedKey": "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIGb9 thomas\nevil"}}, "ssh", "/ssh/authorizedKey"),
    ("an uplink of kind wifi without the wifi object", {**EXAMPLE, "uplink": {"kind": "wifi"}}, "uplink", "/uplink/wifi"),
    ("an unknown uplink kind", {**EXAMPLE, "uplink": {"kind": "satellite"}}, "uplink", "/uplink/kind"),
    ("a display the box has no driver for", {**EXAMPLE, "display": {"model": "waveshare-7in5"}}, "association", "/display/model"),
    ("a display model that is a path", {**EXAMPLE, "display": {"model": "../box_agent"}}, "association", "/display/model"),
    ("showWifiQr as a word", {**EXAMPLE, "display": {"model": "waveshare-5in", "showWifiQr": "yes"}}, "association", "/display/showWifiQr"),
    ("a display field the contract does not have", {**EXAMPLE, "display": {"model": "none", "rotate": 90}}, "association", "/display/rotate"),
    ("a display that is a string", {**EXAMPLE, "display": "waveshare-5in"}, "association", "/display"),
    ("a rotation the panel cannot be mounted at", {**EXAMPLE, "display": {"model": "waveshare-5in", "rotation": 90}}, "association", "/display/rotation"),
    ("a rotation the other way round", {**EXAMPLE, "display": {"rotation": -180}}, "association", "/display/rotation"),
    ("a rotation as a word", {**EXAMPLE, "display": {"rotation": "180"}}, "association", "/display/rotation"),
    ("a rotation as a truth value", {**EXAMPLE, "display": {"rotation": True}}, "association", "/display/rotation"),
    ("a rotation with a fraction", {**EXAMPLE, "display": {"rotation": 180.0}}, "association", "/display/rotation"),
    ("no rotation where one is named", {**EXAMPLE, "display": {"rotation": None}}, "association", "/display/rotation"),
    ("a display language the screens have no table for", {**EXAMPLE, "display": {"model": "waveshare-5in", "language": "de"}}, "association", "/display/language"),
    ("a display language as a locale", {**EXAMPLE, "display": {"language": "da-DK"}}, "association", "/display/language"),
    ("a display language in capitals", {**EXAMPLE, "display": {"language": "DA"}}, "association", "/display/language"),
    ("a display language that is a path", {**EXAMPLE, "display": {"language": "../en"}}, "association", "/display/language"),
    ("a display language as a list", {**EXAMPLE, "display": {"language": ["en"]}}, "association", "/display/language"),
    ("no display language where one is named", {**EXAMPLE, "display": {"language": None}}, "association", "/display/language"),
    ("a power-loss pin off the header", {**EXAMPLE, "power": {"lossGpio": 28}}, "association", "/power/lossGpio"),
    ("a negative power-loss pin", {**EXAMPLE, "power": {"lossGpio": -1}}, "association", "/power/lossGpio"),
    ("a power-loss pin with an option after it", {**EXAMPLE, "power": {"lossGpio": "6 --bias=pull-down"}}, "association", "/power/lossGpio"),
    ("a power-loss pin that is true", {**EXAMPLE, "power": {"lossGpio": True}}, "association", "/power/lossGpio"),
    ("a power-loss pin and a half", {**EXAMPLE, "power": {"lossGpio": 6.5}}, "association", "/power/lossGpio"),
    ("the display's reset pin as the power-loss pin", {**EXAMPLE, "power": {"lossGpio": 17}}, "association", "/power/lossGpio"),
    ("the panel LED's pin as the power-loss pin", {**EXAMPLE, "power": {"lossGpio": 13}}, "association", "/power/lossGpio"),
    ("a power field the contract does not have", {**EXAMPLE, "power": {"lossGpio": 6, "chargeGpio": 16}}, "association", "/power/chargeGpio"),
    ("not an object", ["gvf"], "association", ""),
]


class HostileInputs(unittest.TestCase):
    def test_each_hostile_value_is_refused_at_its_pointer(self):
        for label, doc, item, pointer in HOSTILE:
            with self.subTest(label):
                with self.assertRaises(config.ConfigError) as caught:
                    config.validate(doc)
                self.assertEqual(pointer, caught.exception.pointer, label)
                self.assertEqual(item, caught.exception.item, label)

    def test_a_refused_file_renders_nothing_and_runs_nothing(self):
        for label, doc, item, pointer in HOSTILE:
            with self.subTest(label):
                system = FakeSystem()
                box_with_setup_files(system)
                before = dict(system.files)
                result = agent.Agent(system, log=lambda text: None).apply(doc, "test")
                self.assertEqual([], system.commands, label)
                self.assertEqual([], system.writes, label)
                self.assertEqual(before, system.files, label)
                failed = [i for i in result["items"] if i["result"] == "failed"]
                self.assertEqual(1, len(failed), label)
                self.assertEqual(item, failed[0]["item"])
                self.assertIn(pointer, failed[0]["reason"])
                self.assertIn("nothing was applied", failed[0]["reason"])
                self.assertTrue(all(i["result"] == "unchanged" for i in result["items"] if i["item"] != item))
                self.assertFalse(result["needsReboot"])


# --- renderers against the golden files ------------------------------------------------------------


class Renderers(unittest.TestCase):
    def check(self, name: str, actual: str):
        self.assertEqual(golden(name, actual), actual, name)
        self.assertTrue(actual.endswith("\n"))
        self.assertNotIn("\r", actual)

    def test_hostapd_5ghz_is_the_p4_08_sample_byte_for_byte(self):
        actual = render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_5GHZ)
        self.check("hostapd-5ghz.conf", actual)
        with open(os.path.join(REPO, "box", "hostapd", "hostapd-operational.conf"), encoding="utf-8", newline="") as f:
            self.assertEqual(f.read(), actual)

    def test_hostapd_2ghz(self):
        actual = render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_2GHZ)
        self.check("hostapd-2ghz.conf", actual)
        self.assertIn("hw_mode=g\nchannel=6\n", actual)
        self.assertNotIn("ieee80211ac", actual)

    def test_hostapd_is_the_same_for_both_supported_drivers(self):
        """P4-19: the AWUS036ACS (rtw88_8821au) and the AWUS036ACHM (mt76x0u) are both mac80211
        drivers behind nl80211, and the rendered file names nothing that is specific to either —
        no driver= other than nl80211, no vht_capab/ht_capab beyond SHORT-GI-20, 20 MHz only — so
        the renderer takes no driver and renders the same bytes whichever adapter sits in the AP
        port (the agent reports the driver in status.json instead)."""
        for band in (render.BAND_5GHZ, render.BAND_2GHZ):
            text = render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", band)
            self.assertIn("driver=nl80211\n", text)
            self.assertEqual(1, text.count("driver="))
            self.assertNotIn("vht_capab", text)
            self.assertNotIn("80MHZ", text.upper())
            self.assertEqual(["ht_capab=[SHORT-GI-20]"], [line for line in text.splitlines() if line.startswith("ht_capab=")])
            if band == render.BAND_5GHZ:
                self.assertIn("vht_oper_chwidth=0\n", text)
        import inspect

        self.assertNotIn("driver", inspect.signature(render.hostapd_conf).parameters)

    def test_hostapd_on_the_built_in_radio(self):
        """P5-32: the built-in radio's shape is the adapter's with its client limit (8, a named
        constant) and without the options its driver refuses (BUILTIN_LEFT_OUT, none read in the
        driver's source): the same SSID, passphrase, WPA2-PSK, isolation and band rule."""
        self.assertEqual((32, 8), (render.ADAPTER_MAX_STA, render.BUILTIN_MAX_STA))
        self.assertEqual(set(), set(render.BUILTIN_LEFT_OUT) & set(render.NEVER_LEFT_OUT), "isolation and WPA2 are never left out")
        for band, name in ((render.BAND_5GHZ, "hostapd-builtin-5ghz.conf"), (render.BAND_2GHZ, "hostapd-builtin-2ghz.conf")):
            adapter = render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", band)
            builtin = render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", band, render.RADIO_BUILTIN)
            self.check(name, builtin)
            self.assertEqual(adapter, render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", band, render.RADIO_ADAPTER))
            settings = [line for line in adapter.splitlines() if not line.startswith("#")]
            expected = [line.replace("max_num_sta=32", "max_num_sta=8") for line in settings if line.partition("=")[0] not in render.BUILTIN_LEFT_OUT]
            self.assertEqual(expected, [line for line in builtin.splitlines() if not line.startswith("#")])
            self.assertIn("max_num_sta=8\n", builtin)
            for option in render.BUILTIN_LEFT_OUT:
                self.assertNotIn(f"\n{option}=", builtin)
            for kept in ("ap_isolate=1", "wpa=2", "wpa_key_mgmt=WPA-PSK", "rsn_pairwise=CCMP", "country_code=DK", "interface=wlan-ap"):
                self.assertIn(kept + "\n", builtin)
        self.assertIn("channel=36\n", render.hostapd_conf("A", "korrekt-hest-batteri-7", render.BAND_5GHZ, render.RADIO_BUILTIN))
        self.assertIn("channel=6\n", render.hostapd_conf("A", "korrekt-hest-batteri-7", render.BAND_2GHZ, render.RADIO_BUILTIN))
        with self.assertRaises(ValueError):
            render.hostapd_conf("A", "korrekt-hest-batteri-7", render.BAND_5GHZ, "usb")

    def test_the_built_in_setup_file_is_the_setup_file_with_the_built_in_limit(self):
        # box/hostapd/hostapd-setup-builtin.conf (P5-32): the same settings, max_num_sta 8.
        def settings(name):
            with open(os.path.join(REPO, "box", "hostapd", name), encoding="utf-8", newline="") as f:
                return [line for line in f.read().splitlines() if line and not line.startswith("#")]
        adapter = settings("hostapd-setup.conf")
        builtin = settings("hostapd-setup-builtin.conf")
        self.assertIn("max_num_sta=32", adapter)
        self.assertEqual([line.replace("max_num_sta=32", f"max_num_sta={render.BUILTIN_MAX_STA}") for line in adapter
                          if line.partition("=")[0] not in render.BUILTIN_LEFT_OUT], builtin)

    def test_uplink_nft(self):
        self.check("uplink-wifi.nft", render.uplink_nft("wlan-up"))
        self.check("uplink-none.nft", render.uplink_nft(None))

    def test_hosts_name(self):
        self.check("hosts.d-box", render.hosts_name("gvf", "bcentral.dk"))

    def test_networkmanager_profiles(self):
        self.check("box-uplink-wifi.nmconnection", render.nm_wifi("Hjemmenet", "sommerhus2026", "wlan-up"))
        self.check("box-uplink-tether.nmconnection", render.nm_tether())
        self.check("box-uplink-lte.nmconnection", render.nm_lte("internet"))

    def test_box_env_keeps_the_other_lines_and_switches_providers(self):
        with_desec = render.cert_env(BOX_ENV_SETUP, "desec", "test-desec-token-not-real-0001")
        self.check("box.env.golden", with_desec)
        self.assertTrue(with_desec.startswith(BOX_ENV_SETUP))
        with_cloudflare = render.cert_env(with_desec, "cloudflare", "test-cloudflare-token-not-real-0001")
        self.assertNotIn("DESEC_TOKEN", with_cloudflare)
        self.assertIn("CLOUDFLARE_DNS_API_TOKEN=test-cloudflare-token-not-real-0001\n", with_cloudflare)
        self.assertIn("BOX_CERT_PROVIDER=cloudflare\n", with_cloudflare)
        manual = render.cert_env(with_cloudflare, "manual", None)
        self.assertEqual(BOX_ENV_SETUP + "BOX_CERT_PROVIDER=manual\n", manual)
        # The same text again changes nothing.
        self.assertEqual(with_desec, render.cert_env(with_desec, "desec", "test-desec-token-not-real-0001"))
        # The ACME contact address (P5-05): set when the configuration names one, gone when not.
        with_email = render.cert_env(with_desec, "desec", "test-desec-token-not-real-0001", "vagt@gvf.example")
        self.assertEqual(with_desec + "BOX_ACME_EMAIL=vagt@gvf.example\n", with_email)
        self.assertEqual(with_desec, render.cert_env(with_email, "desec", "test-desec-token-not-real-0001", None))

    def test_mode_env(self):
        self.check("mode-operational.env", render.mode_env("operational", "gvf", "bcentral.dk"))
        setup = render.mode_env("setup", "gvf", "bcentral.dk")
        self.assertEqual({"BOX_MODE": "setup", "BOX_NAME": "box", "BOX_PUBLIC_URL": "http://192.168.4.1"}, parse.parse_env(setup))

    def test_hosts_file_and_authorized_keys(self):
        self.assertEqual(ETC_HOSTS.replace("bcentral-box", "gvf"), render.hosts_file(ETC_HOSTS, "gvf"))
        self.assertTrue(render.hosts_file("127.0.0.1\tlocalhost\n", "gvf").endswith("127.0.1.1\tgvf\n"))
        self.check("authorized_keys", render.authorized_keys("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIGb9 thomas@laptop"))


# --- parsers ------------------------------------------------------------------------------------------


class Parsers(unittest.TestCase):
    def test_hostapd_status_and_stations(self):
        self.assertEqual({"ssid": "BCentral-GVF", "channel": 36, "band": "5 GHz", "state": "ENABLED"}, parse.hostapd_status(HOSTAPD_STATUS))
        self.assertEqual("2.4 GHz", parse.hostapd_status("freq=2437\n")["band"])
        stations = parse.hostapd_stations(HOSTAPD_ALL_STA, NOW)
        self.assertEqual([{"mac": "aa:bb:cc:dd:ee:01", "signal": -48, "since": parse.iso(NOW - 125)}, {"mac": "aa:bb:cc:dd:ee:02", "signal": -71, "since": parse.iso(NOW - 7)}], stations)
        clients = parse.ap_clients(stations, parse.dnsmasq_leases(LEASES))
        self.assertEqual("thomas-laptop", clients[0]["hostname"])
        self.assertEqual("192.168.4.24", clients[1]["ip"])
        self.assertIsNone(clients[1]["hostname"])
        self.assertEqual([], parse.hostapd_stations("", NOW))

    def test_phy_5ghz(self):
        self.assertTrue(parse.phy_has_5ghz(IW_PHY_5GHZ))
        self.assertFalse(parse.phy_has_5ghz(IW_PHY_2GHZ_ONLY))
        self.assertFalse(parse.phy_has_5ghz(IW_PHY_5GHZ_DISABLED))

    def test_uplink_readings(self):
        self.assertEqual({"ssid": "Hjemmenet", "signal": -58}, parse.iw_link(IW_LINK))
        self.assertEqual({}, parse.iw_link("Not connected.\n"))
        # The scan (P4-18): one entry per name, the stronger access point, strongest first, no hidden ones.
        self.assertEqual(
            [{"ssid": "Hjemmenet", "signal": -50, "band": "2.4 GHz"}, {"ssid": "Nabo", "signal": -80, "band": "2.4 GHz"}],
            parse.iw_scan(IW_SCAN),
        )
        self.assertEqual([], parse.iw_scan(""))
        self.assertEqual([{"ssid": "Kun5", "signal": None, "band": "5 GHz"}], parse.iw_scan("BSS 00:00:00:00:00:01(on wlan-up)\n\tfreq: 5180\n\tSSID: Kun5\n"))
        self.assertEqual({"interface": "wlan-up", "gateway": "10.0.0.1"}, parse.ip_default_route(IP_ROUTE))
        self.assertIsNone(parse.ip_default_route("[]"))
        self.assertEqual(["10.0.0.1", "1.1.1.1"], parse.nameservers("# written by box-uplink\nnameserver 10.0.0.1\nnameserver 1.1.1.1\n"))
        self.assertEqual({"interface": "wlan-up", "kind": "wifi", "up": True}, parse.uplink_line("wlan-up wifi up\n"))
        self.assertIsNone(parse.uplink_line(None))
        entries = parse.ip_addr(IP_ADDR)
        self.assertEqual(("wlan-up", "00:c0:ca:44:55:66", "up", "10.0.0.17"), tuple(entries[3][k] for k in ("name", "mac", "state", "ipv4")))
        self.assertIsNone(entries[1]["ipv4"])

    def test_interface_roles(self):
        roles = {n: parse.interface_role(n, "wlan-ap", "wlan-up") for n in ("lo", "veth1a2b", "wlan-ap", "wlan-up", "eth0", "bcentral0", "docker0", "usb0", "enx001122334455", "eth1", "wwan0", "wlan2", "tun0")}
        self.assertEqual({"lo": None, "veth1a2b": None, "wlan-ap": "ap", "wlan-up": "uplink", "eth0": "ethernet", "bcentral0": "container", "docker0": "container", "usb0": "tether", "enx001122334455": "tether", "eth1": "tether", "wwan0": "lte", "wlan2": "wifi", "tun0": "other"}, roles)
        self.assertEqual("uplink", parse.interface_role("eth0", "wlan-ap", "eth0"))

    def test_chrony_tracking(self):
        self.assertEqual({"source": "ntp", "stratum": 3, "offsetMs": -0.012, "gnssFix": None}, parse.chrony_tracking(CHRONY_NTP))
        self.assertEqual("rtc", parse.chrony_tracking(CHRONY_RTC)["source"])
        self.assertEqual("gnss", parse.chrony_tracking(CHRONY_GNSS)["source"])
        self.assertEqual({"source": "none", "stratum": None, "offsetMs": None, "gnssFix": None}, parse.chrony_tracking(CHRONY_NONE))
        self.assertIsNone(parse.chrony_tracking("506 Cannot talk to daemon\n"))

    def test_chrony_sources_gnss_line(self):
        # Positive when the companion is ahead of the box (P5-24): chrony's sign, turned.
        self.assertEqual(400.312, parse.chrony_sources_gnss(CHRONY_SOURCES))
        self.assertEqual(-1500.0, parse.chrony_sources_gnss("#,-,GNSS,0,6,377,41,1.500000000,1.5,0.05\n"), "a companion 1.5 s behind")
        zero = parse.chrony_sources_gnss("#,-,GNSS,0,6,377,41,0.000000000,0.0,0.05\n")
        self.assertEqual("0.0", repr(zero), "never -0.0")
        self.assertIsNone(parse.chrony_sources_gnss(CHRONY_SOURCES_NO_GNSS))
        self.assertIsNone(parse.chrony_sources_gnss(""))
        self.assertIsNone(parse.chrony_sources_gnss("#,-,GNSS,0,6,377,41,garbage,0,0\n"))

    def test_one_companion_ahead_of_the_box_is_positive_in_both_offsets(self):
        # P5-24 (open-questions 4.30): one fact, one sign. The companion is 0.4 s ahead of the
        # box. The hub says so as the companion's time minus its own (+400 ms), chrony — fed that
        # very sample — as -0.400 (CHRONY_REAL is its real answer); the status says positive twice.
        system = FakeSystem()
        box_with_everything(system)
        system.respond(agent.CHRONYC, CHRONY_REAL)
        system.files[agent.COMPANION_CLOCK_JSON] = COMPANION_CLOCK
        box = agent.Agent(system, log=lambda text: None)
        time = box.status(NOW)["time"]
        self.assertEqual((0.4, 400.0), (time["companionOffsetSeconds"], time["gnssOffsetMs"]))
        self.assertGreater(time["companionOffsetSeconds"], 0)
        self.assertGreater(time["gnssOffsetMs"], 0)
        # And one behind is negative twice.
        system.respond(agent.CHRONYC, CHRONY_REAL.replace("-0.400000006", "0.250000000"))
        system.files[agent.COMPANION_CLOCK_JSON] = COMPANION_CLOCK.replace('"offsetMs": 400.0', '"offsetMs": -250.0')
        time = box.status(NOW)["time"]
        self.assertEqual((-0.25, -250.0), (time["companionOffsetSeconds"], time["gnssOffsetMs"]))

    def test_chrony_sources_and_tracking_from_one_answer(self):
        # P5-18: the real answer of `chronyc -c -m sources tracking`, split by the commands' order.
        sources, tracking = parse.chrony_answer(CHRONY_REAL)
        self.assertEqual("#,?,GNSS,0,6,1,17,-0.400000006,-0.400000006,0.100000001\n", sources)
        self.assertTrue(tracking.startswith("7F7F0101,,10,"))
        self.assertEqual({"source": "rtc", "stratum": 10, "offsetMs": 0.0, "gnssFix": None}, parse.chrony_tracking(tracking))
        self.assertEqual(400.0, parse.chrony_sources_gnss(sources), "the companion is ahead: positive (P5-24)")
        # Two sources, then tracking; no source at all, tracking alone.
        sources, tracking = parse.chrony_answer(CHRONY_SOURCES + CHRONY_NTP)
        self.assertEqual((CHRONY_SOURCES, CHRONY_NTP.strip()), (sources, tracking))
        self.assertEqual(("", CHRONY_NTP.strip()), parse.chrony_answer(CHRONY_NTP))
        self.assertEqual(("", ""), parse.chrony_answer(""))
        # chronyc without -m answers the first command only (P5-04): the line that is left is a
        # source's, and tracking's parser refuses it — no time block, never a wrong one.
        sources, tracking = parse.chrony_answer(CHRONY_SOURCES)
        self.assertIsNone(parse.chrony_tracking(tracking))
        # No daemon: one line, no tracking.
        self.assertIsNone(parse.chrony_tracking(parse.chrony_answer(CHRONY_NO_DAEMON)[1]))
        self.assertIsNone(parse.chrony_sources_gnss(parse.chrony_answer(CHRONY_NO_DAEMON)[0]))

    def test_the_firewalls_live_set_is_read_as_json(self):
        # P5-18: nft's own answers; an empty set has no `elem` key.
        read = lambda text: parse.nft_set_elements(text, "inet", "bcentral", "uplink")  # noqa: E731
        self.assertEqual([], read(NFT_SET_EMPTY))
        self.assertEqual(["wlan-up"], read(NFT_SET_WIFI))
        self.assertEqual(["eth0", "wlan-up"], read(NFT_SET_TWO))
        self.assertEqual(("inet", "bcentral", "uplink"), agent.NFT_UPLINK_SET)
        self.assertEqual(["nft", "-j", "list", "set", "inet", "bcentral", "uplink"], agent.NFT_LIST_UPLINK_SET)
        # The fake system answers in the same shape.
        fake = FakeSystem()
        self.assertEqual(json.loads(NFT_SET_EMPTY), json.loads(fake.nft_answer()))
        fake.nft_set = ["wlan-up"]
        self.assertEqual(json.loads(NFT_SET_WIFI), json.loads(fake.nft_answer()))
        # Anything that is not this set, read whole, is not known — never an empty set.
        another = json.loads(NFT_SET_WIFI)
        another["nftables"][1]["set"]["table"] = "filter"
        with_timeout = json.loads(NFT_SET_WIFI)
        with_timeout["nftables"][1]["set"]["elem"] = [{"elem": {"val": "wlan-up", "timeout": 60}}]
        not_a_list = json.loads(NFT_SET_WIFI)
        not_a_list["nftables"][1]["set"]["elem"] = "wlan-up"
        for bad in ("", "garbage", "[]", "{}", '{"nftables": {}}', '{"nftables": [{"metainfo": {}}]}', NFT_NO_TABLE,
                    "table inet bcentral {\n\tset uplink {\n\t\ttype ifname\n\t}\n}\n",
                    json.dumps(another), json.dumps(with_timeout), json.dumps(not_a_list)):
            self.assertIsNone(read(bad), bad)

    def test_companion_clock_file(self):
        sample = parse.companion_clock(COMPANION_CLOCK)
        self.assertEqual({"epochSeconds": 1765000000, "sampledAt": "2025-12-06T05:46:40.100Z", "sampledAtUnix": NOW + 0.1, "offsetMs": 400.0, "gnssFix": None}, sample)
        self.assertIs(True, parse.companion_clock(json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": -1, "gnssFix": True}))["gnssFix"])
        self.assertIs(False, parse.companion_clock(json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": 0, "gnssFix": False}))["gnssFix"])
        # "Not known" is the contract's null (P5-02). The word the hub wrote before P5-17 is a
        # word like any other since P5-18: the file is refused, nothing is fed.
        not_known = parse.companion_clock(json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": 0, "gnssFix": None}))
        self.assertIsNotNone(not_known)
        self.assertIsNone(not_known["gnssFix"])
        self.assertIsNone(parse.companion_clock(COMPANION_CLOCK.replace('"gnssFix": null', '"gnssFix": "unknown"')))
        self.assertIn('"gnssFix": null', COMPANION_CLOCK)
        for bad in (None, "", "garbage", "[]", json.dumps({"epochSeconds": "1", "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": 0, "gnssFix": True}),
                    json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": 0, "gnssFix": "unknown"}),
                    json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": 0, "gnssFix": "null"}),
                    json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": 0}),
                    json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": 0, "gnssFix": 1}),
                    json.dumps({"epochSeconds": 1, "sampledAt": "yesterday", "offsetMs": 0, "gnssFix": True}),
                    json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": "0", "gnssFix": True}),
                    json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": 0, "gnssFix": "maybe"}),
                    json.dumps({"epochSeconds": True, "sampledAt": "2025-12-06T06:26:40Z", "offsetMs": 0, "gnssFix": True}),
                    json.dumps({"epochSeconds": 1, "sampledAt": "2025-12-06T06:26:40", "offsetMs": 0, "gnssFix": True})):
            self.assertIsNone(parse.companion_clock(bad), bad)
        self.assertEqual(NOW, parse.parse_iso("2025-12-06T05:46:40Z"))
        self.assertEqual(NOW, parse.parse_iso("2025-12-06T06:46:40+01:00"))
        self.assertIsNone(parse.parse_iso(None))

    def test_gnss_verdict_rules(self):
        ntp = parse.chrony_tracking(CHRONY_NTP)
        rtc = parse.chrony_tracking(CHRONY_RTC)
        none = parse.chrony_tracking(CHRONY_NONE)

        def sample(fix, offset_ms):
            return {"epochSeconds": 1, "sampledAt": "x", "sampledAtUnix": NOW, "offsetMs": offset_ms, "gnssFix": fix}

        # A fix is believed whatever the box's clock says; no fix never.
        self.assertEqual(True, parse.gnss_verdict(sample(True, 86400_000), none, 2.0)[0])
        self.assertEqual(False, parse.gnss_verdict(sample(False, 0.0), ntp, 2.0)[0])
        # Unknown: within 2 s of a clock chrony has a reference for (NTP, or the RTC-backed orphan).
        self.assertEqual((True, "fix unknown, within 2 s of the box's clock (source ntp)"), parse.gnss_verdict(sample(None, 1999.0), ntp, 2.0))
        self.assertEqual((True, "fix unknown, within 2 s of the box's clock (source rtc)"), parse.gnss_verdict(sample(None, -1999.0), rtc, 2.0))
        self.assertEqual((False, "fix unknown and the companion is +2.000 s from the box's clock (limit 2 s)"), parse.gnss_verdict(sample(None, 2000.0), ntp, 2.0))
        self.assertEqual((False, "fix unknown and the companion is -2.500 s from the box's clock (limit 2 s)"), parse.gnss_verdict(sample(None, -2500.0), ntp, 2.0))
        self.assertEqual((False, "fix unknown and the box's clock is not synchronised"), parse.gnss_verdict(sample(None, 0.0), none, 2.0))
        self.assertEqual((False, "fix unknown and the box's clock is not synchronised"), parse.gnss_verdict(sample(None, 0.0), None, 2.0))

    def test_sock_sample_is_chronys_40_byte_struct(self):
        import struct
        data = parse.sock_sample(NOW + 0.1, 0.4)
        self.assertEqual(parse.SOCK_SAMPLE_SIZE, len(data))
        seconds, micros, offset, pulse, leap, pad, magic = struct.unpack(parse.SOCK_SAMPLE_FORMAT, data)
        self.assertEqual((1765000000, 100000, 0.4, 0, 0, 0, 0x534F434B), (seconds, micros, offset, pulse, leap, pad, magic))
        self.assertEqual(data[-4:], b"KCOS", "the magic reads SOCK in memory, little-endian")
        # A fraction that rounds up to the next second carries over.
        seconds, micros = struct.unpack(parse.SOCK_SAMPLE_FORMAT, parse.sock_sample(NOW + 0.9999999, -1.5))[:2]
        self.assertEqual((1765000001, 0), (seconds, micros))

    def test_x509_summary(self):
        summary = parse.x509_summary(OPENSSL_X509, NOW)
        self.assertEqual("gvf.box.bcentral.dk", summary["name"])
        self.assertEqual(["gvf.box.bcentral.dk"], summary["names"])
        self.assertEqual("C = US, O = Let's Encrypt, CN = R11", summary["issuer"])
        self.assertEqual("2026-03-05T10:00:00Z", summary["notAfter"])
        self.assertEqual(89, summary["daysLeft"])
        expired = parse.x509_summary(OPENSSL_X509, NOW + 100 * 86400)
        self.assertEqual(-11, expired["daysLeft"])
        self.assertIsNone(parse.x509_summary("unable to load certificate\n", NOW))

    def test_system_readings(self):
        flags = parse.throttled("throttled=0x50005\n")
        self.assertEqual({"raw": "0x50005", "underVoltageNow": True, "frequencyCappedNow": False, "throttledNow": True, "underVoltageOccurred": True, "throttledOccurred": True}, flags)
        self.assertIsNone(parse.throttled("VCHI initialization failed\n"))
        self.assertEqual({"MemTotal": 8_388_608 * 1024, "MemAvailable": 7_000_000 * 1024}, parse.meminfo("MemTotal:        8388608 kB\nMemFree:          100 kB\nMemAvailable:    7000000 kB\n"))
        self.assertEqual({"smartHealthy": True, "nvmeTempC": 37.9}, parse.nvme_smart_log(NVME_SMART))
        # /proc/swaps (what `swapon --show` reads): the header alone is no swap; sizes are KiB.
        self.assertEqual(0, parse.swap_bytes(PROC_SWAPS_NONE))
        self.assertEqual(0, parse.swap_bytes(""))
        self.assertEqual((2097148 + 524284) * 1024, parse.swap_bytes(PROC_SWAPS_NONE + "/dev/zram0                              partition\t2097148\t\t0\t\t100\n/var/swap                               file\t\t524284\t\t12\t\t-2\n"))

    def test_max17043_registers(self):
        # VCELL: 12 bits in the upper nibbles, 1.25 mV per LSB: 0xC9A0 >> 4 = 3226 → 4.0325 V, kept
        # to the millivolt (the gauge's own resolution is 1.25 mV).
        self.assertEqual(4.032, parse.max17043_voltage(0xC9A0))
        self.assertEqual(4.04, parse.max17043_voltage(0xCA00))
        # SOC: high byte percent, low byte 1/256 %: 0x5B80 → 91 + 128/256.
        self.assertEqual(91.5, parse.max17043_percent(0x5B80))
        self.assertEqual(100.0, parse.max17043_percent(0x6E00))

    def test_power_source_is_the_discharge_rule(self):
        samples = [{"at": NOW - 120 + 10 * i, "voltage": 4.0, "percent": 90 - i * 0.05, "soc": 0x5A00 - i * 13} for i in range(13)]
        self.assertEqual("battery", parse.power_source(samples, NOW))
        rising = [dict(s, soc=0x5000 + i * 13) for i, s in enumerate(samples)]
        self.assertEqual("mains", parse.power_source(rising, NOW))
        steady = [dict(s, soc=0x6400) for s in samples]
        self.assertEqual("mains", parse.power_source(steady, NOW))
        self.assertEqual("mains", parse.power_source(samples[-3:], NOW), "less than a minute of samples")
        self.assertEqual("mains", parse.power_source([], NOW))

    def test_the_power_loss_pin(self):
        # P5-13. gpiodetect of libgpiod 2 on a Pi 5 (the RP1's chip was gpiochip4 on older kernels).
        detected = "gpiochip0 [pinctrl-rp1] (54 lines)\ngpiochip10 [gpio-brcmstb@107d508500] (32 lines)\ngpiochip11 [gpio-brcmstb@107d517c00] (17 lines)\n"
        self.assertEqual("gpiochip0", parse.gpiochip_by_label(detected, "pinctrl-rp1"))
        self.assertEqual("gpiochip4", parse.gpiochip_by_label("gpiochip0 [gpio-brcmstb@107d508500] (32 lines)\ngpiochip4 [pinctrl-rp1] (54 lines)\n", "pinctrl-rp1"))
        self.assertIsNone(parse.gpiochip_by_label(detected, "pinctrl-bcm2711"))
        self.assertIsNone(parse.gpiochip_by_label("", "pinctrl-rp1"))
        self.assertIsNone(parse.gpiochip_by_label("gpiochip0 [x pinctrl-rp1] (54 lines)\n", "pinctrl-rp1"), "the whole label")
        self.assertEqual((1, 0), (parse.gpio_value("1\n"), parse.gpio_value("0\n")))
        for other in ("", "\n", "active\n", '"6"=active\n', "1 0\n", "2\n"):
            self.assertIsNone(parse.gpio_value(other), other)
        # The X1202 holds the pin high while its input has power (docs/box-hardware.md).
        self.assertEqual(("mains", "battery"), (parse.power_source_from_pin(1), parse.power_source_from_pin(0)))

    def test_minutes_left_from_an_hour_of_discharge(self):
        # 6 % in an hour from 60 %: ten hours left.
        samples = [{"at": NOW - 3600, "voltage": 3.9, "percent": 60.0, "soc": 0x3C00}, {"at": NOW, "voltage": 3.8, "percent": 54.0, "soc": 0x3600}]
        self.assertEqual(540, parse.minutes_left(samples))
        self.assertIsNone(parse.minutes_left(samples[1:]))
        self.assertIsNone(parse.minutes_left([dict(samples[0], percent=50.0), samples[1]]))

    def test_power_log_round_trip(self):
        samples = [{"at": NOW - 10, "voltage": 4.033, "percent": 91.5, "soc": 0x5B80}, {"at": NOW, "voltage": 4.03, "percent": 91.4, "soc": 0x5B66}]
        text = parse.power_log_lines(samples)
        self.assertEqual("1764999990 4.033 91.50 23424\n1765000000 4.030 91.40 23398\n", text)
        self.assertEqual(samples, parse.power_log_parse(text, NOW - 3600))
        self.assertEqual(samples[1:], parse.power_log_parse(text + "garbage line\n", NOW - 5))

    def test_env_update(self):
        text = render.env_update("# c\nA=1\nB=2\n", {"B": "3", "C": "4", "A": None})
        self.assertEqual("# c\nB=3\nC=4\n", text)


# --- apply against a fake system -------------------------------------------------------------------------


class Apply(unittest.TestCase):
    def setUp(self):
        self.system = FakeSystem()
        box_with_setup_files(self.system)
        self.logs = []
        self.agent = agent.Agent(self.system, log=self.logs.append)

    def results(self, result):
        return {i["item"]: i["result"] for i in result["items"]}

    def test_the_example_is_applied_item_by_item(self):
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertEqual(
            {"association": "applied", "wifi": "applied", "uplink": "applied", "passwords": "unchanged", "certificate": "applied", "timezone": "applied", "ssh": "unchanged", "mode": "unchanged"},
            self.results(result),
        )
        self.assertTrue(all(i["reason"] is None for i in result["items"]))
        self.assertFalse(result["needsReboot"])
        self.assertEqual(parse.iso(NOW), result["at"])
        files = self.system.files
        self.assertEqual(render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_5GHZ), files[agent.HOSTAPD_CONF])
        self.assertEqual(0o600, self.system.modes[agent.HOSTAPD_CONF])
        self.assertEqual(render.nm_wifi("Hjemmenet", "sommerhus2026", "wlan-up"), files[f"{agent.NM_DIR}/box-uplink-wifi.nmconnection"])
        self.assertEqual(0o600, self.system.modes[f"{agent.NM_DIR}/box-uplink-wifi.nmconnection"])
        self.assertEqual(render.uplink_nft("wlan-up"), files[agent.UPLINK_NFT])
        self.assertEqual(render.hosts_name("gvf", "bcentral.dk"), files[agent.HOSTS_D_NAME])
        self.assertIn("DESEC_TOKEN=test-desec-token-not-real-0001\n", files[agent.BOX_ENV])
        self.assertEqual(0o600, self.system.modes[agent.BOX_ENV])
        self.assertEqual("127.0.1.1\tgvf\n", files[agent.ETC_HOSTS].splitlines(keepends=True)[-1])
        self.assertEqual(EXAMPLE, json.loads(files[agent.APPLIED_JSON]))
        self.assertEqual(0o600, self.system.modes[agent.APPLIED_JSON])
        # Still setup: no certificate, so mode.env is untouched and the hub is not restarted.
        self.assertEqual(MODE_ENV_SETUP, files[agent.MODE_ENV])
        commands = self.system.commands
        self.assertIn(["hostnamectl", "set-hostname", "gvf"], commands)
        self.assertIn(["systemctl", "restart", "box-hostapd.service"], commands)
        self.assertIn(["nmcli", "connection", "reload"], commands)
        self.assertIn(["nmcli", "connection", "modify", "box-eth0", "connection.autoconnect", "no"], commands)
        self.assertIn(["nmcli", "connection", "down", "box-eth0"], commands)
        self.assertIn(["nmcli", "--wait", "20", "connection", "up", "box-uplink-wifi"], commands)
        self.assertIn(["nft", "-f", agent.UPLINK_NFT], commands)
        self.assertIn(["timedatectl", "set-timezone", "Europe/Copenhagen"], commands)
        self.assertNotIn(["systemctl", "restart", "box-hub.service"], commands)
        # Every command is an argument list; none of them is a shell.
        for argv in commands:
            self.assertIsInstance(argv, list)
            self.assertNotIn(argv[0], ("sh", "bash", "/bin/sh"))

    def test_the_second_apply_changes_nothing(self):
        self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.system.respond(["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"], "no\n")
        self.system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "box-uplink-wifi\n")
        self.system.respond(["timedatectl", "show", "-p", "Timezone", "--value"], "Europe/Copenhagen\n")
        self.system.commands.clear()
        self.system.writes.clear()
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "boot")
        self.assertTrue(all(i["result"] == "unchanged" for i in result["items"]), result)
        mutating = [c for c in self.system.commands if c[0] in ("hostnamectl", "nft", "nmcli") and c[1] not in ("-g", "-j") or c[:2] == ["systemctl", "restart"] or c[:2] == ["timedatectl", "set-timezone"]]
        self.assertEqual([], mutating)
        self.assertEqual([], self.system.writes)

    def test_an_uplink_the_network_refuses_is_a_failed_item_with_the_reason(self):
        self.system.respond(["nmcli", "--wait", "20", "connection", "up", "box-uplink-wifi"], "", code=4, err="Error: Connection activation failed: Secrets were required, but not provided\n")
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        uplink = next(i for i in result["items"] if i["item"] == "uplink")
        self.assertEqual("failed", uplink["result"])
        self.assertIn("box-uplink-wifi: Error: Connection activation failed", uplink["reason"])
        # The other items were still applied, and the profile is in place for the next attempt.
        self.assertEqual("applied", self.results(result)["wifi"])
        self.assertIn(f"{agent.NM_DIR}/box-uplink-wifi.nmconnection", self.system.files)

    def test_the_2_4_ghz_adapter_gets_the_2_4_ghz_configuration(self):
        self.system.respond(["iw", "phy", "phy1", "info"], IW_PHY_2GHZ_ONLY)
        self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertEqual(render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_2GHZ), self.system.files[agent.HOSTAPD_CONF])

    def test_both_radios_get_their_file_and_the_adapter_is_the_default(self):
        # P5-32: no choice written (an adapter, or none yet) is the adapter's file; the built-in
        # radio's file is rendered beside it, its band asked of wlan-builtin (5 GHz when not there).
        self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        files = self.system.files
        self.assertEqual(render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_5GHZ), files[agent.HOSTAPD_CONF])
        self.assertEqual(render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_5GHZ, render.RADIO_BUILTIN), files[agent.HOSTAPD_BUILTIN_CONF])
        self.assertEqual(0o600, self.system.modes[agent.HOSTAPD_BUILTIN_CONF])
        # A built-in radio that is not the AP is asked for its band under its own name.
        self.system.files["/sys/class/net/wlan-builtin/phy80211/name"] = "phy0\n"
        self.system.respond(["iw", "phy", "phy0", "info"], IW_PHY_2GHZ_ONLY)
        self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertEqual(render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_2GHZ, render.RADIO_BUILTIN), files[agent.HOSTAPD_BUILTIN_CONF])
        self.assertEqual(render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_5GHZ), files[agent.HOSTAPD_CONF])

    def test_on_the_built_in_radio_its_file_restarts_hostapd(self):
        # box-ap-radio chose the built-in radio and renamed it wlan-ap: its band is wlan-ap's, and
        # a change of the adapter's file alone restarts nothing.
        self.system.files[agent.AP_RADIO_FILE] = "built-in\n"
        self.system.respond(["iw", "phy", "phy1", "info"], IW_PHY_2GHZ_ONLY)
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertEqual("applied", self.results(result)["wifi"])
        self.assertEqual(render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_2GHZ, render.RADIO_BUILTIN), self.system.files[agent.HOSTAPD_BUILTIN_CONF])
        self.assertEqual(render.hostapd_conf("BCentral-GVF", "korrekt-hest-batteri-7", render.BAND_5GHZ), self.system.files[agent.HOSTAPD_CONF])
        self.assertIn(["systemctl", "restart", "box-hostapd.service"], self.system.commands)
        self.system.commands.clear()
        del self.system.files[agent.HOSTAPD_CONF]
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertEqual("applied", self.results(result)["wifi"])
        self.assertIn(agent.HOSTAPD_CONF, self.system.files)
        self.assertNotIn(["systemctl", "restart", "box-hostapd.service"], self.system.commands)
        # Any other word than built-in is the adapter.
        for word in ("adapter\n", "none\n", "", "built-in-ish\n"):
            self.system.files[agent.AP_RADIO_FILE] = word
            self.assertEqual(render.RADIO_ADAPTER, self.agent.ap_radio())

    def test_a_wifi_uplink_without_an_adapter_in_the_uplink_port_is_refused(self):
        # P5-32: the built-in radio is never the uplink; without wlan-up the kind wifi is refused
        # with the reason, nothing of the uplink is touched, the other items are applied.
        del self.system.files["/sys/class/net/wlan-up/phy80211/name"]
        self.system.files["/sys/class/net/wlan-builtin/phy80211/name"] = "phy0\n"
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        uplink = next(i for i in result["items"] if i["item"] == "uplink")
        self.assertEqual("failed", uplink["result"])
        self.assertEqual(agent.WIFI_UPLINK_REFUSED + "; the uplink was left as it was", uplink["reason"])
        self.assertIn("no wifi adapter in the UPLINK port", uplink["reason"])
        self.assertEqual("applied", self.results(result)["wifi"])
        self.assertNotIn(f"{agent.NM_DIR}/box-uplink-wifi.nmconnection", self.system.files)
        self.assertNotIn(agent.UPLINK_NFT, self.system.files)
        self.assertFalse([c for c in self.system.commands if c[0] in ("nmcli", "nft") and c[1] not in ("-g", "-j")])
        self.assertFalse([c for c in self.system.commands if "wlan-builtin" in c])
        # The other kinds do not need the adapter.
        ethernet = json.loads(json.dumps(EXAMPLE))
        ethernet["uplink"] = {"kind": "ethernet"}
        self.assertEqual("applied", self.results(self.agent.apply(ethernet, "portal"))["uplink"])
        # An adapter in the UPLINK port: the next look brings the wifi uplink up.
        self.system.files["/sys/class/net/wlan-up/phy80211/name"] = "phy2\n"
        self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertEqual(render.nm_wifi("Hjemmenet", "sommerhus2026", "wlan-up"), self.system.files[f"{agent.NM_DIR}/box-uplink-wifi.nmconnection"])

    def test_the_built_in_radio_is_never_the_wifi_uplink(self):
        # Whatever wifi devices there are, the uplink's is the UPLINK port's name.
        for present in ({"wlan-builtin"}, {"wlan-builtin", "wlan-up"}, {"wlan0"}, set()):
            system = FakeSystem()
            for name in present:
                system.files[f"/sys/class/net/{name}/phy80211/name"] = "phy9\n"
            box = agent.Agent(system, log=lambda line: None)
            self.assertEqual("wlan-up", box.wifi_uplink_interface())
            self.assertEqual("wlan-up" in present, box.wifi_adapter_present())
            self.assertIsNone(box.wifi_scan(NOW) if "wlan-up" not in present else None)
            self.assertFalse([c for c in system.commands if "wlan-builtin" in c])

    def test_hostapd_not_starting_is_a_failed_wifi_item(self):
        self.system.respond(["systemctl", "is-active", "--quiet", "box-hostapd.service"], "", code=3)
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        wifi = next(i for i in result["items"] if i["item"] == "wifi")
        self.assertEqual("failed", wifi["result"])
        self.assertIn("hostapd did not start", wifi["reason"])

    def test_other_uplink_kinds(self):
        for kind, extra, profile, device in (
            ("ethernet", {}, "box-eth0", "eth0"),
            ("tether", {}, "box-uplink-tether", "usb0"),
            ("lte", {"lte": {"apn": "internet"}}, "box-uplink-lte", "wwan0"),
            ("none", {}, None, None),
        ):
            with self.subTest(kind):
                system = FakeSystem()
                box_with_setup_files(system)
                system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "box-uplink-wifi\n")
                system.respond(["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"], "no\n")
                if profile:
                    system.respond(["nmcli", "-g", "GENERAL.DEVICES", "connection", "show", profile], device + "\n")
                system.files[f"{agent.NM_DIR}/box-uplink-wifi.nmconnection"] = "old"
                doc = {**EXAMPLE, "uplink": {"kind": kind, **extra}}
                result = agent.Agent(system, log=lambda text: None).apply(doc, "portal")
                self.assertEqual("applied", self.results(result)["uplink"], kind)
                self.assertNotIn(f"{agent.NM_DIR}/box-uplink-wifi.nmconnection", system.files)
                self.assertIn(["nmcli", "connection", "down", "box-uplink-wifi"], system.commands)
                self.assertEqual(render.uplink_nft(device), system.files[agent.UPLINK_NFT])
                if kind == "ethernet":
                    self.assertIn(["nmcli", "connection", "modify", "box-eth0", "connection.autoconnect", "yes"], system.commands)
                if profile and kind != "ethernet":
                    self.assertIn(f"{agent.NM_DIR}/{profile}.nmconnection", system.files)
                    self.assertIn(["nmcli", "--wait", "20", "connection", "up", profile], system.commands)
                if kind == "none":
                    self.assertNotIn("up", [c[3] for c in system.commands if c[0] == "nmcli" and len(c) > 3])

    def test_ssh_enable_and_disable(self):
        key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIGb9 thomas@laptop"
        doc = {**EXAMPLE, "ssh": {"enabled": True, "authorizedKey": key}}
        result = self.agent.apply(doc, "portal")
        self.assertEqual("applied", self.results(result)["ssh"])
        self.assertEqual(render.authorized_keys(key), self.system.files[agent.AUTHORIZED_KEYS])
        self.assertIn([agent.LIB + "/box-ssh", "enable", "--eth0"], self.system.commands)
        # With the Ethernet port as the uplink, SSH never opens on it.
        self.system.commands.clear()
        self.agent.apply({**doc, "uplink": {"kind": "ethernet"}}, "portal")
        self.assertIn([agent.LIB + "/box-ssh", "enable"], self.system.commands)
        self.system.respond(["systemctl", "is-active", "--quiet", "ssh.service"], "", code=0)
        self.system.commands.clear()
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertEqual("applied", self.results(result)["ssh"])
        self.assertIn([agent.LIB + "/box-ssh", "disable"], self.system.commands)
        self.assertNotIn(agent.AUTHORIZED_KEYS, self.system.files)

    def test_the_certificate_for_the_box_name_switches_to_operational(self):
        self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.system.files[agent.CERT_FULLCHAIN] = "-----BEGIN CERTIFICATE-----\n"
        self.system.files[agent.CERT_PRIVKEY] = "-----BEGIN EC PRIVATE KEY-----\nnot-real\n-----END EC PRIVATE KEY-----\n"
        self.system.respond(["openssl", "x509", "-in", agent.CERT_FULLCHAIN], OPENSSL_X509)
        self.system.commands.clear()
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "certificate")
        self.assertEqual("applied", self.results(result)["mode"])
        self.assertEqual({"BOX_MODE": "operational", "BOX_NAME": "gvf", "BOX_PUBLIC_URL": "https://gvf.box.bcentral.dk"}, parse.parse_env(self.system.files[agent.MODE_ENV]))
        self.assertIn(["systemctl", "reload", "caddy.service"], self.system.commands)
        self.assertIn(["systemctl", "restart", "box-hub.service"], self.system.commands)
        # A certificate for another name does not: back to setup.
        self.system.respond(["openssl", "x509", "-in", agent.CERT_FULLCHAIN], OPENSSL_X509.replace("gvf.box", "other.box"))
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "certificate")
        self.assertEqual("applied", self.results(result)["mode"])
        self.assertEqual("setup", parse.parse_env(self.system.files[agent.MODE_ENV])["BOX_MODE"])

    def test_the_cloudflare_and_manual_providers(self):
        doc = {**EXAMPLE, "certificate": {"provider": "cloudflare", "token": "test-cloudflare-token-not-real-0001"}}
        self.agent.apply(doc, "portal")
        self.assertIn("CLOUDFLARE_DNS_API_TOKEN=test-cloudflare-token-not-real-0001\n", self.system.files[agent.BOX_ENV])
        self.agent.apply({**EXAMPLE, "certificate": {"provider": "manual"}}, "portal")
        self.assertNotIn("TOKEN", self.system.files[agent.BOX_ENV])
        self.assertIn("BOX_CERT_PROVIDER=manual\n", self.system.files[agent.BOX_ENV])
        self.assertIn("BOX_SETUP_PASSPHRASE=bcentral-setup\n", self.system.files[agent.BOX_ENV])

    def test_the_certificate_email_reaches_box_cert_as_box_acme_email(self):
        # P5-02's certificate.email: box-cert reads BOX_ACME_EMAIL from /data/box.env.
        doc = {**EXAMPLE, "certificate": {**EXAMPLE["certificate"], "email": "vagt@gvf.example"}}
        result = self.agent.apply(doc, "portal")
        self.assertEqual("applied", self.results(result)["certificate"])
        self.assertIn("BOX_ACME_EMAIL=vagt@gvf.example\n", self.system.files[agent.BOX_ENV])
        self.assertEqual(0o600, self.system.modes[agent.BOX_ENV])
        self.assertEqual("unchanged", self.results(self.agent.apply(doc, "portal"))["certificate"])
        # Taken out of the configuration again, it leaves the file (box-cert falls back to box@<domain>).
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertEqual("applied", self.results(result)["certificate"])
        self.assertNotIn("BOX_ACME_EMAIL", self.system.files[agent.BOX_ENV])
        with open(os.path.join(REPO, "box", "bin", "box-cert"), encoding="utf-8") as f:
            self.assertIn('email=$(env_get "$BOX_ENV" BOX_ACME_EMAIL)', f.read())

    def test_boot_sets_the_hostname_from_data(self):
        # The root is an overlay: /etc/hostname is the image's again at every boot, and the name
        # comes back from /data/box/applied.json when the agent starts (P4-09; verified in P5-05).
        self.system.files[agent.APPLIED_JSON] = json.dumps(EXAMPLE)
        self.assertEqual("bcentral-box", self.system.hostname())
        self.agent.start()
        self.assertEqual("gvf", self.system.hostname())
        self.assertIn(["hostnamectl", "set-hostname", "gvf"], self.system.commands)
        self.assertEqual("127.0.1.1\tgvf\n", self.system.files[agent.ETC_HOSTS].splitlines(keepends=True)[-1])

    def test_the_certificate_item_starts_box_cert_only_with_the_uplink_up(self):
        start = ["systemctl", "start", "--no-block", "box-cert.service"]
        # No uplink yet (the wizard applies before the uplink is up): nothing is started.
        self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertNotIn(start, self.system.commands)
        # With the uplink up the apply starts the issuance (and later the renewal check: "renew now").
        self.system.files[agent.UPLINK_FILE] = "wlan-up wifi up\n"
        self.system.commands.clear()
        result = self.agent.apply(json.loads(json.dumps(EXAMPLE)), "portal")
        self.assertEqual("unchanged", self.results(result)["certificate"], "box.env already holds the token")
        self.assertEqual(1, self.system.commands.count(start))
        # lego is never run by the agent itself: the apply must answer within the hub's 30 s.
        self.assertNotIn("lego", [c[0] for c in self.system.commands])


# --- status against a fake system --------------------------------------------------------------------


def box_with_everything(system: FakeSystem) -> None:
    """Every source of status.json present, so every block is written."""
    box_with_setup_files(system)
    # box.env as the agent left it after the wizard's apply (the provider line, P4-11).
    system.files[agent.BOX_ENV] = render.cert_env(BOX_ENV_SETUP, "desec", "test-desec-token-not-real-0001")
    system.files[agent.MODE_ENV] = render.mode_env("operational", "gvf", "bcentral.dk")
    system.files[agent.PRESENCE_FILE] = f"{int(NOW) - 100}\n"
    system.files[agent.UPLINK_FILE] = "wlan-up wifi up\n"
    system.mtimes[agent.UPLINK_FILE] = NOW - 3000
    system.files[agent.RESOLV_FILE] = "# written by box-uplink from wlan-up\nnameserver 10.0.0.1\n"
    system.files[agent.LEASES_FILE] = LEASES
    system.files[agent.UPTIME_FILE] = "86400.55 170000.00\n"
    system.files[agent.MEMINFO_FILE] = "MemTotal:        8388608 kB\nMemAvailable:    7000000 kB\n"
    system.files[agent.CMDLINE_FILE] = "console=serial0,115200 root=PARTUUID=x-02 overlayroot=tmpfs:recurse=0 cfg80211.ieee80211_regdom=DK\n"
    system.files[agent.SWAPS_FILE] = PROC_SWAPS_NONE
    system.files[agent.AGENT_ENV] = AGENT_ENV_DEFAULT
    system.files[agent.SOC_TEMP_FILE] = "48123\n"
    system.files[agent.MESHCORE_DEVICE] = ""
    system.files[agent.WATCHDOG_DEVICE] = ""
    system.files["/sys/class/hwmon/hwmon2/name"] = "nvme\n"
    system.files["/sys/class/hwmon/hwmon2/temp1_input"] = "37850\n"
    system.files[agent.BACKUPS_DIR + "/bcentral-20251205-020000.sqlite"] = "x" * 4096
    system.mtimes[agent.BACKUPS_DIR + "/bcentral-20251205-020000.sqlite"] = NOW - 16000
    system.files[agent.CERT_FULLCHAIN] = "-----BEGIN CERTIFICATE-----\n"
    system.files[agent.CERT_PRIVKEY] = "-----BEGIN EC PRIVATE KEY-----\nnot-real\n-----END EC PRIVATE KEY-----\n"
    system.files[agent.CERT_RENEWAL] = json.dumps({"at": "2025-12-05T03:00:00Z", "result": "ok"})
    system.respond(["openssl", "x509", "-in", agent.CERT_FULLCHAIN], OPENSSL_X509)
    system.respond(["ip", "-j", "addr", "show"], IP_ADDR)
    system.respond(["ip", "-j", "-4", "addr", "show", "dev", "wlan-up"], IP_ADDR_UPLINK)
    system.respond(["ip", "-j", "-4", "route", "show", "default"], IP_ROUTE)
    system.respond(["iw", "dev", "wlan-up", "link"], IW_LINK)
    system.respond(["hostapd_cli", "-i", "wlan-ap", "status"], HOSTAPD_STATUS)
    system.respond(["hostapd_cli", "-i", "wlan-ap", "all_sta"], HOSTAPD_ALL_STA)
    # One call of chronyc: the sources' lines, then tracking's.
    system.respond(agent.CHRONYC, CHRONY_SOURCES + CHRONY_NTP)
    system.files[agent.COMPANION_CLOCK_JSON] = COMPANION_CLOCK
    system.respond(["nvme", "smart-log", "-o", "json", "/dev/nvme0"], NVME_SMART)
    system.respond(["vcgencmd", "get_throttled"], "throttled=0x0\n")
    system.i2c = [0x0012, 0xC9A0, 0x5B80]
    system.statvfs_result = types.SimpleNamespace(f_blocks=60_000_000, f_bfree=50_000_000, f_bavail=49_000_000, f_frsize=4096)
    system.load = (0.42, 0.31, 0.25)
    system.hostname_value = "gvf"


class Status(unittest.TestCase):
    def test_the_ap_says_which_radio_and_the_uplink_whether_an_adapter_is_there(self):
        # P5-32: box-ap-radio chose the built-in radio; no adapter in the UPLINK port.
        system = FakeSystem()
        box_with_everything(system)
        system.files[agent.AP_RADIO_FILE] = "built-in\n"
        del system.files["/sys/class/net/wlan-up/phy80211/name"]
        box = agent.Agent(system, log=lambda text: None)
        box.applied = json.loads(json.dumps(EXAMPLE))
        doc = box.status(NOW)
        self.assertEqual(("built-in", 8), (doc["ap"]["radio"], doc["ap"]["maxClients"]))
        self.assertFalse(doc["uplink"]["wifiAdapter"])
        # No AP answering: no ap block, so no radio either.
        system.respond(["hostapd_cli", "-i", "wlan-ap", "status"], "", code=255, err="Failed to connect to hostapd")
        self.assertNotIn("ap", box.status(NOW))

    def test_every_block_with_its_time_matches_the_golden_status(self):
        system = FakeSystem()
        box_with_everything(system)
        box = agent.Agent(system, log=lambda text: None)
        box.applied = json.loads(json.dumps(EXAMPLE))
        box.last_apply = {"at": parse.iso(NOW - 600), "items": [{"item": i, "result": "unchanged", "reason": None} for i in config.ITEMS], "needsReboot": False}
        # The companion's reading was fed to chrony half a minute ago (P4-15).
        box.feed_gnss(NOW - 30)
        self.assertEqual(1, len(system.datagrams))
        # Half an hour ago the reconcile found the uplink profile down and brought it up (P5-05).
        system.respond(["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"], "no\n")
        system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "")
        system.files[f"{agent.NM_DIR}/box-uplink-wifi.nmconnection"] = render.nm_wifi("Hjemmenet", "sommerhus2026", "wlan-up")
        system.files[agent.UPLINK_NFT] = render.uplink_nft("wlan-up")
        system.nft_set = ["wlan-up"]
        box.reconcile(NOW - 1800)
        # An update is being downloaded (P5-11); the list was fetched twenty minutes ago.
        paths = update.Paths()
        system.files[paths.progress] = json.dumps({"state": "downloading", "tag": "v0.6.0", "progress": {"doneBytes": 104857600, "totalBytes": 734003200}, "message": None, "at": parse.iso(NOW - 4)})
        system.files[paths.releases] = json.dumps({"repository": update.DEFAULT_REPOSITORY, "etag": None, "checkedAt": parse.iso(NOW - 1200), "checkError": None, "releases": [], "manifests": {}})
        # The backup stick is in its port; the last look, ten minutes ago, found nothing to copy (P5-12).
        stick = backup.Paths()
        copy = {"id": "20251206T034640Z-activity", "at": parse.iso(NOW - 7200), "reason": "activity", "boxName": "gvf", "sizeBytes": 481280,
                "entries": 412, "incidents": 3, "register": 27, "hubVersion": "1.4.0", "schemaVersion": 5}
        system.files[stick.known] = json.dumps({"uuid": "4A1B-9C3D", "label": "BACKUP", "boxName": "gvf", "adoptedAt": parse.iso(NOW - 864000)})
        system.files[stick.state] = json.dumps({
            "stickUuid": "4A1B-9C3D", "freeBytes": 31000000000, "copies": [copy], "newestGoodAt": copy["at"], "newestMarker": "a" * 64, "lastCheckAt": parse.iso(NOW - 600),
            "last": {"at": parse.iso(NOW - 600), "result": "nothing", "reason": None, "copy": None, "sizeBytes": None, "message": "nothing: the journal is as the newest copy has it"}})
        system.respond(backup.LSBLK, json.dumps({"blockdevices": [
            {"name": "nvme0n1", "path": "/dev/nvme0n1", "type": "disk", "tran": "nvme", "fstype": None, "label": None, "uuid": None, "size": 256060514304},
            {"name": "sda", "path": "/dev/sda", "type": "disk", "tran": "usb", "fstype": None, "label": None, "uuid": None, "size": 31914983424, "children": [
                {"name": "sda1", "path": "/dev/sda1", "type": "part", "tran": None, "fstype": "vfat", "label": "BACKUP", "uuid": "4A1B-9C3D", "size": 31913934848}]}]}))
        # The e-paper panel drew the operational screen forty minutes ago (P5-13).
        system.files[agent.DISPLAY_STATE] = json.dumps({"model": "waveshare-5in", "screen": "operational", "lastDrawnAt": parse.iso(NOW - 2400), "qr": "shown", "error": None})
        doc = box.status(NOW)
        text = json.dumps(doc, ensure_ascii=False, indent=2) + "\n"
        self.assertEqual(json.loads(golden("status-full.json", text)), doc)
        self.assertEqual({"model": "waveshare-5in", "screen": "operational", "lastDrawnAt": parse.iso(NOW - 2400), "qr": "shown", "error": None, "at": parse.iso(NOW)}, doc["display"])
        self.assertNotIn("mount", [c[0] for c in system.commands], "the status never mounts the box's own stick")
        self.assertEqual("operational", doc["mode"])
        self.assertEqual({"open": True, "until": parse.iso(NOW - 100 + 600)}, doc["presence"])
        for name in ("interfaces", "ap", "uplink", "power", "time", "disk", "system", "radio", "cert", "update", "backup", "display", "lastApply"):
            self.assertIn(name, doc, name)
        for name in ("ap", "uplink", "power", "time", "disk", "system", "radio", "cert"):
            self.assertEqual(parse.iso(NOW), doc[name]["at"], name)
        self.assertEqual({"wlan-ap": "ap", "wlan-up": "uplink", "eth0": "ethernet", "bcentral0": "container"}, {i["name"]: i["role"] for i in doc["interfaces"]})
        # The driver per interface (P4-19): the name at the end of the sysfs link, null without a device.
        self.assertEqual({"wlan-ap": "rtw88_8821au", "wlan-up": "mt76x0u", "eth0": "macb", "bcentral0": None}, {i["name"]: i["driver"] for i in doc["interfaces"]})
        self.assertEqual("BCentral-GVF", doc["ap"]["ssid"])
        self.assertEqual(2, len(doc["ap"]["clients"]))
        # An adapter in the AP port (P5-32): its radio and its client limit.
        self.assertEqual(("adapter", 32), (doc["ap"]["radio"], doc["ap"]["maxClients"]))
        self.assertEqual({"kind": "wifi", "up": True, "interface": "wlan-up", "ip": "10.0.0.17", "ssid": "Hjemmenet", "signal": -58, "gateway": "10.0.0.1", "dns": ["10.0.0.1"], "since": parse.iso(NOW - 3000),
                          "reconcileCount": 1, "reconciledAt": parse.iso(NOW - 1800), "reconcileReason": "box-uplink-wifi: was not active, brought up",
                          "wifiAdapter": True, "at": parse.iso(NOW)}, doc["uplink"])
        self.assertEqual("presence", doc["led"], "the button was pressed 100 s ago")
        self.assertEqual(0, doc["system"]["swapBytes"])
        self.assertEqual({"source": "mains", "percent": 92, "voltage": 4.032, "minutesLeft": None, "powerOffPercent": 10, "history": [{"at": parse.iso(NOW), "percent": 92}], "at": parse.iso(NOW)}, doc["power"])
        self.assertNotIn("scan", doc["uplink"], "no scan in operational mode: it would interrupt the uplink")
        self.assertEqual({"source": "ntp", "stratum": 3, "offsetMs": -0.012, "gnssFix": None, "companionOffsetSeconds": 0.4, "gnssFedAt": parse.iso(NOW - 30), "gnssOffsetMs": 400.312, "at": parse.iso(NOW)}, doc["time"])
        self.assertEqual({"dataUsedBytes": 40_960_000_000, "dataFreeBytes": 200_704_000_000, "nvmeTempC": 37.9, "smartHealthy": True, "lastBackupAt": parse.iso(NOW - 16000), "lastBackupBytes": 4096, "at": parse.iso(NOW)}, doc["disk"])
        self.assertEqual("0.5.0", doc["system"]["imageVersion"])
        self.assertEqual("0.5.0", doc["system"]["hubVersion"])
        self.assertEqual(86400, doc["system"]["uptimeSeconds"])
        self.assertTrue(doc["system"]["overlayRoot"])
        self.assertTrue(doc["radio"]["devicePresent"])
        self.assertEqual({"state": "downloading", "tag": "v0.6.0", "progress": {"doneBytes": 104857600, "totalBytes": 734003200}, "message": None,
                          "reasonCode": None, "checkedAt": parse.iso(NOW - 1200), "at": parse.iso(NOW)}, doc["update"])
        self.assertEqual(89, doc["cert"]["daysLeft"])
        self.assertEqual("ok", doc["cert"]["lastRenewalResult"])
        self.assertEqual("desec", doc["cert"]["provider"])
        self.assertIsNone(doc["cert"]["pendingChallenge"])

    def test_the_manual_providers_pending_record_is_in_the_cert_block(self):
        system = FakeSystem()
        box_with_setup_files(system)
        system.files[agent.BOX_ENV] = BOX_ENV_SETUP + "BOX_CERT_PROVIDER=manual\n"
        system.files[agent.CERT_PENDING] = json.dumps({"name": "_acme-challenge.gvf.box.bcentral.dk", "type": "TXT", "value": "MsijOYZxqyjGnFGwhjrhfg-Xgbl5r68WPda0J9EgqqI", "since": "2025-12-06T05:40:00Z"})
        system.files[agent.CERT_RENEWAL] = json.dumps({"at": "2025-12-05T03:00:00Z", "result": "failed: time limit exceeded"})
        box = agent.Agent(system, log=lambda text: None)
        box.applied = json.loads(json.dumps(EXAMPLE))
        block = box.status(NOW)["cert"]
        self.assertEqual("manual", block["provider"])
        self.assertIsNone(block["daysLeft"], "no certificate yet")
        self.assertEqual({"name": "_acme-challenge.gvf.box.bcentral.dk", "type": "TXT", "value": "MsijOYZxqyjGnFGwhjrhfg-Xgbl5r68WPda0J9EgqqI", "since": "2025-12-06T05:40:00Z"}, block["pendingChallenge"])
        self.assertEqual("failed: time limit exceeded", block["lastRenewalResult"])
        # A record without the fields is not shown half; nothing pending once the file is gone.
        system.files[agent.CERT_PENDING] = json.dumps({"garbage": True})
        self.assertIsNone(box.status(NOW)["cert"]["pendingChallenge"])
        del system.files[agent.CERT_PENDING]
        self.assertIsNone(box.status(NOW)["cert"]["pendingChallenge"])

    def test_blocks_are_omitted_when_the_hardware_is_not_there(self):
        system = FakeSystem()
        system.respond(["hostapd_cli"], "", code=255, err="Failed to connect to hostapd")
        system.respond(["ip"], "", code=1)
        system.respond(["chronyc"], "", code=1)
        system.respond(["vcgencmd"], "", code=127)
        box = agent.Agent(system, log=lambda text: None)
        doc = box.status(NOW)
        self.assertEqual({"mode": "setup", "at": parse.iso(NOW), "presence": {"open": False, "until": None},
                          "uplink": {"kind": "none", "up": False, "interface": None, "ip": None, "ssid": None, "signal": None, "gateway": None, "dns": [], "since": None,
                                     "reconcileCount": 0, "reconciledAt": None, "reconcileReason": None, "wifiAdapter": False, "at": parse.iso(NOW)},
                          "radio": {"devicePresent": False, "at": parse.iso(NOW)},
                          "update": {"state": "idle", "tag": None, "progress": None, "message": None, "reasonCode": None, "checkedAt": None, "at": parse.iso(NOW)},
                          "backup": {"stick": {"present": False, "known": False, "label": None, "freeBytes": None, "refused": None}, "last": None, "newestGoodAt": None, "nextCheckAt": None,
                                     "copies": 0, "running": False, "at": parse.iso(NOW)}, "led": "setup"}, doc)

    def test_in_setup_mode_the_scan_runs_only_while_a_client_is_on_the_ap(self):
        # P5-05: a box left in setup mode with nobody on its wifi does not scan (P4-18 scanned
        # every 30 s for as long as the mode lasted).
        system = FakeSystem()
        box_with_setup_files(system)
        system.respond(["iw", "dev", "wlan-up", "scan"], IW_SCAN)
        system.respond(["hostapd_cli", "-i", "wlan-ap", "status"], HOSTAPD_STATUS.replace("BCentral-GVF", "BCentral-setup"))
        system.respond(["hostapd_cli", "-i", "wlan-ap", "all_sta"], "")
        box = agent.Agent(system, log=lambda text: None)
        for later in (0, 40, 80):
            doc = box.status(NOW + later)
            self.assertEqual("setup", doc["mode"])
            self.assertEqual([], doc["ap"]["clients"])
            self.assertNotIn("scan", doc["uplink"])
        self.assertEqual(0, system.commands.count(["iw", "dev", "wlan-up", "scan"]))
        # Somebody joins: the next status carries the list. They leave: no key, no scan.
        system.respond(["hostapd_cli", "-i", "wlan-ap", "all_sta"], HOSTAPD_ALL_STA)
        self.assertEqual(["Hjemmenet", "Nabo"], [n["ssid"] for n in box.status(NOW + 120)["uplink"]["scan"]])
        self.assertEqual(1, system.commands.count(["iw", "dev", "wlan-up", "scan"]))
        system.respond(["hostapd_cli", "-i", "wlan-ap", "all_sta"], "")
        self.assertNotIn("scan", box.status(NOW + 160)["uplink"])
        self.assertEqual(1, system.commands.count(["iw", "dev", "wlan-up", "scan"]))
        # No AP at all (hostapd not answering): no clients to scan for.
        system.respond(["hostapd_cli", "-i", "wlan-ap", "status"], "", code=255, err="Failed to connect to hostapd")
        doc = box.status(NOW + 200)
        self.assertNotIn("ap", doc)
        self.assertNotIn("scan", doc["uplink"])

    def test_in_setup_mode_the_uplink_block_carries_the_scan_at_most_every_30_s(self):
        system = FakeSystem()
        box_with_setup_files(system)
        system.respond(["iw", "dev", "wlan-up", "scan"], IW_SCAN)
        # A client on the setup AP: the wizard is open on somebody's screen.
        system.respond(["hostapd_cli", "-i", "wlan-ap", "status"], HOSTAPD_STATUS.replace("BCentral-GVF", "BCentral-setup"))
        system.respond(["hostapd_cli", "-i", "wlan-ap", "all_sta"], HOSTAPD_ALL_STA)
        box = agent.Agent(system, log=lambda text: None)
        doc = box.status(NOW)
        self.assertEqual("setup", doc["mode"])
        self.assertEqual(["Hjemmenet", "Nabo"], [n["ssid"] for n in doc["uplink"]["scan"]])
        self.assertEqual(1, system.commands.count(["iw", "dev", "wlan-up", "scan"]))
        # Ten seconds later the list is the cached one; after 30 s the adapter is asked again, and a
        # scan that fails (the adapter was busy) keeps the last list.
        box.status(NOW + 10)
        self.assertEqual(1, system.commands.count(["iw", "dev", "wlan-up", "scan"]))
        system.respond(["iw", "dev", "wlan-up", "scan"], "", code=240, err="command failed: Device or resource busy (-16)")
        doc = box.status(NOW + 31)
        self.assertEqual(2, system.commands.count(["iw", "dev", "wlan-up", "scan"]))
        self.assertEqual(["Hjemmenet", "Nabo"], [n["ssid"] for n in doc["uplink"]["scan"]])
        # No wifi uplink adapter: no key at all (never an empty list that reads as "nothing around").
        del system.files["/sys/class/net/wlan-up/phy80211/name"]
        box.scan_at = None
        self.assertNotIn("scan", box.status(NOW + 62)["uplink"])

    def test_the_power_history_is_one_sample_a_minute_oldest_first(self):
        samples = [{"at": NOW - 180 + 10 * i, "voltage": 4.0, "percent": 95.0 - i * 0.5, "soc": 0} for i in range(19)]
        history = parse.power_history(samples, agent.POWER_HISTORY_STEP_SECONDS)
        self.assertEqual([parse.iso(NOW - 180), parse.iso(NOW - 120), parse.iso(NOW - 60), parse.iso(NOW)], [h["at"] for h in history])
        self.assertEqual([95, 92, 89, 86], [h["percent"] for h in history])
        self.assertEqual([], parse.power_history([], 60))
        # The block carries it from the ring buffer, the old sample dropped with the rest.
        system = FakeSystem()
        box_with_setup_files(system)
        system.files[agent.POWER_LOG] = parse.power_log_lines([{"at": NOW - 25 * 3600, "voltage": 4.1, "percent": 99.0, "soc": 0x6300}, {"at": NOW - 120, "voltage": 4.0, "percent": 93.0, "soc": 0x5D00}])
        system.i2c = [0x0012, 0xC9A0, 0x5B80]
        box = agent.Agent(system, log=lambda text: None)
        self.assertEqual([{"at": parse.iso(NOW - 120), "percent": 93}, {"at": parse.iso(NOW), "percent": 92}], box.power_block(NOW)["history"])

    def test_the_power_log_is_a_24_hour_ring(self):
        system = FakeSystem()
        box_with_setup_files(system)
        old = NOW - 25 * 3600
        system.files[agent.POWER_LOG] = parse.power_log_lines([{"at": old, "voltage": 4.1, "percent": 99.0, "soc": 0x6300}, {"at": NOW - 100, "voltage": 4.0, "percent": 91.6, "soc": 0x5B99}])
        system.i2c = [0x0012, 0xC9A0, 0x5B80]
        box = agent.Agent(system, log=lambda text: None)
        block = box.power_block(NOW)
        self.assertEqual("battery", block["source"], "the state of charge fell since the sample a minute ago")
        self.assertEqual(2, len(box.power_samples), "the sample older than 24 h is dropped")
        self.assertEqual(3, len(system.files[agent.POWER_LOG].splitlines()), "appended; rewritten every 60 samples")
        box.power_appended = agent.POWER_LOG_REWRITE_EVERY
        box.power_block(NOW + 10)
        self.assertEqual(3, len(system.files[agent.POWER_LOG].splitlines()), "rewritten without the old sample")


# --- the loop: flags, apply results, the low-battery power-off ----------------------------------------


class Loop(unittest.TestCase):
    def setUp(self):
        self.system = FakeSystem()
        box_with_setup_files(self.system)
        self.logs = []
        self.agent = agent.Agent(self.system, log=self.logs.append)

    def test_an_apply_flag_produces_the_result_the_hub_waits_for(self):
        self.system.files[agent.BOX_JSON] = json.dumps(EXAMPLE)
        self.system.files[agent.APPLY_FLAG] = "01JEJ0000000000000000REQ01\n"
        self.agent.start()
        self.assertIn("no configuration applied yet", "\n".join(self.logs))
        self.agent.tick(NOW)
        self.assertNotIn(agent.APPLY_FLAG, self.system.files, "the flag is taken so the next request is new")
        result = json.loads(self.system.files[agent.APPLY_RESULT])
        self.assertEqual("01JEJ0000000000000000REQ01", result["requestId"])
        self.assertEqual(config.ITEMS, tuple(i["item"] for i in result["items"]))
        self.assertEqual(0o644, self.system.modes[agent.APPLY_RESULT], "the hub's user reads it")
        status = json.loads(self.system.files[agent.STATUS_JSON])
        self.assertEqual("applied", next(i for i in status["lastApply"]["items"] if i["item"] == "wifi")["result"])
        self.assertEqual(0o644, self.system.modes[agent.STATUS_JSON])

    def test_a_refused_box_json_is_reported_not_applied(self):
        self.system.files[agent.BOX_JSON] = json.dumps(with_("/wifi/ssid", "BCentral\nGVF"))
        self.system.files[agent.APPLY_FLAG] = "req\n"
        self.agent.tick(NOW)
        result = json.loads(self.system.files[agent.APPLY_RESULT])
        self.assertEqual("failed", next(i for i in result["items"] if i["item"] == "wifi")["result"])
        self.assertNotIn(agent.HOSTAPD_CONF, self.system.files)
        self.assertNotIn(agent.APPLIED_JSON, self.system.files)

    def test_boot_reapplies_the_applied_file_not_box_json(self):
        self.system.files[agent.APPLIED_JSON] = json.dumps(EXAMPLE)
        self.system.files[agent.BOX_JSON] = json.dumps(with_("/wifi/ssid", "Saved-but-not-applied"))
        self.agent.start()
        self.assertIn("ssid=BCentral-GVF\n", self.system.files[agent.HOSTAPD_CONF])
        self.assertIn(agent.STATUS_JSON, self.system.files)

    def test_reboot_and_factory_reset_flags(self):
        self.system.files[agent.REBOOT_FLAG] = ""
        self.agent.tick(NOW)
        self.assertEqual([["systemctl", "reboot"]], self.system.commands)
        self.assertNotIn(agent.REBOOT_FLAG, self.system.files)
        self.system.commands.clear()
        self.system.files[agent.FACTORY_RESET_FLAG] = ""
        self.agent.tick(NOW + 2)
        self.assertEqual([[agent.LIB + "/box-factory-reset", "--yes"]], self.system.commands)

    def test_a_cert_renew_flag_starts_box_cert_force_and_is_answered_at_once(self):
        self.system.files[agent.CERT_RENEW_FLAG] = "01JEJ0000000000000000REN01\n"
        self.agent.tick(NOW)
        self.assertEqual([["systemctl", "start", "--no-block", agent.CERT_FORCE_SERVICE]], [c for c in self.system.commands if c[:1] == ["systemctl"] and "box-cert" in c[-1]])
        self.assertNotIn(agent.CERT_RENEW_FLAG, self.system.files, "the flag is taken")
        result = json.loads(self.system.files[agent.CERT_RENEW_RESULT])
        self.assertEqual({"requestId": "01JEJ0000000000000000REN01", "at": parse.iso(NOW)}, result)
        self.assertEqual(0o644, self.system.modes[agent.CERT_RENEW_RESULT])
        # lego itself never runs in the loop (the tick must stay at 2 s).
        self.assertNotIn("lego", [c[0] for c in self.system.commands])
        self.assertNotIn(agent.LIB + "/box-cert", [c[0] for c in self.system.commands])
        self.assertIn("certificate renewal requested by the hub", "\n".join(self.logs))

    def test_a_new_certificate_reloads_caddy_and_switches_the_mode(self):
        self.system.files[agent.APPLIED_JSON] = json.dumps(EXAMPLE)
        self.agent.start()
        self.system.files[agent.CERT_FULLCHAIN] = "-----BEGIN CERTIFICATE-----\n"
        self.system.files[agent.CERT_PRIVKEY] = "-----BEGIN EC PRIVATE KEY-----\nnot-real\n-----END EC PRIVATE KEY-----\n"
        self.system.mtimes[agent.CERT_FULLCHAIN] = NOW + 5
        self.system.respond(["openssl", "x509", "-in", agent.CERT_FULLCHAIN], OPENSSL_X509)
        self.system.commands.clear()
        self.agent.tick(NOW + 10)
        self.assertEqual("operational", parse.parse_env(self.system.files[agent.MODE_ENV])["BOX_MODE"])
        self.assertIn(["systemctl", "reload", "caddy.service"], self.system.commands)
        self.assertIn(["systemctl", "restart", "box-hub.service"], self.system.commands)
        self.assertEqual("operational", json.loads(self.system.files[agent.STATUS_JSON])["mode"])
        self.assertEqual(89, json.loads(self.system.files[agent.STATUS_JSON])["cert"]["daysLeft"])

    def test_uplink_up_starts_the_first_issuance_until_a_certificate_exists(self):
        start = ["systemctl", "start", "--no-block", "box-cert.service"]
        self.system.files[agent.APPLIED_JSON] = json.dumps(EXAMPLE)
        self.agent.start()
        self.assertNotIn(start, self.system.commands, "no uplink at boot: nothing started")
        self.system.commands.clear()
        self.agent.tick(NOW)
        self.assertNotIn(start, self.system.commands)
        # The uplink comes up: one start, and only one while it stays up.
        self.system.files[agent.UPLINK_FILE] = "wlan-up wifi up\n"
        self.agent.tick(NOW + 2)
        self.assertEqual(1, self.system.commands.count(start))
        self.agent.tick(NOW + 4)
        self.assertEqual(1, self.system.commands.count(start))
        # Down and up again before any certificate arrived: another try.
        del self.system.files[agent.UPLINK_FILE]
        self.agent.tick(NOW + 6)
        self.system.files[agent.UPLINK_FILE] = "wlan-up wifi up\n"
        self.agent.tick(NOW + 8)
        self.assertEqual(2, self.system.commands.count(start))
        # With a certificate for the box name in place, an uplink-up starts nothing (the timer renews).
        self.system.files[agent.CERT_FULLCHAIN] = "-----BEGIN CERTIFICATE-----\n"
        self.system.files[agent.CERT_PRIVKEY] = "-----BEGIN EC PRIVATE KEY-----\nnot-real\n-----END EC PRIVATE KEY-----\n"
        self.system.respond(["openssl", "x509", "-in", agent.CERT_FULLCHAIN], OPENSSL_X509)
        self.system.commands.clear()
        del self.system.files[agent.UPLINK_FILE]
        self.agent.tick(NOW + 10)
        self.system.files[agent.UPLINK_FILE] = "wlan-up wifi up\n"
        self.agent.tick(NOW + 12)
        self.assertNotIn(start, self.system.commands)
        # The certificate's arrival re-applied the configuration (the mode switch) without
        # starting a second run for a certificate that is already there.
        self.assertIn("apply (certificate): mode applied", "\n".join(self.logs))
        # A box with no configuration applied yet (before the wizard) starts nothing on uplink-up.
        self.agent.applied = None
        self.system.files[agent.BOX_ENV] = BOX_ENV_SETUP
        del self.system.files[agent.CERT_FULLCHAIN]
        del self.system.files[agent.UPLINK_FILE]
        self.agent.tick(NOW + 14)
        self.system.files[agent.UPLINK_FILE] = "wlan-up wifi up\n"
        self.agent.tick(NOW + 16)
        self.assertNotIn(start, self.system.commands)

    def test_low_battery_warns_in_status_then_powers_off_cleanly(self):
        soc = {"value": 0x0A80}  # 10.5 %
        self.system.i2c = lambda registers: [0x0012, 0xB000, soc["value"]]
        self.system.files[agent.POWER_LOG] = parse.power_log_lines([{"at": NOW - 70 + 10 * i, "voltage": 3.5, "percent": 11.0, "soc": 0x0B00 - i * 10} for i in range(7)])
        self.agent.tick(NOW)
        power = json.loads(self.system.files[agent.STATUS_JSON])["power"]
        self.assertEqual("battery", power["source"])
        self.assertNotIn("shutdown", power, "10.5 % is above the 10 % threshold")
        self.assertEqual(0, self.system.slept)
        soc["value"] = 0x09C0  # 9.75 %
        self.agent.tick(NOW + 10)
        power = json.loads(self.system.files[agent.STATUS_JSON])["power"]
        self.assertEqual({"at": parse.iso(NOW + 10), "percent": 10, "reason": "battery at 10 %, below 10 %: clean power-off"}, power["shutdown"])
        self.assertEqual(agent.SHUTDOWN_GRACE_SECONDS, self.system.slept, "the hub gets its chance to journal the warning")
        self.assertEqual(["systemctl", "poweroff"], self.system.commands[-1])
        self.system.commands.clear()
        self.agent.tick(NOW + 30)
        self.assertNotIn(["systemctl", "poweroff"], self.system.commands, "once")

    def test_the_threshold_comes_from_agent_env(self):
        # P5-05: the agent's settings have a file of their own; box.env is the secrets file and a
        # setting written there is not read.
        self.assertEqual("/data/box/agent.env", agent.AGENT_ENV)
        self.assertEqual(10, self.agent.power_off_percent(), "no file yet: the default")
        self.system.files[agent.AGENT_ENV] = AGENT_ENV_DEFAULT.replace("=10", "=25")
        self.assertEqual(25, self.agent.power_off_percent())
        for bad in ("abc", "0", "100", "-5", ""):
            self.system.files[agent.AGENT_ENV] = f"BOX_POWER_OFF_PERCENT={bad}\n"
            self.assertEqual(10, self.agent.power_off_percent(), bad)
        del self.system.files[agent.AGENT_ENV]
        self.system.files[agent.BOX_ENV] = BOX_ENV_SETUP + "BOX_POWER_OFF_PERCENT=25\n"
        self.assertEqual(10, self.agent.power_off_percent())
        with open(os.path.join(REPO, "box", "bin", "box-data"), encoding="utf-8") as f:
            box_data = f.read()
        self.assertIn('echo "BOX_POWER_OFF_PERCENT=10"', box_data)
        self.assertIn('> "$DATA/box/agent.env.tmp"', box_data)

    # --- the uplink's reconcile (P5-05) ---

    def applied_box(self):
        """A box after its boot apply: the wifi uplink's profile written and active."""
        self.system.files[agent.APPLIED_JSON] = json.dumps(EXAMPLE)
        self.agent.start()
        self.system.respond(["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"], "no\n")
        self.system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "box-uplink-wifi\n")
        self.system.respond(["timedatectl", "show", "-p", "Timezone", "--value"], "Europe/Copenhagen\n")
        self.system.commands.clear()
        self.system.writes.clear()
        self.logs.clear()
        # The boot's apply was a look at the uplink: the minute runs from where it ended.
        self.base = self.system.now()

    def at(self, seconds):
        """One tick `seconds` after the boot's apply, on the system's own clock."""
        self.system.time = getattr(self, "base", NOW) + seconds
        self.agent.tick(self.system.time)

    def nmcli(self):
        return [c for c in self.system.commands if c[0] in ("nmcli", "nft")]

    def test_the_reconcile_runs_once_a_minute_and_changes_nothing_on_a_healthy_uplink(self):
        self.applied_box()
        for seconds in range(2, 60, 2):
            self.at(seconds)
        self.assertEqual([], self.nmcli(), "not before a minute after the boot's apply")
        self.at(60)
        # Four questions, no change: the autoconnect, the active profiles, the profile's device,
        # and what the firewall's uplink set holds (P5-18).
        self.assertEqual(
            [["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"],
             ["nmcli", "-g", "NAME", "connection", "show", "--active"],
             ["nmcli", "-g", "GENERAL.DEVICES", "connection", "show", "box-uplink-wifi"],
             agent.NFT_LIST_UPLINK_SET],
            self.nmcli(),
        )
        self.assertNotIn("up", [c[4] for c in self.nmcli() if len(c) > 4], "nmcli up never on an active profile")
        self.system.commands.clear()
        for seconds in range(62, 120, 2):
            self.at(seconds)
        self.assertEqual([], self.nmcli())
        self.at(120)
        self.assertEqual(4, len(self.nmcli()))
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual((0, None, None), (uplink["reconcileCount"], uplink["reconciledAt"], uplink["reconcileReason"]))
        self.assertEqual(["reconcile: the uplink is as applied"], [line for line in self.logs if line.startswith("reconcile")], "said once, not every minute")

    def test_the_reconcile_brings_a_dropped_profile_back_and_counts_it(self):
        self.applied_box()
        up = ["nmcli", "--wait", "0", "connection", "up", "box-uplink-wifi"]
        # NetworkManager dropped the profile (somebody ran `nmcli connection down`).
        self.system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "")
        self.at(60)
        self.assertEqual(1, self.system.commands.count(up), "brought up without waiting: the tick does not stand still")
        self.assertEqual(self.base + 60, self.system.now(), "no sleep in the round")
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual((1, parse.iso(self.base + 60), "box-uplink-wifi: was not active, brought up"), (uplink["reconcileCount"], uplink["reconciledAt"], uplink["reconcileReason"]))
        self.assertIn("reconcile: box-uplink-wifi: was not active, brought up", self.logs)
        # It is active again: the next rounds ask and do nothing; the counter and its time stay.
        self.system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "box-uplink-wifi\n")
        self.at(120)
        self.at(180)
        self.assertEqual(1, self.system.commands.count(up))
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual((1, parse.iso(self.base + 60)), (uplink["reconcileCount"], uplink["reconciledAt"]))

    def test_the_reconcile_puts_a_deleted_keyfile_and_a_changed_autoconnect_back(self):
        self.applied_box()
        path = f"{agent.NM_DIR}/box-uplink-wifi.nmconnection"
        del self.system.files[path]
        self.system.respond(["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"], "yes\n")
        self.system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "box-eth0\n")
        self.at(60)
        self.assertEqual(render.nm_wifi("Hjemmenet", "sommerhus2026", "wlan-up"), self.system.files[path])
        self.assertEqual(0o600, self.system.modes[path])
        commands = self.nmcli()
        self.assertIn(["nmcli", "connection", "reload"], commands)
        self.assertIn(["nmcli", "connection", "modify", "box-eth0", "connection.autoconnect", "no"], commands)
        self.assertIn(["nmcli", "connection", "down", "box-eth0"], commands)
        self.assertIn(["nmcli", "--wait", "0", "connection", "up", "box-uplink-wifi"], commands)
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual(1, uplink["reconcileCount"], "one round, however many steps")
        self.assertEqual("box-uplink-wifi: keyfile written; box-eth0: autoconnect no; box-eth0: taken down; box-uplink-wifi: was not active, brought up", uplink["reconcileReason"])
        # The applied configuration is the measure, not a saved box.json nobody applied.
        self.system.files[agent.BOX_JSON] = json.dumps({**EXAMPLE, "uplink": {"kind": "ethernet"}})
        self.system.respond(["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"], "no\n")
        self.system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "box-uplink-wifi\n")
        self.system.commands.clear()
        self.at(120)
        self.assertEqual(4, len(self.nmcli()))
        self.assertIn(path, self.system.files)

    def test_the_reconcile_leaves_the_firewall_set_alone_until_the_device_is_known(self):
        # A tethered phone that is not plugged in: the profile is not active, `nmcli up` is tried
        # each minute, and the uplink set is not rewritten on a guess.
        self.system.files[agent.APPLIED_JSON] = json.dumps({**EXAMPLE, "uplink": {"kind": "tether"}})
        self.system.respond(["nmcli", "-g", "GENERAL.DEVICES", "connection", "show", "box-uplink-tether"], "usb0\n")
        self.system.respond(["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"], "no\n")
        self.system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "box-uplink-tether\n")
        self.agent.start()
        self.base = self.system.now()
        self.assertEqual(render.uplink_nft("usb0"), self.system.files[agent.UPLINK_NFT])
        self.system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "")
        self.system.respond(["nmcli", "-g", "GENERAL.DEVICES", "connection", "show", "box-uplink-tether"], "\n")
        self.system.commands.clear()
        self.at(60)
        self.at(120)
        self.assertEqual(2, self.system.commands.count(["nmcli", "--wait", "0", "connection", "up", "box-uplink-tether"]))
        self.assertNotIn(["nft", "-f", agent.UPLINK_NFT], self.system.commands)
        self.assertEqual(render.uplink_nft("usb0"), self.system.files[agent.UPLINK_NFT])
        self.assertEqual(2, json.loads(self.system.files[agent.STATUS_JSON])["uplink"]["reconcileCount"])
        self.assertEqual(1, len([line for line in self.logs if line.startswith("reconcile")]), "the same outcome is logged once")

    def test_the_reconcile_does_nothing_before_a_configuration_is_applied_and_survives_nmcli(self):
        self.agent.start()
        self.system.commands.clear()
        self.at(0)
        self.at(60)
        self.assertEqual([], self.nmcli(), "setup mode before the wizard: nothing to compare with")
        # nmcli refusing a step is a counted round with the reason, and the loop goes on.
        self.applied_box()
        del self.system.files[f"{agent.NM_DIR}/box-uplink-wifi.nmconnection"]
        self.system.respond(["nmcli", "connection", "reload"], "", code=8, err="Error: NetworkManager is not running.\n")
        self.at(60)
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual(1, uplink["reconcileCount"])
        self.assertEqual("failed: nmcli connection reload: Error: NetworkManager is not running.", uplink["reconcileReason"])

    def test_an_apply_from_the_portal_starts_the_reconcile_minute_again(self):
        self.applied_box()
        self.system.files[agent.BOX_JSON] = json.dumps(EXAMPLE)
        self.system.files[agent.APPLY_FLAG] = "req\n"
        self.at(50)
        self.assertNotIn(agent.APPLY_FLAG, self.system.files)
        # The apply ended here (it may have waited on a service); the minute runs from this point.
        self.base = self.system.now() - 50
        self.system.commands.clear()
        self.at(60)
        self.at(108)
        self.assertEqual([], self.nmcli())
        self.at(110)
        self.assertEqual(4, len(self.nmcli()))

    # --- the firewall's live uplink set (P5-18) ---

    def test_the_reconcile_puts_the_firewall_set_back_after_a_reload_of_nftables(self):
        self.applied_box()
        load = ["nft", "-f", agent.UPLINK_NFT]
        self.assertEqual(["wlan-up"], self.system.nft_set, "the boot's apply loaded the set")
        rendered = self.system.files[agent.UPLINK_NFT]
        # `systemctl reload nftables`: /etc/nftables.conf again — the set is empty, the agent's
        # file is as it was, NetworkManager noticed nothing.
        self.system.nft_set = []
        self.at(60)
        self.assertEqual(1, self.system.commands.count(load))
        self.assertEqual(["wlan-up"], self.system.nft_set)
        self.assertEqual(rendered, self.system.files[agent.UPLINK_NFT])
        self.assertNotIn(agent.UPLINK_NFT, self.system.writes, "the file was right all along: loaded, not written")
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual((1, parse.iso(self.base + 60), "firewall set: held nothing, wlan-up put back"), (uplink["reconcileCount"], uplink["reconciledAt"], uplink["reconcileReason"]))
        self.assertTrue(uplink["reconcileReason"].startswith("firewall set"))
        self.assertIn("reconcile: firewall set: held nothing, wlan-up put back", self.logs)
        # Right again: the next rounds ask and load nothing, the counter stays.
        self.at(120)
        self.at(180)
        self.assertEqual(1, self.system.commands.count(load))
        self.assertEqual(1, json.loads(self.system.files[agent.STATUS_JSON])["uplink"]["reconcileCount"])
        # An interface a hand added is as much a difference as one that went missing.
        self.system.nft_set = ["wlan-up", "eth0"]
        self.at(240)
        self.assertEqual(["wlan-up"], self.system.nft_set)
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual((2, "firewall set: held eth0 wlan-up, wlan-up put back"), (uplink["reconcileCount"], uplink["reconcileReason"]))

    def test_a_box_with_no_uplink_keeps_the_firewall_set_empty(self):
        self.system.files[agent.APPLIED_JSON] = json.dumps({**EXAMPLE, "uplink": {"kind": "none"}})
        self.system.respond(["nmcli", "-g", "connection.autoconnect", "connection", "show", "box-eth0"], "no\n")
        self.system.respond(["nmcli", "-g", "NAME", "connection", "show", "--active"], "")
        self.agent.start()
        self.base = self.system.now()
        self.assertEqual([], self.system.nft_set)
        self.system.nft_set = ["eth0"]
        self.at(60)
        self.assertEqual([], self.system.nft_set)
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual((1, "firewall set: held eth0, nothing put back"), (uplink["reconcileCount"], uplink["reconcileReason"]))

    def test_a_firewall_set_that_cannot_be_read_is_a_failed_round_never_an_empty_set(self):
        self.applied_box()
        load = ["nft", "-f", agent.UPLINK_NFT]
        # The table is gone (nft's own words, exit 1): nothing is loaded on a guess.
        self.system.respond(agent.NFT_LIST_UPLINK_SET, "", code=1, err=NFT_NO_TABLE)
        self.at(60)
        self.assertNotIn(load, self.system.commands)
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual((1, "failed: firewall set: not read (Error: No such file or directory)"), (uplink["reconcileCount"], uplink["reconcileReason"]))
        # An answer that is not JSON (an nft without -j's output) is not read either.
        self.system.respond(agent.NFT_LIST_UPLINK_SET, "table inet bcentral {\n\tset uplink {\n\t\ttype ifname\n\t}\n}\n")
        self.at(120)
        self.assertNotIn(load, self.system.commands)
        uplink = json.loads(self.system.files[agent.STATUS_JSON])["uplink"]
        self.assertEqual((2, "failed: firewall set: not read (the answer is not the set as JSON)"), (uplink["reconcileCount"], uplink["reconcileReason"]))
        # nft's real answer for the right set: as applied, nothing counted.
        self.system.respond(agent.NFT_LIST_UPLINK_SET, NFT_SET_WIFI)
        self.at(180)
        self.assertEqual(2, json.loads(self.system.files[agent.STATUS_JSON])["uplink"]["reconcileCount"])
        self.assertIn("reconcile: the uplink is as applied", self.logs)
        # ... and its real answer after a reload: put back.
        self.system.respond(agent.NFT_LIST_UPLINK_SET, NFT_SET_EMPTY)
        self.at(240)
        self.assertEqual(1, self.system.commands.count(load))
        self.assertEqual("firewall set: held nothing, wlan-up put back", json.loads(self.system.files[agent.STATUS_JSON])["uplink"]["reconcileReason"])

    # --- the LED word follows at once (P5-18) ---

    def status_writes(self):
        return self.system.writes.count(agent.STATUS_JSON)

    def led_on_disk(self):
        return json.loads(self.system.files[agent.STATUS_JSON])["led"]

    def test_a_changed_led_word_is_on_disk_before_the_next_tick(self):
        self.applied_box()
        self.system.files[agent.MODE_ENV] = render.mode_env("operational", "gvf", "bcentral.dk")
        self.system.files[agent.UPLINK_FILE] = "wlan-up wifi up\n"
        self.at(10)
        self.assertEqual(1, self.status_writes(), "the interval's own write")
        before = self.led_on_disk()
        self.assertNotEqual("presence", before)
        self.at(12)
        self.assertEqual(1, self.status_writes(), "nothing changed: nothing written between the intervals")
        # The button is pressed between two ticks (box-presence writes the time of the press).
        self.system.files[agent.PRESENCE_FILE] = f"{int(self.base + 13)}\n"
        self.at(14)
        self.assertEqual(2, self.status_writes(), "written by the tick that saw it, eight seconds before the interval")
        self.assertEqual("presence", self.led_on_disk())
        status = json.loads(self.system.files[agent.STATUS_JSON])
        self.assertTrue(status["presence"]["open"], "the whole status, not the word alone")
        self.assertEqual(parse.iso(self.base + 14), status["at"])
        # The word stays: no write on every tick, the interval runs from the last write.
        self.at(16)
        self.at(18)
        self.at(22)
        self.assertEqual(2, self.status_writes())
        self.at(24)
        self.assertEqual(3, self.status_writes(), "the interval, ten seconds after the write the press caused")
        # The window is closed again (the file is gone) and, two ticks later, the uplink drops:
        # each is on disk at the tick that saw it.
        del self.system.files[agent.PRESENCE_FILE]
        self.at(26)
        self.assertEqual((4, before), (self.status_writes(), self.led_on_disk()))
        self.at(28)
        self.assertEqual(4, self.status_writes())
        del self.system.files[agent.UPLINK_FILE]
        self.at(30)
        self.assertEqual((5, "no_uplink"), (self.status_writes(), self.led_on_disk()))
        # The mode's file changing under the agent (a fallback to setup) is seen the same way.
        self.system.files[agent.MODE_ENV] = MODE_ENV_SETUP
        self.at(32)
        self.assertEqual((6, "setup"), (self.status_writes(), self.led_on_disk()))
        self.at(34)
        self.assertEqual(6, self.status_writes())

    def test_the_led_watch_writes_nothing_before_the_first_status(self):
        fresh = agent.Agent(self.system, log=self.logs.append)
        fresh.watch_led(NOW)
        self.assertEqual(0, self.status_writes())

    # --- the LED word (P5-05) ---

    def led_of(self, system, cfg=EXAMPLE):
        box = agent.Agent(system, log=lambda text: None)
        box.applied = json.loads(json.dumps(cfg)) if cfg else None
        return box.status(NOW)["led"]

    def operational_box(self):
        system = FakeSystem()
        box_with_everything(system)
        del system.files[agent.PRESENCE_FILE]
        return system

    def test_the_led_word_follows_what_the_agent_knows_in_priority_order(self):
        system = self.operational_box()
        self.assertEqual("operational", self.led_of(system))
        # The configured uplink is down.
        del system.files[agent.UPLINK_FILE]
        self.assertEqual("no_uplink", self.led_of(system))
        # A box with no uplink configured has none to miss.
        self.assertEqual("operational", self.led_of(system, {**EXAMPLE, "uplink": {"kind": "none"}}))
        # The certificate has 13 days left: that outranks the uplink.
        system.respond(["openssl", "x509", "-in", agent.CERT_FULLCHAIN], OPENSSL_X509.replace("Mar  5 10:00:00 2026", "Dec 19 10:00:00 2025"))
        self.assertEqual("cert_soon", self.led_of(system))
        system.respond(["openssl", "x509", "-in", agent.CERT_FULLCHAIN], OPENSSL_X509.replace("Mar  5 10:00:00 2026", "Dec 20 10:00:00 2025"))
        self.assertEqual("no_uplink", self.led_of(system), "14 days left is not under 14")
        system.respond(["openssl", "x509", "-in", agent.CERT_FULLCHAIN], OPENSSL_X509.replace("Mar  5 10:00:00 2026", "Dec 19 10:00:00 2025"))
        # On the battery (the charge fell over the last minute): that outranks the certificate.
        system.files[agent.POWER_LOG] = parse.power_log_lines([{"at": NOW - 100, "voltage": 4.0, "percent": 91.6, "soc": 0x5B99}])
        self.assertEqual("on_battery", self.led_of(system))
        # Setup mode outranks the battery; the error (no AP adapter) outranks setup; the presence
        # window outranks the error.
        system.files[agent.MODE_ENV] = MODE_ENV_SETUP
        self.assertEqual("setup", self.led_of(system))
        system.files[agent.FALLBACK_FLAG] = "2025-12-06T05:40:00Z\n"
        self.assertEqual("error", self.led_of(system))
        system.files[agent.PRESENCE_FILE] = f"{int(NOW) - 100}\n"
        self.assertEqual("presence", self.led_of(system))
        # The clean power-off outranks everything: the box halts in 20 s.
        system.i2c = [0x0012, 0xB000, 0x0500]
        system.files[agent.POWER_LOG] = parse.power_log_lines([{"at": NOW - 100, "voltage": 3.5, "percent": 6.0, "soc": 0x0600}])
        self.assertEqual("powering_off", self.led_of(system))

    def test_the_led_word_is_in_every_status_and_always_one_of_the_contracts(self):
        self.agent.tick(NOW)
        self.assertEqual("setup", json.loads(self.system.files[agent.STATUS_JSON])["led"], "before the wizard")
        self.assertIn(self.led_of(self.operational_box()), agent.LED_STATES)
        self.assertEqual("setup", self.led_of(FakeSystem(), None), "nothing readable at all")

    def test_on_mains_a_low_charge_does_not_power_off(self):
        self.system.i2c = [0x0012, 0xB000, 0x0500]
        self.agent.tick(NOW)
        power = json.loads(self.system.files[agent.STATUS_JSON])["power"]
        self.assertEqual("mains", power["source"])
        self.assertNotIn("shutdown", power)
        self.assertNotIn(["systemctl", "poweroff"], self.system.commands)

    # --- the companion's clock into chrony (P4-15) ---

    def companion_clock(self, sampled_at, offset_ms, fix=None):
        self.system.files[agent.COMPANION_CLOCK_JSON] = json.dumps({"epochSeconds": 1765000000, "sampledAt": sampled_at, "offsetMs": offset_ms, "gnssFix": fix})

    def test_a_new_companion_reading_is_fed_to_chrony_once_as_a_sock_sample(self):
        import struct
        self.system.respond(agent.CHRONYC, CHRONY_NTP)
        self.companion_clock("2025-12-06T05:46:40.100Z", 400.0)
        self.agent.tick(NOW)
        self.assertEqual(1, len(self.system.datagrams))
        path, data = self.system.datagrams[0]
        self.assertEqual(agent.CHRONY_SOCK, path)
        seconds, micros, offset = struct.unpack(parse.SOCK_SAMPLE_FORMAT, data)[:3]
        self.assertEqual((1765000000, 100000, 0.4), (seconds, micros, offset), "the hub's time at the reading, the companion's offset in seconds")
        self.assertIn("companion clock fed to chrony as GNSS: fix unknown, within 2 s of the box's clock (source ntp)", self.logs)
        # The same reading on the next ticks is not fed again; a new one (the hub reads every 60 s) is.
        self.agent.tick(NOW + 2)
        self.agent.tick(NOW + 4)
        self.assertEqual(1, len(self.system.datagrams))
        self.companion_clock("2025-12-06T05:47:40.100Z", 300.0)
        self.agent.tick(NOW + 60)
        self.assertEqual(2, len(self.system.datagrams))
        self.assertEqual(1765000060, struct.unpack(parse.SOCK_SAMPLE_FORMAT, self.system.datagrams[1][1])[0])
        status = json.loads(self.system.files[agent.STATUS_JSON])
        self.assertEqual(parse.iso(NOW + 60), status["time"]["gnssFedAt"])
        self.assertEqual(0.3, status["time"]["companionOffsetSeconds"])
        self.assertIsNone(status["time"]["gnssFix"])

    def test_a_reading_with_a_fix_is_fed_whatever_the_boxs_clock_a_reading_without_is_not(self):
        self.system.respond(agent.CHRONYC, CHRONY_NONE)
        self.companion_clock("2025-12-06T06:26:40Z", 3600_000.0, fix=True)
        self.agent.tick(NOW)
        self.assertEqual(1, len(self.system.datagrams), "a fix is the better clock, even an hour from an unsynchronised box")
        self.assertIs(True, json.loads(self.system.files[agent.STATUS_JSON])["time"]["gnssFix"])
        self.companion_clock("2025-12-06T06:27:40Z", 0.0, fix=False)
        self.agent.tick(NOW + 60)
        self.assertEqual(1, len(self.system.datagrams))
        self.assertIn("companion clock not fed to chrony: no gnss fix", self.logs)
        self.assertIs(False, json.loads(self.system.files[agent.STATUS_JSON])["time"]["gnssFix"])

    def test_a_box_with_a_dead_rtc_battery_is_handed_the_companions_time_on_a_fix(self):
        # P5-06. The box woke in 1970 with no uplink: chrony has no reference, the hub's stamp on
        # the reading is the box's own wrong clock, and the companion — a fix reported by its
        # firmware — is 56 years ahead of it. The sample goes out with the whole offset; chrony's
        # `makestep 1 3` does the step.
        import struct
        self.system.respond(agent.CHRONYC, CHRONY_NONE)
        offset_ms = 1765000000_500.0 - 100_000.0
        self.system.files[agent.COMPANION_CLOCK_JSON] = json.dumps({"epochSeconds": 1765000000, "sampledAt": "1970-01-01T00:01:40.000Z", "offsetMs": offset_ms, "gnssFix": True})
        self.agent.tick(NOW)
        self.assertEqual(1, len(self.system.datagrams))
        seconds, micros, offset, pulse, leap, _pad, magic = struct.unpack(parse.SOCK_SAMPLE_FORMAT, self.system.datagrams[0][1])
        self.assertEqual((100, 0), (seconds, micros), "the box's clock at the reading, wrong as it is")
        self.assertEqual(1764999900.5, offset, "the companion minus the box, in seconds")
        self.assertEqual((0, 0, parse.SOCK_MAGIC), (pulse, leap, magic))
        self.assertIn("companion clock fed to chrony as GNSS: gnss fix", self.logs)
        # The same box while the hub has not yet seen the fix settle (not known), and with the
        # firmware saying there is none: nothing is fed, the box stays where it is.
        self.companion_clock("1970-01-01T00:02:40.000Z", offset_ms, fix=None)
        self.agent.tick(NOW + 60)
        self.companion_clock("1970-01-01T00:03:40.000Z", offset_ms, fix=False)
        self.agent.tick(NOW + 120)
        self.assertEqual(1, len(self.system.datagrams))
        self.assertIn("companion clock not fed to chrony: fix unknown and the box's clock is not synchronised", self.logs)
        self.assertIn("companion clock not fed to chrony: no gnss fix", self.logs)

    def test_no_fix_is_not_fed_even_when_the_companion_agrees_with_a_synchronised_box(self):
        # P5-06. A companion without a fix that is within 2 s of the box is the box's own time
        # coming back (the hub set it from NTP at the connect): no reference, and the firmware
        # says so. The 2 s rule is for a firmware that says nothing, not for one that says no.
        self.system.respond(agent.CHRONYC, CHRONY_NTP)
        self.companion_clock("2025-12-06T05:46:40.100Z", 400.0, fix=False)
        self.agent.tick(NOW)
        self.assertEqual([], self.system.datagrams)
        self.assertIn("companion clock not fed to chrony: no gnss fix", self.logs)
        status = json.loads(self.system.files[agent.STATUS_JSON])
        self.assertIs(False, status["time"]["gnssFix"])
        self.assertIsNone(status["time"]["gnssFedAt"])

    def test_an_unknown_fix_is_believed_only_within_2_s_of_a_synchronised_clock(self):
        # Indoors after a week without power: the companion's clock is nonsense, the RTC-backed box
        # clock is what chrony serves — nothing is fed, nothing is claimed.
        self.system.respond(agent.CHRONYC, CHRONY_RTC)
        self.companion_clock("2025-12-06T06:26:40Z", -86400_000.0)
        self.agent.tick(NOW)
        self.assertEqual([], self.system.datagrams)
        self.assertIn("companion clock not fed to chrony: fix unknown and the companion is -86400.000 s from the box's clock (limit 2 s)", self.logs)
        # The companion with a fix the firmware does not report, within 2 s of the RTC: believed.
        self.companion_clock("2025-12-06T06:27:40Z", 800.0)
        self.agent.tick(NOW + 60)
        self.assertEqual(1, len(self.system.datagrams))
        # A box whose chrony has no reference at all believes nothing.
        self.system.respond(agent.CHRONYC, CHRONY_NONE)
        self.companion_clock("2025-12-06T06:28:40Z", 100.0)
        self.agent.tick(NOW + 120)
        self.assertEqual(1, len(self.system.datagrams))
        self.assertIn("companion clock not fed to chrony: fix unknown and the box's clock is not synchronised", self.logs)
        # chronyd not answering on the socket is said once, not every tick.
        self.system.respond(agent.CHRONYC, CHRONY_NTP)
        self.system.socket_open = False
        self.companion_clock("2025-12-06T06:29:40Z", 100.0)
        self.agent.tick(NOW + 180)
        self.agent.tick(NOW + 182)
        self.assertEqual(1, [line for line in self.logs if "did not take the sample" in line].__len__())

    def test_a_removed_or_broken_reading_file_feeds_nothing(self):
        self.system.respond(agent.CHRONYC, CHRONY_NTP)
        self.companion_clock("2025-12-06T06:26:40Z", 100.0)
        self.agent.tick(NOW)
        self.assertEqual(1, len(self.system.datagrams))
        # The hub removes the file when the radio disconnects.
        del self.system.files[agent.COMPANION_CLOCK_JSON]
        self.agent.tick(NOW + 2)
        self.assertIn("no companion clock reading (radio disconnected or the hub not running)", self.logs)
        self.system.files[agent.COMPANION_CLOCK_JSON] = "{not json"
        self.agent.tick(NOW + 12)
        self.assertEqual(1, len(self.system.datagrams))
        status = json.loads(self.system.files[agent.STATUS_JSON])
        self.assertIsNone(status["time"]["companionOffsetSeconds"])
        self.assertIsNone(status["time"]["gnssFix"])
        self.assertIsNone(status["time"]["gnssOffsetMs"], "no sources line without a response")


# --- the presence reader ----------------------------------------------------------------------------------


class PowerPin(unittest.TestCase):
    """P5-13: mains or battery from the UPS's power-loss pin where one is configured, from the
    charge's trend where none is."""

    DETECT = "gpiochip0 [pinctrl-rp1] (54 lines)\ngpiochip10 [gpio-brcmstb@107d508500] (32 lines)\n"
    PIN_ENV = AGENT_ENV_DEFAULT + "BOX_POWER_LOSS_GPIO=6\n"

    def box(self, env=AGENT_ENV_DEFAULT, applied=None, pin=None, gauge=True, trend="falling"):
        """A box whose charge is falling (the trend says battery), rising (mains) or just read."""
        system = FakeSystem()
        box_with_setup_files(system)
        system.files[agent.AGENT_ENV] = env
        if gauge:
            system.i2c = [0x0012, 0xC9A0, 0x5B80]
        step = {"falling": 1, "rising": -1}.get(trend)
        if step is not None:
            system.files[agent.POWER_LOG] = parse.power_log_lines([{"at": NOW - 120 + 10 * i, "voltage": 4.0, "percent": 91.5, "soc": 0x5B80 + step * (12 - i) * 13} for i in range(12)])
        system.respond(["gpiodetect"], self.DETECT)
        if pin is not None:
            system.respond(["gpioget"], f"{pin}\n")
        logs = []
        box = agent.Agent(system, log=logs.append)
        box.applied = applied
        return system, box, logs

    def test_the_decision_table(self):
        cfg = lambda power: {**EXAMPLE, "power": power}  # noqa: E731
        low, high = 0, 1
        table = [
            # (the case, agent.env, the applied configuration, the pin, the trend, the source, gpioget ran)
            ("the image's pin, high, the charge falling", self.PIN_ENV, EXAMPLE, high, "falling", "mains", True),
            ("the image's pin, low, the charge rising", self.PIN_ENV, EXAMPLE, low, "rising", "battery", True),
            ("the image's pin, low, the first reading", self.PIN_ENV, EXAMPLE, low, None, "battery", True),
            ("the image's pin before the wizard, low", self.PIN_ENV, None, low, "rising", "battery", True),
            ("the configuration's pin, high, falling", AGENT_ENV_DEFAULT, cfg({"lossGpio": 5}), high, "falling", "mains", True),
            ("the configuration's pin, low, rising", AGENT_ENV_DEFAULT, cfg({"lossGpio": 5}), low, "rising", "battery", True),
            ("the configuration says no pin, over the image's: the trend, falling", self.PIN_ENV, cfg({"lossGpio": None}), high, "falling", "battery", False),
            ("the configuration says no pin, over the image's: the trend, rising", self.PIN_ENV, cfg({"lossGpio": None}), low, "rising", "mains", False),
            ("an empty power object leaves the image's pin", self.PIN_ENV, cfg({}), low, "rising", "battery", True),
            ("no pin anywhere (a box set up before P5-13): falling", AGENT_ENV_DEFAULT, EXAMPLE, low, "falling", "battery", False),
            ("no pin anywhere: rising", AGENT_ENV_DEFAULT, EXAMPLE, low, "rising", "mains", False),
            ("no pin anywhere: the first reading", AGENT_ENV_DEFAULT, EXAMPLE, low, None, "mains", False),
        ]
        for label, env, applied, pin, trend, source, asked in table:
            system, box, _ = self.box(env=env, applied=applied, pin=pin, trend=trend)
            self.assertEqual(source, box.power_block(NOW)["source"], label)
            self.assertEqual(asked, any(c[0] == "gpioget" for c in system.commands), label)
            self.assertEqual(asked, ["gpiodetect"] in system.commands, label)

    def test_the_pin_is_read_as_an_argument_list_from_the_chip_with_the_rp1s_label(self):
        system, box, logs = self.box(env=self.PIN_ENV, pin=1)
        box.power_block(NOW)
        self.assertEqual([["gpiodetect"], ["gpioget", "--numeric", "-c", "gpiochip0", "6"]], [c for c in system.commands if c[0].startswith("gpio")])
        self.assertEqual("pinctrl-rp1", agent.GPIO_CHIP_LABEL)
        # The chip is found once; each reading after that is one command.
        box.power_block(NOW + 10)
        self.assertEqual(1, system.commands.count(["gpiodetect"]))
        self.assertEqual(2, system.commands.count(["gpioget", "--numeric", "-c", "gpiochip0", "6"]))
        self.assertEqual([], [line for line in logs if "GPIO" in line])
        # The configuration's pin wins over the image's.
        system, box, _ = self.box(env=self.PIN_ENV, applied={**EXAMPLE, "power": {"lossGpio": 26}}, pin=1)
        box.power_block(NOW)
        self.assertIn(["gpioget", "--numeric", "-c", "gpiochip0", "26"], system.commands)

    def test_without_the_gauge_there_is_no_power_block_whatever_the_pin_says(self):
        for pin in (0, 1):
            system, box, _ = self.box(env=self.PIN_ENV, pin=pin, gauge=False)
            self.assertIsNone(box.power_block(NOW))
            self.assertNotIn("power", box.status(NOW))

    def test_a_pin_that_cannot_be_read_falls_back_to_the_trend_and_says_so_once(self):
        # No chip with the label (not a Pi 5), gpioget failing, gpioget answering nonsense.
        cases = [
            ("no chip", lambda s: s.respond(["gpiodetect"], "gpiochip0 [pinctrl-bcm2711] (58 lines)\n"), "no GPIO chip labelled pinctrl-rp1"),
            ("gpiodetect missing", lambda s: s.respond(["gpiodetect"], "", code=127, err="gpiodetect: not found"), "no GPIO chip labelled pinctrl-rp1"),
            ("gpioget fails", lambda s: s.respond(["gpioget"], "", code=1, err="gpioget: unable to request lines: Device or resource busy"), "Device or resource busy"),
            ("gpioget says something else", lambda s: s.respond(["gpioget"], '"6"=active\n'), "gpioget on gpiochip0 line 6"),
        ]
        for label, breakage, said in cases:
            system, box, logs = self.box(env=self.PIN_ENV, pin=1, trend="falling")
            breakage(system)
            self.assertEqual("battery", box.power_block(NOW)["source"], label + ": the trend")
            self.assertEqual("battery", box.power_block(NOW + 10)["source"], label)
            lines = [line for line in logs if "GPIO6" in line]
            self.assertEqual(1, len(lines), label)
            self.assertIn(said, lines[0], label)
            self.assertIn("told from the charge's trend", lines[0], label)
            # Repaired: the pin decides again, and the log says so.
            system.respond(["gpiodetect"], self.DETECT)
            system.respond(["gpioget"], "1\n")
            self.assertEqual("mains", box.power_block(NOW + 20)["source"], label)
            self.assertEqual("power: GPIO6 is read again", logs[-1], label)

    def test_a_bad_pin_in_agent_env_is_no_pin(self):
        for bad in ("17", "28", "-6", "six", "6 --bias=pull-down", ""):
            system, box, _ = self.box(env=AGENT_ENV_DEFAULT + f"BOX_POWER_LOSS_GPIO={bad}\n", pin=0, trend="rising")
            self.assertIsNone(box.power_loss_gpio(), bad)
            self.assertEqual("mains", box.power_block(NOW)["source"], bad)
            self.assertEqual([], [c for c in system.commands if c[0].startswith("gpio")], bad)

    def test_pulling_the_charger_is_in_the_status_within_one_tick(self):
        system, box, logs = self.box(env=self.PIN_ENV, applied=json.loads(json.dumps(EXAMPLE)), pin=1, trend=None)
        box.tick(NOW)
        self.assertEqual("mains", json.loads(system.files[agent.STATUS_JSON])["power"]["source"])
        # A second later nothing has changed: the pin is read, the status is not written again.
        system.writes.clear()
        box.tick(NOW + 1)
        self.assertNotIn(agent.STATUS_JSON, system.writes)
        # The charger is pulled: the next tick, a second later, says battery — the charge has not moved.
        system.respond(["gpioget"], "0\n")
        box.tick(NOW + 2)
        self.assertIn(agent.STATUS_JSON, system.writes)
        status = json.loads(system.files[agent.STATUS_JSON])
        self.assertEqual("battery", status["power"]["source"])
        self.assertEqual(parse.iso(NOW + 2), status["at"])
        self.assertIn("power: the UPS's input lost power (running on the battery)", logs)
        # And back.
        system.writes.clear()
        system.respond(["gpioget"], "1\n")
        box.tick(NOW + 3)
        self.assertEqual("mains", json.loads(system.files[agent.STATUS_JSON])["power"]["source"])
        self.assertIn("power: the UPS's input has power again", logs)

    def test_a_box_without_a_pin_runs_no_gpio_command_in_its_loop(self):
        system, box, _ = self.box(applied=json.loads(json.dumps(EXAMPLE)))
        for second in range(30):
            box.tick(NOW + second)
        self.assertEqual([], [c for c in system.commands if c[0].startswith("gpio")])

    def test_on_the_pin_a_low_charge_on_mains_does_not_power_off(self):
        # 9.75 % and falling for a minute (a worn cell under load), the input powered: the trend
        # alone would say battery and power the box off.
        system, box, _ = self.box(env=self.PIN_ENV, pin=1, trend=None)
        system.i2c = [0x0012, 0xB000, 0x09C0]
        system.files[agent.POWER_LOG] = parse.power_log_lines([{"at": NOW - 70 + 10 * i, "voltage": 3.5, "percent": 10.0, "soc": 0x0B00 - i * 10} for i in range(7)])
        box.tick(NOW)
        self.assertNotIn(["systemctl", "poweroff"], system.commands)
        self.assertEqual("mains", json.loads(system.files[agent.STATUS_JSON])["power"]["source"])
        system.respond(["gpioget"], "0\n")
        box.tick(NOW + 1)
        self.assertEqual(["systemctl", "poweroff"], system.commands[-1], "the charger pulled at 10 %: at once")


class DisplayBlock(unittest.TestCase):
    """P5-13: what box-display wrote to /run/bcentral/display.json, as the status's `display`."""

    def block(self, state):
        system = FakeSystem()
        if state is not None:
            system.files[agent.DISPLAY_STATE] = state if isinstance(state, str) else json.dumps(state)
        return agent.Agent(system, log=lambda text: None).display_block(NOW)

    def test_the_block_is_the_services_state_with_the_time_it_was_read(self):
        self.assertEqual("/run/bcentral/display.json", agent.DISPLAY_STATE)
        self.assertEqual({"model": "none", "screen": None, "lastDrawnAt": None, "qr": "off", "error": None, "at": parse.iso(NOW)},
                         self.block({"model": "none", "screen": None, "lastDrawnAt": None, "qr": "off", "error": None}))
        self.assertEqual({"model": "waveshare-2in9-v2", "screen": "presence", "lastDrawnAt": "2025-12-06T05:46:00Z", "qr": "too-long", "error": None, "at": parse.iso(NOW)},
                         self.block({"model": "waveshare-2in9-v2", "screen": "presence", "lastDrawnAt": "2025-12-06T05:46:00Z", "qr": "too-long", "error": None}))
        failed = self.block({"model": "waveshare-5in", "screen": None, "lastDrawnAt": None, "qr": "shown", "error": "PanelError: BUSY stayed high for 30 s (is the display connected?)"})
        self.assertEqual("PanelError: BUSY stayed high for 30 s (is the display connected?)", failed["error"])

    def test_no_file_or_a_file_that_is_not_the_services_is_no_block(self):
        for state in (None, "not json", [], {}, {"model": "a-television"}, {"screen": "operational"}):
            self.assertIsNone(self.block(state), state)
        self.assertEqual("off", self.block({"model": "waveshare-5in", "qr": "maybe"})["qr"])


class PresenceReader(unittest.TestCase):
    def test_key_power_bit(self):
        # KEY_POWER is bit 116: word 1 of 2 (64-bit words), bit 52 → 0x10000000000000.
        self.assertTrue(presence.has_key("10000000000000 0", presence.KEY_POWER))
        self.assertFalse(presence.has_key("0", presence.KEY_POWER))
        self.assertFalse(presence.has_key("", presence.KEY_POWER))

    def test_event_size_is_24_bytes(self):
        # struct input_event on arm64 (and every 64-bit Linux): two longs, two shorts, an int. On a
        # Windows workstation `long` is 4 bytes and the same format packs to 16; the box is Linux.
        import struct
        self.assertEqual(presence.EVENT_SIZE, 24 if struct.calcsize("l") == 8 else 16)

    def test_record_press_writes_the_integer_time(self):
        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, "presence")
            presence.record_press(1_700_000_000.7, path)
            with open(path, encoding="ascii") as f:
                self.assertEqual(f.read(), "1700000000\n")

    def test_the_agent_reads_the_window_the_reader_writes(self):
        system = FakeSystem()
        system.files[agent.PRESENCE_FILE] = "1700000000\n"
        box = agent.Agent(system, log=lambda text: None)
        self.assertEqual({"open": True, "until": parse.iso(1_700_000_600)}, box.presence(1_700_000_599))
        self.assertEqual({"open": False, "until": None}, box.presence(1_700_000_600))
        self.assertEqual({"open": False, "until": None}, box.presence(1_699_999_999), "a press in the future does not open")
        system.files[agent.PRESENCE_FILE] = "garbage\n"
        self.assertEqual({"open": False, "until": None}, box.presence(1_700_000_000))


class RealSystemWrites(unittest.TestCase):
    def test_write_text_is_atomic_and_leaves_no_temporary_file(self):
        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, "nested", "status.json")
            agent.System().write_text(path, '{"mode":"setup"}\n', 0o644)
            with open(path, encoding="utf-8") as f:
                self.assertEqual({"mode": "setup"}, json.load(f))
            self.assertEqual(["status.json"], sorted(os.listdir(os.path.dirname(path))))


if __name__ == "__main__":
    unittest.main()
