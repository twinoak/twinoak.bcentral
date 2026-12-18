"""Backups to a USB stick, and the takeover of a dead box by a spare (P5-12).

The box copies its data to a stick an admin has told it to use ("Use this stick"; a stick is
never formatted and never adopted unasked). One copy is a folder

    BCENTRAL-BACKUP/<box name>/<UTC time>-<reason>/
        store.sqlite.age          the hub's store (SQLite's backup API, integrity-checked);
                                  it carries the journal, the devices and the hub's own identity
        journal-export.json.age   the journal in the export's envelope (`bcentral verify` reads it)
        box.age                   a tar of BOX_FILES below: the box's own configuration
        manifest.json             not encrypted: what the copy holds and each file's SHA-256
        .done                     written last, after the three files were read back

Every `.age` file is encrypted with `age` to the association's backup key, whose public half is
`backups.recipient` of the applied configuration and whose private half is only on the printed
admin card: the box cannot read its own copies. The stick is mounted only while a run works on
it (MOUNT_OPTIONS, the agent's own uid), synced and unmounted before the run ends.

Two sides, as with updates:

  * `Backups` is what box_agent.py does between its other work: it watches the USB port,
    publishes the hub's backups.json and status.json's `backup` block, answers the hub's flags
    (back up now, use/forget the stick, the takeover offer and the takeover) and restores a copy.
  * `box-backup run` (box-backup.service; hourly and five minutes after boot from
    box-backup.timer, by the agent for "Back up now", by box-update before an update) decides
    whether a copy is due, writes it, and thins the old ones.

Since P5-19: a stick that runs at SuperSpeed (a blue port) is refused, not mounted and not
written; the takeover stages everything first and switches by a numbered list of renames under a
marker, so a power cut leaves the box either as it was or — finished by `box-backup
takeover-finish` from box-data at the next boot — fully restored; and for 14 days after a
takeover the agent looks on the wifi for the box it replaced.

Standard library only; every command is an argument list.
"""

import base64
import fnmatch
import hashlib
import json
import os
import re
import shutil
import sqlite3
import sys
import tarfile
from datetime import datetime, timezone

import box_agent_config as config
import box_agent_parse as parse

try:
    import fcntl
except ImportError:  # a Windows workstation running the unit tests
    fcntl = None

# --- where things are ---------------------------------------------------------------------------
DATA = "/data"
HUB_DATA = "/data/hub"
RUN = "/run/bcentral"
LIB = "/usr/lib/bcentral"
HUB_CONTAINER = "bcentral-hub"
# /data/hub as the hub's container sees it (box/compose/docker-compose.yml).
HUB_CONTAINER_DATA = "/data"

STICK_DIR = "BCENTRAL-BACKUP"
STICK_JSON = "stick.json"
MANIFEST = "manifest.json"
DONE = ".done"
FILESYSTEMS = ("vfat", "exfat")
# The stick is somebody's USB stick: nothing on it is a device, set-uid or a program to this box.
MOUNT_OPTIONS = ("nodev", "nosuid", "noexec")
LSBLK = ["lsblk", "--json", "--bytes", "--output", "NAME,PATH,TYPE,TRAN,FSTYPE,LABEL,UUID,SIZE"]

REASONS = ("weekly", "activity", "manual", "before-update")
RESULTS = ("ok", "nothing", "no_stick", "no_key", "stick_full", "failed")
STICK_STATES = ("adopted", "new", "foreign", "unusable", "refused")
# Why a stick is unusable — and the one reason it is refused (P5-19): it runs at SuperSpeed.
STICK_REASONS = ("filesystem", "partitions", "unreadable", "superspeed")
SYS_BLOCK = "/sys/block"
# A blue (USB 3) port signals at 5 Gbit/s and more, and that signalling is broadband noise around
# 2.4 GHz, beside the box's radios (docs/box-hardware.md, the port rule). The same stick in a
# black port runs at 480 and is fine, whatever its connector.
SUPERSPEED_MBPS = 5000
SUPERSPEED_WORDS = "it is in a blue (USB 3) port and runs at SuperSpeed, which disturbs the radios; move it to a black port"
TAKEOVER_STATES = ("verifying", "restoring", "done", "failed")
COPY_ID_PATTERN = r"^[0-9]{8}T[0-9]{6}Z-(weekly|activity|manual|before-update)(?![\s\S])"
ULID_PATTERN = r"^[0-9A-HJKMNP-TV-Z]{26}(?![\s\S])"

WEEK_SECONDS = 7 * 86400
CHECK_SECONDS = 3600
BEFORE_UPDATE_DAYS = 90
# Room left on the stick beyond the copy itself (FAT's own bookkeeping, the manifest).
SPACE_MARGIN_BYTES = 4 * 1024 * 1024
RUNNING_STALE_SECONDS = 2 * 3600
# The one-time key of a takeover offer lives this long (the presence window's length).
OFFER_SECONDS = 600
# The takeover's switch (P5-19): the marker, the staged new content and the old content, in /data.
TAKEOVER_MARKER = ".takeover.json"
STAGED_PREFIX = ".takeover-"
BEFORE_PREFIX = ".before-takeover-"
# How often the agent asks whether the restored box is healthy, to delete what the switch left.
LEFTOVER_CHECK_SECONDS = 30
# The old box on the wifi (P5-19): for 14 days after a takeover the uplink's adapter scans every
# five minutes, also while it is associated (a scan interrupts the uplink for a second or two);
# a scan the adapter refused (busy) is tried again sooner.
OLD_BOX_WATCH_SECONDS = 14 * 86400
OLD_BOX_SCAN_SECONDS = 300
OLD_BOX_RETRY_SECONDS = 30
BSSID_PATTERN = r"^[0-9a-f]{2}(:[0-9a-f]{2}){5}(?![\s\S])"
# The box's own access point's address (P5-24): a copy's manifest carries it as `apBssid`, and
# the box that takes over from the copy knows the old box on the wifi by it — not by the network
# name, which a neighbour's network may share. wlan-ap is the AP whichever radio it is: an adapter,
# or the Pi's built-in radio that box-ap-radio renamed when no adapter was in the AP port (P5-32).
AP_ADDRESS = "/sys/class/net/wlan-ap/address"
CHUNK = 1024 * 1024

# One copy's three encrypted files: the name on the stick, and the plain name it is made from.
STORE_FILE = "store.sqlite"
EXPORT_FILE = "journal-export.json"
BOX_TAR = "box.tar"
INFO_FILE = "info.json"
COPY_FILES = (("store.sqlite.age", STORE_FILE), ("journal-export.json.age", EXPORT_FILE), ("box.age", BOX_TAR))

# --- what a copy holds of /data -----------------------------------------------------------------
# The one list of what box.age carries, relative to /data: files, and directories with all they
# hold. test_box_backup.py walks everything a box keeps under /data and fails on a path that is
# neither here, nor in the store, nor in NOT_NEEDED with its reason.
BOX_FILES = (
    "hub/box.json",            # the configuration as the portal saved it (wifi passphrases, the DNS token)
    "box/applied.json",        # the configuration in force: re-applied at boot; holds the backup key's public half
    "box/agent.env",           # the agent's own settings (the power-off threshold)
    "box/backup-stick.json",   # which stick this box uses, so the spare keeps using it
    "box.env",                 # the setup passphrase, the domain, the certificate's provider and token
    "cert",                    # the certificate and its key, as Caddy serves them
    "lego",                    # the ACME account and lego's own copy of the certificate
    "ssh/authorized_keys",     # who may log in for service
)
# In store.sqlite.age: the journal, the register, the devices and sessions, the association's
# password hashes, the peers — and the hub's identity (its id, its counter and its signing key
# are rows of the store's meta table, not a file).
IN_STORE = ("hub/bcentral.sqlite",)
# Under /data and in no copy, each with the reason it is not needed to stand in for the box.
NOT_NEEDED = {
    "hub/bcentral.sqlite-wal": "SQLite's write-ahead log: the backup API's copy already holds its content",
    "hub/bcentral.sqlite-shm": "SQLite's shared-memory index, rebuilt on open",
    "hub/backups": "the hub's own local store backups (before an update): older states of the same store",
    "hub/status.json": "the agent's status, written again every few seconds",
    "hub/backups.json": "the agent's list of the stick's copies, written again from the stick",
    "hub/updates.json": "the agent's list of releases, fetched again",
    "hub/update-record.json": "the agent's record of this machine's last update, which the hub's audit rows were written from",
    "hub/companion-clock.json": "the radio's last clock reading, read again",
    "hub/backup-staging": "a copy being made, deleted when it is on the stick",
    "hub/takeover-scratch": "a copy being checked before a takeover, deleted afterwards",
    "hub/*.flag": "a request from the hub to the agent, answered or withdrawn within seconds",
    "hub/*-result.json": "the agent's answer to a request",
    "hub/takeover-offer.json": "the agent's answer to a takeover offer",
    "box.json": "a link to hub/box.json",
    "box/mode.env": "setup or operational: decided again by the agent from the certificate",
    "box/backup-state.json": "what the agent remembers of the stick between runs, read again from the stick",
    "box/takeover.json": "the outcome of this box's own takeover",
    "box/hostapd.conf": "the access point's configuration, rendered again from applied.json at boot",
    "box/hostapd-builtin.conf": "the access point's configuration for the Pi's built-in radio (P5-32), rendered again from applied.json at boot",
    "status.json": "a link to hub/status.json",
    "presence": "when the button of this machine was last pressed",
    "power.log": "the battery's history on this hardware",
    "ssh/host": "the SSH host keys: the spare is another machine and keeps its own",
    "docker": "Docker's images and containers, loaded again from the root partition",
    "log": "the journal of this machine",
    "update": "an update's downloads and the trial's state: about this machine's slots",
    "lost+found": "the filesystem's own directory for what fsck recovers",
    ".takeover.json": "the marker of a takeover's switch under way: about this machine, removed when the switch is finished",
    ".takeover-*": "a takeover's staged content, moved into place by the switch",
    ".before-takeover-*": "what this machine held before it took over, deleted after the first healthy start",
}
# The switch of a takeover (P5-19), in its order: the store, the box's own files, and last the note
# that says the takeover is done. And what must go without anything taking its place.
SWITCH_ORDER = ("hub/bcentral.sqlite",) + BOX_FILES + ("box/takeover.json",)
SWITCH_AWAY = ("hub/bcentral.sqlite-wal", "hub/bcentral.sqlite-shm", "box/backup-state.json")


