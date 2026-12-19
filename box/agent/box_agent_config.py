"""The desired configuration (/data/box.json) as the agent reads it: every field checked against
the contract's patterns (contract/sync-api.openapi.yaml, BoxConfig) before a byte of it is
rendered into a root-owned file.

The agent is the trust boundary (tasks/CONVENTIONS.md, Box): the hub validated the same file, but
the agent does not trust the container. The whole file is rejected on the first failing field;
`ConfigError` names the apply item, the JSON pointer and the reason the portal shows. Nothing is
escaped: a value that would need escaping in hostapd.conf or a NetworkManager keyfile fails here.

The patterns are copied from the contract; test_box_agent.py reads the YAML and asserts they are
equal, so the two cannot drift apart unnoticed.
"""

import re

# --- the contract's patterns (sync-api.openapi.yaml, components/schemas) ------------------------

PATTERNS = {
    "BoxName": r"^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?(?![\s\S])",
    "Ssid": r'^[^\x00-\x20\x7F"#\\;]([^\x00-\x1F\x7F"#\\;]{0,30}[^\x00-\x20\x7F"#\\;])?(?![\s\S])',
    "Passphrase": r"^[\x21-\x3A\x3C-\x5B\x5D-\x7E][\x20-\x3A\x3C-\x5B\x5D-\x7E]{6,61}[\x21-\x3A\x3C-\x5B\x5D-\x7E](?![\s\S])",
    "Apn": r"^[A-Za-z0-9.-]{1,63}(?![\s\S])",
    "Timezone": r"^[A-Za-z_]+(/[A-Za-z0-9_+-]+)+(?![\s\S])",
    "association.name": r"^[^\x00-\x1F\x7F]{1,64}(?![\s\S])",
    "certificate.token": r"^[A-Za-z0-9._-]{8,256}(?![\s\S])",
    "certificate.email": r"^[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?(?![\s\S])",
    "UpdateRepository": r"^[A-Za-z0-9]([A-Za-z0-9-]{0,37}[A-Za-z0-9])?/[A-Za-z0-9._-]{1,100}(?![\s\S])",
    "ssh.authorizedKey": r"^(ssh-ed25519|ecdsa-sha2-nistp256|ssh-rsa) [A-Za-z0-9+/]+={0,3}( [^\x00-\x1F\x7F ]{1,64})?(?![\s\S])",
    "AgeRecipient": r"^age1[02-9ac-hj-np-z]{58}(?![\s\S])",
}
# BoxConfig.backups: the contract's minimum and maximum of each number, and its default.
BACKUP_KEEP_RANGES = {"keepHours": (1, 8760), "keepDays": (0, 3650), "keepWeeks": (0, 520)}
BACKUP_KEEP_DEFAULTS = {"keepHours": 48, "keepDays": 30, "keepWeeks": 52}
# BoxConfig.display (P5-13): the e-paper panel's model, and BoxStatus.display.qr's three words.
DISPLAY_MODELS = ("none", "waveshare-4in26", "waveshare-5in", "waveshare-2in9-v2")
DISPLAY_QR_STATES = ("shown", "off", "too-long")
DISPLAY_SCREENS = ("operational", "setup", "presence", "powered_off", "error")
# BoxConfig.display.rotation (P5-18): the picture as drawn, or turned half a turn for a panel that
# sits the other way up in its enclosure. The contract's two numbers, 0 the default.
DISPLAY_ROTATIONS = (0, 180)
# BoxConfig.display.language (P5-21): the words on the screens, Danish without the field.
DISPLAY_LANGUAGES = ("da", "en")
# BoxConfig.power.lossGpio (P5-13): a GPIO of the 40-pin header, the contract's 0 to 27 — and, the
# agent's own rule, none of the pins the box itself uses (hardware/enclosure/BOM.md): I2C for the
# fuel gauge (2, 3), SPI0 for the display (7 to 11), the panel LED (13), the display's RST, PWR,
# BUSY and DC (17, 18, 24, 25). Reading one of those as an input would take it from its owner.
GPIO_MIN = 0
GPIO_MAX = 27
GPIO_RESERVED = (2, 3, 7, 8, 9, 10, 11, 13, 17, 18, 24, 25)
UPLINK_KINDS = ("none", "wifi", "ethernet", "tether", "lte")
CERT_PROVIDERS = ("desec", "cloudflare", "manual")
SSID_MAX_BYTES = 32
EMAIL_MAX_LENGTH = 254
# The apply items of the contract's ApplyItem, in its order.
ITEMS = ("association", "wifi", "uplink", "passwords", "certificate", "timezone", "ssh", "mode")

# What the renderers would have to escape, and therefore refuse (the contract: "a value that
# would need escaping is a value that fails validation"). Since P5-02 the contract's Ssid and
# Passphrase patterns spell the same rule, so these sets are the agent's second look at it; the
# 32 bytes of an SSID are what no pattern can count. A `\` is GLib's escape character in a
# NetworkManager keyfile and `;` its list separator; `"` and `#` in an SSID would need quoting in
# hostapd's and NetworkManager's files; a leading or trailing space is stripped by a keyfile
# reader and would make the box join another network than the one typed.
SSID_UNSAFE = set('"#\\;')
PASSPHRASE_UNSAFE = set("\\;")
# Never in this file: the hub hashes them and they never reach the agent.
WRITE_ONLY_PASSWORDS = ("staffPassword", "adminPassword")


