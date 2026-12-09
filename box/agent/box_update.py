"""box-update (P5-11): the box updates itself from the releases its repository publishes on GitHub.

Three parts, one file:

  - the rules, as pure functions: a release list as GitHub's public API answers it → the releases a
    box could install (parse_releases); a bundle's manifest (validate_manifest); versions compared
    (parse_version, compare_versions); the decision table installed / newer / older / cannot
    install (decide); the signer a bundle must carry (signer_identity); a slot's three words
    (slot_cmdline, slot_fstab);
  - `Updates`, the agent's side (box_agent.py holds one): the hub's install and check requests,
    the hourly check, the `update` block of status.json, the list the hub serves as
    GET /box/updates (updates.json), and the look at a trial boot's outcome when the agent starts;
  - the two commands box-update.service and box-update-check.service run (`box-update install`,
    `box-update check`), because neither a download nor a write of a root partition fits in the
    agent's two-second tick.

An update is accepted only when cosign verifies the bundle against a signature made by the
repository's own release workflow on the tag the admin picked (docs/security.md, "On the box").
The identity is built here, from constants in the image and the repository of the applied
configuration — never from anything the network said. Nothing is installed without a request from
the portal; only the list is fetched unasked.

Python 3 standard library only.
"""

import hashlib
import json
import lzma
import os
import pathlib
import re
import sqlite3
import sys
import tarfile
import urllib.error
import urllib.parse
import urllib.request

import box_agent_parse as parse

# --- where things are ---------------------------------------------------------------------------
DATA = "/data"
HUB_DATA = "/data/hub"
LIB = "/usr/lib/bcentral"
IMAGE_ENV = "/etc/bcentral/image.env"
CMDLINE_FILE = "/proc/cmdline"

DEFAULT_REPOSITORY = "twinoak/twinoak.bcentral"
# The workflow that signs a release (.github/workflows/release.yml) and the issuer of its identity
# token: the two constants of the signer's identity. box/check.sh compares both with the workflow.
RELEASE_WORKFLOW = "release.yml"
OIDC_ISSUER = "https://token.actions.githubusercontent.com"
GITHUB = "https://github.com"
API = "https://api.github.com"
# Where a release asset may be served from: github.com answers with a redirect to its storage.
ASSET_HOSTS = ("github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com")
USER_AGENT = "bcentral-box"

CHECK_SECONDS = 3600
RELEASES_PER_PAGE = 30
API_MAX_BYTES = 4 * 1024 * 1024
MANIFEST_MAX_BYTES = 64 * 1024
SIGNATURE_MAX_BYTES = 1024 * 1024
NOTES_MAX_LENGTH = 4000
# Free space /data must keep beside the downloads and the store's backup.
SPACE_MARGIN_BYTES = 256 * 1024 * 1024
# How often a dropped download is picked up where it stopped (a Range request each time).
DOWNLOAD_ATTEMPTS = 5
CHUNK = 1024 * 1024
HUB_CONTAINER = "bcentral-hub"

STATES = ("idle", "downloading", "verifying", "writing", "rebooting", "trial", "failed")
RUNNING_STATES = ("downloading", "verifying", "writing", "rebooting")
RELEASE_STATES = ("installed", "newer", "older", "cannot_install")
REASON_CODES = ("schema_older", "min_from_version", "manifest_invalid")

# The contract's patterns (sync-api.openapi.yaml: UpdateRepository, UpdateTag);
# test_box_update.py reads the YAML and asserts they are equal.
REPOSITORY_PATTERN = r"^[A-Za-z0-9]([A-Za-z0-9-]{0,37}[A-Za-z0-9])?/[A-Za-z0-9._-]{1,100}(?![\s\S])"
TAG_PATTERN = r"^v(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})(-[0-9A-Za-z]+(\.[0-9A-Za-z]+){0,7})?(?![\s\S])"
SHA256_PATTERN = r"^[0-9a-f]{64}(?![\s\S])"
PARTS = ("boot", "root")


class Paths:
    """Every file of an update; the tests point `data` and `hub` at a temporary directory."""

    def __init__(self, data: str = DATA, hub: str = HUB_DATA, lib: str = LIB, image_env: str = IMAGE_ENV, cmdline: str = CMDLINE_FILE):
        self.data = data
        self.hub = hub
        self.lib = lib
        self.image_env = image_env
        self.cmdline = cmdline
        self.dir = data + "/update"
        # The list as GitHub gave it, with the ETag and the manifests, between checks.
        self.releases = self.dir + "/releases.json"
        # What the portal asked for; read by `box-update install`.
        self.request = self.dir + "/request.json"
        self.progress = self.dir + "/progress.json"
        # A trial boot that is under way: written right before the reboot, removed by whoever
        # settles it (box-update-commit, or the old slot's agent).
        self.state = self.dir + "/state.json"
        self.last = self.dir + "/last.json"
        self.tuf = self.dir + "/tuf"
        self.mount = self.dir + "/mnt"
        self.applied = data + "/box/applied.json"
        self.uplink = "/run/bcentral/uplink"
        # The hub's side: what GET /box/updates serves, and the two request flags.
        self.updates = hub + "/updates.json"
        self.install_flag = hub + "/update-install.flag"
        self.install_result = hub + "/update-install-result.json"
        self.check_flag = hub + "/update-check.flag"
        self.store = hub + "/bcentral.sqlite"
        self.slot_tool = lib + "/box-slot"
        self.backup_tool = lib + "/agent/box-backup"
        self.cosign = lib + "/cosign"


class UpdateError(Exception):
    """One step of an install refused: the step and the reason the portal shows."""

    def __init__(self, step: str, message: str):
        super().__init__(f"{step}: {message}")
        self.step = step
        self.message = message


# --- versions -----------------------------------------------------------------------------------

def parse_version(text) -> tuple | None:
    """`1.2.3` or `1.2.3-rc.1` as (1, 2, 3, ("rc", 1)); None for anything else. The release part
    is three numbers; a pre-release is dot-separated identifiers, numeric or alphanumeric
    (semver 2.0.0 without build metadata — a tag carries none)."""
    if not isinstance(text, str) or re.fullmatch(TAG_PATTERN, "v" + text) is None:
        return None
    core, _, pre = text.partition("-")
    major, minor, patch = (int(part) for part in core.split("."))
    identifiers = tuple(int(part) if part.isdigit() else part for part in pre.split(".")) if pre else ()
    return (major, minor, patch, identifiers)