def classify(path: str) -> str | None:
    """`copied`, `store` or `not needed` for a path relative to /data; None when nobody has said."""
    for root in BOX_FILES:
        if path == root or path.startswith(root + "/"):
            return "copied"
    if path in IN_STORE:
        return "store"
    for pattern in NOT_NEEDED:
        if fnmatch.fnmatch(path, pattern) or path.startswith(pattern + "/"):
            return "not needed"
    return None


class Paths:
    """Every file of the backups; the tests point `data`, `hub`, `run` and `mount` at a temporary
    directory."""

    def __init__(self, data: str = DATA, hub: str = HUB_DATA, run: str = RUN, lib: str = LIB, mount: str | None = None, sys_block: str = SYS_BLOCK):
        self.data = data
        self.sys_block = sys_block
        self.ap_address = AP_ADDRESS
        self.marker = data + "/" + TAKEOVER_MARKER
        self.hub = hub
        self.run = run
        self.lib = lib
        self.mount = mount or run + "/stick"
        self.applied = data + "/box/applied.json"
        # The stick this box uses ({uuid, label, boxName, adoptedAt}); absent: none.
        self.known = data + "/box/backup-stick.json"
        # Between runs: the copies as last seen on the stick, the newest good one's marker, the
        # last outcome, when the box last looked.
        self.state = data + "/box/backup-state.json"
        self.takeover = data + "/box/takeover.json"
        self.request = run + "/backup-request.json"
        self.running = run + "/backup-running"
        self.lock = run + "/backup.lock"
        # What the agent learnt of the stick in the port without mounting it twice.
        self.seen = run + "/stick-seen.json"
        # A takeover's one-time key and the backup key it protects: tmpfs, root only, minutes.
        self.offer_identity = run + "/takeover-identity"
        self.offer_at = run + "/takeover-identity.at"
        self.takeover_cipher = run + "/takeover-key.age"
        self.takeover_key = run + "/takeover-key"
        self.staging = hub + "/backup-staging"
        self.scratch = hub + "/takeover-scratch"
        self.store = hub + "/bcentral.sqlite"
        self.backups = hub + "/backups.json"
        self.now_flag = hub + "/backup-now.flag"
        self.stick_flag = hub + "/backup-stick.flag"
        self.stick_result = hub + "/backup-stick-result.json"
        self.offer_flag = hub + "/takeover-offer.flag"
        self.offer = hub + "/takeover-offer.json"
        self.takeover_flag = hub + "/takeover.flag"
        self.takeover_result = hub + "/takeover-result.json"
        self.backup_tool = lib + "/agent/box-backup"

    def in_container(self, path: str) -> str:
        """A path under /data/hub as the hub's container names it."""
        return HUB_CONTAINER_DATA + path[len(self.hub):]


class BackupError(Exception):
    """A run that ends without a copy: the result word of the outcome and the line that says why."""

    def __init__(self, result: str, message: str):
        super().__init__(message)
        self.result = result
        self.message = message


class Refused(Exception):
    """A takeover (or a stick request) refused before anything was written: the file and why."""

    def __init__(self, what: str, why: str, code: str = "takeover_refused"):
        super().__init__(f"{what}: {why}")
        self.code = code


# --- pure rules ---------------------------------------------------------------------------------

def iso(unix: float) -> str:
    return parse.iso(unix)


def unix_of(text) -> float | None:
    if not isinstance(text, str):
        return None
    try:
        return datetime.fromisoformat(text.replace("Z", "+00:00")).timestamp()
    except ValueError:
        return None


def copy_id(at: float, reason: str) -> str:
    return datetime.fromtimestamp(int(at), tz=timezone.utc).strftime("%Y%m%dT%H%M%SZ") + "-" + reason


def keep_of(applied) -> dict:
    """The retention in force: `backups.keep*` of the applied configuration, else the defaults."""
    backups = (applied or {}).get("backups") if isinstance(applied, dict) else None
    backups = backups if isinstance(backups, dict) else {}
    keep = {}
    for key, word in (("keepHours", "hours"), ("keepDays", "days"), ("keepWeeks", "weeks")):
        value = backups.get(key)
        low, high = config.BACKUP_KEEP_RANGES[key]
        ok = isinstance(value, int) and not isinstance(value, bool) and low <= value <= high
        keep[word] = value if ok else config.BACKUP_KEEP_DEFAULTS[key]
    keep["beforeUpdateDays"] = BEFORE_UPDATE_DAYS
    return keep


def recipient_of(applied) -> str | None:
    backups = (applied or {}).get("backups") if isinstance(applied, dict) else None
    value = backups.get("recipient") if isinstance(backups, dict) else None
    return value if isinstance(value, str) and re.fullmatch(config.PATTERNS["AgeRecipient"], value) else None


def decide(stick: bool, newest_good_at: float | None, newest_marker, marker, now: float) -> tuple:
    """The hourly decision, in its order (docs/open-questions.md 3.23): (reason or None, the one
    line the log gets)."""
    if not stick:
        return None, "no stick: nothing copied"
    if newest_good_at is None:
        return "weekly", "weekly: the stick holds no good copy of this box yet"
    age = now - newest_good_at
    if age > WEEK_SECONDS:
        return "weekly", f"weekly: the newest good copy is {int(age // 86400)} days old"
    if marker != newest_marker:
        return "activity", "activity: the journal changed since the newest copy"
    return None, "nothing: the journal is as the newest copy has it"


def retain(copies: list, now: float, keep: dict) -> list:
    """The ids to delete, oldest first. `copies`: {id, at (unix), reason} of the good copies.
    Kept: the newest, whatever its age; every copy of the last `hours` hours; the newest of each
    UTC day for `days` days; the newest of each ISO week for `weeks` weeks; a before-update copy
    for 90 days (it takes no part in the thinning: it is the way back from an update)."""
    ordered = sorted(copies, key=lambda c: (c["at"], c["id"]), reverse=True)
    delete = []
    days_seen, weeks_seen = set(), set()
    for index, copy in enumerate(ordered):
        age = now - copy["at"]
        if copy["reason"] == "before-update":
            if index > 0 and age > keep["beforeUpdateDays"] * 86400:
                delete.append(copy["id"])
            continue
        moment = datetime.fromtimestamp(int(copy["at"]), tz=timezone.utc)
        day = moment.strftime("%Y-%m-%d")
        week = moment.isocalendar()[:2]
        first_of_day, first_of_week = day not in days_seen, week not in weeks_seen
        days_seen.add(day)
        weeks_seen.add(week)
        if index == 0 or age <= keep["hours"] * 3600:
            continue
        if first_of_day and age <= keep["days"] * 86400:
            continue
        if first_of_week and age <= keep["weeks"] * WEEK_SECONDS:
            continue
        delete.append(copy["id"])
    return list(reversed(delete))


def mount_argv(volume: dict, mount: str, uid: int, gid: int, readonly: bool = False) -> list:
    """The one mount command: the stick's own filesystem type, never guessed; nothing on it is a
    device, set-uid or executable; every file is the agent's and nobody else's."""
    options = list(MOUNT_OPTIONS) + [f"uid={uid}", f"gid={gid}", "fmask=0177", "dmask=0077"]
    if readonly:
        options.insert(0, "ro")
    return ["mount", "-t", volume["filesystem"], "-o", ",".join(options), volume["device"], mount]


def find_stick(doc) -> dict | None:
    """The USB stick in lsblk's JSON: the first USB disk by name, with the one partition a usable
    stick has. None when no USB disk is plugged in."""
    devices = doc.get("blockdevices") if isinstance(doc, dict) else None
    disks = sorted((d for d in devices or [] if isinstance(d, dict) and d.get("type") == "disk" and d.get("tran") == "usb"),
                   key=lambda d: str(d.get("name")))
    if not disks:
        return None
    disk = disks[0]
    parts = [c for c in disk.get("children") or [] if isinstance(c, dict) and c.get("type") == "part"]
    volume = {"device": None, "uuid": None, "label": None, "filesystem": disk.get("fstype"), "sizeBytes": _int(disk.get("size")), "reason": None,
              "disk": disk.get("name") if isinstance(disk.get("name"), str) else None}
    if len(parts) != 1:
        volume["reason"] = "partitions"
        return volume
    part = parts[0]
    volume.update(device=part.get("path") or "/dev/" + str(part.get("name")), uuid=part.get("uuid"), label=part.get("label"),
                  filesystem=part.get("fstype"), sizeBytes=_int(part.get("size")))
    if part.get("fstype") not in FILESYSTEMS:
        volume["reason"] = "filesystem"
    elif not isinstance(part.get("uuid"), str) or not part["uuid"]:
        volume["reason"] = "unreadable"
    return volume


def _int(value) -> int | None:
    return value if isinstance(value, int) and not isinstance(value, bool) else None


def sha256_of(path: str) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(CHUNK), b""):
            digest.update(chunk)
    return digest.hexdigest()


def read_manifest(path: str) -> dict | None:
    """A copy's manifest when it is one this version reads: version 1, the three files each with a
    size and a SHA-256, a time and a reason."""
    try:
        with open(path, encoding="utf-8") as f:
            doc = json.load(f)
    except (OSError, ValueError):
        return None
    if not isinstance(doc, dict) or doc.get("version") != 1 or doc.get("reason") not in REASONS or unix_of(doc.get("time")) is None:
        return None
    files = doc.get("files")
    if not isinstance(files, dict) or sorted(files) != sorted(name for name, _ in COPY_FILES):
        return None
    for entry in files.values():
        if not isinstance(entry, dict) or _int(entry.get("sizeBytes")) is None or not isinstance(entry.get("sha256"), str) \
                or re.fullmatch(r"[0-9a-f]{64}", entry["sha256"]) is None:
            return None
    if not isinstance(doc.get("box"), str) or re.fullmatch(config.PATTERNS["BoxName"], doc["box"]) is None:
        return None
    return doc


