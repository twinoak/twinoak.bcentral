"""box-agent (P4-09): turns the desired configuration (/data/box.json, written by the hub from the
portal) into reality on the host and reports the box's state in /data/status.json.

The hub container never touches the host; this process runs as root under systemd and is the
trust boundary (tasks/CONVENTIONS.md, Box): every field of box.json is validated against the
contract's patterns (box_agent_config) before anything is rendered (box_agent_render), every
program is called with an argument list, every file is written whole and renamed into place.

The loop, every 2 s:
  - a reboot or factory-reset flag from the hub is honoured;
  - an apply flag makes the agent validate box.json, apply every item and write the per-item
    result the hub is waiting for (ApplyResult in the contract); the applied file is kept as
    /data/box/applied.json and re-applied at every boot (the root is an overlay);
  - a cert-renew flag (the portal's "renew now", P4-18) starts box-cert-force.service (`box-cert
    force`, P4-11) and is answered with a result file naming the request; the outcome lands in
    the cert block of status.json when lego is done;
  - a changed certificate reloads Caddy and re-decides the mode (setup → operational when the
    certificate is for the box name);
  - the certificate's first issuance (box-cert.service, P4-11) is started when the certificate
    item is applied with the uplink up, and again on every uplink-up until a certificate for the
    box name exists; renewals are box-cert.timer's;
  - every new reading of the companion's clock the hub wrote (companion-clock.json, P4-15) is
    handed to chrony through its SOCK reference clock when the reading is believable (a GNSS fix,
    or an unknown fix within 2 s of a clock that was synchronised before); chrony itself is
    asked once per look, sources and tracking in one call of chronyc (P5-18);
  - every 60 s the uplink is reconciled (P5-05): the applied configuration against what
    NetworkManager holds — the keyfile, the Ethernet port's autoconnect, which profile is active —
    and what was dropped is put back, each step state-checked (`nmcli up` never on an active
    profile) and counted in the status; the firewall's uplink set is read live (`nft -j list
    set`, P5-18) and put back when a reload of nftables emptied it;
  - every 10 s status.json is written with every block the hardware allows, each with its time,
    and `led`, the one word box-led plays (P5-05) — and at once when that word changes between
    two writes (P5-18: the button, the mode, the uplink); in setup mode, while a client is on the setup
    AP, the uplink block carries the networks the uplink adapter can see (`iw dev wlan-up scan`,
    at most every 30 s) for the wizard, and the power block carries 24 hours of the charge, one
    sample a minute, for the status page's sparkline (P4-18).

Python 3 standard library only (nothing is installed with pip on the box).
"""

import glob
import json
import os
import socket
import subprocess
import sys
import time

try:
    import fcntl
except ImportError:  # not Linux: the tests run the agent against a fake system
    fcntl = None

import box_agent_config as config
import box_agent_parse as parse
import box_agent_render as render
import box_backup as backup
import box_update as update

# --- where things are (the hub's /data is the host's /data/hub) ---------------------------------
DATA = "/data"
HUB_DATA = "/data/hub"
BOX_JSON = HUB_DATA + "/box.json"
STATUS_JSON = HUB_DATA + "/status.json"
APPLY_FLAG = HUB_DATA + "/apply.flag"
APPLY_RESULT = HUB_DATA + "/apply-result.json"
REBOOT_FLAG = HUB_DATA + "/reboot.flag"
FACTORY_RESET_FLAG = HUB_DATA + "/factory-reset.flag"
CERT_RENEW_FLAG = HUB_DATA + "/cert-renew.flag"
CERT_RENEW_RESULT = HUB_DATA + "/cert-renew-result.json"
COMPANION_CLOCK_JSON = HUB_DATA + "/companion-clock.json"
# chrony's SOCK reference clock (box/chrony/bcentral.conf: refid GNSS); chronyd creates the socket.
CHRONY_SOCK = "/run/chrony.meshcore.sock"
BACKUPS_DIR = HUB_DATA + "/backups"
APPLIED_JSON = DATA + "/box/applied.json"
MODE_ENV = DATA + "/box/mode.env"
HOSTAPD_CONF = DATA + "/box/hostapd.conf"
# The built-in radio's shape (P5-32): both files are rendered on every apply, so box-hostapd finds
# the one for this boot's radio before the agent has started.
HOSTAPD_BUILTIN_CONF = DATA + "/box/hostapd-builtin.conf"
BOX_ENV = DATA + "/box.env"
# The agent's settings (P5-05; box-data writes the file once): what is no secret and may be tuned.
# box.env stays the secrets file.
AGENT_ENV = DATA + "/box/agent.env"
PRESENCE_FILE = DATA + "/presence"
POWER_LOG = DATA + "/power.log"
CERT_DIR = DATA + "/cert"
CERT_FULLCHAIN = CERT_DIR + "/fullchain.pem"
CERT_PRIVKEY = CERT_DIR + "/privkey.pem"
CERT_RENEWAL = CERT_DIR + "/renewal.json"
CERT_PENDING = CERT_DIR + "/pending-challenge.json"
CERT_SERVICE = "box-cert.service"
# `box-cert force` as a unit, so the agent's tick never waits for lego (the portal's "renew now").
CERT_FORCE_SERVICE = "box-cert-force.service"
AUTHORIZED_KEYS = DATA + "/ssh/authorized_keys"
IMAGE_ENV = "/etc/bcentral/image.env"
ETC_HOSTS = "/etc/hosts"
NM_DIR = "/etc/NetworkManager/system-connections"
RUN = "/run/bcentral"
UPLINK_FILE = RUN + "/uplink"
RESOLV_FILE = RUN + "/resolv.conf"
HOSTS_D_NAME = RUN + "/hosts.d/box"
UPLINK_NFT = RUN + "/uplink.nft"
LEASES_FILE = RUN + "/dnsmasq.leases"
FALLBACK_FLAG = RUN + "/fallback"
# Which radio is the AP this boot (P5-32): box-ap-radio writes `adapter`, `built-in` or `none`.
AP_RADIO_FILE = RUN + "/ap-radio"
# Why the uplink kind `wifi` is refused (P5-32): the portal says the same in the user's language.
WIFI_UPLINK_REFUSED = ("no wifi adapter in the UPLINK port: a wifi uplink needs one, and the Pi's built-in radio is never "
                       "the uplink (it is the staff wifi when no adapter is in the AP port, and never AP and client at once)")
# What box-display last drew (P5-13; box_display.py writes it, the status carries it as `display`).
DISPLAY_STATE = RUN + "/display.json"
I2C_BUS = "/dev/i2c-1"
# The UPS's power-loss signal (P5-13): the header's GPIOs are the lines of the chip with this
# label on a Pi 5; the chip's number is found from it (`gpiodetect`), never assumed.
GPIO_CHIP_LABEL = "pinctrl-rp1"
MESHCORE_DEVICE = "/dev/meshcore"
LIB = "/usr/lib/bcentral"
SYS_NET = "/sys/class/net"
UPTIME_FILE = "/proc/uptime"
MEMINFO_FILE = "/proc/meminfo"
CMDLINE_FILE = "/proc/cmdline"
# What `swapon --show` reads; the box is built without swap (box/rpi/swap.conf.d).
SWAPS_FILE = "/proc/swaps"
SOC_TEMP_FILE = "/sys/class/thermal/thermal_zone0/temp"
WATCHDOG_DEVICE = "/dev/watchdog"

