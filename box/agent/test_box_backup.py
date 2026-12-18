"""Unit tests for the backups to a USB stick and the takeover (box_backup.py; python3 -m unittest,
run by box/check.sh): the contract's words, the decision table, the retention, the stick as lsblk
shows it, the mount options, one run after another against a directory that stands for the
mounted stick — with the real `age`, a key pair made here for the test and the hub's CLI played
by a small fake — the agent's side, a takeover into a fresh /data, every refusal with nothing
written, and the list of what a copy holds against everything a box keeps under /data.

BOX_STICK_IMAGE=<file> (set by box/check.sh) adds the run against a real FAT filesystem,
loop-mounted with the options the box uses."""

import base64
import json
import os
import re
import shutil
import sqlite3
import subprocess
import sys
import tarfile
import tempfile
import types
import unittest

import box_agent as agent
import box_agent_config as config
import box_agent_render as render
import box_backup as backup
from test_box_agent import CONTRACT, EXAMPLE, NOW, REPO, FakeSystem

AGE = shutil.which("age")
ASSOCIATION = "01JE0000000000000000000A55"
OTHER_ASSOCIATION = "01JE0000000000000000000B77"
OLD_HUB = "01JE00000000000000000HVB01"
NEW_HUB = "01JE00000000000000000HVB02"
KNOWN_SCHEMA = 5
UUID = "4A1B-9C3D"
DAY = 86400


def lsblk(fstype="vfat", parts=1, uuid=UUID, tran="usb") -> dict:
    children = [{"name": f"sda{i + 1}", "path": f"/dev/sda{i + 1}", "type": "part", "tran": None, "fstype": fstype, "label": "BACKUP", "uuid": uuid, "size": 31913934848}
                for i in range(parts)]
    return {"blockdevices": [
        {"name": "nvme0n1", "path": "/dev/nvme0n1", "type": "disk", "tran": "nvme", "fstype": None, "label": None, "uuid": None, "size": 256060514304,
         "children": [{"name": "nvme0n1p1", "path": "/dev/nvme0n1p1", "type": "part", "tran": "nvme", "fstype": "vfat", "label": "bootfs", "uuid": "AAAA-0001", "size": 536870912}]},
        {"name": "sda", "path": "/dev/sda", "type": "disk", "tran": tran, "fstype": None, "label": None, "uuid": None, "size": 31914983424, "children": children},
    ]}


def load(path: str):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def keygen(path: str) -> str:
    """An age key pair made for this test run (never a key of anybody's): the recipient."""
    subprocess.run(["age-keygen", "--output", path], check=True, capture_output=True)
    return subprocess.run(["age-keygen", "-y", path], check=True, capture_output=True, text=True).stdout.strip()


class DiskSystem(agent.System):
    """Real files under a temporary directory; the commands are answered here. `age` and
    `age-keygen` are the real programs; `mount` and `umount` do nothing (the mount point is a
    directory that stands for the stick) unless `real_mount`; the hub's CLI is `hub`."""

    def __init__(self, hub_dir: str):
        self.time = NOW
        self.commands = []
        self.blockdevices = lsblk()
        self.real_mount = False
        self.mount_fails = False
        self.free = None
        self.on_unmount = None
        self.on_hub = None
        self.hub_dir = hub_dir
        # box-hub.service as `systemctl is-active` says it, and `iw dev <adapter> scan`'s answer
        # (None: the adapter is busy).
        self.hub_active = True
        self.scan = ""
        # What the fake hub says the journal holds, and what it writes into a copy.
        self.info = {"associationId": ASSOCIATION, "hubId": OLD_HUB, "schemaVersion": KNOWN_SCHEMA, "hubVersion": "1.4.0", "entries": 412, "incidents": 3, "register": 27,
                     "devices": [{"deviceId": OLD_HUB, "maxSeq": 12}, {"deviceId": "01JE000000000000000000DEV1", "maxSeq": 400}], "marker": "a" * 64}
        self.store_schema = KNOWN_SCHEMA
        self.store_association = ASSOCIATION
        # A directory holding what a real hub's `backup-set` wrote (the hub's test keeps one when
        # BCENTRAL_KEEP_BACKUP_SET names a directory): the fake hub hands out those files
        # instead of its own, so the copy on the stick is one docs/restore.md can be followed on.
        self.real_set = None

    def now(self):
        return self.time

    def sleep(self, seconds):
        self.time += seconds

    def statvfs(self, path):
        if self.free is not None:
            return types.SimpleNamespace(f_bavail=self.free, f_frsize=1)
        return super().statvfs(path)

    def host(self, container_path: str) -> str:
        return self.hub_dir + container_path[len(backup.HUB_CONTAINER_DATA):]

    def run(self, argv, timeout=20):
        self.commands.append(list(argv))
        ok = agent.Result(0, "", "")
        if argv[0] in ("age", "age-keygen"):
            return super().run(argv, timeout)
        if argv == backup.LSBLK:
            return agent.Result(0, json.dumps(self.blockdevices), "")
        if argv[0] == "mount":
            if self.mount_fails:
                return agent.Result(32, "", "mount: wrong fs type, bad option, bad superblock")
            return super().run(argv, timeout) if self.real_mount else ok
        if argv[0] == "umount":
            result = super().run(argv, timeout) if self.real_mount else ok
            if self.on_unmount is not None:
                hook, self.on_unmount = self.on_unmount, None
                hook()
            return result
        if argv[0] == "sync":
            return super().run(argv, timeout) if self.real_mount else ok
        if argv[:3] == ["systemctl", "is-active", "--quiet"]:
            return ok if self.hub_active else agent.Result(3, "", "")
        if argv[:2] == ["iw", "dev"]:
            return agent.Result(0, self.scan, "") if self.scan is not None else agent.Result(240, "", "command failed: Device or resource busy (-16)")
        if argv[:5] == ["docker", "exec", backup.HUB_CONTAINER, "dotnet", "bcentral.dll"]:
            if self.on_hub is not None:
                self.on_hub(argv[5:])
            return self.hub(argv[5:])
        return ok

    # --- the hub's CLI, as far as the agent uses it -------------------------------------------

    def write_store(self, path: str) -> None:
        connection = sqlite3.connect(path)
        connection.execute("CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT)")
        connection.executemany("INSERT INTO meta VALUES (?, ?)", [("association", self.store_association), ("hub.deviceId", self.info["hubId"]),
                                                                  ("schema", str(self.store_schema)), ("note", "PLAINTEXT-STORE-" + "x" * 2000)])
        connection.commit()
        connection.close()

    def hub(self, args: list):
        if args[0] == "backup-set":
            folder = self.host(args[1])
            if self.real_set is not None:
                shutil.copytree(self.real_set, folder)
                return agent.Result(0, json.dumps(self.info) + "\n", "")
            os.makedirs(folder)
            self.write_store(os.path.join(folder, backup.STORE_FILE))
            with open(os.path.join(folder, backup.EXPORT_FILE), "w", encoding="utf-8") as f:
                json.dump({"format": "bcentral-journal", "version": 1, "deviceId": self.info["hubId"], "entries": [{"text": "PLAINTEXT-ENTRY Hans er hørt 19:12"}]}, f, ensure_ascii=False)
            with open(os.path.join(folder, backup.INFO_FILE), "w", encoding="utf-8") as f:
                json.dump(self.info, f)
            return agent.Result(0, json.dumps(self.info) + "\n", "")
        data = self.host(args[args.index("--data") + 1]) if "--data" in args else None
        if args[0] == "backup-info":
            if data is None:
                return agent.Result(0, json.dumps(self.info) + "\n", "")
            meta = self.meta(os.path.join(data, "bcentral.sqlite"))
            if int(meta["schema"]) > KNOWN_SCHEMA:
                return agent.Result(1, "", "bcentral: the store was written by a newer version of BCentral (schema 6; this hub knows 5); nothing was changed")
            return agent.Result(0, json.dumps(dict(self.info, associationId=meta["association"], hubId=meta["hub.deviceId"])) + "\n", "")
        if args[0] == "takeover":
            store = os.path.join(data, "bcentral.sqlite")
            previous = self.meta(store)["hub.deviceId"]
            connection = sqlite3.connect(store)
            connection.execute("UPDATE meta SET value = ? WHERE key = 'hub.deviceId'", (NEW_HUB,))
            connection.execute("INSERT OR REPLACE INTO meta VALUES ('takeover.backupAt', ?)", (args[args.index("--backup-at") + 1],))
            connection.commit()
            connection.close()
            return agent.Result(0, json.dumps({"previousHubId": previous, "hubId": NEW_HUB}) + "\n", "")
        return agent.Result(2, "", "usage")

    @staticmethod
    def meta(path: str) -> dict:
        connection = sqlite3.connect(path)
        try:
            return dict(connection.execute("SELECT key, value FROM meta").fetchall())
        finally:
            connection.close()


class Rig:
    """One box's /data, /run/bcentral and the stick in its port, under a temporary directory."""

    def __init__(self, test: unittest.TestCase, recipient: str | None = None, adopted: bool = True, configured: bool = True):
        self.root = tempfile.mkdtemp(prefix="bcentral-backup-")
        test.addCleanup(shutil.rmtree, self.root, True)
        self.data = os.path.join(self.root, "data")
        self.stick = os.path.join(self.root, "stick")
        self.sys = os.path.join(self.root, "sys")
        self.paths = backup.Paths(data=self.data, hub=os.path.join(self.data, "hub"), run=os.path.join(self.root, "run"), lib=os.path.join(self.root, "lib"), mount=self.stick,
                                  sys_block=os.path.join(self.sys, "block"))
        self.set_speed("480")
        for folder in (self.paths.hub, os.path.join(self.data, "box"), self.paths.run, self.stick):
            os.makedirs(folder)
        # This box's own access point's address as sysfs holds it (P5-24): a copy's manifest
        # carries it. Every rig is the box that makes the copies until a test says otherwise.
        self.paths.ap_address = os.path.join(self.sys, "net", "wlan-ap", "address")
        self.set_ap("00:c0:ca:98:76:54")
        self.system = DiskSystem(self.paths.hub)
        self.lines = []
        if configured:
            applied = json.loads(json.dumps(EXAMPLE))
            if recipient is not None:
                applied["backups"] = {"recipient": recipient}
            self.write(self.paths.applied, json.dumps(applied))
            self.write(os.path.join(self.paths.hub, "box.json"), json.dumps(applied))
            self.write(os.path.join(self.data, "box.env"), "BOX_SETUP_PASSPHRASE=bcentral-setup\nBOX_DOMAIN=bcentral.dk\nBOX_CERT_PROVIDER=desec\nDESEC_TOKEN=test-desec-token-not-real-0001\n")
            self.write(os.path.join(self.data, "box", "agent.env"), "BOX_POWER_OFF_PERCENT=10\n")
            self.write(os.path.join(self.data, "cert", "fullchain.pem"), "-----BEGIN CERTIFICATE-----\nnot-real\n")
            self.write(os.path.join(self.data, "cert", "privkey.pem"), "-----BEGIN EC PRIVATE KEY-----\nnot-real\n-----END EC PRIVATE KEY-----\n")
            self.write(os.path.join(self.data, "lego", "accounts", "account.json"), "{\"registration\":\"not-real\"}\n")
            self.write(os.path.join(self.data, "ssh", "authorized_keys"), "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAInot-real vagt@gvf\n")
            self.write(os.path.join(self.data, "ssh", "host", "ssh_host_ed25519_key"), "not-real host key of this machine\n")
            self.system.write_store(self.paths.store)
        if adopted:
            self.adopt()

    def write(self, path: str, text: str) -> None:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(text)

    def set_ap(self, address: str | None) -> None:
        """The access point's adapter with this address, as the kernel prints it; None: no adapter."""
        if address is None:
            shutil.rmtree(os.path.dirname(self.paths.ap_address), ignore_errors=True)
            return
        os.makedirs(os.path.dirname(self.paths.ap_address), exist_ok=True)
        with open(self.paths.ap_address, "w", encoding="utf-8") as f:
            f.write(address + "\n")

    def set_speed(self, speed: str | None, disk: str = "sda") -> None:
        """sysfs as the kernel lays it out for a USB disk: /sys/block/<disk> is a link into the
        device tree, and the USB device four directories up has the `speed` file (Mbit/s): 480
        in a black port, 5000 or 10000 in a blue one. None: no `speed` anywhere above the disk."""
        shutil.rmtree(self.sys, ignore_errors=True)
        device = os.path.join(self.sys, "devices", "platform", "xhci-hcd.0", "usb2", "2-1")
        block = os.path.join(device, "2-1:1.0", "host0", "target0:0:0", "0:0:0:0", "block", disk)
        os.makedirs(block)
        os.makedirs(os.path.join(self.sys, "block"))
        os.symlink(os.path.relpath(block, os.path.join(self.sys, "block")), os.path.join(self.sys, "block", disk))
        if speed is not None:
            self.write(os.path.join(device, "speed"), speed + "\n")
            # What the port could do says nothing about what the stick does.
            self.write(os.path.join(device, "version"), " 3.20\n")

    def adopt(self, association: str = ASSOCIATION, box: str = "gvf", known: bool = True) -> None:
        self.write(os.path.join(self.stick, backup.STICK_DIR, backup.STICK_JSON),
                   json.dumps({"version": 1, "associationId": association, "boxName": box, "hubId": OLD_HUB, "adoptedAt": backup.iso(NOW - 10 * DAY)}))
        if known:
            self.write(self.paths.known, json.dumps({"uuid": UUID, "label": "BACKUP", "boxName": box, "adoptedAt": backup.iso(NOW - 10 * DAY)}))

    def run(self, reason: str | None = None) -> dict:
        return backup.Run(self.system, self.paths, log=self.lines.append).run(reason)

    def copies(self, box: str = "gvf") -> list:
        folder = os.path.join(self.stick, backup.STICK_DIR, box)
        return sorted(os.listdir(folder)) if os.path.isdir(folder) else []

    def copy_dir(self, identifier: str, box: str = "gvf") -> str:
        return os.path.join(self.stick, backup.STICK_DIR, box, identifier)

    def data_tree(self) -> dict:
        """/data without the agent's own answers to the hub and its note of a takeover's outcome."""
        found = self.tree(self.data)
        for name in ("hub/takeover-offer.json", "hub/takeover-result.json", "hub/backups.json", "box/takeover.json"):
            found.pop(name, None)
        return found

    def tree(self, top: str) -> dict:
        """Every file under `top` with its bytes: what "nothing was written" is compared on."""
        found = {}
        for root, _, files in os.walk(top):
            for name in files:
                path = os.path.join(root, name)
                with open(path, "rb") as f:
                    found[os.path.relpath(path, top).replace(os.sep, "/")] = f.read()
        return found

    def fake_copy(self, at: float, reason: str, done: bool = True, box: str = "gvf", marker: str = "old") -> str:
        """A copy as an earlier run left it (the files' content does not matter to the rules)."""
        identifier = backup.copy_id(at, reason)
        folder = self.copy_dir(identifier, box)
        files = {}
        for name, _ in backup.COPY_FILES:
            self.write(os.path.join(folder, name), "ciphertext of " + name)
            files[name] = {"sizeBytes": os.path.getsize(os.path.join(folder, name)), "sha256": backup.sha256_of(os.path.join(folder, name))}
        self.write(os.path.join(folder, backup.MANIFEST), json.dumps({
            "version": 1, "box": box, "associationId": ASSOCIATION, "hubId": OLD_HUB, "time": backup.iso(at), "reason": reason, "hubVersion": "1.4.0", "schemaVersion": 5,
            "counts": {"entries": 1, "incidents": 1, "register": 0}, "devices": [], "marker": marker, "files": files}))
        if done:
            self.write(os.path.join(folder, backup.DONE), backup.iso(at) + "\n")
        return identifier