def compare_versions(a: tuple, b: tuple) -> int:
    """-1, 0 or 1 by semver precedence: a version with a pre-release comes before the same without;
    numeric identifiers compare as numbers and sort before alphanumeric ones; more identifiers win
    when the shared ones are equal."""
    if a[:3] != b[:3]:
        return -1 if a[:3] < b[:3] else 1
    pre_a, pre_b = a[3], b[3]
    if not pre_a or not pre_b:
        if pre_a == pre_b:
            return 0
        return 1 if not pre_a else -1
    for x, y in zip(pre_a, pre_b):
        if x == y:
            continue
        if isinstance(x, int) != isinstance(y, int):
            return -1 if isinstance(x, int) else 1
        return -1 if x < y else 1
    if len(pre_a) == len(pre_b):
        return 0
    return -1 if len(pre_a) < len(pre_b) else 1


def version_of_tag(tag) -> str | None:
    if not isinstance(tag, str) or re.fullmatch(TAG_PATTERN, tag) is None:
        return None
    return tag[1:]


# --- the release list ---------------------------------------------------------------------------

def bundle_name(version: str) -> str:
    return f"bcentral-box-{version}.update.tar"


def asset_url_ok(url, repository: str, tag: str, name: str) -> bool:
    """The asset's download address is the one GitHub gives a release file of this repository and
    tag: https, github.com, /<repository>/releases/download/<tag>/<name>. Anything else is not
    fetched."""
    return url == f"{GITHUB}/{repository}/releases/download/{tag}/{name}"


def clean_notes(text) -> str:
    """The release notes as plain text: no control characters but the line feed, at most
    NOTES_MAX_LENGTH characters."""
    if not isinstance(text, str):
        return ""
    kept = "".join(c for c in text.replace("\r\n", "\n") if c == "\n" or (ord(c) >= 0x20 and ord(c) != 0x7F))
    return kept[:NOTES_MAX_LENGTH]


def parse_releases(doc, repository: str) -> list:
    """GitHub's `GET /repos/<repository>/releases` → the releases a box could install: published
    (no draft), tagged `v<version>`, carrying both the update bundle and its signature bundle under
    their exact names and this repository's download address. Newest version first. The manifest
    file beside them is optional here (`manifest` is None without it)."""
    if not isinstance(doc, list):
        raise ValueError("the release list is not a JSON array")
    releases = []
    seen = set()
    for item in doc:
        if not isinstance(item, dict) or item.get("draft") is not False:
            continue
        tag = item.get("tag_name")
        version = version_of_tag(tag)
        if version is None or tag in seen:
            continue
        assets = {}
        for asset in item.get("assets") or []:
            if isinstance(asset, dict) and isinstance(asset.get("name"), str) and asset.get("state") == "uploaded":
                assets[asset["name"]] = asset
        bundle = assets.get(bundle_name(version))
        signature = assets.get(bundle_name(version) + ".sigstore.json")
        if bundle is None or signature is None:
            continue
        if not asset_url_ok(bundle.get("browser_download_url"), repository, tag, bundle["name"]):
            continue
        if not asset_url_ok(signature.get("browser_download_url"), repository, tag, signature["name"]):
            continue
        sizes = (bundle.get("size"), signature.get("size"))
        if not all(isinstance(size, int) and not isinstance(size, bool) and size > 0 for size in sizes):
            continue
        if signature["size"] > SIGNATURE_MAX_BYTES:
            continue
        release = {
            "tag": tag,
            "version": version,
            "name": clean_notes(item.get("name")).replace("\n", " ")[:200] or tag,
            "publishedAt": _timestamp(item.get("published_at")),
            "prerelease": item.get("prerelease") is True,
            "notes": clean_notes(item.get("body")),
            "bundle": {"name": bundle["name"], "url": bundle["browser_download_url"], "size": bundle["size"]},
            "signature": {"name": signature["name"], "url": signature["browser_download_url"], "size": signature["size"]},
            "manifest": None,
        }
        manifest = assets.get(f"bcentral-box-{version}.update.json")
        if manifest is not None and asset_url_ok(manifest.get("browser_download_url"), repository, tag, manifest["name"]):
            release["manifest"] = {"name": manifest["name"], "url": manifest["browser_download_url"],
                                   "updatedAt": manifest.get("updated_at") if isinstance(manifest.get("updated_at"), str) else None}
        seen.add(tag)
        releases.append(release)
    return sorted(releases, key=_precedence_key, reverse=True)


def _timestamp(value) -> str | None:
    """GitHub's `2026-02-01T10:33:02Z`, or None: the contract's date-time and nothing looser."""
    if isinstance(value, str) and re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z", value):
        return value
    return None


def _precedence_key(release):
    version = parse_version(release["version"])
    # A sort key equal to compare_versions: no pre-release sorts after any pre-release.
    pre = tuple((0, part, "") if isinstance(part, int) else (1, 0, part) for part in version[3])
    return (version[:3], 1 if not pre else 0, pre)


# --- the manifest -------------------------------------------------------------------------------