TICK_SECONDS = 2
STATUS_SECONDS = 10
# How often the uplink is compared with the applied configuration and put back (P5-05).
RECONCILE_SECONDS = 60
# nmcli's wait for an activation: an apply waits (the portal shows the outcome), the reconcile
# does not (the tick must not stand still for a network that is out of range).
APPLY_UP_WAIT_SECONDS = 20
RECONCILE_UP_WAIT_SECONDS = 0
# The firewall's live uplink set, asked for as JSON (P5-18): `systemctl reload nftables` empties it
# and leaves the agent's file as it was, so the file's text says nothing about the set.
NFT_UPLINK_SET = (*render.NFT_TABLE.split(), render.NFT_UPLINK_SET)
NFT_LIST_UPLINK_SET = ["nft", "-j", "list", "set", *NFT_UPLINK_SET]
# chrony's sources and its tracking in one call (P5-18). `-m` is what makes chronyc read more than
# one command from its arguments: without it the second is dropped without a word (P5-04).
CHRONYC = ["chronyc", "-c", "-m", "sources", "tracking"]
# The LED (P5-05): the contract's BoxStatus.led, in the order the agent decides it — the first
# that holds. box-led plays the word and reads nothing else.
LED_STATES = ("powering_off", "presence", "error", "setup", "on_battery", "cert_soon", "no_uplink", "operational")
CERT_SOON_DAYS = 14
PRESENCE_WINDOW_SECONDS = 600
POWER_LOG_SECONDS = 24 * 3600
POWER_LOG_REWRITE_EVERY = 60
# The status page's sparkline: one sample a minute of the 24-hour log (P4-18).
POWER_HISTORY_STEP_SECONDS = 60
# How often the uplink adapter is asked for the networks it sees, in setup mode only (P4-18).
SCAN_SECONDS = 30
DEFAULT_POWER_OFF_PERCENT = 10
SHUTDOWN_GRACE_SECONDS = 20
# A companion reading whose GNSS fix is not known — a firmware that does not report one, or a fix
# the hub has seen for less than its settle time (P5-06) — is believed only this close to the
# box's clock. A reported fix needs no such agreement; a reported "no fix" is never fed.
GNSS_AGREEMENT_SECONDS = 2.0
DEFAULT_DOMAIN = "bcentral.dk"
I2C_SLAVE = 0x0703


class Result:
    def __init__(self, code: int, out: str, err: str):
        self.code = code
        self.out = out
        self.err = err

    @property
    def first_line(self) -> str:
        for text in (self.err, self.out):
            for line in text.splitlines():
                if line.strip():
                    return line.strip()
        return f"exit {self.code}"


class System:
    """Every side effect of the agent, so the tests can replace it (FakeSystem)."""

    def now(self) -> float:
        return time.time()

    def sleep(self, seconds: float) -> None:
        time.sleep(seconds)

    def hostname(self) -> str:
        return socket.gethostname()

    def read_text(self, path: str) -> str | None:
        try:
            with open(path, encoding="utf-8") as f:
                return f.read()
        except OSError:
            return None

    def write_text(self, path: str, text: str, mode: int) -> None:
        """Whole file to a temporary name beside it, fsync, rename into place."""
        os.makedirs(os.path.dirname(path), exist_ok=True)
        tmp = path + ".tmp"
        fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, mode)
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            f.write(text)
            f.flush()
            os.fsync(f.fileno())
        os.chmod(tmp, mode)
        os.replace(tmp, path)

    def append_text(self, path: str, text: str, mode: int) -> None:
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_APPEND, mode)
        with os.fdopen(fd, "a", encoding="utf-8") as f:
            f.write(text)

    def remove(self, path: str) -> bool:
        try:
            os.remove(path)
            return True
        except FileNotFoundError:
            return False

    def exists(self, path: str) -> bool:
        return os.path.exists(path)

    def readlink(self, path: str) -> str | None:
        """The target of a symbolic link (sysfs: a device's driver), None when there is none."""
        try:
            return os.readlink(path)
        except OSError:
            return None

    def mtime(self, path: str) -> float | None:
        try:
            return os.stat(path).st_mtime
        except OSError:
            return None

    def size(self, path: str) -> int | None:
        try:
            return os.stat(path).st_size
        except OSError:
            return None

    def listdir(self, path: str) -> list:
        try:
            return sorted(os.listdir(path))
        except OSError:
            return []

    def glob(self, pattern: str) -> list:
        return sorted(glob.glob(pattern))

    def statvfs(self, path: str):
        try:
            return os.statvfs(path)
        except OSError:
            return None

    def loadavg(self) -> tuple | None:
        try:
            return os.getloadavg()
        except (OSError, AttributeError):
            return None

    def run(self, argv: list, timeout: float = 20) -> Result:
        """An argument list, never a shell string (tasks/CONVENTIONS.md)."""
        try:
            completed = subprocess.run(argv, capture_output=True, text=True, timeout=timeout, check=False)
            return Result(completed.returncode, completed.stdout, completed.stderr)
        except FileNotFoundError:
            return Result(127, "", f"{argv[0]}: not found")
        except subprocess.TimeoutExpired:
            return Result(124, "", f"{argv[0]}: timed out after {timeout} s")

    def send_datagram(self, path: str, data: bytes) -> bool:
        """One datagram to a Unix socket (chrony's SOCK reference clock); False when the socket is
        not there or refuses (chronyd not running, or a workstation without Unix sockets)."""
        family = getattr(socket, "AF_UNIX", None)
        if family is None:
            return False
        try:
            with socket.socket(family, socket.SOCK_DGRAM) as sock:
                sock.sendto(data, path)
            return True
        except OSError:
            return False

    def i2c_read_words(self, bus: str, address: int, registers: list) -> list | None:
        """Big-endian 16-bit registers over the I2C bus device; None when there is no bus or no
        chip answers (the HAT is not fitted)."""
        if fcntl is None:
            return None
        try:
            fd = os.open(bus, os.O_RDWR)
        except OSError:
            return None
        try:
            fcntl.ioctl(fd, I2C_SLAVE, address)
            words = []
            for register in registers:
                os.write(fd, bytes([register]))
                data = os.read(fd, 2)
                if len(data) != 2:
                    return None
                words.append((data[0] << 8) | data[1])
            return words
        except OSError:
            return None
        finally:
            os.close(fd)