# --- the contract -----------------------------------------------------------------------------------


class Contract(unittest.TestCase):
    def setUp(self):
        with open(CONTRACT, encoding="utf-8") as f:
            self.yaml = f.read()

    def schema(self, name: str) -> str:
        block = re.search(rf"\n    {re.escape(name)}:\n((?:(?:      .*)?\n)+)", self.yaml)
        self.assertIsNotNone(block, name)
        return block.group(1)

    def enum(self, schema: str, prop: str | None = None) -> list:
        text = self.schema(schema)
        if prop is not None:
            text = re.search(rf"\n        {prop}:\n((?:          .*\n)+)", "\n" + text).group(1)
        match = re.search(r"enum: \[([a-z_, -]+)\]", text)
        self.assertIsNotNone(match, f"{schema}.{prop}")
        return sorted(word for word in match.group(1).split(", ") if word != "null")

    def test_the_words_and_patterns_are_the_contracts(self):
        self.assertEqual(self.enum("BackupReason"), sorted(backup.REASONS))
        self.assertEqual(self.enum("BackupOutcome", "result"), sorted(backup.RESULTS))
        self.assertEqual(self.enum("BackupStick", "state"), sorted(backup.STICK_STATES))
        self.assertEqual(self.enum("BackupStick", "reason"), sorted(backup.STICK_REASONS))
        # P5-19: `refused: superspeed` in the status, and the address of the old box's access point.
        self.assertIn("enum: [superspeed, null]", self.schema("BackupStatus"))
        match = re.search(r'pattern: ("(?:[^"\\]|\\.)*")', self.schema("Bssid"))
        self.assertEqual(json.loads(match.group(1)), backup.BSSID_PATTERN)
        for name in ("BackupStatus", "TakeoverStatus"):
            self.assertIn("oldBoxSeenAt:", self.schema(name))
            self.assertIn("oldBoxBssid:", self.schema(name))
        self.assertIn("enum: [" + ", ".join(backup.TAKEOVER_STATES) + "]", self.schema("BackupStatus"))
        for name, pattern in (("BackupCopyId", backup.COPY_ID_PATTERN), ("AgeRecipient", config.PATTERNS["AgeRecipient"])):
            match = re.search(r'pattern: ("(?:[^"\\]|\\.)*")', self.schema(name))
            self.assertEqual(json.loads(match.group(1)), pattern, name)

    def test_the_retention_numbers_are_the_contracts(self):
        block = re.search(r"\n        backups:\n((?:          .*\n|            .*\n)+)", self.yaml).group(1)
        for key in ("keepHours", "keepDays", "keepWeeks"):
            numbers = re.search(rf"            {key}:\n              type: integer\n              minimum: (\d+)\n              maximum: (\d+)\n              default: (\d+)\n", block)
            self.assertIsNotNone(numbers, key)
            self.assertEqual((int(numbers.group(1)), int(numbers.group(2))), config.BACKUP_KEEP_RANGES[key])
            self.assertEqual(int(numbers.group(3)), config.BACKUP_KEEP_DEFAULTS[key])
        self.assertEqual({"hours": 48, "days": 30, "weeks": 52, "beforeUpdateDays": 90}, backup.keep_of(None))
        self.assertEqual({"hours": 12, "days": 30, "weeks": 4, "beforeUpdateDays": 90}, backup.keep_of({"backups": {"keepHours": 12, "keepWeeks": 4, "keepDays": "many"}}))

    def test_the_configuration_takes_a_recipient_and_the_three_numbers_and_nothing_else(self):
        good = json.loads(json.dumps(EXAMPLE))
        good["backups"] = {"recipient": "age1" + "q" * 58, "keepHours": 48, "keepDays": 0, "keepWeeks": 520}
        config.validate(good)
        for bad in ({"recipient": "age1" + "q" * 57}, {"recipient": "AGE-SECRET-KEY-1" + "Q" * 58}, {"recipient": "age1" + "q" * 58 + "\n"}, {"recipient": "age1" + "b" * 58},
                    {"keepHours": 0}, {"keepHours": True}, {"keepDays": 3651}, {"keepWeeks": 1.5}, {"identity": "x"}, []):
            hostile = json.loads(json.dumps(EXAMPLE))
            hostile["backups"] = bad
            with self.assertRaises(config.ConfigError, msg=repr(bad)):
                config.validate(hostile)


# --- the pure rules ---------------------------------------------------------------------------------


class Decision(unittest.TestCase):
    def test_the_decision_table_in_its_order(self):
        m, other = "a" * 64, "b" * 64
        table = (
            # stick, newest good copy's age (days; None: no copy), its marker, the journal's marker → reason
            (False, None, None, m, None, "no stick"),
            (False, 30, other, m, None, "no stick"),          # no stick wins over everything
            (True, None, None, m, "weekly", "weekly"),          # the first copy on a stick
            (True, 7.01, m, m, "weekly", "weekly"),             # older than a week, journal unchanged
            (True, 31, other, m, "weekly", "weekly"),           # weekly wins over activity
            (True, 6.99, other, m, "activity", "activity"),     # the journal changed
            (True, 0.01, other, m, "activity", "activity"),
            (True, 6.99, m, m, None, "nothing"),                # nothing to do
            (True, 0, m, m, None, "nothing"),
        )
        for stick, age, newest_marker, marker, reason, word in table:
            at = None if age is None else NOW - age * DAY
            decided, line = backup.decide(stick, at, newest_marker, marker, NOW)
            self.assertEqual(reason, decided, (stick, age))
            self.assertTrue(line.startswith(word + ":"), line)

    def test_a_box_switched_on_after_a_month_takes_its_weekly_copy(self):
        self.assertEqual("weekly", backup.decide(True, NOW - 31 * DAY, "a", "a", NOW)[0])
        self.assertIn("31 days old", backup.decide(True, NOW - 31 * DAY, "a", "a", NOW)[1])