def validate_manifest(doc) -> dict:
    """A bundle's manifest.json when every field is what box/pi-gen/postrun.sh writes; ValueError
    naming the first field that is not."""
    if not isinstance(doc, dict):
        raise ValueError("the manifest is not a JSON object")
    allowed = {"version", "imageVersion", "hubDigest", "schemaVersion", "minFromVersion", "parts"}
    for key in doc:
        if key not in allowed:
            raise ValueError(f"{key} is not a field of the manifest")
    if parse_version(doc.get("version")) is None:
        raise ValueError("version is not a version")
    if not isinstance(doc.get("imageVersion"), str) or not doc["imageVersion"]:
        raise ValueError("imageVersion is missing")
    digest = doc.get("hubDigest")
    if not isinstance(digest, str) or (digest != "unknown" and re.fullmatch(r"sha256:[0-9a-f]{64}", digest) is None):
        raise ValueError("hubDigest is not a sha256 digest")
    schema = doc.get("schemaVersion")
    if not isinstance(schema, int) or isinstance(schema, bool) or schema < 1:
        raise ValueError("schemaVersion is not a positive integer")
    minimum = doc.get("minFromVersion")
    if minimum is not None and parse_version(minimum) is None:
        raise ValueError("minFromVersion is not a version")
    parts = doc.get("parts")
    if not isinstance(parts, dict) or set(parts) != set(PARTS):
        raise ValueError("parts must name boot and root")
    for name in PARTS:
        part = parts[name]
        if not isinstance(part, dict) or set(part) != {"file", "size", "sha256", "rawSize", "rawSha256"}:
            raise ValueError(f"parts.{name} must carry file, size, sha256, rawSize and rawSha256")
        if part["file"] != f"{name}.img.xz":
            raise ValueError(f"parts.{name}.file must be {name}.img.xz")
        for key in ("size", "rawSize"):
            if not isinstance(part[key], int) or isinstance(part[key], bool) or part[key] <= 0:
                raise ValueError(f"parts.{name}.{key} is not a positive integer")
        for key in ("sha256", "rawSha256"):
            if not isinstance(part[key], str) or re.fullmatch(SHA256_PATTERN, part[key]) is None:
                raise ValueError(f"parts.{name}.{key} is not a SHA-256")
    return doc


# --- the decision table -------------------------------------------------------------------------

def decide(version: str, manifest, running_version, data_schema) -> tuple:
    """(state, reasonCode, reason) of one release on this box.

      installed       its version is the running one;
      cannot_install  its manifest says the hub in it knows an older store schema than the data on
                      this box holds (that hub would refuse the journal), or names a version the
                      box must run first (minFromVersion above the running one);
      newer / older   by version precedence, when nothing above holds.

    `manifest` is the validated manifest, None when the release carries none to read before the
    download (the signed one inside the bundle is judged again at install); `data_schema` is the
    highest migration the box's store has applied, None before a store exists."""
    if version == running_version:
        return "installed", None, None
    if manifest is not None:
        if data_schema is not None and manifest["schemaVersion"] < data_schema:
            return ("cannot_install", "schema_older",
                    f"its hub knows store schema {manifest['schemaVersion']}, the data on this box is at {data_schema}: the older version would refuse the journal")
        minimum = manifest.get("minFromVersion")
        running = parse_version(running_version)
        if minimum is not None and (running is None or compare_versions(running, parse_version(minimum)) < 0):
            return ("cannot_install", "min_from_version", f"it can be installed from version {minimum} or newer; this box runs {running_version}")
    running = parse_version(running_version)
    if running is None or compare_versions(parse_version(version), running) > 0:
        return "newer", None, None
    return "older", None, None


# --- the signer ---------------------------------------------------------------------------------

def signer_identity(repository: str, tag: str) -> str:
    """The certificate identity a bundle's signature must carry: this repository's release
    workflow, run on this tag."""
    if re.fullmatch(REPOSITORY_PATTERN, repository) is None:
        raise ValueError("not a repository name")
    if re.fullmatch(TAG_PATTERN, tag) is None:
        raise ValueError("not a release tag")
    return f"{GITHUB}/{repository}/.github/workflows/{RELEASE_WORKFLOW}@refs/tags/{tag}"


def cosign_argv(cosign: str, blob: str, bundle: str, identity: str, repository: str, ref: str) -> list:
    """`cosign verify-blob` for a keyless signature in a Sigstore bundle: the certificate chains
    to Sigstore's root, names exactly this identity and issuer — and, as GitHub's own claims in
    the certificate, this repository and this ref — and the bundle's transparency-log entry is
    checked (no --insecure flag is ever given)."""
    return [cosign, "verify-blob",
            "--bundle", bundle,
            "--certificate-identity", identity,
            "--certificate-oidc-issuer", OIDC_ISSUER,
            "--certificate-github-workflow-repository", repository,
            "--certificate-github-workflow-ref", ref,
            blob]


def verify_blob(system, cosign: str, blob: str, bundle: str, identity: str, repository: str, ref: str, tuf_root: str | None = None) -> tuple:
    """(True, "") when cosign verifies the blob; (False, why) otherwise — a missing signature
    file included. cosign keeps Sigstore's root of trust up to date under TUF_ROOT."""
    if not os.path.isfile(bundle):
        return False, "the signature bundle is missing"
    if not os.path.isfile(blob):
        return False, "the file to verify is missing"
    argv = cosign_argv(cosign, blob, bundle, identity, repository, ref)
    if tuf_root is not None:
        argv = ["env", f"TUF_ROOT={tuf_root}", f"HOME={tuf_root}"] + argv
    result = system.run(argv, timeout=900)
    if result.code != 0:
        return False, result.first_line
    return True, ""


# --- a slot's three words -----------------------------------------------------------------------

def machine_id_word(cmdline) -> str | None:
    """The `systemd.machine_id=<id>` word box-firstboot pinned on the running command line."""
    for word in (cmdline or "").split():
        if re.fullmatch(r"systemd\.machine_id=[0-9a-f]{32}", word):
            return word
    return None


def slot_cmdline(text: str, slot: str, machine_word: str | None) -> str:
    """A bundle's cmdline.txt for the slot it is written to: `root=PARTLABEL=root-<slot>`, and
    the box's own machine id carried over (the bundle has none)."""
    lines = text.split("\n")
    words = lines[0].split(" ")
    roots = [word for word in words if re.fullmatch(r"root=PARTLABEL=root-[ab]", word)]
    if len(roots) != 1:
        raise ValueError("cmdline.txt does not name one root=PARTLABEL=root-<slot>")
    words = [f"root=PARTLABEL=root-{slot}" if word == roots[0] else word for word in words if not word.startswith("systemd.machine_id=")]
    if machine_word is not None:
        words.append(machine_word)
    lines[0] = " ".join(word for word in words if word)
    return "\n".join(lines)