class Agent:
    def __init__(self, system: System, log=None):
        self.system = system
        self.log = log or (lambda text: print(f"box-agent: {text}", flush=True))
        self.applied = None
        self.last_apply = None
        self.last_status_at = 0.0
        self.last_presence_open = None
        self.cert_mtime = None
        self.uplink_was_up = None
        self.apply_cause = None
        self.power_samples = None
        self.power_appended = 0
        self.shutdown = None
        self.powered_off = False
        # The power-loss pin (P5-13): the GPIO chip's name once found, the value the loop last
        # saw, and what the log last said about a pin that cannot be read.
        self.gpio_chip = None
        self.power_pin_seen = None
        self.power_pin_said = None
        # The last wifi scan and when it was taken (setup mode, P4-18).
        self.scan = None
        self.scan_at = None
        # The companion's clock (P4-15): the reading last handled, when one was last fed, the verdict.
        self.gnss_sample = None
        self.gnss_fed_at = None
        self.gnss_verdict = None
        # The uplink's reconcile (P5-05): when it last looked, how often it had to put something
        # back since the agent started, when and what the last time, and what the log last said.
        self.reconciled_at = None
        self.reconcile_count = 0
        self.reconcile_last_at = None
        self.reconcile_reason = None
        self.reconcile_said = None
        # What the agent last put into the firewall's uplink set (P5-18): [] for emptied, one
        # interface otherwise; None until an apply has rendered it.
        self.uplink_set = None
        # The status last written and the LED word the tick last worked out from it (P5-18).
        self.last_doc = None
        self.led_seen = None
        self.swap_said = None
        # Updates from the repository's releases (P5-11, box_update.py): the list, the hub's
        # requests, the trial's outcome. The download and the write are box-update.service's.
        self.updates = update.Updates(system, log=self.log)
        # Backups to the USB stick and the takeover from one (P5-12, box_backup.py): the stick in
        # the port, the hub's requests, the restore. The copies themselves are box-backup.service's.
        self.backups = backup.Backups(
            system, log=self.log,
            mode=lambda: self.env(MODE_ENV).get("BOX_MODE", "setup"),
            presence_open=lambda now: self.presence(now)["open"],
            apply_restored=lambda: self.apply(self.read_json(APPLIED_JSON), "takeover"),
            wifi=self.own_wifi)

    def own_wifi(self) -> tuple | None:
        """For the watch for the old box after a takeover (P5-19, box_backup.py): the uplink's wifi
        adapter, this box's own network name and its own access point's address. None when there
        is no configuration or no such adapter."""
        if self.applied is None:
            return None
        interface = self.wifi_uplink_interface()
        if not self.system.exists(f"{SYS_NET}/{interface}/phy80211"):
            return None
        own = (self.system.read_text(f"{SYS_NET}/{render.AP_INTERFACE}/address") or "").strip().lower()
        return interface, self.applied["wifi"]["ssid"], {own} if own else set()

    # --- files ---------------------------------------------------------------------------------

    def read_json(self, path: str):
        text = self.system.read_text(path)
        if text is None:
            return None
        try:
            return json.loads(text)
        except ValueError as error:
            self.log(f"{path} is not JSON: {error}")
            return None

    def write_json(self, path: str, doc, mode: int = 0o644) -> None:
        self.system.write_text(path, json.dumps(doc, ensure_ascii=False, separators=(",", ":")) + "\n", mode)

    def write_if_changed(self, path: str, text: str, mode: int) -> bool:
        if self.system.read_text(path) == text:
            return False
        self.system.write_text(path, text, mode)
        return True

    def env(self, path: str) -> dict:
        return parse.parse_env(self.system.read_text(path) or "")

    def domain(self) -> str:
        return self.env(BOX_ENV).get("BOX_DOMAIN") or self.env(IMAGE_ENV).get("BOX_DOMAIN") or DEFAULT_DOMAIN

    def take_flag(self, path: str) -> str | None:
        """The flag's content when it exists (removed here, so a second request is a new one)."""
        text = self.system.read_text(path)
        if text is None:
            return None
        self.system.remove(path)
        return text.strip()

    # --- apply ---------------------------------------------------------------------------------

    def apply(self, raw, cause: str) -> dict:
        """Every item of the contract's ApplyResult, in its order. The whole file is refused on the
        first failing field: that item is `failed` with the reason, nothing is rendered."""
        at = parse.iso(self.system.now())
        try:
            cfg = config.validate(raw)
        except config.ConfigError as error:
            self.log(f"apply ({cause}): refused, {error}")
            items = [
                {"item": item, "result": "failed" if item == error.item else "unchanged",
                 "reason": f"{error.pointer}: {error.message}; nothing was applied" if item == error.item else None}
                for item in config.ITEMS
            ]
            return {"at": at, "items": items, "needsReboot": False}

        steps = {
            "association": self.apply_association,
            "wifi": self.apply_wifi,
            "uplink": self.apply_uplink,
            "passwords": self.apply_passwords,
            "certificate": self.apply_certificate,
            "timezone": self.apply_timezone,
            "ssh": self.apply_ssh,
            "mode": self.apply_mode,
        }
        items = []
        self.apply_cause = cause
        for item in config.ITEMS:
            try:
                result, reason = steps[item](cfg)
            except Exception as error:  # one failing item must not stop the others
                result, reason = "failed", str(error)
            items.append({"item": item, "result": result, "reason": reason})
            self.log(f"apply ({cause}): {item} {result}" + (f": {reason}" if reason else ""))
        # The desired state is now the applied state: re-applied at every boot.
        if cause != "boot":
            self.write_json(APPLIED_JSON, cfg, 0o600)
        self.applied = cfg
        result = {"at": at, "items": items, "needsReboot": any(i["result"] == "needs_reboot" for i in items)}
        self.last_apply = result
        return result

    def apply_association(self, cfg) -> tuple:
        name = cfg["association"]["boxName"]
        changed = False
        if self.system.hostname() != name:
            self.run_or_raise(["hostnamectl", "set-hostname", name])
            changed = True
        hosts = self.system.read_text(ETC_HOSTS) or ""
        changed |= self.write_if_changed(ETC_HOSTS, render.hosts_file(hosts, name), 0o644)
        # dnsmasq watches hostsdir and picks the file up by itself.
        changed |= self.write_if_changed(HOSTS_D_NAME, render.hosts_name(name, self.domain()), 0o644)
        return ("applied" if changed else "unchanged"), None

    def ap_radio(self) -> str:
        """Which radio is the AP this boot (P5-32): `built-in` when box-ap-radio chose the Pi's own
        radio, else `adapter` — an adapter in the AP port, or none yet (box-hostapd waits for one
        as it always did)."""
        word = (self.system.read_text(AP_RADIO_FILE) or "").strip()
        return render.RADIO_BUILTIN if word == render.RADIO_BUILTIN else render.RADIO_ADAPTER

    def band_of(self, interface: str) -> str:
        """5 GHz when the radio's phy lists channel 36, else 2.4 GHz; 5 GHz (the hardware
        document's choice) when the radio is not there to ask."""
        phy = (self.system.read_text(f"{SYS_NET}/{interface}/phy80211/name") or "").strip()
        if not phy:
            return render.BAND_5GHZ
        info = self.system.run(["iw", "phy", phy, "info"])
        if info.code != 0:
            return render.BAND_5GHZ
        return render.BAND_5GHZ if parse.phy_has_5ghz(info.out) else render.BAND_2GHZ

    def ap_band(self) -> str:
        """The band of the radio that is the AP now (wlan-ap, an adapter or the built-in radio)."""
        return self.band_of(render.AP_INTERFACE)

    def apply_wifi(self, cfg) -> tuple:
        """Both shapes of the staff wifi (P5-32), each with its radio's band: the adapter's and the
        built-in radio's. The radio that is the AP now is asked through wlan-ap; the other one
        through its own name (the built-in radio is wlan-builtin while an adapter is the AP) or,
        when it is not there, the 5 GHz default — the next boot's apply asks it again. hostapd is
        restarted when this boot's file changed."""
        radio = self.ap_radio()
        if radio == render.RADIO_BUILTIN:
            bands = {render.RADIO_BUILTIN: self.ap_band(), render.RADIO_ADAPTER: render.BAND_5GHZ}
        else:
            bands = {render.RADIO_ADAPTER: self.ap_band(), render.RADIO_BUILTIN: self.band_of(render.BUILTIN_INTERFACE)}
        files = {render.RADIO_ADAPTER: HOSTAPD_CONF, render.RADIO_BUILTIN: HOSTAPD_BUILTIN_CONF}
        changed = {}
        for which, path in files.items():
            text = render.hostapd_conf(cfg["wifi"]["ssid"], cfg["wifi"]["passphrase"], bands[which], which)
            changed[which] = self.write_if_changed(path, text, 0o600)
        if not changed[radio]:
            return ("applied" if any(changed.values()) else "unchanged"), None
        self.run_or_raise(["systemctl", "restart", "box-hostapd.service"])
        self.system.sleep(2)
        if self.system.run(["systemctl", "is-active", "--quiet", "box-hostapd.service"]).code != 0:
            return "failed", "hostapd did not start with the new configuration (journalctl -u box-hostapd)"
        return "applied", None

    def wifi_uplink_interface(self) -> str:
        """The adapter in the port labelled UPLINK, by its udev name, whether it is plugged in or
        not. Never the AP and never the Pi's built-in radio (P5-32): a wifi device under any other
        name — the built-in radio, an adapter in a port of no role — is not the uplink."""
        return render.UPLINK_WIFI_INTERFACE

    def wifi_adapter_present(self) -> bool:
        """An adapter is in the UPLINK port (P5-32): the uplink kind `wifi` needs one."""
        return self.system.exists(f"{SYS_NET}/{render.UPLINK_WIFI_INTERFACE}/phy80211")

    def apply_uplink(self, cfg) -> tuple:
        actions, failure = self.ensure_uplink(cfg, APPLY_UP_WAIT_SECONDS)
        # An apply is a look at the uplink too: the next reconcile is a minute from here.
        self.reconciled_at = self.system.now()
        if failure is not None:
            return "failed", failure
        return ("applied" if actions else "unchanged"), None

    def ensure_uplink(self, cfg, wait: int) -> tuple:
        """The uplink as the configuration says, each step checked against the state before it is
        taken: the keyfile of the chosen kind and no other, the Ethernet port's autoconnect, the
        other profiles down, the chosen one up — `nmcli up` only when it is not active — and the
        firewall's uplink set, the live one (P5-18), not only its file. Returns what had to be
        done (empty: everything was in place) and why the chosen profile did not come up or the
        set could not be read, if so. `wait` is nmcli's activation wait: an apply waits for the
        outcome, the reconcile (0) does not."""
        uplink = cfg["uplink"]
        kind = uplink["kind"]
        if kind == "wifi" and not self.wifi_adapter_present():
            # Refused (P5-32): nothing is written, nothing taken down; the next look after an
            # adapter is in the UPLINK port brings the wifi uplink up.
            return [], WIFI_UPLINK_REFUSED + "; the uplink was left as it was"
        actions = []
        wanted = {}
        expected_device = None
        if kind == "wifi":
            expected_device = self.wifi_uplink_interface()
            wanted[render.NM_WIFI_ID] = render.nm_wifi(uplink["wifi"]["ssid"], uplink["wifi"]["passphrase"], expected_device)
        elif kind == "tether":
            wanted[render.NM_TETHER_ID] = render.nm_tether()
        elif kind == "lte":
            wanted[render.NM_LTE_ID] = render.nm_lte(uplink["lte"]["apn"])
        elif kind == "ethernet":
            expected_device = "eth0"
        rewritten = False
        for profile in (render.NM_WIFI_ID, render.NM_TETHER_ID, render.NM_LTE_ID):
            path = f"{NM_DIR}/{profile}.nmconnection"
            if profile in wanted:
                if self.write_if_changed(path, wanted[profile], 0o600):
                    actions.append(f"{profile}: keyfile written")
                    rewritten = True
            elif self.system.remove(path):
                actions.append(f"{profile}: keyfile removed")
                rewritten = True
        if rewritten:
            self.run_or_raise(["nmcli", "connection", "reload"])

        # Exactly one profile active: the Ethernet port autoconnects only as the chosen uplink —
        # unless the portal fallback runs on it (no AP adapter), which the agent leaves alone.
        fallback = self.system.exists(FALLBACK_FLAG)
        if not fallback:
            auto = "yes" if kind == "ethernet" else "no"
            current = self.system.run(["nmcli", "-g", "connection.autoconnect", "connection", "show", render.NM_ETHERNET_ID])
            if current.code == 0 and current.out.strip() != auto:
                self.run_or_raise(["nmcli", "connection", "modify", render.NM_ETHERNET_ID, "connection.autoconnect", auto])
                actions.append(f"{render.NM_ETHERNET_ID}: autoconnect {auto}")
        chosen = {"wifi": render.NM_WIFI_ID, "tether": render.NM_TETHER_ID, "lte": render.NM_LTE_ID, "ethernet": render.NM_ETHERNET_ID}.get(kind)
        active = set(self.system.run(["nmcli", "-g", "NAME", "connection", "show", "--active"]).out.splitlines())
        for profile in (render.NM_WIFI_ID, render.NM_TETHER_ID, render.NM_LTE_ID, render.NM_ETHERNET_ID):
            if profile != chosen and profile in active and not (profile == render.NM_ETHERNET_ID and fallback):
                self.system.run(["nmcli", "connection", "down", profile])
                actions.append(f"{profile}: taken down")
        failure = None
        if chosen is not None and chosen not in active:
            up = self.system.run(["nmcli", "--wait", str(wait), "connection", "up", chosen], timeout=wait + 20)
            actions.append(f"{chosen}: was not active, brought up")
            if up.code != 0:
                failure = f"{chosen}: {up.first_line}"
        device = expected_device
        # No uplink at all is known for certain: the empty set.
        device_known = chosen is None
        if chosen is not None and failure is None:
            shown = self.system.run(["nmcli", "-g", "GENERAL.DEVICES", "connection", "show", chosen])
            if shown.code == 0 and shown.out.strip():
                device = shown.out.strip()
                device_known = True
        # The forwarding and NAT set of the firewall: the one active uplink, or nothing. An apply
        # renders it either way (the kind's own interface when the profile is not up); the
        # reconcile leaves the set as it is until NetworkManager names the profile's device.
        loaded = False
        if wait > 0 or device_known:
            self.uplink_set = [device] if device else []
            if self.write_if_changed(UPLINK_NFT, render.uplink_nft(device), 0o644):
                self.run_or_raise(["nft", "-f", UPLINK_NFT])
                loaded = True
                actions.append("firewall: uplink set " + (device or "emptied"))
        # The live set against what the agent put there (P5-18). The file's text alone says
        # nothing: `systemctl reload nftables` loads /etc/nftables.conf again, which empties the
        # set (the AP network then reaches nothing) and leaves the file as it was, and a hand
        # can add an interface the configuration does not name. A difference is put right from
        # the file and is a counted round, its reason starting with `firewall set`. A set that
        # cannot be read is a failure with nft's words, never taken for empty or for right.
        if self.uplink_set is not None and not loaded:
            listed = self.system.run(NFT_LIST_UPLINK_SET)
            live = parse.nft_set_elements(listed.out, *NFT_UPLINK_SET) if listed.code == 0 else None
            if live is None:
                why = listed.first_line if listed.code != 0 else "the answer is not the set as JSON"
                failure = failure or f"firewall set: not read ({why})"
            elif live != self.uplink_set:
                self.run_or_raise(["nft", "-f", UPLINK_NFT])
                actions.append(f"firewall set: held {' '.join(live) or 'nothing'}, {' '.join(self.uplink_set) or 'nothing'} put back")
        return actions, failure

    def reconcile(self, now: float) -> None:
        """What NetworkManager dropped by itself is put back (P5-05): a deleted keyfile, a changed
        autoconnect, a profile that went down and stayed down — and what the firewall's live
        uplink set lost or gained (P5-18: a reload of nftables). The applied configuration is the
        measure — a saved but unapplied box.json is not the box's state. Every round that had to
        do something is counted for the status; the log says a line when the outcome changes."""
        self.reconciled_at = now
        if self.applied is None:
            return
        try:
            actions, failure = self.ensure_uplink(self.applied, RECONCILE_UP_WAIT_SECONDS)
        except Exception as error:  # nmcli or nft refused: said in the status, tried again in a minute
            actions, failure = [], str(error)
        if not actions and failure is None:
            self.say_reconcile("reconcile: the uplink is as applied")
            return
        self.reconcile_count += 1
        self.reconcile_last_at = now
        self.reconcile_reason = "; ".join(actions + ([f"failed: {failure}"] if failure is not None else []))
        self.say_reconcile(f"reconcile: {self.reconcile_reason}")

    def say_reconcile(self, line: str) -> None:
        if line != self.reconcile_said:
            self.reconcile_said = line
            self.log(line)

    def apply_passwords(self, cfg) -> tuple:
        # Pairing, peers and the password hashes live in the hub's own store; the agent never
        # sees a password. The hub replaces this item with its own outcome.
        return "unchanged", None

    def apply_certificate(self, cfg) -> tuple:
        existing = self.system.read_text(BOX_ENV) or ""
        text = render.cert_env(existing, cfg["certificate"]["provider"], cfg["certificate"].get("token"), cfg["certificate"].get("email"))
        changed = text != existing
        if changed:
            self.system.write_text(BOX_ENV, text, 0o600)
        # The issuance (or the 30-day renewal check — the portal's "renew now") runs in
        # box-cert.service, never here: lego waits for DNS and the apply must answer in 30 s.
        # Not on the re-apply a changed certificate causes: that certificate has just arrived.
        if self.uplink_up() and self.apply_cause != "certificate":
            self.start_cert_run("apply")
        return ("applied" if changed else "unchanged"), None

    def uplink_up(self) -> bool:
        line = parse.uplink_line(self.system.read_text(UPLINK_FILE))
        return bool(line and line["up"])

    def cert_wanted(self, now: float) -> bool:
        """A provider is configured and no certificate for the box name exists yet."""
        if self.applied is None or not self.env(BOX_ENV).get("BOX_CERT_PROVIDER"):
            return False
        return self.desired_mode(self.applied, now) != "operational"

    def start_cert_run(self, reason: str) -> None:
        self.log(f"starting {CERT_SERVICE} ({reason})")
        self.system.run(["systemctl", "start", "--no-block", CERT_SERVICE])

    def apply_timezone(self, cfg) -> tuple:
        zone = cfg["timezone"]
        current = self.system.run(["timedatectl", "show", "-p", "Timezone", "--value"])
        if current.code == 0 and current.out.strip() == zone:
            return "unchanged", None
        self.run_or_raise(["timedatectl", "set-timezone", zone])
        return "applied", None

    def apply_ssh(self, cfg) -> tuple:
        ssh = cfg.get("ssh", {"enabled": False})
        was_active = self.system.run(["systemctl", "is-active", "--quiet", "ssh.service"]).code == 0
        if ssh["enabled"]:
            changed = self.write_if_changed(AUTHORIZED_KEYS, render.authorized_keys(ssh["authorizedKey"]), 0o644)
            argv = [LIB + "/box-ssh", "enable"]
            if cfg["uplink"]["kind"] != "ethernet":
                # The Ethernet port is not the uplink: the portal may open SSH on it too.
                argv.append("--eth0")
            self.run_or_raise(argv)
            return ("applied" if changed or not was_active else "unchanged"), None
        if was_active or self.system.exists(AUTHORIZED_KEYS):
            self.run_or_raise([LIB + "/box-ssh", "disable"])
            self.system.remove(AUTHORIZED_KEYS)
            return "applied", None
        return "unchanged", None

    def certificate(self, now: float) -> dict | None:
        """What /data/cert holds, or None when there is no certificate."""
        if not self.system.exists(CERT_FULLCHAIN) or not self.system.exists(CERT_PRIVKEY):
            return None
        shown = self.system.run(["openssl", "x509", "-in", CERT_FULLCHAIN, "-noout", "-subject", "-issuer", "-enddate", "-ext", "subjectAltName"])
        if shown.code != 0:
            return None
        return parse.x509_summary(shown.out, now)

    def desired_mode(self, cfg, now: float) -> str:
        fqdn = f"{cfg['association']['boxName']}.box.{self.domain()}"
        cert = self.certificate(now)
        if cert is not None and (fqdn in cert["names"] or cert["name"] == fqdn):
            return "operational"
        return "setup"

    def apply_mode(self, cfg) -> tuple:
        mode = self.desired_mode(cfg, self.system.now())
        text = render.mode_env(mode, cfg["association"]["boxName"], self.domain())
        current = self.env(MODE_ENV)
        wanted = parse.parse_env(text)
        if all(current.get(key) == value for key, value in wanted.items()):
            return "unchanged", None
        self.system.write_text(MODE_ENV, text, 0o644)
        self.log(f"mode {current.get('BOX_MODE', '?')} -> {mode}: reloading caddy, restarting the hub")
        # Caddy's reload runs box-caddy-config first (the unit's ExecReload); the hub reads the
        # mode from its environment, so compose recreates the container.
        self.run_or_raise(["systemctl", "reload", "caddy.service"])
        self.run_or_raise(["systemctl", "restart", "box-hub.service"])
        return "applied", None

    def run_or_raise(self, argv: list, timeout: float = 60) -> Result:
        result = self.system.run(argv, timeout=timeout)
        if result.code != 0:
            raise RuntimeError(f"{' '.join(argv[:3])}: {result.first_line}")
        return result

    # --- status --------------------------------------------------------------------------------

    def status(self, now: float) -> dict:
        """The BoxStatus object as far as the hardware allows: every block guarded, omitted when its
        source is not there, each with the time it was read."""
        cfg = self.applied
        mode = self.env(MODE_ENV).get("BOX_MODE", "setup")
        doc = {
            "mode": mode if mode in ("setup", "operational") else "setup",
            "at": parse.iso(now),
            "presence": self.presence(now),
        }
        uplink_line = parse.uplink_line(self.system.read_text(UPLINK_FILE))
        blocks = (
            ("interfaces", lambda: self.interfaces(now, uplink_line)),
            ("ap", lambda: self.ap_block(now)),
            # The scan runs only for somebody (P5-05): in setup mode, while a client is on the AP.
            ("uplink", lambda: self.uplink_block(now, cfg, uplink_line, scan=doc["mode"] == "setup" and bool((doc.get("ap") or {}).get("clients")))),
            ("power", lambda: self.power_block(now)),
            ("time", lambda: self.time_block(now)),
            ("disk", lambda: self.disk_block(now)),
            ("system", lambda: self.system_block(now)),
            ("radio", lambda: {"devicePresent": self.system.exists(MESHCORE_DEVICE), "at": parse.iso(now)}),
            ("cert", lambda: self.cert_block(now, cfg)),
            ("update", lambda: self.updates.block(now)),
            ("backup", lambda: self.backups.block(now)),
            ("display", lambda: self.display_block(now)),
        )
        for name, read in blocks:
            try:
                block = read()
            except Exception as error:  # a block that cannot be read is omitted, never faked
                self.log(f"status: {name} not read: {error}")
                block = None
            if block is not None:
                doc[name] = block
        if self.last_apply is not None:
            doc["lastApply"] = self.last_apply
        doc["led"] = self.led(doc)
        return doc

    def led(self, doc) -> str:
        """The one word box-led plays (the contract's BoxStatus.led), decided here from what the
        agent has just read — the first of LED_STATES that holds: the clean power-off has been
        decided; the presence window is open; there is no AP adapter (the portal is on the
        Ethernet port); setup mode; running on the battery; the certificate has fewer than 14 days
        left; an uplink is configured and down; else operational."""
        power = doc.get("power") or {}
        if "shutdown" in power:
            return "powering_off"
        if doc["presence"]["open"]:
            return "presence"
        if self.system.exists(FALLBACK_FLAG):
            return "error"
        if doc["mode"] == "setup":
            return "setup"
        if power.get("source") == "battery":
            return "on_battery"
        days = (doc.get("cert") or {}).get("daysLeft")
        if days is not None and days < CERT_SOON_DAYS:
            return "cert_soon"
        uplink = doc.get("uplink") or {}
        if uplink.get("kind", "none") != "none" and not uplink.get("up"):
            return "no_uplink"
        return "operational"

    def led_facts(self, now: float, doc) -> dict:
        """A status with the facts that move the LED between two writes read again (P5-18): the
        button's window, the mode, whether the configured uplink is up — three small files. The
        charge and the certificate stay as the status has them: a lost input is the power pin's
        own watch (P5-13), a certificate's days do not change in ten seconds, and reading either
        here would be the fuel gauge and openssl every tick."""
        mode = self.env(MODE_ENV).get("BOX_MODE", "setup")
        return {**doc, "mode": mode if mode in ("setup", "operational") else "setup", "presence": self.presence(now),
                "uplink": {"kind": self.applied["uplink"]["kind"] if self.applied else "none", "up": self.uplink_up()}}

    def watch_led(self, now: float) -> None:
        """Every tick (P5-18): when the LED's word is another than at the last look, the status is
        written now, not at the next interval — box-led reads the file once a second, so a press
        of the button blinks within three seconds, not twelve. The word is compared with the one
        this watch saw last, not with the file's: a status that could not read a block never
        makes the agent write every tick."""
        if self.last_doc is None:
            return
        word = self.led(self.led_facts(now, self.last_doc))
        if word != self.led_seen:
            self.led_seen = word
            self.write_status(now)

    def presence(self, now: float) -> dict:
        text = self.system.read_text(PRESENCE_FILE)
        try:
            pressed_at = float(text.strip()) if text else None
        except ValueError:
            pressed_at = None
        if pressed_at is None:
            return {"open": False, "until": None}
        until = pressed_at + PRESENCE_WINDOW_SECONDS
        if pressed_at <= now < until:
            return {"open": True, "until": parse.iso(until)}
        return {"open": False, "until": None}

    def interfaces(self, now: float, uplink_line) -> list | None:
        shown = self.system.run(["ip", "-j", "addr", "show"])
        if shown.code != 0:
            return None
        uplink = uplink_line["interface"] if uplink_line else None
        out = []
        for entry in parse.ip_addr(shown.out):
            role = parse.interface_role(entry["name"], render.AP_INTERFACE, uplink)
            if role is None:
                continue
            out.append({"name": entry["name"], "role": role, "mac": entry["mac"], "ipv4": entry["ipv4"], "state": entry["state"],
                        "driver": self.driver_of(entry["name"]), "at": parse.iso(now)})
        return out

    def driver_of(self, iface: str) -> str | None:
        """The kernel driver behind an interface (P4-19: `rtw88_8821au` for an AWUS036ACS,
        `mt76x0u` for an AWUS036ACHM), read off the sysfs link; None for an interface without a
        device (a bridge, a veth). The two drivers take the same hostapd configuration, so nothing
        is rendered differently per driver — the name is reported for the status page and dmesg."""
        target = self.system.readlink(f"{SYS_NET}/{iface}/device/driver")
        if not target:
            return None
        name = target.rstrip("/").rsplit("/", 1)[-1]
        return name or None

    def ap_block(self, now: float) -> dict | None:
        status = self.system.run(["hostapd_cli", "-i", render.AP_INTERFACE, "status"])
        if status.code != 0:
            return None
        block = parse.hostapd_status(status.out)
        if "ssid" not in block:
            return None
        # Which radio it is and how many clients it lets in (P5-32).
        block["radio"] = self.ap_radio()
        block["maxClients"] = render.BUILTIN_MAX_STA if block["radio"] == render.RADIO_BUILTIN else render.ADAPTER_MAX_STA
        stations = self.system.run(["hostapd_cli", "-i", render.AP_INTERFACE, "all_sta"])
        leases = parse.dnsmasq_leases(self.system.read_text(LEASES_FILE) or "")
        block["clients"] = parse.ap_clients(parse.hostapd_stations(stations.out if stations.code == 0 else "", now), leases)
        block["at"] = parse.iso(now)
        return block

    def uplink_block(self, now: float, cfg, uplink_line, scan: bool = False) -> dict:
        kind = cfg["uplink"]["kind"] if cfg else "none"
        block = {"kind": kind, "up": False, "interface": None, "ip": None, "ssid": None, "signal": None,
                 "gateway": None, "dns": [], "since": None,
                 # The reconcile (P5-05): how often it had to put the uplink back since the agent
                 # started, when it last did and what it did.
                 "reconcileCount": self.reconcile_count,
                 "reconciledAt": parse.iso(self.reconcile_last_at) if self.reconcile_last_at is not None else None,
                 "reconcileReason": self.reconcile_reason,
                 # An adapter is in the UPLINK port (P5-32): without one the kind `wifi` is refused.
                 "wifiAdapter": self.wifi_adapter_present(),
                 "at": parse.iso(now)}
        if scan:
            # Setup mode with a client on the AP: the networks the wizard's uplink step offers (a
            # scan interrupts a connected uplink, so never in operational mode, and a box left in
            # setup mode with nobody on it does not scan). No key when there is no adapter.
            networks = self.wifi_scan(now)
            if networks is not None:
                block["scan"] = networks
        if uplink_line is None or not uplink_line["up"]:
            return block
        iface = uplink_line["interface"]
        block["up"] = True
        block["interface"] = iface
        route = self.system.run(["ip", "-j", "-4", "route", "show", "default"])
        default = parse.ip_default_route(route.out) if route.code == 0 else None
        if default:
            block["gateway"] = default.get("gateway")
        addr = self.system.run(["ip", "-j", "-4", "addr", "show", "dev", iface])
        if addr.code == 0:
            entries = parse.ip_addr(addr.out)
            block["ip"] = entries[0]["ipv4"] if entries else None
        block["dns"] = parse.nameservers(self.system.read_text(RESOLV_FILE) or "")
        since = self.system.mtime(UPLINK_FILE)
        block["since"] = parse.iso(since) if since else None
        if self.system.exists(f"{SYS_NET}/{iface}/phy80211"):
            link = self.system.run(["iw", "dev", iface, "link"])
            if link.code == 0:
                parsed = parse.iw_link(link.out)
                block["ssid"] = parsed.get("ssid")
                block["signal"] = parsed.get("signal")
        return block

    def wifi_scan(self, now: float) -> list | None:
        """`iw dev <uplink adapter> scan`, at most every SCAN_SECONDS; the last list while a scan
        fails (the adapter was busy); None when there is no wifi uplink adapter."""
        iface = self.wifi_uplink_interface()
        if not self.system.exists(f"{SYS_NET}/{iface}/phy80211"):
            return None
        if self.scan_at is not None and now - self.scan_at < SCAN_SECONDS:
            return self.scan
        self.scan_at = now
        result = self.system.run(["iw", "dev", iface, "scan"], timeout=15)
        if result.code == 0:
            self.scan = parse.iw_scan(result.out)
        return self.scan

    def power_block(self, now: float) -> dict | None:
        words = self.system.i2c_read_words(I2C_BUS, parse.MAX17043_ADDRESS, [parse.MAX17043_VERSION, parse.MAX17043_VCELL, parse.MAX17043_SOC])
        if words is None or words[0] == 0:
            return None
        sample = {"at": now, "voltage": parse.max17043_voltage(words[1]), "percent": parse.max17043_percent(words[2]), "soc": words[2]}
        if self.power_samples is None:
            self.power_samples = parse.power_log_parse(self.system.read_text(POWER_LOG) or "", now - POWER_LOG_SECONDS)
        self.power_samples.append(sample)
        self.power_samples = [s for s in self.power_samples if s["at"] >= now - POWER_LOG_SECONDS]
        self.power_appended += 1
        if self.power_appended >= POWER_LOG_REWRITE_EVERY or not self.system.exists(POWER_LOG):
            self.system.write_text(POWER_LOG, parse.power_log_lines(self.power_samples), 0o644)
            self.power_appended = 0
        else:
            self.system.append_text(POWER_LOG, parse.power_log_lines([sample]), 0o644)
        # From the pin alone when one is configured and can be read (P5-13); the charge's trend is
        # the rule of a box without a pin.
        pin = self.read_power_pin()
        source = parse.power_source_from_pin(pin) if pin is not None else parse.power_source(self.power_samples, now)
        block = {
            "source": source,
            "percent": int(round(sample["percent"])),
            "voltage": sample["voltage"],
            "minutesLeft": parse.minutes_left(self.power_samples) if source == "battery" else None,
            "powerOffPercent": self.power_off_percent(),
            "history": parse.power_history(self.power_samples, POWER_HISTORY_STEP_SECONDS),
            "at": parse.iso(now),
        }
        if self.shutdown is None and source == "battery" and sample["percent"] <= block["powerOffPercent"]:
            self.shutdown = {"at": parse.iso(now), "percent": block["percent"], "reason": f"battery at {block['percent']} %, below {block['powerOffPercent']} %: clean power-off"}
            self.log(self.shutdown["reason"])
        if self.shutdown is not None:
            block["shutdown"] = self.shutdown
        return block

    def power_loss_gpio(self) -> int | None:
        """The GPIO the UPS signals a lost input on, or None for a box without such a pin. The
        applied configuration decides when it says anything (`power.lossGpio`: a number, or null
        for "no pin"); else the image's default, BOX_POWER_LOSS_GPIO in agent.env (box-data writes
        the X1202's pin there; a box set up before P5-13 has no such line and keeps the trend)."""
        power = (self.applied or {}).get("power")
        if isinstance(power, dict) and "lossGpio" in power:
            return power["lossGpio"]
        value = self.env(AGENT_ENV).get("BOX_POWER_LOSS_GPIO", "")
        if value.isdigit() and config.usable_gpio(int(value)):
            return int(value)
        return None

    def read_power_pin(self) -> int | None:
        """1 (the UPS's input has power) or 0 (it is lost) from the configured pin, read with
        Debian's `gpioget`; None when no pin is configured or it cannot be read — said once in the
        log, and the charge's trend decides for as long as that lasts."""
        pin = self.power_loss_gpio()
        if pin is None:
            return None
        value = None
        problem = None
        if self.gpio_chip is None:
            detected = self.system.run(["gpiodetect"])
            self.gpio_chip = parse.gpiochip_by_label(detected.out, GPIO_CHIP_LABEL) if detected.code == 0 else None
            if self.gpio_chip is None:
                problem = f"no GPIO chip labelled {GPIO_CHIP_LABEL} (gpiodetect: {detected.first_line})"
        if self.gpio_chip is not None:
            got = self.system.run(["gpioget", "--numeric", "-c", self.gpio_chip, str(pin)])
            value = parse.gpio_value(got.out) if got.code == 0 else None
            if value is None:
                problem = f"gpioget on {self.gpio_chip} line {pin}: {got.first_line}"
                # The chip is looked up again next time: a name that changed is found.
                self.gpio_chip = None
        said = f"power: GPIO{pin} cannot be read ({problem}); mains or battery is told from the charge's trend" if problem else None
        if said != self.power_pin_said:
            self.power_pin_said = said
            self.log(said or f"power: GPIO{pin} is read again")
        return value

    def watch_power_pin(self, now: float) -> None:
        """Every tick (P5-13): a pin that changed is in the status at once, not ten seconds later."""
        if self.power_loss_gpio() is None:
            return
        value = self.read_power_pin()
        if value != self.power_pin_seen:
            first = self.power_pin_seen is None
            self.power_pin_seen = value
            if value is not None and not first:
                self.log("power: the UPS's input " + ("has power again" if value == 1 else "lost power (running on the battery)"))
                self.write_status(now)

    def display_block(self, now: float) -> dict | None:
        """What box-display says it drew (P5-13): the model, the screen on the glass and when it
        was drawn, what a press shows of the wifi (`qr`) and the panel's last error. None before
        the service has written anything."""
        state = self.read_json(DISPLAY_STATE)
        if not isinstance(state, dict) or state.get("model") not in config.DISPLAY_MODELS:
            return None
        error = state.get("error")
        return {"model": state["model"], "screen": state.get("screen") if state.get("screen") in config.DISPLAY_SCREENS else None,
                "lastDrawnAt": state.get("lastDrawnAt") if isinstance(state.get("lastDrawnAt"), str) else None,
                "qr": state.get("qr") if state.get("qr") in config.DISPLAY_QR_STATES else "off",
                "error": error[:300] if isinstance(error, str) else None, "at": parse.iso(now)}

    def power_off_percent(self) -> int:
        value = self.env(AGENT_ENV).get("BOX_POWER_OFF_PERCENT", "")
        return int(value) if value.isdigit() and 0 < int(value) < 100 else DEFAULT_POWER_OFF_PERCENT

    def chrony(self) -> tuple:
        """chrony's tracking and its sources from one call of chronyc (P5-18): (tracking as
        parse.chrony_tracking reads it, the sources' lines); (None, "") when chronyd does not
        answer."""
        answer = self.system.run(CHRONYC)
        if answer.code != 0:
            return None, ""
        sources, tracking = parse.chrony_answer(answer.out)
        return parse.chrony_tracking(tracking), sources

    def time_block(self, now: float) -> dict | None:
        block, sources = self.chrony()
        if block is None:
            return None
        # The companion's clock as the hub last read it (P4-15), what the agent did with it, and
        # how chrony sees the GNSS reference clock it was fed as. One sign for both offsets
        # (P5-24): positive when the other clock — the companion's — is ahead of the box's. The
        # hub's reading is the companion's time minus the hub's, so it is that already; chrony's
        # number is turned where it is read (parse.chrony_sources_gnss).
        sample = parse.companion_clock(self.system.read_text(COMPANION_CLOCK_JSON))
        block["gnssFix"] = sample["gnssFix"] if sample else None
        block["companionOffsetSeconds"] = round(sample["offsetMs"] / 1000, 3) if sample else None
        block["gnssFedAt"] = parse.iso(self.gnss_fed_at) if self.gnss_fed_at is not None else None
        block["gnssOffsetMs"] = parse.chrony_sources_gnss(sources)
        block["at"] = parse.iso(now)
        return block

    # --- the companion's clock (P4-15) ----------------------------------------------------------

    def feed_gnss(self, now: float) -> None:
        """A new reading in the hub's companion-clock.json (by its sampledAt) is judged
        (parse.gnss_verdict) and, when believed, handed to chrony as one SOCK sample: the hub's
        time at the reading as the sample's time, the companion's offset as the sample's offset.
        A reading is handled once; the verdict is logged when it changes."""
        sample = parse.companion_clock(self.system.read_text(COMPANION_CLOCK_JSON))
        if sample is None:
            if self.gnss_sample is not None:
                self.gnss_sample = None
                self.say_gnss("no companion clock reading (radio disconnected or the hub not running)")
            return
        if self.gnss_sample is not None and self.gnss_sample["sampledAt"] == sample["sampledAt"]:
            return
        self.gnss_sample = sample
        fed, reason = parse.gnss_verdict(sample, self.chrony()[0], GNSS_AGREEMENT_SECONDS)
        if not fed:
            self.say_gnss(f"companion clock not fed to chrony: {reason}")
            return
        datagram = parse.sock_sample(sample["sampledAtUnix"], sample["offsetMs"] / 1000)
        if not self.system.send_datagram(CHRONY_SOCK, datagram):
            self.say_gnss(f"companion clock not fed: {CHRONY_SOCK} did not take the sample (is chronyd running?)")
            return
        self.gnss_fed_at = now
        self.say_gnss(f"companion clock fed to chrony as GNSS: {reason}")

    def say_gnss(self, verdict: str) -> None:
        if verdict != self.gnss_verdict:
            self.gnss_verdict = verdict
            self.log(verdict)

    def disk_block(self, now: float) -> dict | None:
        stat = self.system.statvfs(DATA)
        if stat is None:
            return None
        block = {
            "dataUsedBytes": (stat.f_blocks - stat.f_bfree) * stat.f_frsize,
            "dataFreeBytes": stat.f_bavail * stat.f_frsize,
            "nvmeTempC": None,
            "smartHealthy": None,
            "lastBackupAt": None,
            "lastBackupBytes": None,
            "at": parse.iso(now),
        }
        for name_file in self.system.glob("/sys/class/hwmon/hwmon*/name"):
            if (self.system.read_text(name_file) or "").strip() == "nvme":
                temp = self.system.read_text(os.path.dirname(name_file) + "/temp1_input")
                if temp and temp.strip().lstrip("-").isdigit():
                    block["nvmeTempC"] = round(int(temp.strip()) / 1000, 1)
        smart = self.system.run(["nvme", "smart-log", "-o", "json", "/dev/nvme0"])
        if smart.code == 0:
            try:
                block.update(parse.nvme_smart_log(smart.out))
            except (ValueError, KeyError):
                pass
        backups = [p for p in self.system.glob(BACKUPS_DIR + "/*.sqlite")]
        if backups:
            newest = max(backups, key=lambda p: self.system.mtime(p) or 0)
            block["lastBackupAt"] = parse.iso(self.system.mtime(newest) or 0)
            block["lastBackupBytes"] = self.system.size(newest)
        return block

    def system_block(self, now: float) -> dict | None:
        image = self.env(IMAGE_ENV)
        hub_image = image.get("BCENTRAL_HUB_IMAGE", "")
        hub_version = hub_image.rsplit(":", 1)[1] if ":" in hub_image.rsplit("/", 1)[-1] else None
        if not image.get("BOX_IMAGE_VERSION") or not hub_version:
            return None
        block = {"imageVersion": image["BOX_IMAGE_VERSION"], "hubVersion": hub_version, "hostname": self.system.hostname(), "at": parse.iso(now)}
        uptime = self.system.read_text(UPTIME_FILE)
        if uptime:
            block["uptimeSeconds"] = int(float(uptime.split()[0]))
        temp = self.system.read_text(SOC_TEMP_FILE)
        if temp and temp.strip().isdigit():
            block["socTempC"] = round(int(temp.strip()) / 1000, 1)
        vc = self.system.run(["vcgencmd", "get_throttled"])
        if vc.code == 0:
            block["throttled"] = parse.throttled(vc.out)
        load = self.system.loadavg()
        if load:
            block["load"] = [round(x, 2) for x in load]
        mem = parse.meminfo(self.system.read_text(MEMINFO_FILE) or "")
        if "MemAvailable" in mem:
            block["memFreeBytes"] = mem["MemAvailable"]
            block["memTotalBytes"] = mem.get("MemTotal")
        # `swapon --show` as a number (P5-05): the box is built without swap, so anything but 0 is
        # a fault of the image, said once in the log and shown for as long as it lasts.
        swaps = self.system.read_text(SWAPS_FILE)
        if swaps is not None:
            block["swapBytes"] = parse.swap_bytes(swaps)
            said = f"swap is active ({block['swapBytes']} bytes); the box is built without (box/rpi/swap.conf.d)" if block["swapBytes"] else None
            if said != self.swap_said:
                self.swap_said = said
                if said:
                    self.log(said)
        block["overlayRoot"] = "overlayroot=tmpfs" in (self.system.read_text(CMDLINE_FILE) or "")
        block["watchdog"] = self.system.exists(WATCHDOG_DEVICE)
        return block

    def cert_block(self, now: float, cfg) -> dict | None:
        if cfg is None:
            return None
        name = f"{cfg['association']['boxName']}.box.{self.domain()}"
        block = {"name": name, "daysLeft": None, "notAfter": None, "issuer": None, "lastRenewalAt": None, "lastRenewalResult": None,
                 "provider": self.env(BOX_ENV).get("BOX_CERT_PROVIDER") or None, "pendingChallenge": None, "at": parse.iso(now)}
        cert = self.certificate(now)
        if cert is not None and (name in cert["names"] or cert["name"] == name):
            block["daysLeft"] = cert["daysLeft"]
            block["notAfter"] = cert["notAfter"]
            block["issuer"] = cert["issuer"]
        renewal = self.read_json(CERT_RENEWAL)
        if isinstance(renewal, dict):
            block["lastRenewalAt"] = renewal.get("at")
            block["lastRenewalResult"] = renewal.get("result")
        # The manual provider: the TXT record box-cert-manual asks the admin to publish.
        pending = self.read_json(CERT_PENDING)
        if isinstance(pending, dict) and isinstance(pending.get("name"), str) and isinstance(pending.get("value"), str):
            block["pendingChallenge"] = {"name": pending["name"], "type": "TXT", "value": pending["value"], "since": pending.get("since") or parse.iso(now)}
        return block

    def write_status(self, now: float) -> dict:
        doc = self.status(now)
        self.write_json(STATUS_JSON, doc, 0o644)
        self.last_status_at = now
        self.last_doc = doc
        self.led_seen = self.led(self.led_facts(now, doc))
        if doc["presence"]["open"] != self.last_presence_open:
            self.last_presence_open = doc["presence"]["open"]
            self.log("presence window " + ("open" if self.last_presence_open else "closed"))
        return doc

    # --- the loop ------------------------------------------------------------------------------

    def start(self) -> None:
        """What a boot does: re-apply the configuration last applied, then report. Before that, a
        takeover that was cut off is settled (P5-19): finished when its switch had begun, called
        failed when it had not — so what is applied next is one box's configuration, never half."""
        try:
            self.backups.resume(apply=False)
        except Exception as error:  # a takeover's leftovers never keep the agent from starting
            self.log(f"backups: an interrupted takeover was not settled: {error}")
        applied = self.read_json(APPLIED_JSON)
        if applied is not None:
            self.apply(applied, "boot")
        else:
            self.log("no configuration applied yet (setup mode until the wizard applies one)")
        self.cert_mtime = self.system.mtime(CERT_FULLCHAIN)
        self.uplink_was_up = self.uplink_up()
        try:
            self.updates.start()
        except Exception as error:  # an update's leftovers never keep the agent from starting
            self.log(f"updates: not settled: {error}")
        try:
            self.backups.start()
        except Exception as error:  # a stick that misbehaves never keeps the agent from starting
            self.log(f"backups: not read: {error}")
        self.write_status(self.system.now())

    def tick(self, now: float) -> None:
        if self.take_flag(REBOOT_FLAG) is not None:
            self.log("reboot requested by the hub")
            self.system.run(["systemctl", "reboot"])
            return
        if self.take_flag(FACTORY_RESET_FLAG) is not None:
            self.log("factory reset requested by the hub: wiping /data and rebooting into setup mode")
            self.system.run([LIB + "/box-factory-reset", "--yes"], timeout=120)
            return
        request = self.take_flag(APPLY_FLAG)
        if request is not None:
            result = self.apply(self.read_json(BOX_JSON), "portal")
            result = dict(result, requestId=request)
            self.write_json(APPLY_RESULT, result, 0o644)
            self.write_status(now)
        renew = self.take_flag(CERT_RENEW_FLAG)
        if renew is not None:
            # The portal's "renew now" (P4-18): lego runs in its own unit, never in this loop; the
            # hub is answered at once and reads the outcome off the cert block later.
            self.log(f"certificate renewal requested by the hub: starting {CERT_FORCE_SERVICE}")
            self.system.run(["systemctl", "start", "--no-block", CERT_FORCE_SERVICE])
            self.write_json(CERT_RENEW_RESULT, {"requestId": renew, "at": parse.iso(now)}, 0o644)
        cert_mtime = self.system.mtime(CERT_FULLCHAIN)
        if cert_mtime != self.cert_mtime:
            self.cert_mtime = cert_mtime
            self.log("certificate changed under /data/cert")
            if self.applied is not None:
                self.apply(self.applied, "certificate")
            self.system.run(["systemctl", "reload", "caddy.service"])
            self.write_status(now)
        # The first issuance is retried on every uplink-up until a certificate for the name is
        # there (renewals are the timer's, and a steady uplink gets the daily run).
        up = self.uplink_up()
        if up and self.uplink_was_up is False and self.cert_wanted(now):
            self.start_cert_run("uplink up")
        self.uplink_was_up = up
        # The first tick starts the minute (a boot's apply, when there was one, already did).
        if self.reconciled_at is None:
            self.reconciled_at = now
        if now - self.reconciled_at >= RECONCILE_SECONDS:
            self.reconcile(now)
        self.feed_gnss(now)
        self.watch_power_pin(now)
        if self.updates.tick(now):
            self.write_status(now)
        if self.backups.tick(now):
            self.write_status(now)
        self.watch_led(now)
        if now - self.last_status_at >= STATUS_SECONDS:
            self.write_status(now)
        if self.shutdown is not None and not self.powered_off:
            # The hub reads status.json within 2 s and journals the warning; then a clean halt.
            self.powered_off = True
            self.system.sleep(SHUTDOWN_GRACE_SECONDS)
            self.system.run(["systemctl", "poweroff"])

    def run(self, once: bool = False) -> int:
        self.log(f"starting; status every {STATUS_SECONDS} s, flags every {TICK_SECONDS} s, the uplink reconciled every {RECONCILE_SECONDS} s")
        self.start()
        if once:
            self.tick(self.system.now())
            return 0
        while True:
            try:
                self.tick(self.system.now())
            except Exception as error:  # the agent must outlive any one bad tick
                self.log(f"tick failed: {error}")
            self.system.sleep(TICK_SECONDS)


def main(argv: list) -> int:
    once = "--once" in argv
    return Agent(System()).run(once=once)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