def copy_of(manifest: dict, identifier: str) -> dict:
    """The contract's BackupCopy from a manifest."""
    counts = manifest.get("counts") if isinstance(manifest.get("counts"), dict) else {}
    return {
        "id": identifier, "at": manifest["time"], "reason": manifest["reason"], "boxName": manifest["box"],
        "sizeBytes": sum(entry["sizeBytes"] for entry in manifest["files"].values()),
        "entries": _int(counts.get("entries")) or 0, "incidents": _int(counts.get("incidents")) or 0, "register": _int(counts.get("register")) or 0,
        "hubVersion": manifest.get("hubVersion") if isinstance(manifest.get("hubVersion"), str) else None,
        "schemaVersion": _int(manifest.get("schemaVersion")),
    }


def tar_member_ok(member: tarfile.TarInfo) -> bool:
    """A member box.age may hold: a file or a directory of BOX_FILES, by a plain relative name."""
    name = member.name
    if name.startswith("/") or ".." in name.split("/") or not (member.isreg() or member.isdir()):
        return False
    return classify(name) == "copied"


# --- a stick at SuperSpeed (P5-19) --------------------------------------------------------------

def usb_speed(disk: str, sys_block: str = SYS_BLOCK) -> int | None:
    """The speed, in Mbit/s, the USB device behind the block device `disk` runs at: the `speed`
    file of its nearest ancestor in sysfs that has one (the USB device: 480 in a black port,
    5000 or 10000 in a blue one). None when no ancestor has the file or it holds no number."""
    top = os.path.realpath(os.path.dirname(sys_block))
    path = os.path.realpath(os.path.join(sys_block, disk))
    while path != top and path.startswith(top + os.sep):
        try:
            with open(os.path.join(path, "speed"), encoding="ascii") as f:
                text = f.read().strip()
        except (OSError, ValueError):
            text = None
        if text is not None:
            try:
                return int(float(text))
            except ValueError:
                return None
        path = os.path.dirname(path)
    return None


# --- the old box on the wifi (P5-19) ------------------------------------------------------------

def iw_ssid(ssid: str) -> str:
    """A network name as `iw` prints it: printable ASCII as it is, a space inside the name as a
    space, every other byte of its UTF-8 as \\xNN."""
    data = ssid.encode("utf-8")
    out = []
    for index, byte in enumerate(data):
        if 0x21 <= byte <= 0x7E and byte != 0x5C:
            out.append(chr(byte))
        elif byte == 0x20 and 0 < index < len(data) - 1:
            out.append(" ")
        else:
            out.append(f"\\x{byte:02x}")
    return "".join(out)


def bssid_of(value) -> str | None:
    """An access point's address as the contract's Bssid spells one (lower-case hex), or None:
    what sysfs holds, what a manifest carries, what a note kept."""
    if not isinstance(value, str):
        return None
    address = value.strip().lower()
    return address if re.fullmatch(BSSID_PATTERN, address) else None


def old_box_bss(scan: str, ssid: str, old: str | None) -> str | None:
    """In the output of `iw dev <interface> scan`: `old` — the address (BSSID) of the old box's
    access point, from the manifest of the copy this box took over from — when an access point
    with that address sends this box's own network name; None otherwise. That is the box this one
    replaced, switched on again: it has the same name, the same wifi and the same passphrase, and
    every device at the table may join it.

    The address decides (P5-24; docs/open-questions.md 4.31): the network name alone raises
    nothing — a neighbour's network may carry it — and neither does the address under another
    name, which is the old box after its factory reset, as it should be. Without an address to
    look for nothing is seen."""
    if old is None:
        return None
    wanted = iw_ssid(ssid)
    bssid = None
    for raw in scan.splitlines():
        if raw.startswith("BSS "):
            match = re.match(r"BSS ([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})(?![0-9A-Fa-f:])", raw)
            bssid = match.group(1).lower() if match else None
            continue
        # The access point's own name is the line one tab in; deeper lines are its elements'.
        if bssid == old and raw.startswith("\tSSID: ") and raw[len("\tSSID: "):] == wanted:
            return bssid
    return None


# --- the takeover's switch (P5-19) --------------------------------------------------------------
# A takeover replaces /data's content, and a power cut must never leave half of each. So the new
# content is complete in /data/.takeover-<stamp>/ before anything is touched; the switch is a
# numbered list of renames inside /data (one filesystem: each is atomic), the old content going to
# /data/.before-takeover-<stamp>/; and the list, with the number of the last finished step, is in
# a marker file from before the first rename until after the last. Whoever finds the marker — the
# agent, or box-data at the next boot (`box-backup takeover-finish`) — finishes the list from
# that step. Before the marker the box is what it was; after it, it becomes the restored box.

def fsync_dir(path: str) -> None:
    """A rename is on the disk when its directory is."""
    if not hasattr(os, "O_DIRECTORY"):
        return
    try:
        fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY)
    except OSError:
        return
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def switch_steps(data: str, stamp: str) -> list:
    """The switch as a numbered list: what must go that nothing replaces, then for everything the
    staged directory holds — in SWITCH_ORDER, the note that says "done" last — the old one out
    (`out`) and the new one in (`in`). Paths are relative to /data."""
    staged, before = STAGED_PREFIX + stamp, BEFORE_PREFIX + stamp
    steps = []

    def step(kind: str, source: str, target: str) -> None:
        steps.append({"n": len(steps) + 1, "kind": kind, "from": source, "to": target})

    for name in SWITCH_AWAY:
        step("out", name, f"{before}/{name}")
    for name in SWITCH_ORDER:
        if os.path.lexists(os.path.join(data, staged, *name.split("/"))):
            step("out", name, f"{before}/{name}")
            step("in", f"{staged}/{name}", name)
    return steps


def _relative(name) -> bool:
    return isinstance(name, str) and name != "" and not name.startswith("/") and all(part not in ("", ".", "..") for part in name.split("/"))


def read_marker(data: str) -> dict | None:
    """The marker of a switch under way; None when there is none. ValueError for a file that is
    not a marker — it is written whole and renamed into place, so that is no torn write."""
    try:
        with open(os.path.join(data, TAKEOVER_MARKER), encoding="utf-8") as f:
            doc = json.load(f)
    except FileNotFoundError:
        return None
    stamp = doc.get("stamp") if isinstance(doc, dict) else None
    steps = doc.get("steps") if isinstance(doc, dict) else None
    done = _int(doc.get("done")) if isinstance(doc, dict) else None
    if not isinstance(stamp, str) or re.fullmatch(r"[0-9]{8}T[0-9]{6}Z", stamp) is None or not isinstance(steps, list) or done is None or not 0 <= done <= len(steps):
        raise ValueError(f"{TAKEOVER_MARKER} is not a takeover's marker")
    staged, before = STAGED_PREFIX + stamp + "/", BEFORE_PREFIX + stamp + "/"
    for step in steps:
        ok = isinstance(step, dict) and _relative(step.get("from")) and _relative(step.get("to")) and (
            (step.get("kind") == "out" and step["to"] == before + step["from"])
            or (step.get("kind") == "in" and step["from"] == staged + step["to"]))
        # Only what the switch is about: nothing else under /data is ever a step's (the host
        # keys, the log, Docker's directory), whatever a file named like the marker says.
        if not ok or (step["from"] if step["kind"] == "out" else step["to"]) not in SWITCH_ORDER + SWITCH_AWAY:
            raise ValueError(f"{TAKEOVER_MARKER} holds a step that is no step of a takeover")
    return doc