class ConfigError(Exception):
    """One failing field: the apply item it belongs to, its JSON pointer and the reason."""

    def __init__(self, item: str, pointer: str, message: str):
        super().__init__(f"{pointer}: {message}")
        self.item = item
        self.pointer = pointer
        self.message = message


def _item_of(pointer: str) -> str:
    head = pointer.split("/")[1] if pointer.startswith("/") and len(pointer) > 1 else ""
    if head in ("staffPassword", "adminPassword"):
        return "passwords"
    return head if head in ITEMS else "association"


def _fail(pointer: str, message: str) -> ConfigError:
    return ConfigError(_item_of(pointer), pointer, message)


def _require_object(value, pointer: str, allowed: tuple, required: tuple) -> None:
    if not isinstance(value, dict):
        raise _fail(pointer, "must be an object")
    for key in value:
        if key not in allowed:
            raise _fail(f"{pointer}/{key}", "is not a field of the configuration")
    for key in required:
        if key not in value:
            raise _fail(f"{pointer}/{key}", "is required")


def _require_pattern(value, pointer: str, pattern: str, what: str) -> str:
    if not isinstance(value, str):
        raise _fail(pointer, "must be a string")
    # fullmatch over the contract's anchored pattern: the whole value, no trailing newline.
    if re.fullmatch(pattern, value) is None:
        raise _fail(pointer, f"does not match the pattern for {what}")
    return value


def _require_text(value, pointer: str, pattern: str, what: str, unsafe: set, max_bytes: int | None) -> str:
    text = _require_pattern(value, pointer, pattern, what)
    if max_bytes is not None and len(text.encode("utf-8")) > max_bytes:
        raise _fail(pointer, f"is more than {max_bytes} bytes of UTF-8")
    bad = sorted(set(text) & unsafe)
    if bad:
        raise _fail(pointer, "contains " + ", ".join(repr(c) for c in bad) + ", which would need escaping")
    if text != text.strip(" "):
        raise _fail(pointer, "starts or ends with a space")
    return text


def usable_gpio(value) -> bool:
    """A header GPIO the box does not use itself: what `power.lossGpio` may name."""
    return not isinstance(value, bool) and isinstance(value, int) and GPIO_MIN <= value <= GPIO_MAX and value not in GPIO_RESERVED