def slot_fstab(text: str, slot: str) -> str:
    """A bundle's /etc/fstab for the slot it is written to: the boot and root partitions of that
    slot, by partition label."""
    for label in ("boot", "root"):
        if len(re.findall(rf"^PARTLABEL={label}-[ab]\s", text, flags=re.MULTILINE)) != 1:
            raise ValueError(f"fstab does not name one PARTLABEL={label}-<slot>")
    return re.sub(r"^PARTLABEL=(boot|root)-[ab](\s)", rf"PARTLABEL=\1-{slot}\2", text, flags=re.MULTILINE)


# --- the box's own facts ------------------------------------------------------------------------

def data_schema_version(path: str) -> int | None:
    """The highest migration the hub's store has applied (schema_migrations), read without
    writing; None when there is no store yet or it cannot be read."""
    if not os.path.isfile(path):
        return None
    try:
        connection = sqlite3.connect(pathlib.Path(path).resolve().as_uri() + "?mode=ro", uri=True, timeout=5)
        try:
            row = connection.execute("SELECT MAX(version) FROM schema_migrations").fetchone()
        finally:
            connection.close()
    except sqlite3.Error:
        return None
    return row[0] if row and isinstance(row[0], int) else None


iso = parse.iso


class Box:
    """The files and facts both sides share, over the agent's System (a FakeSystem in the tests)."""

    SERVICE = "box-update.service"
    CHECK_SERVICE = "box-update-check.service"

    def __init__(self, system, paths: Paths | None = None, log=None):
        self.system = system
        self.paths = paths or Paths()
        self.log = log or (lambda text: print(f"box-update: {text}", flush=True))
        self.schema_reader = data_schema_version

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

    def running_version(self) -> str:
        return parse.parse_env(self.system.read_text(self.paths.image_env) or "").get("BOX_IMAGE_VERSION", "")

    def repository(self) -> str:
        """`updates.repository` of the applied configuration (the agent validated it), else the
        default. A saved but unapplied box.json is not the box's state."""
        applied = self.read_json(self.paths.applied)
        repository = ((applied or {}).get("updates") or {}).get("repository") if isinstance(applied, dict) else None
        if isinstance(repository, str) and re.fullmatch(REPOSITORY_PATTERN, repository):
            return repository
        return DEFAULT_REPOSITORY

    def slot(self, which: str = "current") -> str | None:
        result = self.system.run([self.paths.slot_tool, which])
        word = result.out.strip()
        return word if result.code == 0 and word in ("a", "b") else None

    def uplink_up(self) -> bool:
        line = parse.uplink_line(self.system.read_text(self.paths.uplink))
        return bool(line and line["up"])

    def progress(self) -> dict:
        doc = self.read_json(self.paths.progress)
        if not isinstance(doc, dict) or doc.get("state") not in STATES:
            return {"state": "idle", "tag": None, "progress": None, "message": None}
        return {"state": doc["state"], "tag": doc.get("tag"), "progress": doc.get("progress"), "message": doc.get("message")}

    def set_progress(self, state: str, tag, done: int | None = None, total: int | None = None, message: str | None = None) -> None:
        progress = None if done is None or total is None else {"doneBytes": done, "totalBytes": total}
        self.write_json(self.paths.progress, {"state": state, "tag": tag, "progress": progress, "message": message, "at": iso(self.system.now())})

    def cache(self) -> dict:
        doc = self.read_json(self.paths.releases)
        if not isinstance(doc, dict) or doc.get("repository") != self.repository() or not isinstance(doc.get("releases"), list):
            return {"repository": self.repository(), "etag": None, "checkedAt": None, "checkError": None, "releases": [], "manifests": {}}
        doc.setdefault("manifests", {})
        return doc

    def listing(self) -> dict:
        """What the hub serves as GET /box/updates (the contract's BoxUpdates): the running version
        and slot, the releases with their state on this box, the last update's outcome."""
        cache = self.cache()
        running = self.running_version()
        schema = self.schema_reader(self.paths.store)
        releases = []
        for release in cache["releases"]:
            entry = cache["manifests"].get(release["tag"]) or {}
            manifest = entry.get("manifest")
            if entry.get("error"):
                state, code, reason = "cannot_install", "manifest_invalid", "its manifest could not be read: " + entry["error"]
                if release["version"] == running:
                    state, code, reason = "installed", None, None
            else:
                state, code, reason = decide(release["version"], manifest, running, schema)
            releases.append({
                "tag": release["tag"], "version": release["version"], "name": release["name"],
                "publishedAt": release["publishedAt"], "prerelease": release["prerelease"], "notes": release["notes"],
                "sizeBytes": release["bundle"]["size"],
                "schemaVersion": manifest["schemaVersion"] if manifest else None,
                "state": state, "reasonCode": code, "reason": reason,
            })
        last = self.read_json(self.paths.last)
        return {
            "running": {"version": running, "slot": self.slot("current")},
            "repository": cache["repository"],
            "checkedAt": cache["checkedAt"],
            "checkError": cache["checkError"],
            "dataSchemaVersion": schema,
            "releases": releases,
            "last": last if isinstance(last, dict) and last.get("result") in ("installed", "failed") else None,
        }

    def publish(self) -> dict:
        doc = self.listing()
        self.write_json(self.paths.updates, doc)
        return doc

    def settle(self) -> None:
        """A trial boot that is over, seen from the slot the box ended on. state.json was written
        right before the reboot into the trial: when this boot runs from another slot than the one
        it names, the trial did not come up (the commit unit gave up, or never ran) and the
        outcome is recorded here; when it runs from that slot and the slot is the default, the
        trial was committed. A trial still under way is box-update-commit's."""
        state = self.read_json(self.paths.state)
        if not isinstance(state, dict) or state.get("toSlot") not in ("a", "b"):
            progress = self.progress()
            if progress["state"] == "trial":
                # box-update-commit made the slot permanent, wrote last.json and removed the state.
                self.set_progress("idle", progress["tag"])
            elif progress["state"] in RUNNING_STATES and self.system.run(["systemctl", "is-active", "--quiet", self.SERVICE]).code != 0:
                # An install that was cut off (a power cut during the write): the slot it was
                # writing is not the default and is never booted.
                tag = progress["tag"]
                self.record(tag, None, "failed", f"the installation of {tag} was interrupted; the running slot was not changed")
            return
        current = self.slot("current")
        tag = state.get("tag")
        if current == state["toSlot"]:
            if self.slot("default") == current:
                self.record(tag, state.get("fromVersion"), "installed", None)
                self.system.remove(self.paths.state)
            else:
                self.set_progress("trial", tag)
            return
        running = self.running_version()
        message = f"{tag} did not come up; still on v{running}"
        if isinstance(state.get("failure"), str) and state["failure"]:
            message += f" ({state['failure']})"
        self.log(message)
        self.record(tag, state.get("fromVersion"), "failed", message)
        self.system.remove(self.paths.state)

    def record(self, tag, from_version, result: str, message) -> None:
        """The last update's outcome, kept for the portal; the update is over."""
        self.write_json(self.paths.last, {"tag": tag, "version": self.running_version(), "fromVersion": from_version,
                                          "slot": self.slot("current"), "result": result, "message": message, "at": iso(self.system.now())})
        self.set_progress("idle" if result == "installed" else "failed", tag, message=message)