class Retention(unittest.TestCase):
    KEEP = {"hours": 48, "days": 30, "weeks": 52, "beforeUpdateDays": 90}

    @staticmethod
    def copies(*specs) -> list:
        return [{"id": backup.copy_id(NOW - age * 3600, reason), "at": NOW - age * 3600, "reason": reason} for age, reason in specs]

    def kept(self, copies: list, keep=None) -> list:
        deleted = set(backup.retain(copies, NOW, keep or self.KEEP))
        return [c for c in copies if c["id"] not in deleted]

    def test_every_copy_of_the_last_48_hours_is_kept(self):
        copies = self.copies(*((hours, "activity") for hours in range(0, 48)))
        self.assertEqual([], backup.retain(copies, NOW, self.KEEP))

    def test_one_a_day_for_30_days_then_one_a_week_for_52_weeks(self):
        # Three copies a day for 400 days, eight hours apart.
        copies = self.copies(*((hours, "activity") for hours in range(0, 400 * 24, 8)))
        kept = self.kept(copies)
        ages = sorted((NOW - c["at"]) / DAY for c in kept)
        recent = [a for a in ages if a <= 2]
        daily = [a for a in ages if 2 < a <= 30]
        weekly = [a for a in ages if 30 < a <= 364]
        self.assertEqual(7, len(recent), "every copy of the last 48 hours")
        self.assertIn(len(daily), (28, 29), daily)
        self.assertIn(len(weekly), (47, 48, 49), weekly)
        self.assertEqual([], [a for a in ages if a > 365], "nothing older than 52 weeks")
        # The one kept of a day is that day's newest.
        by_day = {}
        for copy in copies:
            by_day.setdefault(int(copy["at"] // DAY), []).append(copy["at"])
        for copy in kept:
            age = (NOW - copy["at"]) / DAY
            if 2 < age <= 30:
                self.assertEqual(max(by_day[int(copy["at"] // DAY)]), copy["at"])

    def test_the_newest_copy_is_never_deleted_whatever_its_age(self):
        copies = self.copies((800 * 24, "weekly"), (900 * 24, "activity"))
        self.assertEqual([copies[1]["id"]], backup.retain(copies, NOW, self.KEEP))
        alone = self.copies((5000 * 24, "before-update"))
        self.assertEqual([], backup.retain(alone, NOW, self.KEEP))

    def test_a_before_update_copy_is_kept_90_days_and_takes_no_part_in_the_thinning(self):
        copies = self.copies((1, "activity"), (60 * 24, "before-update"), (60 * 24 + 1, "activity"), (60 * 24 + 2, "before-update"), (91 * 24, "before-update"), (89 * 24, "before-update"))
        deleted = backup.retain(copies, NOW, self.KEEP)
        self.assertEqual([copies[4]["id"]], deleted)
        # The activity copy of the same day is that day's keeper although a before-update copy is newer.
        self.assertNotIn(copies[2]["id"], deleted)

    def test_the_numbers_are_the_configurations_and_the_oldest_goes_first(self):
        copies = self.copies(*((days * 24, "weekly") for days in range(0, 20)))
        keep = {"hours": 1, "days": 3, "weeks": 0, "beforeUpdateDays": 90}
        deleted = backup.retain(copies, NOW, keep)
        self.assertEqual(4, len(self.kept(copies, keep)))
        self.assertEqual(sorted(deleted), deleted)


class Stick(unittest.TestCase):
    def test_a_usb_disk_with_one_fat_or_exfat_partition_is_a_usable_stick(self):
        for fstype in ("vfat", "exfat"):
            volume = backup.find_stick(lsblk(fstype))
            self.assertEqual({"device": "/dev/sda1", "uuid": UUID, "label": "BACKUP", "filesystem": fstype, "sizeBytes": 31913934848, "reason": None, "disk": "sda"}, volume)

    def test_what_is_not_usable_says_why_and_the_boxs_own_disk_is_never_the_stick(self):
        self.assertEqual("filesystem", backup.find_stick(lsblk("ext4"))["reason"])
        self.assertEqual("filesystem", backup.find_stick(lsblk("ntfs"))["reason"])
        self.assertEqual("filesystem", backup.find_stick(lsblk(None))["reason"])
        self.assertEqual("partitions", backup.find_stick(lsblk(parts=2))["reason"])
        self.assertEqual("partitions", backup.find_stick(lsblk(parts=0))["reason"])
        self.assertEqual("unreadable", backup.find_stick(lsblk(uuid=None))["reason"])
        self.assertIsNone(backup.find_stick(lsblk(tran="nvme")))
        self.assertIsNone(backup.find_stick(lsblk(tran="sata")))
        for junk in ({}, {"blockdevices": "x"}, [], None, {"blockdevices": [None, 3]}):
            self.assertIsNone(backup.find_stick(junk))

    def test_the_mount_options(self):
        volume = backup.find_stick(lsblk("exfat"))
        argv = backup.mount_argv(volume, "/run/bcentral/stick", 0, 0)
        self.assertEqual(["mount", "-t", "exfat", "-o", "nodev,nosuid,noexec,uid=0,gid=0,fmask=0177,dmask=0077", "/dev/sda1", "/run/bcentral/stick"], argv)
        self.assertEqual("ro,nodev,nosuid,noexec,uid=0,gid=0,fmask=0177,dmask=0077", backup.mount_argv(volume, "/run/bcentral/stick", 0, 0, readonly=True)[4])
        self.assertEqual(("nodev", "nosuid", "noexec"), backup.MOUNT_OPTIONS)
        self.assertEqual("/run/bcentral/stick", backup.Paths().mount)


# --- one run after another --------------------------------------------------------------------------


@unittest.skipUnless(AGE, "age is not installed (box/check.sh runs these in its container)")
class Runs(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.keys = tempfile.mkdtemp(prefix="bcentral-keys-")
        cls.identity = os.path.join(cls.keys, "not-real-backup-key.txt")
        cls.recipient = keygen(cls.identity)

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.keys, ignore_errors=True)

    def decrypt(self, path: str) -> bytes:
        return subprocess.run(["age", "--decrypt", "--identity", self.identity, path], check=True, capture_output=True).stdout

    def test_a_copy_made_on_the_built_in_radio_carries_its_address(self):
        # P5-32: with no adapter in the AP port the Pi's own radio is the AP, renamed wlan-ap by
        # box-ap-radio, so the copy's address is read where it always was and is the built-in
        # radio's (a Raspberry Pi address): what a box that takes over looks for on the air.
        self.assertEqual(f"/sys/class/net/{render.AP_INTERFACE}/address", backup.AP_ADDRESS)
        rig = Rig(self, self.recipient)
        rig.set_ap("d8:3a:dd:12:34:56")
        outcome = rig.run()
        self.assertEqual("ok", outcome["result"], outcome)
        with open(os.path.join(rig.copy_dir(outcome["copy"]), "manifest.json"), encoding="utf-8") as f:
            self.assertEqual("d8:3a:dd:12:34:56", json.load(f)["apBssid"])

    def test_a_copy_is_encrypted_read_back_marked_done_and_the_stick_unmounted(self):
        rig = Rig(self, self.recipient)
        outcome = rig.run()
        self.assertEqual("ok", outcome["result"], outcome)
        self.assertEqual("weekly", outcome["reason"])
        identifier = backup.copy_id(NOW, "weekly")
        self.assertEqual(identifier, outcome["copy"])
        self.assertEqual([identifier], rig.copies())
        folder = rig.copy_dir(identifier)
        self.assertEqual(sorted([".done", "box.age", "journal-export.json.age", "manifest.json", "store.sqlite.age"]), sorted(os.listdir(folder)))

        # The manifest, unencrypted: what the copy holds and each file's hash.
        with open(os.path.join(folder, "manifest.json"), encoding="utf-8") as f:
            manifest = json.load(f)
        self.assertEqual((1, "gvf", backup.iso(NOW), "weekly", "1.4.0", 5), tuple(manifest[k] for k in ("version", "box", "time", "reason", "hubVersion", "schemaVersion")))
        self.assertEqual({"entries": 412, "incidents": 3, "register": 27}, manifest["counts"])
        self.assertEqual(rig.system.info["devices"], manifest["devices"])
        self.assertEqual(ASSOCIATION, manifest["associationId"])
        # The box's own access point's address (P5-24): what a box that takes over looks for.
        self.assertEqual("00:c0:ca:98:76:54", manifest["apBssid"])
        for name, _ in backup.COPY_FILES:
            self.assertEqual(backup.sha256_of(os.path.join(folder, name)), manifest["files"][name]["sha256"])
            self.assertEqual(os.path.getsize(os.path.join(folder, name)), manifest["files"][name]["sizeBytes"])
        self.assertEqual(outcome["sizeBytes"], sum(entry["sizeBytes"] for entry in manifest["files"].values()))

        # Every file opens with the backup key and holds what the box had; nothing on the stick
        # is readable without it.
        self.assertTrue(self.decrypt(os.path.join(folder, "store.sqlite.age")).startswith(b"SQLite format 3\x00"))
        self.assertIn("Hans er hørt 19:12", self.decrypt(os.path.join(folder, "journal-export.json.age")).decode("utf-8"))
        with open(os.path.join(rig.root, "box.tar"), "wb") as f:
            f.write(self.decrypt(os.path.join(folder, "box.age")))
        with tarfile.open(os.path.join(rig.root, "box.tar")) as tar:
            names = sorted(member.name for member in tar.getmembers() if member.isreg())
        self.assertEqual(["box.env", "box/agent.env", "box/applied.json", "box/backup-stick.json", "cert/fullchain.pem", "cert/privkey.pem", "hub/box.json",
                          "lego/accounts/account.json", "ssh/authorized_keys"], names)
        for name, content in rig.tree(rig.stick).items():
            for secret in (b"PLAINTEXT", b"test-desec-token-not-real-0001", b"BEGIN EC PRIVATE KEY", b"korrekt-hest"):
                self.assertNotIn(secret, content, name)
            if name.endswith(".age"):
                self.assertTrue(content.startswith(b"age-encryption.org/v1\n"), name)

        # Mounted with the options, written, unmounted and mounted again for the read-back, and
        # unmounted when the run ends; the plain files are gone from /data.
        mounts = [c for c in rig.system.commands if c[0] == "mount"]
        self.assertEqual(2, len(mounts))
        for argv in mounts:
            self.assertEqual(["mount", "-t", "vfat", "-o"], argv[:4])
            self.assertEqual(["nodev", "nosuid", "noexec"], argv[4].split(",")[:3])
            self.assertEqual(["/dev/sda1", rig.stick], argv[5:])
        words = [c[0] for c in rig.system.commands if c[0] in ("mount", "umount", "sync")]
        self.assertEqual(["mount", "sync", "umount", "mount", "sync", "umount"], words)
        self.assertFalse(os.path.exists(rig.paths.staging))
        self.assertFalse(os.path.exists(rig.paths.running))

        # One line says what was decided and why.
        self.assertEqual(1, len(rig.lines), rig.lines)
        self.assertTrue(rig.lines[0].startswith("weekly: the stick holds no good copy of this box yet; wrote " + identifier), rig.lines[0])

    def test_hour_after_hour_nothing_then_activity_then_weekly(self):
        rig = Rig(self, self.recipient)
        self.assertEqual("ok", rig.run()["result"])
        rig.system.commands.clear()

        # An hour later nothing has changed: nothing is copied, and the stick is not even mounted.
        rig.system.time += 3600
        outcome = rig.run()
        self.assertEqual(("nothing", None), (outcome["result"], outcome["reason"]))
        self.assertEqual("nothing: the journal is as the newest copy has it", rig.lines[-1])
        self.assertNotIn("mount", [c[0] for c in rig.system.commands])
        self.assertEqual(1, len(rig.copies()))

        # An entry was written: the marker moved.
        rig.system.time += 3600
        rig.system.info = dict(rig.system.info, marker="b" * 64, entries=413)
        outcome = rig.run()
        self.assertEqual(("ok", "activity"), (outcome["result"], outcome["reason"]))
        self.assertTrue(rig.lines[-1].startswith("activity: the journal changed since the newest copy; wrote "))
        self.assertEqual(2, len(rig.copies()))

        # Eight days of nothing: the weekly copy, although the journal is as it was.
        rig.system.time += 8 * DAY
        outcome = rig.run()
        self.assertEqual(("ok", "weekly"), (outcome["result"], outcome["reason"]))
        self.assertIn("8 days old", rig.lines[-1])
        # The first two copies were of one day, now older than 48 hours: that day keeps its newest.
        self.assertEqual(f"deleted {backup.copy_id(NOW, 'weekly')}: beyond what the box keeps", rig.lines[-2])
        self.assertEqual(2, len(rig.copies()))

        # What the agent remembers between runs is what the portal lists, newest first.
        state = load(rig.paths.state)
        self.assertEqual([backup.copy_id(rig.system.time, "weekly"), backup.copy_id(NOW + 7200, "activity")], [c["id"] for c in state["copies"]])
        self.assertEqual(backup.iso(rig.system.time), state["newestGoodAt"])
        self.assertEqual("b" * 64, state["newestMarker"])
        self.assertEqual("ok", state["last"]["result"])

    def test_manual_and_before_update_copy_whatever_the_table_says(self):
        rig = Rig(self, self.recipient)
        self.assertEqual("ok", rig.run()["result"])
        for seconds, reason in ((60, "manual"), (120, "before-update")):
            rig.system.time = NOW + seconds
            outcome = rig.run(reason)
            self.assertEqual(("ok", reason, backup.copy_id(NOW + seconds, reason)), (outcome["result"], outcome["reason"], outcome["copy"]))
        self.assertEqual(3, len(rig.copies()))
        # "Back up now" pressed while a run is at work: the request is taken when the run ends.
        rig.system.time = NOW + 180
        rig.write(rig.paths.request, json.dumps({"reason": "manual", "requestId": "x"}))
        outcome = rig.run()
        self.assertEqual(("ok", "manual"), (outcome["result"], outcome["reason"]))
        self.assertFalse(os.path.exists(rig.paths.request))

    def test_no_stick_no_key_and_a_stick_that_is_not_this_boxs_write_nothing(self):
        # No stick at all.
        rig = Rig(self, self.recipient)
        rig.system.blockdevices = lsblk(tran="nvme")
        outcome = rig.run()
        self.assertEqual("no_stick", outcome["result"])
        self.assertEqual(["no stick: nothing copied"], rig.lines)
        # A stick nobody told the box to use.
        rig = Rig(self, self.recipient, adopted=False)
        before = rig.tree(rig.stick)
        self.assertEqual("no_stick", rig.run("manual")["result"])
        self.assertEqual(before, rig.tree(rig.stick))
        self.assertNotIn("mount", [c[0] for c in rig.system.commands])
        # Another stick than the one it was told to use.
        rig = Rig(self, self.recipient)
        rig.system.blockdevices = lsblk(uuid="FFFF-0000")
        self.assertEqual("no_stick", rig.run()["result"])
        # The right filesystem id, but stick.json names another box: never written.
        rig = Rig(self, self.recipient, adopted=False)
        rig.adopt(box="nord")
        before = rig.tree(rig.stick)
        outcome = rig.run("manual")
        self.assertEqual("no_stick", outcome["result"])
        self.assertIn("another box or association", outcome["message"])
        self.assertEqual(before, rig.tree(rig.stick))
        # ... or another association.
        rig = Rig(self, self.recipient, adopted=False)
        rig.adopt(association=OTHER_ASSOCIATION)
        self.assertEqual("no_stick", rig.run("manual")["result"])
        self.assertEqual([], rig.copies())
        # No backup key: nothing can be encrypted, so nothing is copied.
        rig = Rig(self, None)
        outcome = rig.run()
        self.assertEqual("no_key", outcome["result"])
        self.assertEqual([], rig.copies())
        # An ext4 stick.
        rig = Rig(self, self.recipient)
        rig.system.blockdevices = lsblk("ext4")
        self.assertEqual("no_stick", rig.run()["result"])
        self.assertNotIn("mount", [c[0] for c in rig.system.commands])

    def test_a_file_that_reads_back_differently_fails_the_copy_and_removes_it(self):
        rig = Rig(self, self.recipient)

        def corrupt():
            # Between the write and the read-back: one byte of the store's file changes on the stick.
            path = os.path.join(rig.copy_dir(backup.copy_id(NOW, "weekly")), "store.sqlite.age")
            with open(path, "r+b") as f:
                f.seek(100)
                byte = f.read(1)
                f.seek(100)
                f.write(bytes([byte[0] ^ 0x01]))

        rig.system.on_unmount = corrupt
        outcome = rig.run()
        self.assertEqual("failed", outcome["result"])
        self.assertIn("store.sqlite.age read back from the stick is not what was written", outcome["message"])
        self.assertEqual([], rig.copies())
        self.assertEqual("umount", [c[0] for c in rig.system.commands if c[0] in ("mount", "umount")][-1])
        # The next run writes a good one.
        rig.system.time += 3600
        self.assertEqual("ok", rig.run()["result"])

    def test_an_incomplete_copy_is_deleted_by_the_next_run_and_never_counts(self):
        rig = Rig(self, self.recipient)
        cut_off = rig.fake_copy(NOW - 3600, "activity", done=False, marker="a" * 64)
        good = rig.fake_copy(NOW - 2 * DAY, "weekly", marker="b" * 64)
        outcome = rig.run()
        # The copy without .done is gone; the decision was taken on the good one (its marker differs).
        self.assertEqual(("ok", "activity"), (outcome["result"], outcome["reason"]))
        self.assertNotIn(cut_off, rig.copies())
        self.assertIn(good, rig.copies())
        self.assertIn(f"deleted {cut_off}: an incomplete copy (no .done)", rig.lines)

    def test_a_copy_cut_off_by_the_hub_or_the_mount_fails_and_leaves_nothing(self):
        rig = Rig(self, self.recipient)
        rig.system.mount_fails = True
        outcome = rig.run()
        self.assertEqual("failed", outcome["result"])
        self.assertIn("could not be mounted", outcome["message"])
        self.assertEqual([], rig.copies())
        rig = Rig(self, self.recipient)
        hub = rig.system.hub
        rig.system.hub = lambda args: agent.Result(1, "", "bcentral: the store's copy failed its integrity check") if args[0] == "backup-set" else hub(args)
        outcome = rig.run()
        self.assertEqual("failed", outcome["result"])
        self.assertIn("integrity check", outcome["message"])
        self.assertEqual([], rig.copies())
        self.assertEqual("umount", [c[0] for c in rig.system.commands if c[0] in ("mount", "umount")][-1])

    def test_the_old_copies_are_thinned_after_a_copy_and_a_full_stick_is_said(self):
        rig = Rig(self, self.recipient)
        # Three copies of one day, 100 days ago, and one of 500 days ago.
        old = [rig.fake_copy(NOW - 100 * DAY - hours * 3600, "activity") for hours in (0, 1, 2)]
        ancient = rig.fake_copy(NOW - 500 * DAY, "weekly")
        outcome = rig.run()
        self.assertEqual("ok", outcome["result"])
        self.assertEqual(sorted([old[0], outcome["copy"]]), rig.copies(), "the newest of the day stays for its week; the rest is beyond the rules")
        self.assertIn(f"deleted {ancient}: beyond what the box keeps", rig.lines)

        # No room, and every copy left is one the box keeps: nothing is written, and it is said.
        rig.system.time += 3600
        rig.system.info = dict(rig.system.info, marker="c" * 64)
        rig.system.free = 1024
        before = rig.copies()
        outcome = rig.run()
        self.assertEqual("stick_full", outcome["result"])
        self.assertIn("every copy left is one the box keeps", outcome["message"])
        self.assertEqual(before, rig.copies())
        self.assertTrue(rig.lines[-1].startswith("stick_full: "))

    def test_the_command(self):
        self.assertEqual(2, backup.main([]))
        self.assertEqual(2, backup.main(["run", "--reason", "because"]))
        self.assertEqual(2, backup.main(["restore"]))


# --- the agent's side -------------------------------------------------------------------------------


class Agent(unittest.TestCase):
    def backups(self, rig: Rig, mode: str = "operational", presence: bool = False) -> backup.Backups:
        rig.applied = []
        return backup.Backups(rig.system, rig.paths, log=rig.lines.append, mode=lambda: mode, presence_open=lambda now: presence, apply_restored=lambda: rig.applied.append(True))

    def test_use_this_stick_adopts_a_new_stick_and_never_one_that_is_somebodys(self):
        rig = Rig(self, "age1" + "q" * 58, adopted=False)
        side = self.backups(rig)
        side.start()
        listing = load(rig.paths.backups)
        self.assertEqual(("new", False, []), (listing["stick"]["state"], listing["known"], listing["copies"]))
        # One read-only look classified it; the next publish does not mount again.
        self.assertEqual(1, len([c for c in rig.system.commands if c[0] == "mount"]))
        self.assertTrue(rig.system.commands[[c[0] for c in rig.system.commands].index("mount")][4].startswith("ro,"))
        side.tick(NOW + 5)
        self.assertEqual(1, len([c for c in rig.system.commands if c[0] == "mount"]))

        rig.write(rig.paths.stick_flag, json.dumps({"requestId": "01JE0000000000000000000REQ", "action": "use"}))
        self.assertTrue(side.tick(NOW + 10))
        answer = load(rig.paths.stick_result)
        self.assertEqual(("01JE0000000000000000000REQ", True), (answer["requestId"], answer["accepted"]))
        self.assertFalse(os.path.exists(rig.paths.stick_flag))
        with open(os.path.join(rig.stick, backup.STICK_DIR, backup.STICK_JSON), encoding="utf-8") as f:
            mine = json.load(f)
        self.assertEqual((1, ASSOCIATION, "gvf", OLD_HUB), (mine["version"], mine["associationId"], mine["boxName"], mine["hubId"]))
        listing = load(rig.paths.backups)
        self.assertEqual(("adopted", True, "gvf"), (listing["stick"]["state"], listing["known"], listing["stick"]["boxName"]))
        self.assertEqual("umount", [c[0] for c in rig.system.commands if c[0] in ("mount", "umount")][-1])

        # Forget: the box stops using it; the stick is not touched.
        before = rig.tree(rig.stick)
        rig.write(rig.paths.stick_flag, json.dumps({"requestId": "r2", "action": "forget"}))
        side.tick(NOW + 20)
        self.assertTrue(load(rig.paths.stick_result)["accepted"])
        self.assertFalse(os.path.exists(rig.paths.known))
        self.assertEqual(before, rig.tree(rig.stick))
        # Its stick.json names this box, so it is not somebody else's: it can be used again.
        rig.write(rig.paths.stick_flag, json.dumps({"requestId": "r3", "action": "use"}))
        side.tick(NOW + 30)
        self.assertTrue(load(rig.paths.stick_result)["accepted"])
        self.assertEqual(before, rig.tree(rig.stick))

    def test_a_foreign_an_unusable_and_an_absent_stick_are_refused_in_words(self):
        cases = (
            (lambda rig: rig.adopt(box="nord", known=False), "stick_refused", "the stick belongs to box 'nord'; it is shown, never written"),
            (lambda rig: rig.adopt(association=OTHER_ASSOCIATION, known=False), "stick_refused", "the stick belongs to box 'gvf' of another association; it is shown, never written"),
            (lambda rig: setattr(rig.system, "blockdevices", lsblk("ext4")), "stick_refused", "the stick cannot be used: it is ext4, not FAT32 or exFAT; the box never formats a stick"),
            (lambda rig: setattr(rig.system, "blockdevices", lsblk(parts=3)), "stick_refused", "the stick cannot be used: it does not have exactly one partition; the box never formats a stick"),
            (lambda rig: setattr(rig.system, "blockdevices", lsblk(tran="nvme")), "no_stick", "no stick is plugged in"),
        )
        for prepare, code, reason in cases:
            rig = Rig(self, "age1" + "q" * 58, adopted=False)
            prepare(rig)
            before = rig.tree(rig.stick)
            side = self.backups(rig)
            rig.write(rig.paths.stick_flag, json.dumps({"requestId": "r", "action": "use"}))
            side.tick(NOW)
            answer = load(rig.paths.stick_result)
            self.assertEqual((False, code, reason), (answer["accepted"], answer["code"], answer["reason"]))
            self.assertEqual(before, rig.tree(rig.stick))
            self.assertFalse(os.path.exists(rig.paths.known))
        # A foreign stick is shown as that.
        rig = Rig(self, "age1" + "q" * 58, adopted=False)
        rig.adopt(box="nord", known=False)
        listing = self.backups(rig).listing(NOW)
        self.assertEqual(("foreign", "nord"), (listing["stick"]["state"], listing["stick"]["boxName"]))
        self.assertNotIn("mount", " ".join(c[0] for c in rig.system.commands if c[0] == "mount" and not c[4].startswith("ro,")))

    def test_back_up_now_hands_the_request_to_the_unit(self):
        rig = Rig(self, "age1" + "q" * 58)
        side = self.backups(rig)
        rig.write(rig.paths.now_flag, "01JE0000000000000000000REQ\n")
        self.assertTrue(side.tick(NOW))
        self.assertFalse(os.path.exists(rig.paths.now_flag))
        self.assertEqual("manual", load(rig.paths.request)["reason"])
        self.assertIn(["systemctl", "start", "--no-block", "box-backup.service"], rig.system.commands)
        self.assertTrue(side.listing(NOW)["running"])

    def test_the_status_block_warns_material_a_known_stick_that_is_absent(self):
        rig = Rig(self, "age1" + "q" * 58)
        side = self.backups(rig)
        rig.system.blockdevices = lsblk(tran="nvme")
        block = side.block(NOW)
        self.assertEqual({"present": False, "known": True, "label": None, "freeBytes": None, "refused": None}, block["stick"])
        self.assertEqual((None, None, 0, False), (block["last"], block["newestGoodAt"], block["copies"], block["running"]))
        self.assertNotIn("takeover", block)
        # With the fake system of the agent's own tests: no lsblk at all is no stick.
        fake = FakeSystem()
        self.assertEqual({"present": False, "known": False, "label": None, "freeBytes": None, "refused": None}, backup.Backups(fake).block(NOW)["stick"])

    def test_the_agent_settles_a_takeover_before_it_applies_anything_at_start(self):
        # P5-19: what is applied at a start is one box's configuration, never half of each.
        fake = FakeSystem()
        fake.files[agent.APPLIED_JSON] = json.dumps(EXAMPLE)
        said = []
        box = agent.Agent(fake, log=said.append)
        order = []
        real_apply = box.apply
        box.backups.resume = lambda apply: order.append(("resume", apply)) or False
        box.apply = lambda doc, why: order.append(("apply", why)) or real_apply(doc, why)
        box.start()
        self.assertEqual([("resume", False), ("apply", "boot")], order[:2])
        # What a takeover left never keeps the agent from starting.
        fake = FakeSystem()
        box = agent.Agent(fake, log=said.append)

        def broken(apply):
            raise OSError("Input/output error")

        box.backups.resume = broken
        box.start()
        self.assertIn("backups: an interrupted takeover was not settled: Input/output error", said)
        self.assertIn(agent.STATUS_JSON, fake.files)

    def test_the_agent_carries_the_backups_through_its_own_loop(self):
        fake = FakeSystem()
        box = agent.Agent(fake, log=lambda text: None)
        box.start()
        paths = backup.Paths()
        self.assertIn(paths.backups, fake.files)
        self.assertIn("backup", json.loads(fake.files[agent.STATUS_JSON]))
        fake.files[paths.now_flag] = "01JE0000000000000000000REQ\n"
        box.tick(NOW + 2)
        self.assertNotIn(paths.now_flag, fake.files)
        self.assertIn(["systemctl", "start", "--no-block", "box-backup.service"], fake.commands)


# --- the takeover -----------------------------------------------------------------------------------


@unittest.skipUnless(AGE, "age is not installed (box/check.sh runs these in its container)")
class Takeover(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.keys = tempfile.mkdtemp(prefix="bcentral-keys-")
        cls.identity = os.path.join(cls.keys, "not-real-backup-key.txt")
        cls.recipient = keygen(cls.identity)
        cls.other_identity = os.path.join(cls.keys, "not-real-other-key.txt")
        keygen(cls.other_identity)

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.keys, ignore_errors=True)

    def dead_box_stick(self) -> tuple:
        """A box that ran and copied to its stick; the stick is what is left of it."""
        dead = Rig(self, self.recipient)
        outcome = dead.run()
        self.assertEqual("ok", outcome["result"], outcome)
        return dead, outcome["copy"]

    def spare(self, dead: Rig, presence: bool = True, mode: str = "setup") -> tuple:
        """A fresh box in setup mode with the dead box's stick in its port."""
        rig = Rig(self, adopted=False, configured=False)
        # Another machine: its own adapters, its own access point's address.
        rig.set_ap("00:c0:ca:11:22:33")
        shutil.rmtree(rig.stick)
        shutil.copytree(dead.stick, rig.stick)
        rig.write(os.path.join(rig.data, "box.env"), "BOX_SETUP_PASSPHRASE=bcentral-setup\nBOX_DOMAIN=bcentral.dk\n")
        rig.write(os.path.join(rig.data, "ssh", "host", "ssh_host_ed25519_key"), "not-real host key of the spare\n")
        rig.system.info = dict(rig.system.info, hubId="01JE00000000000000000SPARE", associationId="01JE0000000000000000000SET")
        rig.system.write_store(rig.paths.store)
        rig.applied = []
        side = backup.Backups(rig.system, rig.paths, log=rig.lines.append, mode=lambda: mode, presence_open=lambda now: presence, apply_restored=lambda: rig.applied.append(True))
        return rig, side

    def offer(self, rig: Rig, side) -> dict:
        rig.write(rig.paths.offer_flag, "01JE000000000000000000FFER\n")
        side.tick(rig.system.time)
        return load(rig.paths.offer)

    def encrypted_key(self, recipient: str, identity: str | None = None) -> str:
        """What the browser posts: the backup key, encrypted with age to the offer's recipient."""
        with open(identity or self.identity, "rb") as f:
            key = f.read()
        cipher = subprocess.run(["age", "--encrypt", "--recipient", recipient], input=key, check=True, capture_output=True).stdout
        return base64.b64encode(cipher).decode("ascii")

    def ask(self, rig: Rig, side, copy: str, key: str, box: str = "gvf") -> dict:
        rig.write(rig.paths.takeover_flag, json.dumps({"requestId": "01JE0000000000000000000REQ", "copy": copy, "boxName": box, "encryptedKey": key}))
        side.tick(rig.system.time)
        return load(rig.paths.takeover_result)

    def test_a_spare_box_takes_over_from_the_copy_into_a_fresh_data(self):
        dead, copy = self.dead_box_stick()
        rig, side = self.spare(dead)
        offer = self.offer(rig, side)
        self.assertEqual("01JE000000000000000000FFER", offer["requestId"])
        self.assertIsNotNone(re.fullmatch(config.PATTERNS["AgeRecipient"], offer["recipient"]))
        self.assertEqual(("foreign", "gvf"), (offer["stick"]["state"], offer["stick"]["boxName"]))
        self.assertEqual([(copy, "gvf", 412)], [(c["id"], c["boxName"], c["entries"]) for c in offer["copies"]])
        self.assertNotIn("marker", offer["copies"][0])
        # The one-time key's private half: tmpfs, root only.
        if os.name != "nt":
            self.assertEqual(0o600, os.stat(rig.paths.offer_identity).st_mode & 0o777)

        stick_before = rig.tree(rig.stick)
        answer = self.ask(rig, side, copy, self.encrypted_key(offer["recipient"]))
        self.assertEqual((True, None), (answer["accepted"], answer["code"]), answer)
        # Step 1 is over and nothing of /data has changed yet; the keys are gone already.
        self.assertFalse(os.path.exists(os.path.join(rig.data, "cert")))
        for path in (rig.paths.offer_identity, rig.paths.takeover_key, rig.paths.takeover_cipher):
            self.assertFalse(os.path.exists(path), path)
        self.assertEqual("restoring", side.block(rig.system.time)["takeover"]["state"])
        self.assertNotIn(["systemctl", "stop", "box-hub.service"], rig.system.commands)

        # The next tick restores, in the one order.
        rig.system.commands.clear()
        self.assertTrue(side.tick(rig.system.time + 2))
        words = [" ".join(c[5:6] if c[0] == "docker" else c[:3]) for c in rig.system.commands if c[0] in ("docker", "systemctl")]
        self.assertEqual(["takeover", "systemctl stop box-hub.service", "systemctl start box-hub.service"], words)
        self.assertEqual([True], rig.applied, "the restored configuration was applied once")
        rotate = next(c for c in rig.system.commands if c[0] == "docker")
        self.assertEqual(["takeover", "--backup-at", backup.iso(NOW), "--name", "gvf", "--data", "/data/takeover-scratch"], rotate[5:])

        # /data is the dead box's: every file of the list, byte for byte, and the store with the
        # rotated identity. The spare's own host key is still its own.
        dead_files = dead.tree(dead.data)
        mine = rig.tree(rig.data)
        for name in ("hub/box.json", "box/applied.json", "box/agent.env", "box.env", "cert/fullchain.pem", "cert/privkey.pem", "lego/accounts/account.json", "ssh/authorized_keys"):
            self.assertEqual(dead_files[name], mine[name], name)
        self.assertEqual(b"not-real host key of the spare\n", mine["ssh/host/ssh_host_ed25519_key"])
        meta = DiskSystem.meta(rig.paths.store)
        self.assertEqual((NEW_HUB, ASSOCIATION, backup.iso(NOW)), (meta["hub.deviceId"], meta["association"], meta["takeover.backupAt"]))
        self.assertFalse(os.path.exists(rig.paths.scratch))
        self.assertFalse(os.path.exists(rig.paths.store + "-wal"))

        # The stick was read, never written, and is this box's backup stick from now on.
        self.assertEqual(stick_before, rig.tree(rig.stick))
        known = load(rig.paths.known)
        self.assertEqual((UUID, "gvf"), (known["uuid"], known["boxName"]))
        for argv in (c for c in rig.system.commands if c[0] == "mount"):
            self.assertTrue(argv[4].startswith("ro,nodev,nosuid,noexec"), argv)

        # What the wizard shows: done, from which copy, and what may be missing.
        block = side.block(rig.system.time + 3)["takeover"]
        self.assertEqual(("done", copy), (block["state"], block["copy"]))
        self.assertIn(f"restored from the copy of {backup.iso(NOW)}", block["message"])
        self.assertIn("must be entered again", block["message"])
        self.assertIn("The old box must stay switched off", block["message"])

        # And the restored box copies on to the same stick, beside the dead box's copies.
        rig.system.time += 3600
        rig.system.info = dict(rig.system.info, hubId=NEW_HUB, associationId=ASSOCIATION, marker="d" * 64)
        outcome = backup.Run(rig.system, rig.paths, log=rig.lines.append).run()
        self.assertEqual(("ok", "activity"), (outcome["result"], outcome["reason"]), outcome)
        self.assertEqual(2, len(rig.copies()))

    def refused(self, prepare, expected: str, key_identity: str | None = None, copy_of=None, box: str = "gvf"):
        dead, copy = self.dead_box_stick()
        rig, side = self.spare(dead)
        prepare(rig, copy)
        offer = self.offer(rig, side)
        data_before, stick_before = rig.data_tree(), rig.tree(rig.stick)
        answer = self.ask(rig, side, copy_of(copy) if copy_of else copy, self.encrypted_key(offer["recipient"], key_identity), box)
        self.assertEqual((False, "takeover_refused"), (answer["accepted"], answer["code"]), answer)
        self.assertTrue(answer["reason"].startswith(expected), answer["reason"])
        self.assertTrue(answer["reason"].endswith("; nothing was written"), answer["reason"])
        # Nothing was written: /data is byte for byte what it was (bar the agent's note of the
        # refusal), the stick too, no key is left behind, and the next tick restores nothing.
        note = rig.tree(rig.data).get("box/takeover.json")
        self.assertEqual(data_before, rig.data_tree())
        self.assertEqual(stick_before, rig.tree(rig.stick))
        for path in (rig.paths.offer_identity, rig.paths.takeover_key, rig.paths.takeover_cipher, rig.paths.scratch):
            self.assertFalse(os.path.exists(path), path)
        rig.system.commands.clear()
        side.tick(rig.system.time + 2)
        self.assertEqual([], [c for c in rig.system.commands if c[0] in ("docker", "systemctl")])
        self.assertEqual([], rig.applied)
        if note is not None:
            self.assertEqual("failed", json.loads(note)["state"])
        return answer

    def change_byte(self, name: str):
        def prepare(rig, copy):
            path = os.path.join(rig.copy_dir(copy), name)
            with open(path, "r+b") as f:
                f.seek(os.path.getsize(path) // 2)
                byte = f.read(1)
                f.seek(os.path.getsize(path) // 2)
                f.write(bytes([byte[0] ^ 0x80]))
        return prepare

    def test_a_wrong_key_is_refused_naming_the_file(self):
        self.refused(lambda rig, copy: None, "store.sqlite.age: the backup key does not open it", key_identity=self.other_identity)

    def test_a_changed_byte_in_any_file_is_refused_naming_the_file(self):
        for name, _ in backup.COPY_FILES:
            self.refused(self.change_byte(name), f"{name}: the SHA-256 is not the manifest's")

    def test_a_changed_file_with_a_manifest_changed_to_match_still_does_not_open(self):
        def prepare(rig, copy):
            self.change_byte("box.age")(rig, copy)
            path = os.path.join(rig.copy_dir(copy), backup.MANIFEST)
            with open(path, encoding="utf-8") as f:
                manifest = json.load(f)
            manifest["files"]["box.age"]["sha256"] = backup.sha256_of(os.path.join(rig.copy_dir(copy), "box.age"))
            rig.write(path, json.dumps(manifest))
        self.refused(prepare, "box.age: the backup key does not open it")

    def test_a_copy_of_another_association_is_refused(self):
        # The stick is one association's, the copy on it names another.
        def other_manifest(rig, copy):
            path = os.path.join(rig.copy_dir(copy), backup.MANIFEST)
            with open(path, encoding="utf-8") as f:
                manifest = json.load(f)
            manifest["associationId"] = OTHER_ASSOCIATION
            rig.write(path, json.dumps(manifest))
        self.refused(other_manifest, "manifest.json: it names another association than the stick does")

        # The store inside is another association's than the manifest and the stick say.
        dead = Rig(self, self.recipient)
        dead.system.store_association = OTHER_ASSOCIATION
        copy = dead.run()["copy"]
        rig, side = self.spare(dead)
        offer = self.offer(rig, side)
        before = rig.data_tree()
        answer = self.ask(rig, side, copy, self.encrypted_key(offer["recipient"]))
        self.assertEqual("store.sqlite.age: the store is another association's than the manifest names; nothing was written", answer["reason"])
        self.assertEqual(before, rig.data_tree())

    def test_a_store_a_newer_hub_wrote_is_refused_by_the_hub_itself(self):
        dead = Rig(self, self.recipient)
        dead.system.store_schema = KNOWN_SCHEMA + 1
        copy = dead.run()["copy"]
        rig, side = self.spare(dead)
        offer = self.offer(rig, side)
        before = rig.data_tree()
        answer = self.ask(rig, side, copy, self.encrypted_key(offer["recipient"]))
        self.assertFalse(answer["accepted"])
        self.assertTrue(answer["reason"].startswith("store.sqlite.age: this box's hub cannot open it: bcentral: the store was written by a newer version of BCentral"), answer["reason"])
        self.assertEqual(before, rig.data_tree())
        self.assertNotIn(["systemctl", "stop", "box-hub.service"], rig.system.commands)

    def test_an_incomplete_copy_an_unknown_copy_and_a_key_for_nobody_are_refused(self):
        self.refused(lambda rig, copy: os.remove(os.path.join(rig.copy_dir(copy), backup.DONE)), "the copy: it is not complete (no .done)")
        self.refused(lambda rig, copy: None, "the copy: it is not complete", copy_of=lambda copy: "20200101T000000Z-weekly")
        self.refused(lambda rig, copy: None, "takeover: not a copy of a box", copy_of=lambda copy: "../../etc")
        self.refused(lambda rig, copy: None, "takeover: not a copy of a box", box="../gvf")
        # The key was encrypted to something else than this box's one-time key.
        dead, copy = self.dead_box_stick()
        rig, side = self.spare(dead)
        self.offer(rig, side)
        answer = self.ask(rig, side, copy, self.encrypted_key(self.recipient))
        self.assertEqual("the backup key: it was not encrypted to this box's one-time key; nothing was written", answer["reason"])
        # ... or the offer is older than ten minutes.
        rig, side = self.spare(dead)
        offer = self.offer(rig, side)
        rig.system.time += backup.OFFER_SECONDS + 1
        answer = self.ask(rig, side, copy, self.encrypted_key(offer["recipient"]))
        self.assertTrue(answer["reason"].startswith("the backup key: the one-time key it was encrypted to has expired"), answer["reason"])

    def test_only_a_box_in_setup_mode_with_the_button_pressed_offers_or_takes_over(self):
        dead, copy = self.dead_box_stick()
        for mode, presence, why in (("operational", True, "takeover: this box is set up"), ("setup", False, "takeover: the box's button was not pressed")):
            rig, side = self.spare(dead, presence=presence, mode=mode)
            offer = self.offer(rig, side)
            self.assertEqual((None, None, []), (offer["recipient"], offer["stick"], offer["copies"]))
            self.assertFalse(os.path.exists(rig.paths.offer_identity))
            self.assertNotIn("age-keygen", [c[0] for c in rig.system.commands])
            answer = self.ask(rig, side, copy, base64.b64encode(b"age-encryption.org/v1\nnot-real").decode("ascii"))
            self.assertFalse(answer["accepted"])
            self.assertTrue(answer["reason"].startswith(why), answer["reason"])


# --- a stick at SuperSpeed (P5-19) --------------------------------------------------------------------


class Speed(unittest.TestCase):
    def backups(self, rig: Rig, mode: str = "operational", presence: bool = False) -> backup.Backups:
        return backup.Backups(rig.system, rig.paths, log=rig.lines.append, mode=lambda: mode, presence_open=lambda now: presence)

    def mounts(self, rig: Rig) -> list:
        return [c for c in rig.system.commands if c[0] in ("mount", "umount")]

    def recipient(self) -> str:
        """A key pair made for this test: the tests that write a copy encrypt for real."""
        if not AGE:
            self.skipTest("age is not installed (box/check.sh runs these in its container)")
        keys = tempfile.mkdtemp(prefix="bcentral-keys-")
        self.addCleanup(shutil.rmtree, keys, True)
        return keygen(os.path.join(keys, "not-real-backup-key.txt"))

    def test_the_speed_is_the_usb_devices_above_the_disk_in_sysfs(self):
        rig = Rig(self, "age1" + "q" * 58)
        for text, speed in (("480", 480), ("5000", 5000), ("10000", 10000), ("20000", 20000), ("12", 12), ("1.5", 1), (None, None), ("unknown", None), ("", None)):
            rig.set_speed(text)
            self.assertEqual(speed, backup.usb_speed("sda", rig.paths.sys_block), repr(text))
        # A disk sysfs does not have, and a name that is no disk's.
        self.assertIsNone(backup.usb_speed("sdb", rig.paths.sys_block))
        self.assertIsNone(backup.usb_speed("../../../etc", rig.paths.sys_block))
        self.assertEqual(5000, backup.SUPERSPEED_MBPS)

    def test_a_stick_at_480_is_fine_and_nothing_is_said_about_its_speed(self):
        rig = Rig(self, self.recipient(), adopted=False)
        side = self.backups(rig)
        side.start()
        self.assertEqual(("new", None), (load(rig.paths.backups)["stick"]["state"], load(rig.paths.backups)["stick"]["reason"]))
        self.assertIsNone(side.block(NOW)["stick"]["refused"])
        rig.write(rig.paths.stick_flag, json.dumps({"requestId": "r", "action": "use"}))
        side.tick(NOW + 5)
        self.assertTrue(load(rig.paths.stick_result)["accepted"])
        self.assertEqual("ok", rig.run()["result"])
        self.assertEqual([], [line for line in rig.lines if "speed" in line.lower()])

    def test_a_new_stick_at_superspeed_is_refused_not_adopted_and_nothing_is_written(self):
        for speed in ("5000", "10000"):
            rig = Rig(self, "age1" + "q" * 58, adopted=False)
            rig.set_speed(speed)
            before = rig.tree(rig.stick)
            side = self.backups(rig)
            side.start()
            stick = load(rig.paths.backups)["stick"]
            self.assertEqual(("refused", "superspeed", "BACKUP", None, None), (stick["state"], stick["reason"], stick["label"], stick["freeBytes"], stick["boxName"]), speed)
            status = side.block(NOW)["stick"]
            self.assertEqual({"present": False, "known": False, "label": "BACKUP", "freeBytes": None, "refused": "superspeed"}, status)
            rig.write(rig.paths.stick_flag, json.dumps({"requestId": "r", "action": "use"}))
            side.tick(NOW + 5)
            answer = load(rig.paths.stick_result)
            self.assertEqual((False, "stick_refused"), (answer["accepted"], answer["code"]))
            self.assertEqual("the stick is not used: it is in a blue (USB 3) port and runs at SuperSpeed, which disturbs the radios; move it to a black port; nothing was written to it", answer["reason"])
            # Not adopted, never mounted — not even read-only — and not a byte on it changed.
            self.assertFalse(os.path.exists(rig.paths.known))
            self.assertFalse(os.path.exists(rig.paths.seen))
            self.assertEqual([], self.mounts(rig), speed)
            self.assertEqual(before, rig.tree(rig.stick))
            # A run (the timer's) writes nothing either, and says why.
            outcome = rig.run()
            self.assertEqual("no_stick", outcome["result"])
            self.assertTrue(outcome["message"].startswith("refused: superspeed"), outcome["message"])
            self.assertEqual(before, rig.tree(rig.stick))
            self.assertEqual([], self.mounts(rig))

    def test_the_boxs_own_stick_moved_to_a_blue_port_is_refused_until_it_is_moved_back(self):
        rig = Rig(self, self.recipient())
        self.assertEqual("ok", rig.run()["result"])
        copies = rig.copies()
        side = self.backups(rig)
        side.start()
        self.assertEqual("adopted", load(rig.paths.backups)["stick"]["state"])
        self.assertTrue(side.block(NOW)["stick"]["present"])

        rig.set_speed("5000")
        rig.system.commands.clear()
        before = rig.tree(rig.stick)
        rig.system.time += 3600
        rig.system.info = dict(rig.system.info, marker="b" * 64)
        outcome = rig.run()
        self.assertEqual(("no_stick", None), (outcome["result"], outcome["copy"]))
        self.assertEqual("refused: superspeed — the stick is not used: it is in a blue (USB 3) port and runs at SuperSpeed, which disturbs the radios; move it to a black port; nothing was written",
                         outcome["message"])
        self.assertEqual("no_stick", rig.run("manual")["result"], "asked for by hand: refused the same")
        self.assertEqual(before, rig.tree(rig.stick))
        self.assertEqual([], self.mounts(rig))
        self.assertEqual(copies, rig.copies())
        # The portal: refused, the box still knows its stick, and the status says both.
        side.tick(rig.system.time)
        listing = load(rig.paths.backups)
        self.assertEqual(("refused", "superspeed", True), (listing["stick"]["state"], listing["stick"]["reason"], listing["known"]))
        status = side.block(rig.system.time)["stick"]
        self.assertEqual((False, True, "superspeed"), (status["present"], status["known"], status["refused"]))

        # Back in a black port: the copy that was due is written.
        rig.set_speed("480")
        outcome = rig.run()
        self.assertEqual(("ok", "activity"), (outcome["result"], outcome["reason"]), outcome)
        side.tick(rig.system.time + 5)
        self.assertEqual("adopted", load(rig.paths.backups)["stick"]["state"])
        self.assertIsNone(side.block(rig.system.time + 5)["stick"]["refused"])

    def test_superspeed_is_said_before_any_other_reason(self):
        # An ext4 stick in a blue port: moving it comes first, the box has not looked further.
        rig = Rig(self, "age1" + "q" * 58, adopted=False)
        rig.system.blockdevices = lsblk("ext4")
        rig.set_speed("5000")
        stick = self.backups(rig).listing(NOW)["stick"]
        self.assertEqual(("refused", "superspeed"), (stick["state"], stick["reason"]))
        rig.set_speed("480")
        stick = self.backups(rig).listing(NOW)["stick"]
        self.assertEqual(("unusable", "filesystem"), (stick["state"], stick["reason"]))

    def test_a_speed_that_cannot_be_read_is_logged_once_and_the_stick_is_used(self):
        rig = Rig(self, self.recipient(), adopted=False)
        rig.set_speed(None)
        side = self.backups(rig)
        side.start()
        for seconds in range(2, 40, 2):
            side.tick(NOW + seconds)
        said = [line for line in rig.lines if "speed" in line]
        self.assertEqual([f"the USB speed of the stick (sda) is not known: no `speed` above {rig.paths.sys_block}/sda; it is used all the same"], said)
        self.assertEqual("new", load(rig.paths.backups)["stick"]["state"])
        rig.write(rig.paths.stick_flag, json.dumps({"requestId": "r", "action": "use"}))
        side.tick(NOW + 60)
        self.assertTrue(load(rig.paths.stick_result)["accepted"])
        # The unit's run is another process: it says it once of its own, and copies.
        lines_before = len(rig.lines)
        self.assertEqual("ok", rig.run()["result"])
        self.assertEqual(1, len([line for line in rig.lines[lines_before:] if "speed" in line]))

    @unittest.skipUnless(AGE, "age is not installed (box/check.sh runs these in its container)")
    def test_a_takeover_is_not_read_from_a_stick_at_superspeed(self):
        keys = tempfile.mkdtemp(prefix="bcentral-keys-")
        self.addCleanup(shutil.rmtree, keys, True)
        identity = os.path.join(keys, "not-real-backup-key.txt")
        dead = Rig(self, keygen(identity))
        copy = dead.run()["copy"]
        rig = Rig(self, adopted=False, configured=False)
        # Another machine: its own adapters, its own access point's address.
        rig.set_ap("00:c0:ca:11:22:33")
        shutil.rmtree(rig.stick)
        shutil.copytree(dead.stick, rig.stick)
        rig.set_speed("10000")
        side = self.backups(rig, mode="setup", presence=True)
        rig.write(rig.paths.offer_flag, "01JE000000000000000000FFER\n")
        side.tick(NOW)
        offer = load(rig.paths.offer)
        self.assertEqual(("refused", "superspeed", []), (offer["stick"]["state"], offer["stick"]["reason"], offer["copies"]))
        self.assertIsNotNone(offer["recipient"])
        with open(identity, "rb") as f:
            cipher = subprocess.run(["age", "--encrypt", "--recipient", offer["recipient"]], input=f.read(), check=True, capture_output=True).stdout
        before = rig.data_tree()
        rig.write(rig.paths.takeover_flag, json.dumps({"requestId": "r", "copy": copy, "boxName": "gvf", "encryptedKey": base64.b64encode(cipher).decode("ascii")}))
        side.tick(NOW + 5)
        answer = load(rig.paths.takeover_result)
        self.assertEqual((False, "takeover_refused"), (answer["accepted"], answer["code"]))
        self.assertEqual("the stick: it is in a blue (USB 3) port and runs at SuperSpeed, which disturbs the radios; move it to a black port and start again; nothing was written", answer["reason"])
        self.assertEqual(before, rig.data_tree())
        self.assertEqual([], self.mounts(rig))
        for path in (rig.paths.offer_identity, rig.paths.takeover_key, rig.paths.takeover_cipher):
            self.assertFalse(os.path.exists(path), path)


# --- the takeover's switch, stopped after every step (P5-19) ------------------------------------------


HERE = os.path.dirname(os.path.abspath(__file__))
RESTORED_FILES = ("hub/box.json", "box/applied.json", "box/agent.env", "box.env", "cert/fullchain.pem", "cert/privkey.pem", "lego/accounts/account.json", "ssh/authorized_keys")
AS_IT_WAS = "as it was: in setup mode, /data byte for byte what it held, nothing staged left"
RESTORED = "fully restored: every file of the copy, the store with the rotated identity, no marker"


@unittest.skipUnless(AGE and hasattr(os, "fork"), "needs age and fork (box/check.sh runs these in its container)")
class Switch(unittest.TestCase):
    """A takeover stopped at every point there is — after the staging, after the hub was stopped,
    after the marker, after each single rename of the list, after the marker was removed — by
    ending the process there with no goodbye, as a pulled plug leaves nobody to tidy up. Then the
    box starts again: box-data's `box-backup takeover-finish`, then the agent. Every time the box
    is one of two things and never anything between."""

    setUpClass = Takeover.__dict__["setUpClass"]
    tearDownClass = Takeover.__dict__["tearDownClass"]
    dead_box_stick = Takeover.dead_box_stick
    spare = Takeover.spare
    offer = Takeover.offer
    encrypted_key = Takeover.encrypted_key
    ask = Takeover.ask

    def begin(self, dead: Rig, copy: str) -> tuple:
        """A spare box with the copy checked and accepted: its next tick restores."""
        rig, side = self.spare(dead)
        offer = self.offer(rig, side)
        before = rig.data_tree()
        answer = self.ask(rig, side, copy, self.encrypted_key(offer["recipient"]))
        self.assertTrue(answer["accepted"], answer)
        # Step 1 changed nothing but its own scratch directory, where the checked copy lies open.
        self.assertEqual(before, {name: data for name, data in rig.data_tree().items() if not name.startswith("hub/takeover-scratch/")})
        return rig, side, before

    def cut(self, work, stop: str) -> int:
        """`work(checkpoint)` in a child process that ends at the checkpoint named `stop`
        (os._exit: no handler, no cleanup, nothing flushed by Python). 77: it was stopped there;
        0: it ran to its end and the point never came."""
        sys.stdout.flush()
        sys.stderr.flush()
        pid = os.fork()
        if pid == 0:
            code = 99
            try:
                def checkpoint(name: str) -> None:
                    if name == stop:
                        os._exit(77)

                work(checkpoint)
                code = 0
            except BaseException:  # noqa: B902 — the child must never return into the test runner
                import traceback
                traceback.print_exc()
            finally:
                os._exit(code)
        return os.waitstatus_to_exitcode(os.waitpid(pid, 0)[1])

    def restore_until(self, rig: Rig, side, stop: str) -> int:
        def work(checkpoint) -> None:
            side.on_checkpoint = checkpoint
            side.tick(rig.system.time + 2)

        return self.cut(work, stop)

    def finisher(self, rig: Rig):
        """What box-data runs at boot when it finds the marker (box/bin/box-data)."""
        return subprocess.run([sys.executable, os.path.join(HERE, "box-backup"), "takeover-finish", "--data", rig.data], capture_output=True, text=True, env=dict(os.environ, PYTHONDONTWRITEBYTECODE="1"))

    def agent_again(self, rig: Rig, mode: str = "setup"):
        """A new agent process over the same /data: it looks at what a takeover left before it
        applies anything, then ticks."""
        rig.system.commands.clear()
        rig.applied = []
        side = backup.Backups(rig.system, rig.paths, log=rig.lines.append, mode=lambda: mode, presence_open=lambda now: True, apply_restored=lambda: rig.applied.append(True))
        side.resume(apply=False)
        side.start()
        side.tick(rig.system.time + 10)
        return side

    def state_of(self, rig: Rig, dead: Rig, before: dict) -> str:
        """Which of the two the box is — and the test fails here when it is neither."""
        mine = rig.tree(rig.data)
        marker = ".takeover.json" in mine
        staged = sorted({name.split("/")[0] for name in mine if name.startswith(backup.STAGED_PREFIX) and name.split("/")[0] != ".takeover.json"})
        scratch = [name for name in mine if name.startswith("hub/takeover-scratch/")]
        self.assertFalse(marker, "a marker is left: the switch was not finished")
        self.assertEqual([], scratch, "the checked copy's plain files are left in the scratch directory")
        meta = DiskSystem.meta(rig.paths.store)
        if meta["hub.deviceId"] == NEW_HUB:
            dead_files = dead.tree(dead.data)
            for name in RESTORED_FILES:
                self.assertEqual(dead_files[name], mine.get(name), f"{name} is not the copy's")
            self.assertEqual((ASSOCIATION, backup.iso(NOW)), (meta["association"], meta["takeover.backupAt"]))
            self.assertEqual(b"not-real host key of the spare\n", mine["ssh/host/ssh_host_ed25519_key"], "the spare keeps its own host key")
            self.assertEqual((UUID, "gvf"), (load(rig.paths.known)["uuid"], load(rig.paths.known)["boxName"]))
            self.assertEqual("done", load(rig.paths.takeover)["state"])
            # The dead box's access point, out of the copy's manifest: what the watch looks for.
            self.assertEqual("00:c0:ca:98:76:54", load(rig.paths.takeover)["oldBoxApBssid"])
            self.assertNotIn("hub/bcentral.sqlite-wal", mine)
            self.assertNotIn("box/backup-state.json", mine)
            # Nothing of the staging is left to move: what is there is empty directories.
            self.assertEqual([], [name for name in mine if name.startswith(backup.STAGED_PREFIX)], "a staged file was not moved in")
            return RESTORED
        # Not restored: then nothing at all may have changed.
        self.assertEqual("01JE00000000000000000SPARE", meta["hub.deviceId"])
        self.assertEqual(before, rig.data_tree(), "neither restored nor as it was")
        self.assertEqual([], staged)
        self.assertEqual([], backup.leftovers(rig.data), "staging is left behind")
        self.assertFalse(os.path.exists(rig.paths.applied), "still in setup mode: no configuration")
        note = load(rig.paths.takeover)
        self.assertEqual("failed", note["state"])
        self.assertIn("this box is as it was", note["message"])
        return AS_IT_WAS

    def stops(self, dead: Rig, copy: str) -> list:
        """Every point of a takeover, in its order — from a takeover that ran to its end."""
        rig, side, _ = self.begin(dead, copy)
        seen = []
        side.on_checkpoint = seen.append
        side.tick(rig.system.time + 2)
        self.assertEqual(["staged", "hub-stopped", "marker"], seen[:3])
        self.assertEqual(["marker-removed", "done"], seen[-2:])
        steps = seen[3:-2]
        self.assertEqual([f"step-{n}" for n in range(1, len(steps) + 1)], steps)
        self.assertGreaterEqual(len(steps), 20, "a rename out and a rename in for everything the copy holds")
        return seen

    def test_stopped_after_every_single_step_the_box_comes_back_restored_or_untouched_never_between(self):
        dead, copy = self.dead_box_stick()
        stops = self.stops(dead, copy)
        table = []
        for restart in ("boot", "agent"):
            # Cut off after step 1 (the copy was checked), before the restore began at all.
            rig, side, before = self.begin(dead, copy)
            if restart == "boot":
                self.assertEqual(0, self.finisher(rig).returncode)
            self.agent_again(rig)
            self.assertEqual(AS_IT_WAS, self.state_of(rig, dead, before), f"{restart}: after the copy was checked")
            table.append((restart, "the copy was checked (step 1), before the restore", AS_IT_WAS))
            for stop in stops:
                rig, side, before = self.begin(dead, copy)
                self.assertEqual(77, self.restore_until(rig, side, stop), stop)
                if stop == "marker":
                    steps = backup.read_marker(rig.data)["steps"]
                if restart == "boot":
                    done = self.finisher(rig)
                    self.assertEqual(0, done.returncode, done.stderr)
                    # box-data's finisher alone decides which of the two it is.
                    marker_was_written = stop not in ("staged", "hub-stopped")
                    self.assertEqual(marker_was_written and stop not in ("marker-removed", "done"), "the takeover's switch is finished" in done.stdout, f"{stop}: {done.stdout}")
                    self.assertFalse(os.path.exists(rig.paths.marker))
                again = self.agent_again(rig)
                state = self.state_of(rig, dead, before)
                expected = AS_IT_WAS if stop in ("staged", "hub-stopped") else RESTORED
                self.assertEqual(expected, state, f"{restart}: stopped after {stop}")
                table.append((restart, stop, state))
                starts = [c for c in rig.system.commands if c[:2] == ["systemctl", "start"] and c[-1] == "box-hub.service"]
                # Whoever was stopped — the box or the agent alone — the hub is started again by
                # the agent that finds the takeover unsettled, once; a takeover that got to its
                # end started it itself. (The restored configuration is applied by the agent's
                # start, which looks at the takeover first: test_box_agent.py.)
                self.assertEqual(0 if stop == "done" else 1, len(starts), f"{restart}, {stop}: {rig.system.commands}")
                self.assertEqual([], rig.applied)
                if state == AS_IT_WAS:
                    self.assertEqual("failed", again.block(rig.system.time)["takeover"]["state"])
                else:
                    self.assertTrue(load(rig.paths.takeover)["settled"], stop)
                    self.assertEqual("done", again.block(rig.system.time)["takeover"]["state"])
        if os.environ.get("BOX_TAKEOVER_TABLE"):
            names = {"staged": "the new content was staged in /data/.takeover-<stamp>/", "hub-stopped": "the hub was stopped", "marker": "the marker was written (no rename yet)",
                     "marker-removed": "the marker was removed", "done": "the configuration was applied and the hub started"}
            for step in steps:
                source, target = (re.sub(r"-[0-9]{8}T[0-9]{6}Z/", "-<stamp>/", step[name]) for name in ("from", "to"))
                names[f"step-{step['n']}"] = f"step {step['n']}: {'the old' if step['kind'] == 'out' else 'the new'} {source} -> {target}"
            for restart, stop, state in table:
                print(f"TAKEOVER | {restart} | {names.get(stop, stop)} | {state}")

    def test_a_second_cut_during_the_finishing_and_a_third_still_end_restored(self):
        # The power goes again while box-data finishes the list — after every single step of it.
        dead, copy = self.dead_box_stick()
        rig, side, before = self.begin(dead, copy)
        self.assertEqual(77, self.restore_until(rig, side, "marker"))
        marker = backup.read_marker(rig.data)
        self.assertEqual(0, marker["done"])
        count = len(marker["steps"])
        for n in range(1, count + 1):
            code = self.cut(lambda checkpoint: backup.finish_switch(rig.data, lambda text: None, checkpoint), f"step-{n}")
            self.assertEqual(77, code, n)
            self.assertEqual(n, backup.read_marker(rig.data)["done"], "the marker says what is finished")
        done = self.finisher(rig)
        self.assertEqual(0, done.returncode, done.stderr)
        self.assertIn(f"the takeover's switch is finished: {count} steps", done.stdout)
        self.agent_again(rig)
        self.assertEqual(RESTORED, self.state_of(rig, dead, before))
        # And once more with nothing to do.
        self.assertIn("no takeover is under way", self.finisher(rig).stdout)

    def test_a_rename_that_was_done_and_not_yet_noted_is_not_done_twice(self):
        # The cut falls between a rename and the marker's note of it: the step is run again and
        # must find its work done — the old file is not moved out a second time over the new one.
        dead, copy = self.dead_box_stick()
        rig, side, before = self.begin(dead, copy)
        self.assertEqual(77, self.restore_until(rig, side, "marker"))
        marker = backup.read_marker(rig.data)
        for index, step in enumerate(marker["steps"]):
            source, target = os.path.join(rig.data, *step["from"].split("/")), os.path.join(rig.data, *step["to"].split("/"))
            if os.path.lexists(source):
                os.makedirs(os.path.dirname(target), exist_ok=True)
                os.replace(source, target)
            # The marker still says `index` steps are finished; the finisher starts at this one.
            self.assertEqual(index, backup.read_marker(rig.data)["done"])
            code = self.cut(lambda checkpoint: backup.finish_switch(rig.data, lambda text: None, checkpoint), f"step-{index + 1}")
            self.assertEqual(77, code)
        self.assertEqual(0, self.finisher(rig).returncode)
        self.agent_again(rig)
        self.assertEqual(RESTORED, self.state_of(rig, dead, before))
        # What the spare held went aside, whole: its own store, its own box.env.
        old = backup.leftovers(rig.data)
        self.assertEqual(1, len([name for name in old if name.startswith(backup.BEFORE_PREFIX)]))
        aside = rig.tree(os.path.join(rig.data, next(name for name in old if name.startswith(backup.BEFORE_PREFIX))))
        self.assertEqual(before["box.env"], aside["box.env"])
        self.assertEqual(before["hub/bcentral.sqlite"], aside["hub/bcentral.sqlite"])

    def test_the_list_and_its_marker(self):
        dead, copy = self.dead_box_stick()
        rig, side, _ = self.begin(dead, copy)
        self.assertEqual(77, self.restore_until(rig, side, "marker"))
        marker = backup.read_marker(rig.data)
        stamp = marker["stamp"]
        self.assertEqual((1, copy, "gvf", 0), (marker["version"], marker["copy"], marker["box"], marker["done"]))
        self.assertEqual(0o600, os.stat(rig.paths.marker).st_mode & 0o777)
        steps = marker["steps"]
        self.assertEqual(list(range(1, len(steps) + 1)), [step["n"] for step in steps])
        # First what must go with nothing in its place; the store first of the rest; the note
        # that says "done" last of all.
        self.assertEqual([("out", name, f".before-takeover-{stamp}/{name}") for name in backup.SWITCH_AWAY], [(s["kind"], s["from"], s["to"]) for s in steps[:3]])
        self.assertEqual({"n": 4, "kind": "out", "from": "hub/bcentral.sqlite", "to": f".before-takeover-{stamp}/hub/bcentral.sqlite"}, steps[3])
        self.assertEqual({"n": 5, "kind": "in", "from": f".takeover-{stamp}/hub/bcentral.sqlite", "to": "hub/bcentral.sqlite"}, steps[4])
        self.assertEqual({"n": len(steps), "kind": "in", "from": f".takeover-{stamp}/box/takeover.json", "to": "box/takeover.json"}, steps[-1])
        moved_in = [step["to"] for step in steps if step["kind"] == "in"]
        self.assertEqual([name for name in backup.SWITCH_ORDER if name in moved_in], moved_in)
        for name in ("hub/box.json", "box/applied.json", "box.env", "cert", "lego", "ssh/authorized_keys", "box/backup-stick.json"):
            self.assertIn(name, moved_in)
        self.assertNotIn("ssh/host", " ".join(step["from"] + " " + step["to"] for step in steps), "the spare's host keys are never part of the switch")
        # Everything is inside /data: one filesystem, every step one rename.
        for step in steps:
            for name in (step["from"], step["to"]):
                self.assertFalse(name.startswith("/") or ".." in name.split("/"), name)

        # A file that is not a marker is not followed — not one rename.
        tree = rig.tree(rig.data)
        for junk in ("not json", "[]", json.dumps({"stamp": stamp, "steps": steps}), json.dumps(dict(marker, done=len(steps) + 1)), json.dumps(dict(marker, stamp="../x")),
                     json.dumps(dict(marker, steps=[{"n": 1, "kind": "out", "from": "ssh/host", "to": f".before-takeover-{stamp}/ssh/host"}])),
                     json.dumps(dict(marker, steps=[{"n": 1, "kind": "in", "from": f".takeover-{stamp}/../../etc/shadow", "to": "box.env"}])),
                     json.dumps(dict(marker, steps=[{"n": 1, "kind": "in", "from": "/etc/shadow", "to": "box.env"}])),
                     json.dumps(dict(marker, steps=[{"n": 1, "kind": "out", "from": "box.env", "to": "../box.env"}])),
                     json.dumps(dict(marker, steps=[{"n": 1, "kind": "copy", "from": "box.env", "to": f".before-takeover-{stamp}/box.env"}])),
                     json.dumps(dict(marker, steps=[{"n": 1, "kind": "in", "from": f".takeover-{stamp}/somewhere/else", "to": "somewhere/else"}]))):
            rig.write(rig.paths.marker, junk)
            with self.assertRaises(ValueError, msg=junk):
                backup.read_marker(rig.data)
            done = self.finisher(rig)
            self.assertEqual(1, done.returncode, junk)
            self.assertIn("the takeover's switch was not finished", done.stderr)
            tree[".takeover.json"] = junk.encode("utf-8")
            self.assertEqual(tree, rig.tree(rig.data), junk)
        # The agent says so and goes on; the real marker is finished as ever.
        self.assertFalse(backup.Backups(rig.system, rig.paths, log=rig.lines.append).resume(apply=False))
        self.assertIn("the takeover's switch was not finished", rig.lines[-1])
        rig.write(rig.paths.marker, json.dumps(marker))
        self.assertEqual(0, self.finisher(rig).returncode)

    def test_a_failure_before_the_marker_leaves_the_box_as_it_was_and_the_takeover_can_be_started_again(self):
        dead, copy = self.dead_box_stick()
        rig, side, before = self.begin(dead, copy)
        real_run = rig.system.run

        def hub_does_not_stop(argv, timeout=20):
            if argv[:2] == ["systemctl", "stop"]:
                rig.system.commands.append(list(argv))
                return agent.Result(1, "", "Job for box-hub.service failed")
            return real_run(argv, timeout)

        rig.system.run = hub_does_not_stop
        side.tick(rig.system.time + 2)
        note = load(rig.paths.takeover)
        self.assertEqual("failed", note["state"])
        self.assertEqual("the hub: it did not stop: Job for box-hub.service failed; nothing was switched, this box is as it was", note["message"])
        self.assertEqual(before, rig.data_tree())
        self.assertEqual([], backup.leftovers(rig.data))
        self.assertFalse(os.path.exists(rig.paths.scratch))
        self.assertEqual(["systemctl", "start", "box-hub.service"], [c for c in rig.system.commands if c[0] == "systemctl"][-1])
        self.assertEqual([], rig.applied)
        # Again, from the first screen: it goes through.
        rig.system.run = real_run
        offer = self.offer(rig, side)
        self.assertTrue(self.ask(rig, side, copy, self.encrypted_key(offer["recipient"]))["accepted"])
        side.tick(rig.system.time + 2)
        self.assertEqual(RESTORED, self.state_of(rig, dead, before))

    def test_what_the_switch_left_is_deleted_after_the_first_healthy_start(self):
        dead, copy = self.dead_box_stick()
        rig, side, before = self.begin(dead, copy)
        side.tick(rig.system.time + 2)
        left = backup.leftovers(rig.data)
        self.assertEqual(2, len(left), left)
        stamp = load(rig.paths.takeover)["stamp"]
        self.assertEqual([f".before-takeover-{stamp}", f".takeover-{stamp}"], left)
        aside = rig.tree(os.path.join(rig.data, left[0]))
        self.assertEqual(before["hub/bcentral.sqlite"], aside["hub/bcentral.sqlite"], "the spare's own store, kept until the restored box is healthy")
        if os.name != "nt":
            self.assertEqual(0o700, os.stat(os.path.join(rig.data, left[0])).st_mode & 0o777)

        # The hub is not up yet, then up on a store that is not the copy's association: kept.
        rig.system.hub_active = False
        side.tick(rig.system.time + 60)
        self.assertEqual(left, backup.leftovers(rig.data))
        rig.system.hub_active = True
        side.tick(rig.system.time + 120)
        self.assertEqual(left, backup.leftovers(rig.data), "the hub names another association than the copy: not healthy")
        # Asked at most every 30 seconds.
        asked = len([c for c in rig.system.commands if c[:3] == ["systemctl", "is-active", "--quiet"]])
        side.tick(rig.system.time + 125)
        self.assertEqual(asked, len([c for c in rig.system.commands if c[:3] == ["systemctl", "is-active", "--quiet"]]))

        # Healthy: the hub runs and names the copy's association.
        rig.system.info = dict(rig.system.info, hubId=NEW_HUB, associationId=ASSOCIATION)
        side.tick(rig.system.time + 180)
        self.assertEqual([], backup.leftovers(rig.data))
        self.assertIn(f"the restored box is healthy: deleted what the takeover left (.before-takeover-{stamp}, .takeover-{stamp})", rig.lines)
        self.assertEqual(RESTORED, self.state_of(rig, dead, before))
        # The agent that was restarted before that finds them all the same (a new process).
        os.makedirs(os.path.join(rig.data, f".before-takeover-{stamp}", "hub"))
        again = backup.Backups(rig.system, rig.paths, log=rig.lines.append)
        again.tick(rig.system.time + 200)
        self.assertEqual([], backup.leftovers(rig.data))
        # A box that never took over deletes nothing that merely has such a name.
        plain = Rig(self, "age1" + "q" * 58)
        os.makedirs(os.path.join(plain.data, ".before-takeover-20260101T000000Z"))
        backup.Backups(plain.system, plain.paths, log=plain.lines.append).tick(NOW)
        self.assertEqual([".before-takeover-20260101T000000Z"], backup.leftovers(plain.data))

    def test_box_data_finishes_the_switch_before_anything_else_and_goes_on_when_it_cannot(self):
        with open(os.path.join(REPO, "box", "bin", "box-data"), encoding="utf-8") as f:
            script = f.read()
        self.assertIn('if [ -e "$DATA/.takeover.json" ]; then', script)
        self.assertIn('"$BACKUP_TOOL" takeover-finish --data "$DATA"', script)
        self.assertEqual(".takeover.json", backup.TAKEOVER_MARKER)
        self.assertIn("/usr/lib/bcentral/agent/box-backup", script)
        self.assertLess(script.index("takeover-finish"), script.index("install -d"), "before the layout is made, before anything reads /data")
        self.assertLess(script.index('mountpoint -q "$DATA"'), script.index("takeover-finish"), "only on the mounted /data")


# --- the old box on the wifi (P5-19) ------------------------------------------------------------------


OWN_AP = "00:c0:ca:11:22:33"
# The access point of the box this one took over from, as the copy's manifest carried it (P5-24).
OLD_AP = "00:c0:ca:98:76:54"
SSID = EXAMPLE["wifi"]["ssid"]


def scan_fixture(name: str) -> str:
    with open(os.path.join(HERE, "fixtures", "iw-scan", name + ".txt"), encoding="utf-8") as f:
        return f.read()


class OldBox(unittest.TestCase):
    def taken_over(self, days_ago: float = 0.0, **note) -> tuple:
        """A box that took over `days_ago` days ago, its agent watching the wifi."""
        rig = Rig(self, "age1" + "q" * 58)
        doc = {"state": "done", "copy": "20251205T054640Z-weekly", "message": "restored", "at": backup.iso(NOW - days_ago * DAY), "box": "gvf", "backupAt": backup.iso(NOW - DAY),
               "associationId": ASSOCIATION, "stamp": "20251206T054640Z", "oldBoxSeenAt": None, "oldBoxBssid": None, "oldBoxApBssid": OLD_AP}
        doc.update(note)
        rig.write(rig.paths.takeover, json.dumps(doc))
        rig.wifi = ("wlan-up", SSID, {OWN_AP})
        side = backup.Backups(rig.system, rig.paths, log=rig.lines.append, wifi=lambda: rig.wifi)
        return rig, side

    def scans(self, rig: Rig) -> int:
        return rig.system.commands.count(["iw", "dev", "wlan-up", "scan"])

    def test_the_scans(self):
        # P5-24 (open-questions 4.31): the old box is known by its access point's address.
        self.assertEqual(OLD_AP, backup.old_box_bss(scan_fixture("old-bssid"), SSID, OLD_AP), "lower case, whatever iw printed")
        # Another address with the same name — a neighbour's network — is not the old box; and
        # the old address under another name is the old box after its factory reset.
        self.assertIn("BSS 00:C0:CA:55:44:32", scan_fixture("other-bssid-same-ssid"))
        self.assertIn("BSS 00:c0:ca:98:76:54", scan_fixture("other-bssid-same-ssid"))
        self.assertIsNone(backup.old_box_bss(scan_fixture("other-bssid-same-ssid"), SSID, OLD_AP), "the name alone raises nothing")
        self.assertIsNone(backup.old_box_bss(scan_fixture("own-bssid-only"), SSID, OLD_AP), "this box's own access point is not another box")
        self.assertIsNone(backup.old_box_bss(scan_fixture("other-ssid"), SSID, OLD_AP), "another name, a longer name, another case, a name inside an element: none is this box's")
        self.assertIsNone(backup.old_box_bss("", SSID, OLD_AP))
        # No address to look for: nothing is seen, whatever is on the air.
        for scan in ("old-bssid", "other-bssid-same-ssid", "own-bssid-only", "other-ssid"):
            self.assertIsNone(backup.old_box_bss(scan_fixture(scan), SSID, None), scan)
        # An address as the contract spells one, or none.
        self.assertEqual(OLD_AP, backup.bssid_of("00:C0:CA:98:76:54\n"))
        for bad in (None, 7, "", "00:c0:ca:98:76", "00:c0:ca:98:76:54:00", "00-c0-ca-98-76-54", "zz:c0:ca:98:76:54", "00:c0:ca:98:76:54\nBSS"):
            self.assertIsNone(backup.bssid_of(bad), repr(bad))
        # A name as iw prints it: Danish letters as bytes, a space inside as a space.
        self.assertEqual("BCentral-GVF", backup.iw_ssid("BCentral-GVF"))
        self.assertEqual("Vestre F\\xc3\\xa6lled 2", backup.iw_ssid("Vestre Fælled 2"))
        self.assertEqual("\\x20kant\\x20", backup.iw_ssid(" kant "))
        self.assertEqual("a\\x5cb", backup.iw_ssid("a\\b"))
        scan = "BSS 02:00:00:00:00:01(on wlan-up)\n\tfreq: 2412\n\tSSID: Vestre F\\xc3\\xa6lled 2\n"
        self.assertEqual("02:00:00:00:00:01", backup.old_box_bss(scan, "Vestre Fælled 2", "02:00:00:00:00:01"))
        self.assertIsNone(backup.old_box_bss(scan, "Vestre Faelled 2", "02:00:00:00:00:01"))
        # A line that is no access point's first line starts none.
        self.assertIsNone(backup.old_box_bss("BSS Load:\n\tSSID: BCentral-GVF\n", SSID, OLD_AP))

    def test_a_neighbours_network_with_the_same_name_raises_nothing(self):
        rig, side = self.taken_over()
        rig.system.scan = scan_fixture("other-bssid-same-ssid")
        for seconds in range(0, 3000, 300):
            self.assertFalse(side.watch_old_box(NOW + seconds))
            side.tick(NOW + seconds)
        self.assertEqual(10, self.scans(rig), "watched for all the same")
        note = load(rig.paths.takeover)
        self.assertEqual((None, None), (note["oldBoxSeenAt"], note["oldBoxBssid"]))
        self.assertEqual([], [line for line in rig.lines if "took over from" in line])
        self.assertTrue(side.block(NOW + 3000)["takeover"]["oldBoxWatched"])

    def test_the_status_names_the_box_the_copy_is_of(self):
        # P5-25: TakeoverStatus.previousBoxName, from the copy's manifest by way of the note.
        rig, side = self.taken_over()
        self.assertEqual("gvf", side.block(NOW)["takeover"]["previousBoxName"])
        for carried in (None, "", "GVF", "gvf; rm -rf /", 7):
            rig, side = self.taken_over(box=carried)
            self.assertIsNone(side.block(NOW)["takeover"]["previousBoxName"], repr(carried))

    def test_a_copy_without_the_address_is_not_watched_for_and_the_status_says_so(self):
        # A copy from before the manifest carried the address, one whose box had no adapter to
        # say it, a value that is no address — and the old box's adapter moved into this box.
        for carried in (None, "", "BCentral-GVF", "00:c0:ca:98:76", OWN_AP):
            rig, side = self.taken_over(oldBoxApBssid=carried)
            rig.system.scan = scan_fixture("old-bssid")
            for seconds in range(0, 1500, 300):
                self.assertFalse(side.watch_old_box(NOW + seconds), repr(carried))
                side.tick(NOW + seconds)
            self.assertEqual(0, self.scans(rig), repr(carried))
            block = side.block(NOW + 1500)["takeover"]
            self.assertEqual((False, None, None), (block["oldBoxWatched"], block["oldBoxSeenAt"], block["oldBoxBssid"]), repr(carried))
        rig, side = self.taken_over()
        del_note = load(rig.paths.takeover)
        del del_note["oldBoxApBssid"]
        rig.write(rig.paths.takeover, json.dumps(del_note))
        rig.system.scan = scan_fixture("old-bssid")
        self.assertFalse(side.watch_old_box(NOW))
        side.tick(NOW)
        self.assertEqual(0, self.scans(rig))
        self.assertFalse(side.block(NOW)["takeover"]["oldBoxWatched"])

    def test_the_old_box_is_noted_once_with_its_address_and_the_status_carries_it(self):
        rig, side = self.taken_over()
        rig.system.scan = scan_fixture("own-bssid-only")
        self.assertFalse(side.watch_old_box(NOW))
        self.assertEqual(1, self.scans(rig))
        block = side.block(NOW)["takeover"]
        self.assertEqual((None, None, True), (block["oldBoxSeenAt"], block["oldBoxBssid"], block["oldBoxWatched"]))
        # Every five minutes, not sooner — also while the uplink is associated (the scan says so).
        for seconds in range(2, 300, 2):
            side.tick(NOW + seconds)
        self.assertEqual(1, self.scans(rig))
        rig.system.scan = scan_fixture("other-ssid")
        side.tick(NOW + 300)
        self.assertEqual(2, self.scans(rig))
        self.assertIsNone(load(rig.paths.takeover)["oldBoxSeenAt"])

        # The old box is switched on beside the spare: at the next scan, within five minutes.
        rig.system.scan = scan_fixture("old-bssid")
        self.assertFalse(side.tick(NOW + 400))
        self.assertTrue(side.tick(NOW + 600), "the status is written at once")
        note = load(rig.paths.takeover)
        self.assertEqual((backup.iso(NOW + 600), "00:c0:ca:98:76:54", "done"), (note["oldBoxSeenAt"], note["oldBoxBssid"], note["state"]))
        block = side.block(NOW + 600)["takeover"]
        self.assertEqual((backup.iso(NOW + 600), "00:c0:ca:98:76:54"), (block["oldBoxSeenAt"], block["oldBoxBssid"]))
        self.assertRegex(block["oldBoxBssid"], backup.BSSID_PATTERN)
        self.assertEqual(1, len([line for line in rig.lines if "the box this one took over from is switched on" in line]))
        self.assertIn("00:c0:ca:98:76:54", rig.lines[-1])
        # Seen is seen: no more scans for it, and the first sighting stays.
        for seconds in range(900, 3000, 300):
            side.tick(NOW + seconds)
        self.assertEqual(3, self.scans(rig))
        self.assertEqual(backup.iso(NOW + 600), load(rig.paths.takeover)["oldBoxSeenAt"])
        # A new agent process reads it from /data.
        again = backup.Backups(rig.system, rig.paths, log=rig.lines.append, wifi=lambda: rig.wifi)
        self.assertEqual("00:c0:ca:98:76:54", again.block(NOW + 4000)["takeover"]["oldBoxBssid"])

    def test_the_watch_lasts_14_days_and_only_on_a_box_that_took_over(self):
        self.assertEqual((14 * DAY, 300), (backup.OLD_BOX_WATCH_SECONDS, backup.OLD_BOX_SCAN_SECONDS))
        rig, side = self.taken_over(days_ago=13.9)
        rig.system.scan = scan_fixture("old-bssid")
        self.assertTrue(side.watch_old_box(NOW))
        rig, side = self.taken_over(days_ago=14.1)
        rig.system.scan = scan_fixture("old-bssid")
        self.assertFalse(side.watch_old_box(NOW))
        self.assertEqual(0, self.scans(rig), "after 14 days the adapter is left alone")
        # A takeover that failed, one under way, a box that never took over: no scan.
        for note in ({"state": "failed"}, {"state": "restoring"}, {"at": "not a time"}, {"at": backup.iso(NOW + DAY)}):
            rig, side = self.taken_over(**note)
            rig.system.scan = scan_fixture("old-bssid")
            self.assertFalse(side.watch_old_box(NOW), note)
            self.assertEqual(0, self.scans(rig), note)
        plain = Rig(self, "age1" + "q" * 58)
        side = backup.Backups(plain.system, plain.paths, log=plain.lines.append, wifi=lambda: ("wlan-up", SSID, {OWN_AP}))
        plain.system.scan = scan_fixture("old-bssid")
        side.tick(NOW)
        self.assertEqual(0, self.scans(plain))
        self.assertNotIn("takeover", side.block(NOW))

    def test_a_busy_adapter_is_asked_again_soon_and_no_adapter_is_no_scan(self):
        rig, side = self.taken_over()
        rig.system.scan = None
        self.assertFalse(side.watch_old_box(NOW))
        self.assertFalse(side.watch_old_box(NOW + 10))
        self.assertEqual(1, self.scans(rig))
        rig.system.scan = scan_fixture("old-bssid")
        self.assertTrue(side.watch_old_box(NOW + backup.OLD_BOX_RETRY_SECONDS))
        self.assertEqual(2, self.scans(rig))
        for wifi in (None, ("wlan-up", SSID, set())):
            # No adapter; or the box's own access point's address is not known, and its own
            # beacon would be taken for the old box's.
            rig, side = self.taken_over()
            rig.wifi = wifi
            rig.system.scan = scan_fixture("old-bssid")
            self.assertFalse(side.watch_old_box(NOW))
            self.assertEqual(0, self.scans(rig))
            self.assertIsNone(load(rig.paths.takeover)["oldBoxSeenAt"])

    def test_the_agent_names_its_uplink_adapter_its_network_and_its_own_access_point(self):
        fake = FakeSystem()
        box = agent.Agent(fake, log=lambda text: None)
        self.assertIsNone(box.own_wifi(), "no configuration: nothing to compare with")
        fake.files[agent.APPLIED_JSON] = json.dumps(EXAMPLE)
        fake.files[f"{agent.SYS_NET}/wlan-up/phy80211/index"] = "1\n"
        fake.files[f"{agent.SYS_NET}/wlan-ap/address"] = "00:C0:CA:11:22:33\n"
        box.start()
        self.assertEqual(("wlan-up", "BCentral-GVF", {OWN_AP}), box.own_wifi())
        del fake.files[f"{agent.SYS_NET}/wlan-ap/address"]
        self.assertEqual(("wlan-up", "BCentral-GVF", set()), box.own_wifi())
        del fake.files[f"{agent.SYS_NET}/wlan-up/phy80211/index"]
        self.assertIsNone(box.own_wifi(), "no wifi adapter for the uplink: no scan")


# --- what a copy holds --------------------------------------------------------------------------------


class Completeness(unittest.TestCase):
    """Everything a box keeps under /data is in a copy, in the store, or on the list of what is
    not needed — with its reason. A new file under /data fails here until somebody decides."""

    def data_paths(self) -> set:
        found = set()
        # The directories and files the image's scripts make.
        for folder in ("bin", "pi-gen"):
            top = os.path.join(REPO, "box", folder)
            for root, _, files in os.walk(top):
                for name in files:
                    with open(os.path.join(root, name), encoding="utf-8", errors="replace") as f:
                        found.update(re.findall(r"\$\{?DATA\}?/([A-Za-z0-9._/+-]+)", f.read()))
        # A name in a sentence ends with its full stop; a file is written under a .tmp name first.
        found = {re.sub(r"(\.tmp|\.)$", "", path) for path in found}
        # The agent's own constants and the three modules' Paths.
        for module in ("box_agent.py", "box_update.py", "box_backup.py", "box_presence.py"):
            with open(os.path.join(REPO, "box", "agent", module), encoding="utf-8") as f:
                text = f.read()
            found.update(match.lstrip("/") for match in re.findall(r"\bDATA \+ \"(/[^\"]+)\"", text))
            found.update("hub" + match for match in re.findall(r"\bHUB_DATA \+ \"(/[^\"]+)\"", text))
            found.update(match.lstrip("/") for match in re.findall(r"\bdata \+ \"(/[^\"]+)\"", text))
            found.update("hub" + match for match in re.findall(r"\bhub \+ \"(/[^\"]+)\"", text))
        return {path.rstrip("/") for path in found if path}

    def test_every_path_under_data_is_copied_in_the_store_or_listed_as_not_needed(self):
        paths = self.data_paths()
        # The search found what it should: a sample from each source.
        for expected in ("box", "hub", "cert", "lego", "ssh/host", "update", "box.env", "box/applied.json", "hub/status.json", "hub/bcentral.sqlite", "hub/backups.json", "box/backup-stick.json"):
            self.assertIn(expected, paths)
        undecided = sorted(path for path in paths if backup.classify(path) is None and path not in ("box", "hub", "ssh"))
        self.assertEqual([], undecided, "under /data and neither in BOX_FILES, in the store, nor in NOT_NEEDED")

    def test_the_list_holds_what_the_task_names_and_every_reason_is_written(self):
        for name in ("hub/box.json", "box.env", "cert", "lego", "ssh/authorized_keys", "box/applied.json"):
            self.assertEqual("copied", backup.classify(name), name)
        self.assertEqual("copied", backup.classify("cert/privkey.pem"))
        self.assertEqual("copied", backup.classify("lego/accounts/acme-v02.api.letsencrypt.org/vagt@gvf.example/keys/vagt.key"))
        # The hub's identity is rows of the store, and the store is a file of every copy.
        self.assertEqual("store", backup.classify("hub/bcentral.sqlite"))
        self.assertIn(backup.STORE_FILE, [plain for _, plain in backup.COPY_FILES])
        for path, reason in backup.NOT_NEEDED.items():
            self.assertGreater(len(reason), 20, path)
            self.assertIsNone(next((root for root in backup.BOX_FILES if path == root or path.startswith(root + "/")), None), path)
        self.assertEqual("not needed", backup.classify("ssh/host/ssh_host_ed25519_key"))
        self.assertEqual("not needed", backup.classify("hub/apply.flag"))
        self.assertIsNone(backup.classify("something/new"))

    def test_a_tar_member_outside_the_list_is_never_restored(self):
        def member(name: str, kind=tarfile.REGTYPE) -> tarfile.TarInfo:
            info = tarfile.TarInfo(name)
            info.type = kind
            return info

        for name in ("box.env", "cert", "cert/privkey.pem", "hub/box.json", "ssh/authorized_keys"):
            self.assertTrue(backup.tar_member_ok(member(name, tarfile.DIRTYPE if name == "cert" else tarfile.REGTYPE)), name)
        for name in ("/etc/passwd", "../etc/passwd", "cert/../../etc/passwd", "hub/bcentral.sqlite", "ssh/host/key", "etc/shadow", "docker/x"):
            self.assertFalse(backup.tar_member_ok(member(name)), name)
        self.assertFalse(backup.tar_member_ok(member("cert/link", tarfile.SYMTYPE)))
        self.assertFalse(backup.tar_member_ok(member("cert/device", tarfile.CHRTYPE)))


# --- a real FAT filesystem ----------------------------------------------------------------------------


@unittest.skipUnless(os.environ.get("BOX_STICK_IMAGE") and AGE, "BOX_STICK_IMAGE is not set (box/check.sh sets it: a FAT image to loop-mount)")
class LoopMounted(unittest.TestCase):
    """The run against a FAT filesystem in a file, attached to a loop device and mounted by the
    code under test with its own options."""

    def test_a_copy_onto_a_loop_mounted_fat_image_with_the_mount_options_in_force(self):
        image = os.environ["BOX_STICK_IMAGE"]
        device = subprocess.run(["losetup", "--find", "--show", image], check=True, capture_output=True, text=True).stdout.strip()
        self.addCleanup(subprocess.run, ["losetup", "--detach", device], capture_output=True)
        keys = tempfile.mkdtemp(prefix="bcentral-keys-")
        self.addCleanup(shutil.rmtree, keys, True)
        identity = os.path.join(keys, "not-real-backup-key.txt")
        rig = Rig(self, keygen(identity), adopted=False)
        rig.system.real_mount = True
        rig.system.blockdevices = lsblk()
        rig.system.blockdevices["blockdevices"][1]["children"][0]["path"] = device
        self.addCleanup(subprocess.run, ["umount", rig.stick], capture_output=True)
        seen = {}

        def while_mounted(args):
            if args[0] == "backup-set":
                with open("/proc/mounts", encoding="utf-8") as f:
                    seen["line"] = next((line for line in f if f" {rig.stick} " in line), None)

        rig.system.on_hub = while_mounted
        # With BOX_REAL_HUB_SET the copy holds a real hub's store and export (see DiskSystem).
        real_set = os.environ.get("BOX_REAL_HUB_SET")
        if real_set:
            rig.system.real_set = real_set
            rig.system.info = load(os.path.join(real_set, backup.INFO_FILE))
        side = backup.Backups(rig.system, rig.paths, log=rig.lines.append)
        rig.write(rig.paths.stick_flag, json.dumps({"requestId": "r", "action": "use"}))
        side.tick(NOW)
        self.assertTrue(load(rig.paths.stick_result)["accepted"], rig.lines)
        outcome = rig.run()
        self.assertEqual("ok", outcome["result"], outcome)

        # While the copy was made the stick was mounted as vfat with the three options.
        self.assertIsNotNone(seen.get("line"), "the stick was not mounted while the copy was made")
        fields = seen["line"].split()
        self.assertEqual("vfat", fields[2])
        for option in ("rw", "nodev", "nosuid", "noexec"):
            self.assertIn(option, fields[3].split(","), seen["line"])
        # When the run is over it is not mounted.
        with open("/proc/mounts", encoding="utf-8") as f:
            self.assertNotIn(f" {rig.stick} ", f.read())
        self.assertEqual([], os.listdir(rig.stick))

        # Mounted again by hand, the copy is there, complete, and opens with the key.
        subprocess.run(backup.mount_argv({"filesystem": "vfat", "device": device}, rig.stick, os.getuid(), os.getgid(), readonly=True), check=True)
        folder = rig.copy_dir(outcome["copy"])
        self.assertTrue(os.path.isfile(os.path.join(folder, backup.DONE)))
        plain = subprocess.run(["age", "--decrypt", "--identity", identity, os.path.join(folder, "store.sqlite.age")], check=True, capture_output=True).stdout
        self.assertTrue(plain.startswith(b"SQLite format 3\x00"))
        # Nothing on a noexec, nosuid stick keeps a mode bit that would matter.
        mode = os.stat(os.path.join(folder, "store.sqlite.age")).st_mode & 0o7777
        self.assertEqual(0, mode & 0o7111, oct(mode))
        # BOX_KEEP_STICK names a directory that gets what is on the stick and the test's key, so
        # that docs/restore.md, "Reading a copy without a box", can be followed by hand on it.
        keep = os.environ.get("BOX_KEEP_STICK")
        if keep:
            shutil.copytree(os.path.join(rig.stick, backup.STICK_DIR), os.path.join(keep, backup.STICK_DIR), dirs_exist_ok=True)
            shutil.copy(identity, os.path.join(keep, os.path.basename(identity)))
        subprocess.run(["umount", rig.stick], check=True)


if __name__ == "__main__":
    unittest.main()