def validate(config) -> dict:
    """The configuration when every field passes; ConfigError on the first that does not."""
    if not isinstance(config, dict):
        raise _fail("", "the configuration must be a JSON object")
    for key in WRITE_ONLY_PASSWORDS:
        if key in config:
            raise _fail(f"/{key}", "a password never reaches the agent; the hub keeps its hash")
    _require_object(
        config,
        "",
        ("association", "wifi", "uplink", "certificate", "timezone", "ssh", "updates", "backups", "display", "power"),
        ("association", "wifi", "uplink", "certificate", "timezone"),
    )

    association = config["association"]
    _require_object(association, "/association", ("name", "boxName"), ("name", "boxName"))
    _require_pattern(association["name"], "/association/name", PATTERNS["association.name"], "an association name")
    _require_pattern(association["boxName"], "/association/boxName", PATTERNS["BoxName"], "a box name")

    wifi = config["wifi"]
    _require_object(wifi, "/wifi", ("ssid", "passphrase"), ("ssid", "passphrase"))
    _require_text(wifi["ssid"], "/wifi/ssid", PATTERNS["Ssid"], "an SSID", SSID_UNSAFE, SSID_MAX_BYTES)
    _require_text(wifi["passphrase"], "/wifi/passphrase", PATTERNS["Passphrase"], "a WPA2 passphrase", PASSPHRASE_UNSAFE, None)

    uplink = config["uplink"]
    _require_object(uplink, "/uplink", ("kind", "wifi", "lte"), ("kind",))
    kind = uplink["kind"]
    if kind not in UPLINK_KINDS:
        raise _fail("/uplink/kind", "must be one of " + ", ".join(UPLINK_KINDS))
    if kind == "wifi" and "wifi" not in uplink:
        raise _fail("/uplink/wifi", "is required when kind is wifi")
    if kind == "lte" and "lte" not in uplink:
        raise _fail("/uplink/lte", "is required when kind is lte")
    if "wifi" in uplink:
        _require_object(uplink["wifi"], "/uplink/wifi", ("ssid", "passphrase"), ("ssid", "passphrase"))
        _require_text(uplink["wifi"]["ssid"], "/uplink/wifi/ssid", PATTERNS["Ssid"], "an SSID", SSID_UNSAFE, SSID_MAX_BYTES)
        _require_text(uplink["wifi"]["passphrase"], "/uplink/wifi/passphrase", PATTERNS["Passphrase"], "a WPA2 passphrase", PASSPHRASE_UNSAFE, None)
    if "lte" in uplink:
        _require_object(uplink["lte"], "/uplink/lte", ("apn",), ("apn",))
        _require_pattern(uplink["lte"]["apn"], "/uplink/lte/apn", PATTERNS["Apn"], "an APN")

    certificate = config["certificate"]
    _require_object(certificate, "/certificate", ("provider", "token", "email"), ("provider",))
    if certificate["provider"] not in CERT_PROVIDERS:
        raise _fail("/certificate/provider", "must be one of " + ", ".join(CERT_PROVIDERS))
    if "token" in certificate:
        _require_pattern(certificate["token"], "/certificate/token", PATTERNS["certificate.token"], "a DNS token")
    if "email" in certificate:
        # The ACME account's contact address (P5-02): rendered into /data/box.env as BOX_ACME_EMAIL.
        email = _require_pattern(certificate["email"], "/certificate/email", PATTERNS["certificate.email"], "an e-mail address")
        if len(email) > EMAIL_MAX_LENGTH:
            raise _fail("/certificate/email", f"is more than {EMAIL_MAX_LENGTH} characters")

    _require_pattern(config["timezone"], "/timezone", PATTERNS["Timezone"], "an IANA time zone")

    if "ssh" in config:
        ssh = config["ssh"]
        _require_object(ssh, "/ssh", ("enabled", "authorizedKey"), ("enabled",))
        if not isinstance(ssh["enabled"], bool):
            raise _fail("/ssh/enabled", "must be true or false")
        if "authorizedKey" in ssh:
            _require_pattern(ssh["authorizedKey"], "/ssh/authorizedKey", PATTERNS["ssh.authorizedKey"], "an SSH public key")
        if ssh["enabled"] and "authorizedKey" not in ssh:
            raise _fail("/ssh/authorizedKey", "is required to enable SSH")
    if "updates" in config:
        # Where the box looks for its updates (P5-11): a GitHub repository, <owner>/<name>. Absent
        # means the default (box_update.DEFAULT_REPOSITORY). The signer an update must carry is
        # built from this value, so it is the admin's statement of whose releases the box trusts.
        updates = config["updates"]
        _require_object(updates, "/updates", ("repository",), ())
        if "repository" in updates:
            _require_pattern(updates["repository"], "/updates/repository", PATTERNS["UpdateRepository"], "a GitHub repository (owner/name)")
    if "backups" in config:
        # Backups to the USB stick (P5-12): the public half of the association's backup key — the
        # only half the box ever holds — and the three numbers that thin the copies by age.
        backups = config["backups"]
        _require_object(backups, "/backups", ("recipient", "keepHours", "keepDays", "keepWeeks"), ())
        if "recipient" in backups:
            _require_pattern(backups["recipient"], "/backups/recipient", PATTERNS["AgeRecipient"], "an age recipient (age1…)")
        for key, (low, high) in BACKUP_KEEP_RANGES.items():
            if key in backups:
                value = backups[key]
                if isinstance(value, bool) or not isinstance(value, int) or not low <= value <= high:
                    raise _fail(f"/backups/{key}", f"must be a whole number from {low} to {high}")
    if "display" in config:
        # The e-paper panel (P5-13): which of the supported displays is fitted — absent or `none`,
        # the box has none — whether a press of the button shows the staff wifi as a QR code, and
        # which way up the panel sits (P5-18): 0, or 180 for the picture turned half a turn; and
        # the language of the screens' words (P5-21).
        display = config["display"]
        _require_object(display, "/display", ("model", "showWifiQr", "rotation", "language"), ())
        if "model" in display and display["model"] not in DISPLAY_MODELS:
            raise _fail("/display/model", "must be one of " + ", ".join(DISPLAY_MODELS))
        if "showWifiQr" in display and not isinstance(display["showWifiQr"], bool):
            raise _fail("/display/showWifiQr", "must be true or false")
        if "rotation" in display:
            rotation = display["rotation"]
            # A whole number, not true (which Python counts as 1) and not 180.0.
            if isinstance(rotation, bool) or not isinstance(rotation, int) or rotation not in DISPLAY_ROTATIONS:
                raise _fail("/display/rotation", "must be " + " or ".join(str(r) for r in DISPLAY_ROTATIONS))
        if "language" in display and display["language"] not in DISPLAY_LANGUAGES:
            raise _fail("/display/language", "must be " + " or ".join(DISPLAY_LANGUAGES))
    if "power" in config:
        # The UPS's power-loss signal (P5-13): the GPIO it holds high while its input has power,
        # or null for a UPS without one (mains or battery is then told from the charge's trend).
        power = config["power"]
        _require_object(power, "/power", ("lossGpio",), ())
        if "lossGpio" in power and power["lossGpio"] is not None and not usable_gpio(power["lossGpio"]):
            raise _fail("/power/lossGpio", f"must be null or a GPIO from {GPIO_MIN} to {GPIO_MAX} that the box does not use itself ({', '.join(str(p) for p in GPIO_RESERVED)})")
    return config