# --- the agent's side ---------------------------------------------------------------------------

class Updates(Box):
    """What box_agent.py does about updates, between its other work: it settles a trial at start,
    takes the hub's two flags, starts the check once an hour while the uplink is up, and keeps
    status.json's `update` block and the hub's updates.json current. It downloads and writes
    nothing itself: that is box-update.service."""

    def __init__(self, system, paths: Paths | None = None, log=None):
        super().__init__(system, paths, log)
        self.check_started_at = None
        self.seen = None

    def start(self) -> None:
        self.settle()
        self.publish()
        self.seen = self.marks()

    def marks(self) -> tuple:
        return tuple(self.system.mtime(path) for path in (self.paths.progress, self.paths.releases, self.paths.last))

    def block(self, now: float) -> dict:
        """The `update` block of status.json (the contract's BoxStatus.update)."""
        progress = self.progress()
        return {"state": progress["state"], "tag": progress["tag"], "progress": progress["progress"], "message": progress["message"],
                "checkedAt": self.cache()["checkedAt"], "at": iso(now)}

    def running(self) -> bool:
        return self.progress()["state"] in RUNNING_STATES

    def tick(self, now: float) -> bool:
        """One look. True when the status should be written now (something changed)."""
        changed = False
        if self.progress()["state"] == "trial" and self.system.read_text(self.paths.state) is None:
            self.settle()
        request = self.system.read_text(self.paths.install_flag)
        if request is not None:
            self.system.remove(self.paths.install_flag)
            self.write_json(self.paths.install_result, self.take_install(request, now))
            changed = True
        asked = self.system.read_text(self.paths.check_flag)
        if asked is not None:
            self.system.remove(self.paths.check_flag)
        due = self.check_started_at is None or now - self.check_started_at >= CHECK_SECONDS
        if (asked is not None or due) and self.uplink_up() and not self.running():
            self.check_started_at = now
            self.log("looking for releases" + (" (asked by the hub)" if asked is not None else ""))
            self.system.run(["systemctl", "start", "--no-block", self.CHECK_SERVICE])
        marks = self.marks()
        if marks != self.seen:
            self.seen = marks
            self.publish()
            changed = True
        return changed

    def take_install(self, request: str, now: float) -> dict:
        """The hub's install request ({requestId, tag}), judged again here — the agent does not
        trust the container: the tag is a release tag, the release is in the box's own list and
        the decision table allows it, nothing else is being installed. Accepted: the request is
        handed to box-update.service."""
        try:
            doc = json.loads(request)
        except ValueError:
            doc = None
        request_id = doc.get("requestId") if isinstance(doc, dict) else None
        tag = doc.get("tag") if isinstance(doc, dict) else None
        answer = {"requestId": request_id, "accepted": False, "code": None, "reason": None, "at": iso(now)}

        def refuse(code: str, reason: str) -> dict:
            # The code is the hub's error code for the refusal (the contract's 4xx of the route).
            answer["code"], answer["reason"] = code, reason
            self.log(f"install request refused: {reason}")
            return answer

        if not isinstance(tag, str) or re.fullmatch(TAG_PATTERN, tag) is None:
            return refuse("bad_request", "not a release tag")
        if self.running():
            return refuse("update_running", "an update is being installed")
        release = next((r for r in self.listing()["releases"] if r["tag"] == tag), None)
        if release is None:
            return refuse("not_found", f"{tag} is not in the box's list of releases")
        if release["state"] not in ("newer", "older"):
            return refuse("cannot_install", release["reason"] or f"{tag} is the running version")
        if self.slot("other") is None:
            return refuse("cannot_install", "this image has no second slot (it was not written from an A/B image)")
        self.write_json(self.paths.request, {"tag": tag, "requestId": request_id, "at": iso(now)}, 0o600)
        self.set_progress("downloading", tag, 0, release["sizeBytes"])
        self.log(f"installation of {tag} requested by the hub: starting {self.SERVICE}")
        self.system.run(["systemctl", "start", "--no-block", self.SERVICE])
        answer["accepted"] = True
        return answer


# --- the network (box-update's own process) -----------------------------------------------------

class _SafeRedirect(urllib.request.HTTPRedirectHandler):
    """A redirect is followed only to https on a host release assets are served from."""

    def redirect_request(self, req, fp, code, msg, headers, newurl):
        target = urllib.parse.urlsplit(newurl)
        if target.scheme != "https" or target.hostname not in ASSET_HOSTS:
            raise urllib.error.HTTPError(newurl, code, f"redirect to {target.scheme}://{target.hostname} refused", headers, fp)
        return super().redirect_request(req, fp, code, msg, headers, newurl)