def write_marker(data: str, doc: dict) -> None:
    path = os.path.join(data, TAKEOVER_MARKER)
    fd = os.open(path + ".tmp", os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(fd, "w", encoding="utf-8") as f:
        json.dump(doc, f, ensure_ascii=False, separators=(",", ":"))
        f.write("\n")
        f.flush()
        os.fsync(f.fileno())
    os.replace(path + ".tmp", path)
    fsync_dir(data)


def finish_switch(data: str, log, checkpoint=None) -> bool:
    """The list of the marker, from the step after the last finished one to its end; then the
    marker is removed. True when there was a marker. Every step is safe to repeat: a source that
    is gone was moved already; an old file is never moved out twice (what stands in its place
    then is the new one); the marker says a step is finished only after its rename is on the
    disk. `checkpoint` is told after each step (a test stops the process there)."""
    marker = read_marker(data)
    if marker is None:
        return False
    steps = marker["steps"]
    # What the box held goes here: its store and its secrets, root's alone.
    os.makedirs(os.path.join(data, BEFORE_PREFIX + marker["stamp"]), mode=0o700, exist_ok=True)
    for index in range(marker["done"], len(steps)):
        step = steps[index]
        source = os.path.join(data, *step["from"].split("/"))
        target = os.path.join(data, *step["to"].split("/"))
        if os.path.lexists(source) and not (step["kind"] == "out" and os.path.lexists(target)):
            os.makedirs(os.path.dirname(target), mode=0o700, exist_ok=True)
            if os.path.isdir(target) and not os.path.islink(target):
                # Something made the directory again between its two steps: it goes aside too.
                aside = os.path.join(data, BEFORE_PREFIX + marker["stamp"], f"{step['to']}.again-{step['n']}")
                os.makedirs(os.path.dirname(aside), mode=0o700, exist_ok=True)
                os.replace(target, aside)
            os.replace(source, target)
            fsync_dir(os.path.dirname(source))
            fsync_dir(os.path.dirname(target))
        marker["done"] = index + 1
        write_marker(data, marker)
        if checkpoint is not None:
            checkpoint(f"step-{index + 1}")
    os.remove(os.path.join(data, TAKEOVER_MARKER))
    fsync_dir(data)
    log(f"the takeover's switch is finished: {len(steps)} steps, the last of them now")
    if checkpoint is not None:
        checkpoint("marker-removed")
    return True


def leftovers(data: str) -> list:
    """What a takeover leaves beside the new content: the old content, and the emptied staging."""
    try:
        return sorted(name for name in os.listdir(data) if name.startswith((STAGED_PREFIX, BEFORE_PREFIX)))
    except OSError:
        return []


# --- the files and facts both sides share -------------------------------------------------------

class Box:
    SERVICE = "box-backup.service"

    def __init__(self, system, paths: Paths | None = None, log=None):
        self.system = system
        self.paths = paths or Paths()
        self.log = log or (lambda text: print(f"box-backup: {text}", flush=True))
        # The disk whose USB speed could not be read, said once.
        self.speed_said = None

    def read_json(self, path: str):
        text = self.system.read_text(path)
        if text is None:
            return None
        try:
            return json.loads(text)
        except ValueError:
            return None

    def write_json(self, path: str, doc, mode: int = 0o644) -> None:
        self.system.write_text(path, json.dumps(doc, ensure_ascii=False, separators=(",", ":")) + "\n", mode)

    def applied(self):
        doc = self.read_json(self.paths.applied)
        return doc if isinstance(doc, dict) else None

    def box_name(self) -> str | None:
        applied = self.applied()
        name = ((applied or {}).get("association") or {}).get("boxName") if applied else None
        return name if isinstance(name, str) and re.fullmatch(config.PATTERNS["BoxName"], name) else None

    def known(self) -> dict | None:
        doc = self.read_json(self.paths.known)
        return doc if isinstance(doc, dict) and isinstance(doc.get("uuid"), str) else None

    def state(self) -> dict:
        doc = self.read_json(self.paths.state)
        return doc if isinstance(doc, dict) else {}

    def hub(self, *args: str, timeout: float = 600):
        """One command of the hub's CLI, in the hub's container."""
        return self.system.run(["docker", "exec", HUB_CONTAINER, "dotnet", "bcentral.dll", *args], timeout=timeout)

    def hub_info(self, data: str | None = None) -> dict:
        args = ["backup-info"] + (["--data", data] if data else [])
        result = self.hub(*args, timeout=120)
        if result.code != 0:
            raise BackupError("failed", f"the hub did not say what the journal holds: {result.first_line}")
        try:
            info = json.loads(result.out)
        except ValueError:
            info = None
        if not isinstance(info, dict) or not isinstance(info.get("marker"), str) or not isinstance(info.get("associationId"), str):
            raise BackupError("failed", "the hub's backup-info is not what this agent reads")
        return info

    # --- the stick --------------------------------------------------------------------------

    def stick(self) -> dict | None:
        result = self.system.run(LSBLK)
        if result.code != 0:
            return None
        try:
            volume = find_stick(json.loads(result.out))
        except ValueError:
            return None
        if volume is None:
            return None
        # The speed the stick runs at (P5-19): at SuperSpeed it is refused before anything else
        # is asked of it — never mounted, never adopted, never written. A speed that cannot be
        # read is said once and allowed.
        disk = volume["disk"]
        speed = usb_speed(disk, self.paths.sys_block) if disk is not None and re.fullmatch(r"[A-Za-z0-9]+", disk) else None
        if speed is None:
            if disk != self.speed_said:
                self.speed_said = disk
                self.log(f"the USB speed of the stick ({disk}) is not known: no `speed` above {self.paths.sys_block}/{disk}; it is used all the same")
        elif speed >= SUPERSPEED_MBPS:
            volume["reason"] = "superspeed"
        return volume

    def mount(self, volume: dict, readonly: bool = False) -> None:
        os.makedirs(self.paths.mount, exist_ok=True)
        result = self.system.run(mount_argv(volume, self.paths.mount, os.getuid() if hasattr(os, "getuid") else 0, os.getgid() if hasattr(os, "getgid") else 0, readonly), timeout=60)
        if result.code != 0:
            raise BackupError("failed", f"the stick could not be mounted: {result.first_line}")

    def unmount(self) -> None:
        """Everything on its way to the stick is written out, then it is unmounted: it can be
        pulled the moment the run is over."""
        self.system.run(["sync"], timeout=300)
        result = self.system.run(["umount", self.paths.mount], timeout=300)
        if result.code != 0:
            self.log(f"the stick was not unmounted: {result.first_line}")

    def free_bytes(self) -> int | None:
        stat = self.system.statvfs(self.paths.mount)
        return stat.f_bavail * stat.f_frsize if stat is not None else None

    def stick_json(self) -> dict | None:
        try:
            with open(os.path.join(self.paths.mount, STICK_DIR, STICK_JSON), encoding="utf-8") as f:
                doc = json.load(f)
        except (OSError, ValueError):
            return None
        return doc if isinstance(doc, dict) else None

    def copies_on_stick(self, box: str | None = None) -> list:
        """The complete copies on the mounted stick, newest first — of one box, or of every box."""
        root = os.path.join(self.paths.mount, STICK_DIR)
        found = []
        try:
            boxes = [box] if box else sorted(os.listdir(root))
        except OSError:
            return []
        for name in boxes:
            folder = os.path.join(root, name)
            if re.fullmatch(config.PATTERNS["BoxName"], name) is None or not os.path.isdir(folder):
                continue
            for identifier in sorted(os.listdir(folder)):
                copy = os.path.join(folder, identifier)
                if re.fullmatch(COPY_ID_PATTERN, identifier) is None or not os.path.isfile(os.path.join(copy, DONE)):
                    continue
                manifest = read_manifest(os.path.join(copy, MANIFEST))
                if manifest is not None and manifest["box"] == name:
                    found.append(dict(copy_of(manifest, identifier), marker=manifest.get("marker")))
        return sorted(found, key=lambda c: (c["at"], c["id"]), reverse=True)

    def remember(self, volume: dict, copies: list, **changes) -> dict:
        """What the box knows of its stick between runs (no mount needed to answer the portal)."""
        state = self.state()
        newest = copies[0] if copies else None
        state.update(stickUuid=volume["uuid"], freeBytes=self.free_bytes(),
                     copies=[{k: v for k, v in copy.items() if k != "marker"} for copy in copies],
                     newestGoodAt=newest["at"] if newest else None, newestMarker=newest.get("marker") if newest else None)
        state.update(changes)
        self.write_json(self.paths.state, state, 0o600)
        return state

    def running(self) -> bool:
        at = self.system.mtime(self.paths.running)
        return at is not None and self.system.now() - at < RUNNING_STALE_SECONDS


# --- one run (box-backup.service) ---------------------------------------------------------------

class Run(Box):
    """`box-backup run`: decide, copy, thin. One line in the log says what was decided and why."""

    def run(self, reason: str | None = None) -> dict:
        paths = self.paths
        lock = self.take_lock()
        if lock is False:
            self.log("another run holds the stick; this one does nothing")
            return {"at": iso(self.system.now()), "result": "nothing", "reason": None, "copy": None, "sizeBytes": None, "message": "another backup was running"}
        self.system.write_text(paths.running, iso(self.system.now()) + "\n", 0o644)
        try:
            outcome = self.once(reason)
            # "Back up now" pressed while this run was at work: one more, as asked.
            request = self.read_json(paths.request)
            while isinstance(request, dict) and request.get("reason") in REASONS:
                self.system.remove(paths.request)
                outcome = self.once(request["reason"])
                request = self.read_json(paths.request)
            return outcome
        finally:
            self.system.remove(paths.running)
            if lock not in (None, False):
                os.close(lock)

    def take_lock(self):
        if fcntl is None:
            return None
        os.makedirs(os.path.dirname(self.paths.lock), exist_ok=True)
        fd = os.open(self.paths.lock, os.O_WRONLY | os.O_CREAT, 0o600)
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            os.close(fd)
            return False
        return fd

    def once(self, reason: str | None) -> dict:
        now = self.system.now()
        outcome = {"at": iso(now), "result": "failed", "reason": reason, "copy": None, "sizeBytes": None, "message": None}
        try:
            outcome.update(self.work(reason, now))
        except BackupError as error:
            outcome.update(result=error.result, message=error.message)
        except (OSError, ValueError, tarfile.TarError) as error:
            outcome.update(result="failed", message=str(error))
        self.log(outcome["message"] if outcome["result"] in ("ok", "nothing", "no_stick") else f"{outcome['result']}: {outcome['message']}")
        state = self.state()
        state.update(last=outcome, lastCheckAt=outcome["at"])
        self.write_json(self.paths.state, state, 0o600)
        return outcome

    def work(self, forced: str | None, now: float) -> dict:
        paths = self.paths
        applied = self.applied()
        volume = self.stick()
        known = self.known()
        if volume is None:
            raise BackupError("no_stick", decide(False, None, None, None, now)[1])
        if volume["reason"] == "superspeed":
            raise BackupError("no_stick", f"refused: superspeed — the stick is not used: {SUPERSPEED_WORDS}; nothing was written")
        if volume["reason"] is not None:
            raise BackupError("no_stick", f"no stick: the one in the port cannot be used ({volume['reason']})")
        if known is None or known["uuid"] != volume["uuid"]:
            raise BackupError("no_stick", "no stick: the one in the port is not the stick this box was told to use")
        recipient = recipient_of(applied)
        box = self.box_name()
        if recipient is None or box is None:
            raise BackupError("no_key", "this box has no backup key; nothing can be encrypted")
        info = self.hub_info()

        state = self.state()
        cached = state.get("stickUuid") == volume["uuid"] and isinstance(state.get("copies"), list)
        reason, line = forced, None
        if forced is None and cached:
            reason, line = decide(True, unix_of(state.get("newestGoodAt")), state.get("newestMarker"), info["marker"], now)
            if reason is None:
                return {"result": "nothing", "message": line}

        self.mount(volume)
        try:
            mine = self.stick_json()
            if mine is None or mine.get("associationId") != info["associationId"] or mine.get("boxName") != box:
                raise BackupError("no_stick", "no stick: the one in the port is adopted by another box or association; nothing was written")
            folder = os.path.join(paths.mount, STICK_DIR, box)
            os.makedirs(folder, exist_ok=True)
            self.sweep(folder)
            copies = self.copies_on_stick(box)
            if forced is None:
                newest = copies[0] if copies else None
                reason, line = decide(True, unix_of(newest["at"]) if newest else None, newest.get("marker") if newest else None, info["marker"], now)
                if reason is None:
                    self.remember(volume, copies)
                    return {"result": "nothing", "message": line}
            elif forced == "manual":
                line = "manual: asked for from the portal"
            else:
                line = f"{forced}: before the update is installed"
            identifier, size = self.copy(volume, folder, box, reason, recipient, info, now, keep_of(applied))
            copies = self.copies_on_stick(box)
            for old in retain([{"id": c["id"], "at": unix_of(c["at"]), "reason": c["reason"]} for c in copies], now, keep_of(applied)):
                shutil.rmtree(os.path.join(folder, old), ignore_errors=True)
                self.log(f"deleted {old}: beyond what the box keeps")
            copies = self.copies_on_stick(box)
            self.remember(volume, copies)
            return {"result": "ok", "reason": reason, "copy": identifier, "sizeBytes": size, "message": f"{line}; wrote {identifier} ({size} bytes), read back and compared"}
        finally:
            self.unmount()
            shutil.rmtree(paths.staging, ignore_errors=True)

    def sweep(self, folder: str) -> None:
        """A copy without `.done` was cut off (the stick pulled, the power gone): deleted before
        anything else, so it is never taken for a copy and never fills the stick."""
        for name in sorted(os.listdir(folder)):
            path = os.path.join(folder, name)
            if os.path.isdir(path) and not os.path.isfile(os.path.join(path, DONE)):
                shutil.rmtree(path, ignore_errors=True)
                self.log(f"deleted {name}: an incomplete copy (no {DONE})")

    def copy(self, volume: dict, folder: str, box: str, reason: str, recipient: str, info: dict, now: float, keep: dict) -> tuple:
        paths = self.paths
        # 1. the plain files, on /data: the hub's two and the facts, then the box's own tar
        shutil.rmtree(paths.staging, ignore_errors=True)
        identifier = copy_id(now, reason)
        while os.path.exists(os.path.join(folder, identifier)):
            now += 1
            identifier = copy_id(now, reason)
        staging = os.path.join(paths.staging, identifier)
        made = self.hub("backup-set", paths.in_container(staging))
        if made.code != 0:
            raise BackupError("failed", f"the hub did not write the copy's files: {made.first_line}")
        try:
            with open(os.path.join(staging, INFO_FILE), encoding="utf-8") as f:
                info = json.load(f)
        except (OSError, ValueError) as error:
            raise BackupError("failed", f"the hub's {INFO_FILE} was not read: {error}") from error
        self.box_tar(os.path.join(staging, BOX_TAR))

        # 2. encrypted beside them; only ciphertext ever goes to the stick
        files = {}
        for name, plain in COPY_FILES:
            target = os.path.join(staging, name)
            result = self.system.run(["age", "--encrypt", "--recipient", recipient, "--output", target, os.path.join(staging, plain)], timeout=1800)
            if result.code != 0:
                raise BackupError("failed", f"{name} was not encrypted: {result.first_line}")
            files[name] = {"sizeBytes": os.path.getsize(target), "sha256": sha256_of(target)}
        size = sum(entry["sizeBytes"] for entry in files.values())
        manifest = {
            "version": 1, "box": box, "associationId": info.get("associationId"), "hubId": info.get("hubId"),
            "time": iso(now), "reason": reason, "hubVersion": info.get("hubVersion"), "schemaVersion": info.get("schemaVersion"),
            "counts": {"entries": info.get("entries"), "incidents": info.get("incidents"), "register": info.get("register")},
            "devices": info.get("devices"), "marker": info.get("marker"), "files": files,
            # This box's own access point's address (P5-24): the box that takes over from this
            # copy watches the wifi for it. None when the adapter is not there to say.
            "apBssid": bssid_of(self.system.read_text(paths.ap_address)),
        }

        # 3. room: thin first, and when that is not enough the stick is full — nothing is written
        needed = size + SPACE_MARGIN_BYTES
        free = self.free_bytes()
        if free is not None and free < needed:
            copies = self.copies_on_stick(box)
            for old in retain([{"id": c["id"], "at": unix_of(c["at"]), "reason": c["reason"]} for c in copies], now, keep):
                shutil.rmtree(os.path.join(folder, old), ignore_errors=True)
                self.log(f"deleted {old}: beyond what the box keeps (room for the next copy)")
            free = self.free_bytes()
            if free is not None and free < needed:
                raise BackupError("stick_full", f"the stick has {free // (1024 * 1024)} MB free and the copy needs {needed // (1024 * 1024)} MB; every copy left is one the box keeps")

        # 4. onto the stick; unmount and mount again, so the read-back reads the stick, not memory
        target = os.path.join(folder, identifier)
        try:
            os.makedirs(target)
            for name, _ in COPY_FILES:
                self.put(os.path.join(staging, name), os.path.join(target, name))
            with open(os.path.join(target, MANIFEST), "w", encoding="utf-8", newline="\n") as f:
                json.dump(manifest, f, ensure_ascii=False, indent=2)
                f.write("\n")
                f.flush()
                os.fsync(f.fileno())
        except OSError as error:
            shutil.rmtree(target, ignore_errors=True)
            if getattr(error, "errno", None) == 28:  # ENOSPC
                raise BackupError("stick_full", "the stick ran out of room while the copy was written; the copy was removed") from error
            raise BackupError("failed", f"the copy was not written: {error}") from error
        self.unmount()
        self.mount(volume)
        for name, _ in COPY_FILES:
            try:
                read = sha256_of(os.path.join(target, name))
            except OSError as error:
                read = str(error)
            if read != files[name]["sha256"]:
                shutil.rmtree(target, ignore_errors=True)
                raise BackupError("failed", f"{name} read back from the stick is not what was written; the copy was removed")
        with open(os.path.join(target, DONE), "w", encoding="utf-8", newline="\n") as f:
            f.write(iso(self.system.now()) + "\n")
            f.flush()
            os.fsync(f.fileno())
        return identifier, size

    @staticmethod
    def put(source: str, target: str) -> None:
        with open(source, "rb") as src, open(target, "wb") as dst:
            shutil.copyfileobj(src, dst, CHUNK)
            dst.flush()
            os.fsync(dst.fileno())

    def box_tar(self, target: str) -> None:
        """BOX_FILES as one tar, names relative to /data; what is not there is not there (a box
        without SSH keys has no authorized_keys)."""
        fd = os.open(target, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
        with os.fdopen(fd, "wb") as raw, tarfile.open(fileobj=raw, mode="w") as tar:
            for name in BOX_FILES:
                path = os.path.join(self.paths.data, *name.split("/"))
                if os.path.exists(path):
                    tar.add(path, arcname=name, recursive=True, filter=lambda member: member if member.isreg() or member.isdir() else None)


# --- the agent's side ---------------------------------------------------------------------------

class Backups(Box):
    """What box_agent.py does about backups between its other work. `mode` and `presence_open`
    are the agent's own reading of the box's mode and the presence window — the agent does not
    take the hub's word for either; `apply_restored` re-applies a restored configuration."""

    def __init__(self, system, paths: Paths | None = None, log=None, mode=None, presence_open=None, apply_restored=None, wifi=None):
        super().__init__(system, paths, log)
        self.mode = mode or (lambda: "operational")
        self.presence_open = presence_open or (lambda now: False)
        self.apply_restored = apply_restored or (lambda: None)
        # The agent's own wifi for the watch for an old box (P5-19): (the uplink's adapter, this
        # box's network name, its own access point's addresses), or None without an adapter.
        self.wifi = wifi or (lambda: None)
        self.old_box_next = None
        self.leftovers_at = None
        # A test stops the process at the takeover's named points; nothing on a box.
        self.on_checkpoint = None
        self.looked_at = None
        self.published = None
        self.pending_takeover = None
        self.warned = None

    # --- what the portal sees -----------------------------------------------------------------

    def stick_block(self, volume: dict | None, known: dict | None, state: dict) -> dict | None:
        """The contract's BackupStick for what is in the port, without mounting what the box
        already knows: its own stick by its filesystem id, any other from one read-only look."""
        if volume is None:
            return None
        block = {"state": "refused" if volume["reason"] == "superspeed" else "unusable", "reason": volume["reason"], "label": volume["label"], "filesystem": volume["filesystem"],
                 "sizeBytes": volume["sizeBytes"], "freeBytes": None, "boxName": None, "adoptedAt": None}
        if volume["reason"] is not None:
            return block
        if known is not None and known["uuid"] == volume["uuid"]:
            block.update(state="adopted", boxName=known.get("boxName"), adoptedAt=known.get("adoptedAt"),
                         freeBytes=state.get("freeBytes") if state.get("stickUuid") == volume["uuid"] else None)
            return block
        seen = self.read_json(self.paths.seen)
        if not isinstance(seen, dict) or seen.get("uuid") != volume["uuid"]:
            seen = self.look(volume)
        block.update(state=seen["state"], reason=seen.get("reason"), boxName=seen.get("boxName"), adoptedAt=seen.get("adoptedAt"), freeBytes=seen.get("freeBytes"))
        return block

    def look(self, volume: dict) -> dict:
        """One read-only mount of a stick the box does not know: is it nobody's or somebody's."""
        seen = {"uuid": volume["uuid"], "state": "unusable", "reason": "unreadable", "boxName": None, "adoptedAt": None, "freeBytes": None}
        try:
            self.mount(volume, readonly=True)
        except BackupError as error:
            self.log(error.message)
        else:
            try:
                mine = self.stick_json()
                seen.update(state="new" if mine is None else "foreign", reason=None, freeBytes=self.free_bytes())
                if mine is not None:
                    name = mine.get("boxName")
                    seen.update(boxName=name if isinstance(name, str) else None, adoptedAt=mine.get("adoptedAt") if unix_of(mine.get("adoptedAt")) else None)
            finally:
                self.unmount()
        self.write_json(self.paths.seen, seen, 0o600)
        return seen

    def listing(self, now: float) -> dict:
        """The contract's BoxBackups."""
        applied = self.applied()
        state = self.state()
        known = self.known()
        volume = self.stick()
        mine = known is not None and state.get("stickUuid") == known["uuid"]
        last = state.get("last")
        checked = unix_of(state.get("lastCheckAt"))
        return {
            "recipient": recipient_of(applied),
            "known": known is not None,
            "stick": self.stick_block(volume, known, state),
            "copies": state.get("copies") if mine and isinstance(state.get("copies"), list) else [],
            "last": last if isinstance(last, dict) and last.get("result") in RESULTS else None,
            "newestGoodAt": state.get("newestGoodAt") if mine else None,
            "nextCheckAt": iso(checked + CHECK_SECONDS) if checked is not None else None,
            "running": self.running() or self.system.exists(self.paths.request),
            "keep": keep_of(applied),
        }

    def block(self, now: float) -> dict:
        """The `backup` block of status.json (the contract's BackupStatus)."""
        doc = self.published or self.listing(now)
        stick = doc["stick"]
        adopted = stick is not None and stick["state"] == "adopted"
        block = {
            "stick": {"present": adopted, "known": doc["known"], "label": stick["label"] if stick else None, "freeBytes": stick["freeBytes"] if adopted else None,
                      # `refused: superspeed` (P5-19): a stick is in the port and the box will not use it there.
                      "refused": stick["reason"] if stick is not None and stick["state"] == "refused" else None},
            "last": doc["last"], "newestGoodAt": doc["newestGoodAt"], "nextCheckAt": doc["nextCheckAt"],
            "copies": len(doc["copies"]), "running": doc["running"], "at": iso(now),
        }
        takeover = self.read_json(self.paths.takeover)
        if isinstance(takeover, dict) and takeover.get("state") in TAKEOVER_STATES:
            seen, bssid = takeover.get("oldBoxSeenAt"), takeover.get("oldBoxBssid")
            previous_box = takeover.get("box")
            block["takeover"] = {"state": takeover["state"], "copy": takeover.get("copy"), "message": takeover.get("message"),
                                 # The box this one replaced, seen on the wifi since (P5-19).
                                 "oldBoxSeenAt": seen if unix_of(seen) is not None else None,
                                 "oldBoxBssid": bssid if isinstance(bssid, str) and re.fullmatch(BSSID_PATTERN, bssid) else None,
                                 # Whether the old box can be known on the wifi at all (P5-24).
                                 "oldBoxWatched": self.old_box_address(takeover) is not None,
                                 # The box the copy is of, from its manifest (P5-25): Settings → Box names it.
                                 "previousBoxName": previous_box if isinstance(previous_box, str) and re.fullmatch(config.PATTERNS["BoxName"], previous_box) else None}
        return block

    def old_box_address(self, takeover: dict) -> str | None:
        """The address the watch for the old box looks for: the access point's address the copy's
        manifest carried, kept in the takeover's note. None — nothing is watched for — when the
        copy carried none, and when it is this box's own access point's address (the old box's
        wifi adapter was moved into this one: the old box cannot send with it, and this box's own
        beacon must not be taken for it)."""
        old = bssid_of(takeover.get("oldBoxApBssid"))
        wifi = self.wifi()
        if old is None or (wifi is not None and old in wifi[2]):
            return None
        return old

    def publish(self, now: float) -> bool:
        doc = self.listing(now)
        changed = doc != self.published
        if changed:
            self.published = doc
            self.write_json(self.paths.backups, doc)
        return changed

    # --- the loop -----------------------------------------------------------------------------

    def start(self) -> None:
        self.publish(self.system.now())

    def tick(self, now: float) -> bool:
        """One look. True when the status should be written now."""
        changed = False
        if self.system.exists(self.paths.marker):
            # A switch that an error stopped: forward again, from the step it reached.
            changed = self.resume(apply=True)
        if self.pending_takeover is not None:
            pending, self.pending_takeover = self.pending_takeover, None
            self.restore(pending)
            changed = True
        changed = self.watch_old_box(now) or changed
        self.clear_leftovers(now)
        asked = self.system.read_text(self.paths.now_flag)
        if asked is not None:
            self.system.remove(self.paths.now_flag)
            self.write_json(self.paths.request, {"reason": "manual", "requestId": asked.strip(), "at": iso(now)}, 0o600)
            self.log(f"backup asked for by the hub: starting {self.SERVICE}")
            self.system.run(["systemctl", "start", "--no-block", self.SERVICE])
            changed = True
        for flag, result, take in ((self.paths.stick_flag, self.paths.stick_result, self.take_stick),
                                   (self.paths.offer_flag, self.paths.offer, self.take_offer),
                                   (self.paths.takeover_flag, self.paths.takeover_result, self.take_takeover)):
            request = self.system.read_text(flag)
            if request is not None:
                self.system.remove(flag)
                self.write_json(result, take(request, now))
                changed = True
        return self.publish(now) or changed

    @staticmethod
    def _request(text: str) -> tuple:
        try:
            doc = json.loads(text)
        except ValueError:
            doc = None
        doc = doc if isinstance(doc, dict) else {}
        return doc.get("requestId"), doc

    # --- use and forget -----------------------------------------------------------------------

    def take_stick(self, request: str, now: float) -> dict:
        """The portal's "Use this stick" and "Forget this stick". Use writes one small file onto a
        stick that is nobody's; it never formats, and never touches a stick another box adopted."""
        request_id, doc = self._request(request)
        answer = {"requestId": request_id, "accepted": False, "code": None, "reason": None, "at": iso(now)}

        def refuse(code: str, reason: str) -> dict:
            answer["code"], answer["reason"] = code, reason
            self.log(f"stick request refused: {reason}")
            return answer

        action = doc.get("action")
        if action == "forget":
            if self.known() is None:
                return refuse("stick_refused", "this box uses no stick")
            self.system.remove(self.paths.known)
            self.system.remove(self.paths.seen)
            state = self.state()
            for key in ("stickUuid", "copies", "newestGoodAt", "newestMarker", "freeBytes"):
                state.pop(key, None)
            self.write_json(self.paths.state, state, 0o600)
            self.log("the backup stick was forgotten; nothing on it was changed")
            answer["accepted"] = True
            self.publish(now)
            return answer
        if action != "use":
            return refuse("stick_refused", "not a stick request")
        volume = self.stick()
        if volume is None:
            return refuse("no_stick", "no stick is plugged in")
        if volume["reason"] == "superspeed":
            return refuse("stick_refused", f"the stick is not used: {SUPERSPEED_WORDS}; nothing was written to it")
        if volume["reason"] is not None:
            why = {"filesystem": f"it is {volume['filesystem'] or 'not formatted'}, not FAT32 or exFAT", "partitions": "it does not have exactly one partition",
                   "unreadable": "it could not be read"}[volume["reason"]]
            return refuse("stick_refused", f"the stick cannot be used: {why}; the box never formats a stick")
        box = self.box_name()
        if box is None:
            return refuse("stick_refused", "this box has no configuration yet")
        try:
            info = self.hub_info()
            self.mount(volume)
        except BackupError as error:
            return refuse("stick_refused", error.message)
        try:
            mine = self.stick_json()
            if mine is not None and (mine.get("associationId") != info["associationId"] or mine.get("boxName") != box):
                return refuse("stick_refused", f"the stick belongs to box '{mine.get('boxName')}'" + (" of another association" if mine.get("associationId") != info["associationId"] else "")
                              + "; it is shown, never written")
            adopted_at = mine.get("adoptedAt") if mine is not None and unix_of(mine.get("adoptedAt")) else iso(now)
            if mine is None:
                folder = os.path.join(self.paths.mount, STICK_DIR)
                os.makedirs(folder, exist_ok=True)
                with open(os.path.join(folder, STICK_JSON), "w", encoding="utf-8", newline="\n") as f:
                    json.dump({"version": 1, "associationId": info["associationId"], "boxName": box, "hubId": info.get("hubId"), "adoptedAt": adopted_at}, f, indent=2)
                    f.write("\n")
                    f.flush()
                    os.fsync(f.fileno())
            self.write_json(self.paths.known, {"uuid": volume["uuid"], "label": volume["label"], "boxName": box, "adoptedAt": adopted_at}, 0o600)
            self.remember(volume, self.copies_on_stick(box))
        except OSError as error:
            return refuse("stick_refused", f"the stick could not be written: {error}")
        finally:
            self.unmount()
        self.system.remove(self.paths.seen)
        self.log(f"the stick {volume['label'] or volume['uuid']} is this box's backup stick now")
        answer["accepted"] = True
        self.publish(now)
        return answer

    # --- the takeover -------------------------------------------------------------------------

    def takeover_allowed(self, now: float) -> str | None:
        if self.mode() != "setup":
            return "this box is set up; only a box in setup mode takes over from a backup"
        if not self.presence_open(now):
            return "the box's button was not pressed within the last ten minutes"
        return None

    def take_offer(self, request: str, now: float) -> dict:
        """The wizard's first screen asks what the stick holds. The answer carries a one-time age
        recipient made here: the browser encrypts the backup key to it, because the setup wifi is
        plain HTTP. Its private half stays on tmpfs, root only, for ten minutes."""
        request_id = request.strip()
        answer = {"requestId": request_id, "recipient": None, "stick": None, "copies": []}
        if self.takeover_allowed(now) is not None:
            return answer
        paths = self.paths
        self.system.remove(paths.offer_identity)
        made = self.system.run(["age-keygen", "--output", paths.offer_identity], timeout=30)
        shown = self.system.run(["age-keygen", "-y", paths.offer_identity], timeout=30) if made.code == 0 else made
        recipient = shown.out.strip()
        if shown.code != 0 or re.fullmatch(config.PATTERNS["AgeRecipient"], recipient) is None:
            self.log(f"no one-time key for a takeover: {shown.first_line}")
            return answer
        os.chmod(paths.offer_identity, 0o600)
        self.system.write_text(paths.offer_at, f"{now}\n", 0o600)
        answer["recipient"] = recipient
        volume = self.stick()
        if volume is None:
            return answer
        block = {"state": "refused" if volume["reason"] == "superspeed" else "unusable", "reason": volume["reason"], "label": volume["label"], "filesystem": volume["filesystem"],
                 "sizeBytes": volume["sizeBytes"], "freeBytes": None, "boxName": None, "adoptedAt": None}
        answer["stick"] = block
        if volume["reason"] is not None:
            return answer
        try:
            self.mount(volume, readonly=True)
        except BackupError as error:
            self.log(error.message)
            block["reason"] = "unreadable"
            return answer
        try:
            mine = self.stick_json()
            block.update(state="new" if mine is None else "foreign", freeBytes=self.free_bytes())
            if mine is not None:
                block.update(boxName=mine.get("boxName") if isinstance(mine.get("boxName"), str) else None,
                             adoptedAt=mine.get("adoptedAt") if unix_of(mine.get("adoptedAt")) else None)
            answer["copies"] = [{k: v for k, v in copy.items() if k != "marker"} for copy in self.copies_on_stick()]
        finally:
            self.unmount()
        return answer

    def set_takeover(self, state: str, copy, message) -> None:
        self.write_json(self.paths.takeover, {"state": state, "copy": copy, "message": message, "at": iso(self.system.now())})

    def forget_keys(self) -> None:
        for path in (self.paths.offer_identity, self.paths.offer_at, self.paths.takeover_cipher, self.paths.takeover_key):
            self.system.remove(path)

    def take_takeover(self, request: str, now: float) -> dict:
        """Step 1 of a takeover, all of it before the hub is answered: the key opens every file,
        every hash is the manifest's, the store is whole and this hub can open it. A refusal names
        the file; nothing on the box has changed."""
        request_id, doc = self._request(request)
        answer = {"requestId": request_id, "accepted": False, "code": None, "reason": None, "at": iso(now)}
        paths = self.paths
        copy, box = doc.get("copy"), doc.get("boxName")
        try:
            why = self.takeover_allowed(now)
            if why is not None:
                raise Refused("takeover", why)
            if not isinstance(copy, str) or re.fullmatch(COPY_ID_PATTERN, copy) is None or not isinstance(box, str) or re.fullmatch(config.PATTERNS["BoxName"], box) is None:
                raise Refused("takeover", "not a copy of a box")
            offered = self.system.read_text(paths.offer_at)
            try:
                offered_at = float(offered.strip()) if offered else None
            except ValueError:
                offered_at = None
            if offered_at is None or now - offered_at > OFFER_SECONDS or not self.system.exists(paths.offer_identity):
                raise Refused("the backup key", "the one-time key it was encrypted to has expired; start again")
            try:
                cipher = base64.b64decode(doc.get("encryptedKey") or "", validate=True)
            except (ValueError, TypeError) as error:
                raise Refused("the backup key", "it is not base64") from error
            fd = os.open(paths.takeover_cipher, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
            with os.fdopen(fd, "wb") as f:
                f.write(cipher)
            self.system.remove(paths.takeover_key)
            opened = self.system.run(["age", "--decrypt", "--identity", paths.offer_identity, "--output", paths.takeover_key, paths.takeover_cipher], timeout=30)
            if opened.code != 0:
                raise Refused("the backup key", "it was not encrypted to this box's one-time key")
            os.chmod(paths.takeover_key, 0o600)
            volume = self.stick()
            if volume is not None and volume["reason"] == "superspeed":
                raise Refused("the stick", SUPERSPEED_WORDS + " and start again")
            if volume is None or volume["reason"] is not None:
                raise Refused("the stick", "no usable stick is plugged in")
            self.set_takeover("verifying", copy, None)
            self.mount(volume, readonly=True)
            try:
                manifest = self.verify(os.path.join(paths.mount, STICK_DIR, box, copy), box)
            finally:
                self.unmount()
        except (Refused, BackupError, OSError) as error:
            reason = f"{error}; nothing was written"
            self.log(f"takeover refused: {reason}")
            shutil.rmtree(paths.scratch, ignore_errors=True)
            self.forget_keys()
            if isinstance(copy, str) and re.fullmatch(COPY_ID_PATTERN, copy):
                self.set_takeover("failed", copy, reason)
            answer.update(code="takeover_refused", reason=reason)
            return answer
        self.forget_keys()
        self.pending_takeover = {"copy": copy, "box": box, "manifest": manifest, "stick": volume}
        self.set_takeover("restoring", copy, None)
        self.log(f"takeover from {box}/{copy}: every file checked; restoring")
        answer["accepted"] = True
        return answer

    def verify(self, folder: str, box: str) -> dict:
        """Every check of a copy, into the scratch directory; raises Refused naming the file."""
        paths = self.paths
        if not os.path.isfile(os.path.join(folder, DONE)):
            raise Refused("the copy", f"it is not complete (no {DONE})")
        manifest = read_manifest(os.path.join(folder, MANIFEST))
        if manifest is None or manifest["box"] != box:
            raise Refused(MANIFEST, "it is not the manifest of a copy of this box")
        stick = self.stick_json()
        if stick is not None and stick.get("associationId") != manifest.get("associationId"):
            raise Refused(MANIFEST, "it names another association than the stick does")
        for name, _ in COPY_FILES:
            try:
                digest = sha256_of(os.path.join(folder, name))
            except OSError as error:
                raise Refused(name, f"it could not be read ({error.strerror})") from error
            if digest != manifest["files"][name]["sha256"]:
                raise Refused(name, "the SHA-256 is not the manifest's")
        shutil.rmtree(paths.scratch, ignore_errors=True)
        os.makedirs(paths.scratch, mode=0o700)
        plain = {}
        for name, target in COPY_FILES:
            plain[name] = os.path.join(paths.scratch, "bcentral.sqlite" if target == STORE_FILE else target)
            opened = self.system.run(["age", "--decrypt", "--identity", paths.takeover_key, "--output", plain[name], os.path.join(folder, name)], timeout=1800)
            if opened.code != 0:
                raise Refused(name, "the backup key does not open it")
        store = plain["store.sqlite.age"]
        try:
            connection = sqlite3.connect(f"file:{store}?mode=ro", uri=True)
            try:
                verdict = connection.execute("PRAGMA integrity_check").fetchone()[0]
            finally:
                connection.close()
        except sqlite3.Error as error:
            verdict = str(error)
        if verdict != "ok":
            raise Refused("store.sqlite.age", f"the store fails its integrity check ({verdict})")
        try:
            with open(plain["journal-export.json.age"], encoding="utf-8") as f:
                export = json.load(f)
        except (OSError, ValueError) as error:
            raise Refused("journal-export.json.age", "it is not a journal export") from error
        if not isinstance(export, dict) or export.get("format") != "bcentral-journal":
            raise Refused("journal-export.json.age", "it is not a journal export")
        try:
            with tarfile.open(plain["box.age"], "r:") as tar:
                for member in tar.getmembers():
                    if not tar_member_ok(member):
                        raise Refused("box.age", f"it holds {member.name!r}, which is no file of a box")
        except tarfile.TarError as error:
            raise Refused("box.age", "it is not the box's files") from error
        # The hub's own word that it can open this store: a store a newer version wrote is refused
        # here, by the hub, with nothing changed.
        self.hand_to_hub(paths.scratch)
        result = self.hub("backup-info", "--data", paths.in_container(paths.scratch), timeout=300)
        if result.code != 0:
            raise Refused("store.sqlite.age", f"this box's hub cannot open it: {result.first_line}")
        try:
            info = json.loads(result.out)
        except ValueError:
            info = {}
        if info.get("associationId") != manifest.get("associationId"):
            raise Refused("store.sqlite.age", "the store is another association's than the manifest names")
        return manifest

    def hand_to_hub(self, path: str) -> None:
        """The hub's container user owns /data/hub; what it must open is given to it."""
        if not hasattr(os, "chown"):
            return
        owner = os.stat(self.paths.hub)
        for root, _, files in os.walk(path):
            os.chown(root, owner.st_uid, owner.st_gid)
            for name in files:
                os.chown(os.path.join(root, name), owner.st_uid, owner.st_gid)

    def checkpoint(self, name: str) -> None:
        """A named point of the takeover; a test stops the process there. Nothing on a box."""
        if self.on_checkpoint is not None:
            self.on_checkpoint(name)

    def stage(self, pending: dict, stamp: str) -> None:
        """Everything the restored box will hold, complete and beside what the box holds now, in
        /data/.takeover-<stamp>/: the box's own files out of the checked tar, the store with its
        rotated identity, which stick the box uses from now on (the one in the port: the dead
        box's copies stay, and the next copy joins them), and the note that says the takeover is
        done — the switch moves that one in last."""
        paths = self.paths
        copy, box, manifest, volume = pending["copy"], pending["box"], pending["manifest"], pending["stick"]
        staged = os.path.join(paths.data, STAGED_PREFIX + stamp)
        os.makedirs(staged, mode=0o700)
        with tarfile.open(os.path.join(paths.scratch, BOX_TAR), "r:") as tar:
            for member in tar.getmembers():
                if tar_member_ok(member):
                    tar.extract(member, staged, numeric_owner=True, filter="tar")
        for folder in ("hub", "box"):
            os.makedirs(os.path.join(staged, folder), exist_ok=True)
        for suffix in ("-wal", "-shm"):
            self.system.remove(os.path.join(paths.scratch, "bcentral.sqlite" + suffix))
        store = os.path.join(staged, "hub", "bcentral.sqlite")
        os.replace(os.path.join(paths.scratch, "bcentral.sqlite"), store)
        self._own(store)
        now = iso(self.system.now())
        self.write_json(os.path.join(staged, "box", "backup-stick.json"), {"uuid": volume["uuid"], "label": volume["label"], "boxName": box, "adoptedAt": now}, 0o600)
        message = (f"restored from the copy of {manifest['time']}; what the old box wrote after that and did not sync to the internet hub is missing "
                   "and must be entered again. The old box must stay switched off, or be factory-reset before it is used.")
        self.write_json(os.path.join(staged, "box", "takeover.json"), {
            "state": "done", "copy": copy, "message": message, "at": now, "box": box, "backupAt": manifest["time"],
            "associationId": manifest.get("associationId"), "stamp": stamp, "oldBoxSeenAt": None, "oldBoxBssid": None,
            # The old box's access point, from the copy's manifest (P5-24): what the watch looks
            # for. None from a copy that does not carry it — that old box is not watched for.
            "oldBoxApBssid": bssid_of(manifest.get("apBssid")),
            # False until what follows the switch is done (after_switch): whoever finds the note
            # in place and this still false — the agent, after a cut — does it then.
            "settled": False})

    def discard_staged(self) -> None:
        """A takeover that ended before its marker was written: what it staged is nobody's."""
        if self.system.exists(self.paths.marker):
            return
        for name in leftovers(self.paths.data):
            if name.startswith(STAGED_PREFIX):
                shutil.rmtree(os.path.join(self.paths.data, name), ignore_errors=True)

    def restore(self, pending: dict) -> None:
        """Steps 2 to 5, in their one order (staged since P5-19): the hub's identity is rotated in
        the checked copy; the new content is staged, whole, beside the old; the hub is stopped;
        the marker is written; the list of renames is run and the marker removed; the restored
        configuration is applied and the hub started. Until the marker is written the box is what
        it was — a failure, or a power cut, leaves it in setup mode with nothing changed. From the
        marker on there is one way, forward: the list is finished, now or at the next start."""
        paths = self.paths
        copy, box, manifest = pending["copy"], pending["box"], pending["manifest"]
        stamp = datetime.fromtimestamp(int(self.system.now()), tz=timezone.utc).strftime("%Y%m%dT%H%M%SZ")
        try:
            # The hub's identity, rotated in the checked copy before it replaces anything: a new
            # hubId and key, the dead box's hub device revoked, this one named its successor.
            rotated = self.hub("takeover", "--backup-at", manifest["time"], "--name", box, "--data", paths.in_container(paths.scratch), timeout=300)
            if rotated.code != 0:
                raise Refused("the hub's identity", f"it was not rotated: {rotated.first_line}")
            self.discard_staged()
            self.stage(pending, stamp)
            self.system.run(["sync"], timeout=300)
            self.checkpoint("staged")
            stopped = self.system.run(["systemctl", "stop", "box-hub.service"], timeout=120)
            if stopped.code != 0:
                raise Refused("the hub", f"it did not stop: {stopped.first_line}")
            self.checkpoint("hub-stopped")
            write_marker(paths.data, {"version": 1, "stamp": stamp, "copy": copy, "box": box, "steps": switch_steps(paths.data, stamp), "done": 0})
        except (Refused, OSError, tarfile.TarError) as error:
            self.set_takeover("failed", copy, f"{error}; nothing was switched, this box is as it was")
            self.log(f"takeover from {box}/{copy} failed: {error}; nothing was switched")
            shutil.rmtree(paths.scratch, ignore_errors=True)
            self.discard_staged()
            self.system.run(["systemctl", "start", "box-hub.service"], timeout=120)
            return
        self.checkpoint("marker")
        finish_switch(paths.data, self.log, self.checkpoint)
        self.after_switch(apply=True, wait=True)
        self.log(f"takeover from {box}/{copy} done: restored from the copy of {manifest['time']}")
        self.checkpoint("done")

    def after_switch(self, apply: bool, wait: bool) -> None:
        """The list is finished: this is the restored box. What only this machine knew of the
        stick is forgotten, the restored configuration is applied (unless the agent's start does
        that next) and the hub is started on the restored store."""
        paths = self.paths
        self.system.remove(paths.seen)
        shutil.rmtree(paths.scratch, ignore_errors=True)
        self.system.run(["sync"], timeout=300)
        if apply:
            self.apply_restored()
        self.system.run(["systemctl", "start", "box-hub.service"] if wait else ["systemctl", "start", "--no-block", "box-hub.service"], timeout=120)
        takeover = self.read_json(paths.takeover)
        if isinstance(takeover, dict) and takeover.get("settled") is False:
            takeover["settled"] = True
            self.write_json(paths.takeover, takeover)
        self.published = None
        self.leftovers_at = self.system.now()

    def resume(self, apply: bool) -> bool:
        """What an interrupted takeover left, looked at when the agent starts (before it applies
        anything; `apply` False: the start applies next) and whenever a marker is found. With a
        marker the list is finished — box-data has done that already after a power cut; this is
        the agent killed during the switch. Without one, a takeover that still says `verifying`
        or `restoring` was cut off before anything was switched: its staging is deleted and it is
        said to have failed, with the box as it was. True when a switch was finished here."""
        paths = self.paths
        try:
            finished = finish_switch(paths.data, self.log, self.checkpoint)
        except (OSError, ValueError) as error:
            self.log(f"the takeover's switch was not finished: {error}")
            return False
        takeover = self.read_json(paths.takeover)
        if finished or (isinstance(takeover, dict) and takeover.get("state") == "done" and takeover.get("settled") is False):
            # The list is finished — here, or by box-data at boot, or by an agent that was stopped
            # right after it — and what follows it is not done yet.
            self.after_switch(apply, wait=False)
            return True
        if self.pending_takeover is not None:
            return False
        # Nothing is being taken over in this process: what a takeover checked and decrypted in
        # the scratch directory is nobody's now (box-data finished the switch, or it never began).
        shutil.rmtree(paths.scratch, ignore_errors=True)
        if isinstance(takeover, dict) and takeover.get("state") in ("verifying", "restoring"):
            self.discard_staged()
            self.forget_keys()
            self.set_takeover("failed", takeover.get("copy"), "the takeover was cut off before anything was switched; this box is as it was. Start again.")
            self.log("a takeover was cut off before anything was switched; this box is as it was")
            # The agent alone was stopped, after it had stopped the hub: the hub runs again.
            self.system.run(["systemctl", "start", "--no-block", "box-hub.service"], timeout=120)
        return False

    def clear_leftovers(self, now: float) -> None:
        """After the first healthy start as the restored box, what the switch left goes: the old
        content (/data/.before-takeover-<stamp>/) and the emptied staging. Healthy: the hub's unit
        is active and the hub itself opens the store and names the association of the copy."""
        if self.leftovers_at is not None and now - self.leftovers_at < LEFTOVER_CHECK_SECONDS:
            return
        self.leftovers_at = now
        names = leftovers(self.paths.data)
        if not names or self.system.exists(self.paths.marker):
            return
        takeover = self.read_json(self.paths.takeover)
        if not isinstance(takeover, dict) or takeover.get("state") != "done":
            return
        if self.system.run(["systemctl", "is-active", "--quiet", "box-hub.service"]).code != 0:
            return
        try:
            info = self.hub_info()
        except BackupError:
            return
        if info["associationId"] != takeover.get("associationId"):
            return
        for name in names:
            shutil.rmtree(os.path.join(self.paths.data, name), ignore_errors=True)
        self.log("the restored box is healthy: deleted what the takeover left (" + ", ".join(names) + ")")

    def watch_old_box(self, now: float) -> bool:
        """For 14 days after a takeover: a scan on the uplink's wifi adapter every five minutes,
        also while it is associated, for the old box's access point — the address the copy's
        manifest carried (P5-24), sending this box's own network name. That is the box this one
        replaced, switched on again — seen here with no uplink and before it has written a
        single entry. Noted once, with the address; the status carries it and the portal warns.
        A copy without the address is not watched for: no scan, and the status says so
        (`oldBoxWatched`). True when it was seen now."""
        takeover = self.read_json(self.paths.takeover)
        if not isinstance(takeover, dict) or takeover.get("state") != "done" or takeover.get("oldBoxSeenAt"):
            return False
        at = unix_of(takeover.get("at"))
        if at is None or not 0 <= now - at <= OLD_BOX_WATCH_SECONDS:
            return False
        old = self.old_box_address(takeover)
        if old is None:
            return False
        if self.old_box_next is not None and now < self.old_box_next:
            return False
        self.old_box_next = now + OLD_BOX_SCAN_SECONDS
        wifi = self.wifi()
        if wifi is None:
            return False
        interface, ssid, own = wifi
        if not own:
            # The box's own access point's address is not known (the adapter is not there): that
            # the address looked for is not this box's own could not be told. No scan, no
            # accusation.
            self.old_box_next = now + OLD_BOX_RETRY_SECONDS
            return False
        scan = self.system.run(["iw", "dev", interface, "scan"], timeout=20)
        if scan.code != 0:
            self.old_box_next = now + OLD_BOX_RETRY_SECONDS
            return False
        bssid = old_box_bss(scan.out, ssid, old)
        if bssid is None:
            return False
        takeover.update(oldBoxSeenAt=iso(now), oldBoxBssid=bssid)
        self.write_json(self.paths.takeover, takeover)
        self.log(f"the box this one took over from is switched on: its access point {bssid} sends this box's network name '{ssid}'. Switch it off and factory-reset it before it is used")
        return True

    def _own(self, path: str) -> None:
        if hasattr(os, "chown"):
            owner = os.stat(self.paths.hub)
            os.chown(path, owner.st_uid, owner.st_gid)
            os.chmod(path, 0o600)


# --- the command ----------------------------------------------------------------------------------

def main(argv: list) -> int:
    if argv and argv[0] == "takeover-finish" and (len(argv) == 1 or (len(argv) == 3 and argv[1] == "--data")):
        # box-data at boot (P5-19): a takeover whose switch the power cut is finished from the
        # step its marker records, before anything else reads /data. No marker: nothing to do.
        data = argv[2] if len(argv) == 3 else DATA
        try:
            finished = finish_switch(data, lambda text: print(f"box-backup: {text}", flush=True))
        except (OSError, ValueError) as error:
            print(f"box-backup: the takeover's switch was not finished: {error}", file=sys.stderr)
            return 1
        if not finished:
            print("box-backup: no takeover is under way", flush=True)
        return 0
    import box_agent  # the agent's System; imported here because box_agent imports this module
    if not argv or argv[0] != "run" or len(argv) not in (1, 3) or (len(argv) == 3 and (argv[1] != "--reason" or argv[2] not in REASONS)):
        print("usage: box-backup run [--reason weekly|activity|manual|before-update] | takeover-finish [--data <dir>]", file=sys.stderr)
        return 2
    outcome = Run(box_agent.System()).run(argv[2] if len(argv) == 3 else None)
    # A run that found nothing to do, or no stick, did what it should; only a copy that was due
    # and was not written fails the unit.
    return 0 if outcome["result"] in ("ok", "nothing", "no_stick", "no_key") else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