class Net:
    """HTTPS to GitHub: the API's release list and a release's files. No credentials."""

    def __init__(self, timeout: float = 30):
        self.timeout = timeout
        self.opener = urllib.request.build_opener(_SafeRedirect)

    @staticmethod
    def allowed(url: str, hosts: tuple) -> bool:
        target = urllib.parse.urlsplit(url)
        return target.scheme == "https" and target.hostname in hosts and target.port in (None, 443)

    def get(self, url: str, headers: dict, limit: int) -> tuple:
        """(status, headers, body) of a small GET; the body is refused over `limit` bytes."""
        if not self.allowed(url, ("api.github.com",) + ASSET_HOSTS):
            raise OSError(f"{url} is not an address this box fetches")
        request = urllib.request.Request(url, headers=dict(headers, **{"User-Agent": USER_AGENT}))
        try:
            with self.opener.open(request, timeout=self.timeout) as response:
                body = response.read(limit + 1)
                if len(body) > limit:
                    raise OSError(f"{url} answered more than {limit} bytes")
                return response.status, dict(response.headers.items()), body
        except urllib.error.HTTPError as error:
            return error.code, dict(error.headers.items()) if error.headers else {}, b""

    def download(self, url: str, path: str, size: int, on_progress) -> None:
        """The file at `url`, exactly `size` bytes, to `path`: written to `path`.part and picked up
        with a Range request where a dropped connection left it, DOWNLOAD_ATTEMPTS times at most."""
        if not self.allowed(url, ASSET_HOSTS):
            raise OSError(f"{url} is not an address this box fetches")
        part = path + ".part"
        done = os.path.getsize(part) if os.path.exists(part) else 0
        if done > size:
            os.remove(part)
            done = 0
        failure = None
        for _ in range(DOWNLOAD_ATTEMPTS):
            if done == size:
                break
            headers = {"User-Agent": USER_AGENT, "Accept": "application/octet-stream"}
            if done > 0:
                headers["Range"] = f"bytes={done}-"
            try:
                with self.opener.open(urllib.request.Request(url, headers=headers), timeout=self.timeout) as response:
                    if done > 0 and response.status != 206:
                        # The server sent the whole file again: start over.
                        done = 0
                    with open(part, "r+b" if done > 0 else "wb") as out:
                        out.seek(done)
                        out.truncate()
                        while done < size:
                            chunk = response.read(min(CHUNK, size - done))
                            if not chunk:
                                break
                            out.write(chunk)
                            done += len(chunk)
                            on_progress(done)
                        if done == size and response.read(1):
                            raise OSError("the file is longer than the release says")
                        out.flush()
                        os.fsync(out.fileno())
            except (urllib.error.URLError, OSError, TimeoutError) as error:
                failure = error
        if done != size:
            raise OSError(f"{done} of {size} bytes after {DOWNLOAD_ATTEMPTS} attempts" + (f": {failure}" if failure else ""))
        os.replace(part, path)


# --- the check ----------------------------------------------------------------------------------

def check(box: Box, net) -> dict:
    """One look at the repository's releases. The list is asked for with the ETag of the last
    answer (a 304 costs no rate limit); for every release whose manifest file is new, the manifest
    is fetched and validated. The outcome — the list, or why there is none — is kept in
    releases.json and published for the hub. Nothing else is downloaded."""
    cache = box.cache()
    repository = cache["repository"]
    now = iso(box.system.now())
    headers = {"Accept": "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28"}
    if cache.get("etag"):
        headers["If-None-Match"] = cache["etag"]
    try:
        status, answered, body = net.get(f"{API}/repos/{repository}/releases?per_page={RELEASES_PER_PAGE}", headers, API_MAX_BYTES)
    except (OSError, ValueError) as error:
        status, answered, body = None, {}, b""
        cache["checkError"] = f"GitHub was not reached: {error}"
    if status == 304:
        cache["checkedAt"], cache["checkError"] = now, None
    elif status == 200:
        try:
            releases = parse_releases(json.loads(body.decode("utf-8")), repository)
        except (ValueError, UnicodeDecodeError) as error:
            releases = None
            cache["checkError"] = f"GitHub's answer was not a release list: {error}"
        if releases is not None:
            manifests = {}
            for release in releases:
                manifests[release["tag"]] = _manifest_of(release, cache["manifests"].get(release["tag"]), net)
            etag = next((value for key, value in answered.items() if key.lower() == "etag"), None)
            cache.update({"etag": etag, "checkedAt": now, "checkError": None, "releases": releases, "manifests": manifests})
    elif status is not None:
        # 403 and 429 are GitHub's rate limit for an address; the list of the last answer stays.
        cache["checkError"] = f"GitHub answered {status}"
    box.write_json(box.paths.releases, cache)
    box.log(f"releases of {repository}: {len(cache['releases'])} installable" + (f"; {cache['checkError']}" if cache["checkError"] else ""))
    return box.publish()


def _manifest_of(release: dict, cached, net) -> dict:
    """The release's manifest file, fetched once per upload: {manifest, error, updatedAt}."""
    asset = release["manifest"]
    if asset is None:
        return {"manifest": None, "error": None, "updatedAt": None}
    if isinstance(cached, dict) and cached.get("updatedAt") == asset["updatedAt"] and cached.get("manifest") is not None:
        return cached
    try:
        status, _, body = net.get(asset["url"], {"Accept": "application/octet-stream"}, MANIFEST_MAX_BYTES)
        if status != 200:
            raise ValueError(f"GitHub answered {status}")
        manifest = validate_manifest(json.loads(body.decode("utf-8")))
        if manifest["version"] != release["version"]:
            raise ValueError(f"it is the manifest of version {manifest['version']}")
        return {"manifest": manifest, "error": None, "updatedAt": asset["updatedAt"]}
    except (OSError, ValueError, UnicodeDecodeError) as error:
        return {"manifest": None, "error": str(error), "updatedAt": asset["updatedAt"]}


# --- the install --------------------------------------------------------------------------------

class Installer:
    """One update, step by step; every step raises UpdateError on its first failure and nothing
    after it runs. Until the last step the running slot and autoboot.txt are untouched: the box
    stays what it was."""

    def __init__(self, box: Box, net):
        self.box = box
        self.net = net
        self.system = box.system
        self.paths = box.paths
        self.tag = None

    def run(self) -> int:
        box = self.box
        try:
            self.install()
            return 0
        except UpdateError as error:
            box.log(f"{self.tag}: refused at {error.step}: {error.message}")
            box.record(self.tag, None, "failed", f"{self.tag} was not installed ({error.step}): {error.message}")
            box.publish()
            return 1

    def progress(self, state: str, done: int | None = None, total: int | None = None) -> None:
        self.box.set_progress(state, self.tag, done, total)

    def install(self) -> None:
        box, paths = self.box, self.paths
        request = box.read_json(paths.request)
        self.tag = request.get("tag") if isinstance(request, dict) else None
        if not isinstance(self.tag, str) or re.fullmatch(TAG_PATTERN, self.tag) is None:
            raise UpdateError("request", "no release tag was asked for")
        tag = self.tag
        self.system.remove(paths.request)
        repository = box.repository()
        running = box.running_version()
        release = next((r for r in box.cache()["releases"] if r["tag"] == tag), None)
        if release is None:
            raise UpdateError("request", f"{tag} is not in the box's list of releases")
        target = box.slot("other")
        if target is None or box.slot("current") is None:
            raise UpdateError("slot", "this image has no second slot")
        devices = self.devices(target)

        # 1. room for the two files and the store's backup
        bundle = f"{paths.dir}/{release['bundle']['name']}"
        signature = f"{paths.dir}/{release['signature']['name']}"
        self.clean(keep=(bundle + ".part",))
        needed = release["bundle"]["size"] + release["signature"]["size"] + (self.system.size(paths.store) or 0) + SPACE_MARGIN_BYTES
        stat = self.system.statvfs(paths.data)
        free = stat.f_bavail * stat.f_frsize if stat is not None else 0
        if os.path.exists(bundle + ".part"):
            free += os.path.getsize(bundle + ".part")
        if free < needed:
            raise UpdateError("space", f"/data has {free // (1024 * 1024)} MB free, the update needs {needed // (1024 * 1024)} MB")

        # 2. download: the signature bundle, then the update bundle
        total = release["bundle"]["size"]
        self.progress("downloading", 0, total)
        try:
            self.net.download(release["signature"]["url"], signature, release["signature"]["size"], lambda done: None)
            reported = [0]

            def on_progress(done: int) -> None:
                # One line of progress per 8 MiB: the agent turns each into a `box` event.
                if done - reported[0] >= 8 * CHUNK or done == total:
                    reported[0] = done
                    self.progress("downloading", done, total)

            self.net.download(release["bundle"]["url"], bundle, total, on_progress)
        except OSError as error:
            raise UpdateError("download", str(error)) from error

        # 3. the signature: this repository's release workflow, on this tag
        self.progress("verifying")
        ok, why = verify_blob(self.system, paths.cosign, bundle, signature, signer_identity(repository, tag), repository, f"refs/tags/{tag}", paths.tuf)
        if not ok:
            self.clean()
            raise UpdateError("signature", why)
        box.log(f"{tag}: signed by {signer_identity(repository, tag)}")

        # 4. the manifest, then every part against it
        try:
            with tarfile.open(bundle, "r:") as tar:
                manifest = self.manifest(tar, tag)
                state, _, reason = decide(manifest["version"], manifest, running, box.schema_reader(paths.store))
                if state == "cannot_install":
                    raise UpdateError("manifest", reason)
                for name in PARTS:
                    self.check_part(tar, manifest["parts"][name])
                    if manifest["parts"][name]["rawSize"] > self.device_size(devices[name]):
                        raise UpdateError("manifest", f"the {name} image is larger than the slot's {name} partition")

                # 5. write the other slot, read it back
                written = 0
                total_raw = sum(manifest["parts"][name]["rawSize"] for name in PARTS)
                for name in PARTS:
                    self.write_part(tar, manifest["parts"][name], devices[name], written, total_raw)
                    written += manifest["parts"][name]["rawSize"]
                for name in PARTS:
                    self.read_back(manifest["parts"][name], devices[name])
        except (tarfile.TarError, lzma.LZMAError, OSError) as error:
            self.clean()
            raise UpdateError("bundle", str(error)) from error
        except UpdateError:
            self.clean()
            raise
        self.clean()
        self.personalise(target, devices)

        # 6. the store's backup, the trial's state, the reboot into the trial
        backup = self.system.run(["docker", "exec", HUB_CONTAINER, "dotnet", "bcentral.dll", "backup"], timeout=600)
        if backup.code != 0:
            raise UpdateError("backup", f"the hub's store was not backed up: {backup.first_line}")
        box.log(f"{tag}: store backed up to {backup.out.strip()}")
        # A copy on the USB stick too, when the box has one (P5-12): `before-update`, kept 90
        # days. A box without a stick updates all the same — the local backup above is the way
        # back — and a copy that could not be written is said, not fatal.
        stick = self.system.run([paths.backup_tool, "run", "--reason", "before-update"], timeout=3600)
        box.log(f"{tag}: the copy to the backup stick " + ("was taken or was not due" if stick.code == 0 else f"failed: {stick.first_line}"))
        box.write_json(paths.state, {"tag": tag, "version": manifest["version"], "fromVersion": running,
                                     "fromSlot": box.slot("current"), "toSlot": target, "at": iso(self.system.now())})
        self.progress("rebooting")
        self.system.run(["sync"])
        box.log(f"{tag}: written to slot {target}; rebooting into it on trial")
        # The Pi bootloader's one-shot flag: the next boot takes the [tryboot] partition of
        # autoboot.txt, every boot after it the default again.
        reboot = self.system.run(["systemctl", "reboot", "--reboot-argument=0 tryboot"])
        if reboot.code != 0:
            self.system.remove(paths.state)
            raise UpdateError("reboot", reboot.first_line)

    def devices(self, slot: str) -> dict:
        result = self.system.run([self.paths.slot_tool, "devices", slot])
        lines = result.out.split()
        if result.code != 0 or len(lines) != 2:
            raise UpdateError("slot", f"the partitions of slot {slot} are not known: {result.first_line}")
        for path in lines:
            if not os.path.exists(path):
                raise UpdateError("slot", f"{path} does not exist")
        return {"boot": lines[0], "root": lines[1]}

    @staticmethod
    def device_size(path: str) -> int:
        fd = os.open(path, os.O_RDONLY)
        try:
            return os.lseek(fd, 0, os.SEEK_END)
        finally:
            os.close(fd)

    def manifest(self, tar, tag: str) -> dict:
        member = self.member(tar, "manifest.json")
        if member.size > MANIFEST_MAX_BYTES:
            raise UpdateError("manifest", "manifest.json is too large")
        try:
            manifest = validate_manifest(json.loads(tar.extractfile(member).read().decode("utf-8")))
        except (ValueError, UnicodeDecodeError) as error:
            raise UpdateError("manifest", str(error)) from error
        if "v" + manifest["version"] != tag:
            raise UpdateError("manifest", f"the bundle is version {manifest['version']}, not {tag}")
        return manifest

    @staticmethod
    def member(tar, name: str):
        try:
            member = tar.getmember(name)
        except KeyError:
            raise UpdateError("bundle", f"{name} is not in the bundle") from None
        if not member.isreg():
            raise UpdateError("bundle", f"{name} is not a regular file")
        return member

    def check_part(self, tar, part: dict) -> None:
        """The part as it lies in the bundle: its size and SHA-256 are the manifest's."""
        member = self.member(tar, part["file"])
        if member.size != part["size"]:
            raise UpdateError("manifest", f"{part['file']} is {member.size} bytes, the manifest says {part['size']}")
        digest = hashlib.sha256()
        source = tar.extractfile(member)
        while True:
            chunk = source.read(CHUNK)
            if not chunk:
                break
            digest.update(chunk)
        if digest.hexdigest() != part["sha256"]:
            raise UpdateError("manifest", f"{part['file']} does not have the manifest's SHA-256")

    def write_part(self, tar, part: dict, device: str, before: int, total: int) -> None:
        """The part decompressed onto the partition; what is written is hashed on the way and
        must be the manifest's raw image, byte for byte and not one byte more."""
        source = tar.extractfile(self.member(tar, part["file"]))
        decompressor = lzma.LZMADecompressor(format=lzma.FORMAT_XZ)
        digest = hashlib.sha256()
        written = 0
        reported = 0
        self.progress("writing", before, total)
        fd = os.open(device, os.O_WRONLY | getattr(os, "O_BINARY", 0))
        try:
            while not decompressor.eof:
                chunk = source.read(CHUNK)
                if not chunk:
                    raise UpdateError("write", f"{part['file']} ends before its image does")
                data = decompressor.decompress(chunk, max_length=8 * CHUNK)
                while True:
                    if written + len(data) > part["rawSize"]:
                        raise UpdateError("write", f"{part['file']} holds more than the manifest's {part['rawSize']} bytes")
                    view = memoryview(data)
                    while view:
                        count = os.write(fd, view)
                        view = view[count:]
                    digest.update(data)
                    written += len(data)
                    if decompressor.eof or decompressor.needs_input:
                        break
                    data = decompressor.decompress(b"", max_length=8 * CHUNK)
                if written - reported >= 32 * CHUNK:
                    reported = written
                    self.progress("writing", before + written, total)
            os.fsync(fd)
        finally:
            os.close(fd)
        if decompressor.unused_data or source.read(1):
            raise UpdateError("write", f"{part['file']} carries data after its image")
        if written != part["rawSize"] or digest.hexdigest() != part["rawSha256"]:
            raise UpdateError("write", f"{part['file']} did not decompress to the manifest's image")

    def read_back(self, part: dict, device: str) -> None:
        """What the partition holds now, read from the device again, is the manifest's image."""
        digest = hashlib.sha256()
        left = part["rawSize"]
        with open(device, "rb", buffering=0) as source:
            while left > 0:
                chunk = source.read(min(CHUNK, left))
                if not chunk:
                    break
                digest.update(chunk)
                left -= len(chunk)
        if left != 0 or digest.hexdigest() != part["rawSha256"]:
            raise UpdateError("read back", f"{device} does not hold the image that was written")

    def personalise(self, slot: str, devices: dict) -> None:
        """The slot's three words: its own root on the command line, the box's machine id carried
        over, its own partitions in fstab. Done after the read-back, on the mounted filesystems."""
        machine_word = machine_id_word(self.system.read_text(self.paths.cmdline))
        for device, fstype, relative, edit in (
            (devices["boot"], "vfat", "cmdline.txt", lambda text: slot_cmdline(text, slot, machine_word)),
            (devices["root"], "ext4", "etc/fstab", lambda text: slot_fstab(text, slot)),
        ):
            os.makedirs(self.paths.mount, exist_ok=True)
            mounted = self.system.run(["mount", "-t", fstype, device, self.paths.mount], timeout=120)
            if mounted.code != 0:
                raise UpdateError("slot", f"{device} was not mounted: {mounted.first_line}")
            try:
                path = os.path.join(self.paths.mount, relative)
                with open(path, encoding="utf-8", newline="") as source:
                    text = source.read()
                with open(path, "w", encoding="utf-8", newline="") as out:
                    out.write(edit(text))
                    out.flush()
                    os.fsync(out.fileno())
            except (OSError, ValueError) as error:
                raise UpdateError("slot", f"{relative} of slot {slot}: {error}") from error
            finally:
                unmounted = self.system.run(["umount", self.paths.mount], timeout=120)
            if unmounted.code != 0:
                raise UpdateError("slot", f"{device} was not unmounted: {unmounted.first_line}")

    def clean(self, keep: tuple = ()) -> None:
        """The downloads go: a verified bundle that is written, and anything that was refused."""
        for name in self.system.listdir(self.paths.dir):
            path = f"{self.paths.dir}/{name}"
            if path in keep:
                continue
            if name.endswith((".update.tar", ".update.tar.part", ".sigstore.json", ".sigstore.json.part")):
                self.system.remove(path)


def main(argv: list) -> int:
    import box_agent  # the agent's System; imported here because box_agent imports this module
    box = Box(box_agent.System())
    if argv == ["check"]:
        check(box, Net())
        return 0
    if argv == ["install"]:
        return Installer(box, Net(timeout=60)).run()
    print("usage: box-update check | install", file=sys.stderr)
    return 2
