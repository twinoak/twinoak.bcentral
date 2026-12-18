"""The config files the agent writes, as pure functions of validated values (box_agent_config).

Every renderer returns the whole file; the agent writes it to a temporary file and renames it into
place. Nothing here escapes anything: a value reaches a renderer only after validate() has refused
everything that would need it. box/agent/golden/ holds one expected output per renderer and
box/check.sh runs hostapd and nft over them.
"""

AP_INTERFACE = "wlan-ap"
# The wifi adapter in the port labelled UPLINK (box/udev/70-bcentral-wifi.rules): the one radio a
# wifi uplink is ever on.
UPLINK_WIFI_INTERFACE = "wlan-up"
# The Pi's built-in radio while it is not the AP (box/udev/72-bcentral-wifi-builtin.rules, P5-32):
# never the uplink, never scanned on. When it is the AP, box-ap-radio has renamed it AP_INTERFACE.
BUILTIN_INTERFACE = "wlan-builtin"
# Which radio is the AP (box-ap-radio's word, the contract's BoxStatus.ap.radio).
RADIO_ADAPTER = "adapter"
RADIO_BUILTIN = "built-in"
# How many clients the AP lets in. An adapter: 32, as since P4-08. The built-in radio: 8 — its
# firmware's limit as reported for the Pi's CYW43455 (docs/box-hardware.md, the built-in wifi's
# row; docs/open-questions.md 4.50), so hostapd refuses the ninth itself, with a reason the client
# shows, instead of the firmware dropping it without one. The manual list tests it with as many
# devices as are at hand.
ADAPTER_MAX_STA = 32
BUILTIN_MAX_STA = 8
# hostapd options left out of the built-in radio's file, each with the reason: an option the
# driver (brcmfmac, a FullMAC driver: the firmware runs the AP) refuses. None, as read in
# Raspberry Pi's 6.18 kernel (drivers/net/wireless/broadcom/brcm80211/brcmfmac/cfg80211.c at
# rpi-6.18.y 0ee8ea6, P5-32): every option of the shared shape reaches a call the driver
# implements — the AP's start (brcmf_cfg80211_start_ap: SSID, channel, beacon and DTIM periods,
# WPA2-PSK, the 11d country element), the client isolation (brcmf_cfg80211_change_bss, the
# firmware's ap_isolate) — and it advertises the one HT capability asked for (SHORT-GI-20). What
# hostapd on the real Pi refuses is added here as `option: reason`, and the manual list asks for
# its log. ap_isolate and the WPA2 options are never left out: a radio that refuses them is no AP
# for this box (docs/security.md).
BUILTIN_LEFT_OUT: dict = {}
NEVER_LEFT_OUT = ("ap_isolate", "wpa", "wpa_key_mgmt", "rsn_pairwise", "wpa_passphrase", "ssid", "interface")
AP_ADDRESS = "192.168.4.1"
BAND_5GHZ = "5 GHz"
BAND_2GHZ = "2.4 GHz"
CHANNEL_5GHZ = 36
CHANNEL_2GHZ = 6
NFT_TABLE = "inet bcentral"
NFT_UPLINK_SET = "uplink"
NM_WIFI_ID = "box-uplink-wifi"
NM_TETHER_ID = "box-uplink-tether"
NM_LTE_ID = "box-uplink-lte"
NM_ETHERNET_ID = "box-eth0"
# The names tethering shows up under: Android RNDIS (usb0), iPhone (eth1, ipheth), USB Ethernet
# adapters (enx<mac>). The same list box-uplink maps to kind tether.
TETHER_INTERFACES = "usb*;eth1;enx*"
# The env keys the agent owns in /data/box.env; everything else in the file stays as written.
# BOX_ACME_EMAIL (P5-05, the contract's certificate.email) is no secret; it sits beside the token
# because box-cert reads the two together.
CERT_ENV_KEYS = ("BOX_CERT_PROVIDER", "DESEC_TOKEN", "CLOUDFLARE_DNS_API_TOKEN", "BOX_ACME_EMAIL")


def hostapd_conf(ssid: str, passphrase: str, band: str, radio: str = RADIO_ADAPTER) -> str:
    """The staff wifi: box/hostapd/hostapd-operational.conf is this function's output for the
    sample values (5 GHz); the 2.4 GHz shape follows the setup file's. The built-in radio's shape
    (P5-32) is the same file with its client limit and without BUILTIN_LEFT_OUT's options; the
    band rule is the same for both."""
    if radio not in (RADIO_ADAPTER, RADIO_BUILTIN):
        raise ValueError(f"radio {radio!r}")
    builtin = radio == RADIO_BUILTIN
    if band == BAND_5GHZ:
        radio = (
            "ieee80211h=1\n"
            "hw_mode=a\n"
            f"channel={CHANNEL_5GHZ}\n"
            "ieee80211n=1\n"
            "ieee80211ac=1\n"
            "ht_capab=[SHORT-GI-20]\n"
            "vht_oper_chwidth=0\n"
        )
        where = "5 GHz channel 36 (non-DFS), 20 MHz"
    else:
        radio = (
            "hw_mode=g\n"
            f"channel={CHANNEL_2GHZ}\n"
            "ieee80211n=1\n"
            "ht_capab=[SHORT-GI-20]\n"
        )
        where = "2.4 GHz channel 6 (the radio offers no 5 GHz)" if builtin else "2.4 GHz channel 6 (the adapter offers no 5 GHz)"
    header = (
        "# The staff wifi, rendered by box-agent from /data/box.json (box/agent/box_agent_render.py).\n"
        "# Every value passed the contract's patterns and the agent's own rule: nothing is escaped.\n"
        f"# {where}, WPA2-PSK, country DK, ieee80211d so clients learn the\n"
        "# regulatory domain from the beacon. box/check.sh validates this shape with hostapd.\n"
    )
    if builtin:
        header += (
            f"# On the Pi's built-in radio (P5-32): no adapter in the AP port at boot; at most {BUILTIN_MAX_STA}\n"
            "# clients, its firmware's limit.\n"
        )
    body = (
        f"interface={AP_INTERFACE}\n"
        "driver=nl80211\n"
        f"ssid={ssid}\n"
        "country_code=DK\n"
        "ieee80211d=1\n"
        f"{radio}"
        "wmm_enabled=1\n"
        "auth_algs=1\n"
        "wpa=2\n"
        "wpa_key_mgmt=WPA-PSK\n"
        "rsn_pairwise=CCMP\n"
        f"wpa_passphrase={passphrase}\n"
        "ap_isolate=1\n"
        "ignore_broadcast_ssid=0\n"
        "macaddr_acl=0\n"
        f"max_num_sta={BUILTIN_MAX_STA if builtin else ADAPTER_MAX_STA}\n"
        "ctrl_interface=/run/hostapd\n"
        "ctrl_interface_group=0\n"
        "logger_stdout=-1\n"
        "logger_stdout_level=2\n"
        "logger_syslog=0\n"
    )
    if builtin:
        body = "".join(line + "\n" for line in body.splitlines() if line.partition("=")[0] not in BUILTIN_LEFT_OUT)
    return header + body


def uplink_nft(interface: str | None) -> str:
    """The one interface the AP network and the hub container are forwarded to and masqueraded
    behind (box/nftables/bcentral.nft, set uplink); none = no forwarding and no NAT at all."""
    lines = [
        "#!/usr/sbin/nft -f",
        "# Rendered by box-agent from /data/box.json: the active uplink. table inet bcentral forwards",
        "# the AP network and the hub container to this set and masquerades behind it; empty = none.",
        f"flush set {NFT_TABLE} {NFT_UPLINK_SET}",
    ]
    if interface is not None:
        lines.append(f'add element {NFT_TABLE} {NFT_UPLINK_SET} {{ "{interface}" }}')
    return "\n".join(lines) + "\n"


def hosts_name(box_name: str, domain: str) -> str:
    """dnsmasq's local answer for the box's own name (/run/bcentral/hosts.d/box, hostsdir)."""
    return (
        "# Rendered by box-agent from /data/box.json: the box's own name, answered locally by dnsmasq.\n"
        f"{AP_ADDRESS} {box_name}.box.{domain}\n"
    )


def _nm_header(what: str) -> str:
    return (
        f"# Rendered by box-agent from /data/box.json: {what}.\n"
        "# Replaced whole on every apply; the root is an overlay, so it is rendered again at boot.\n"
    )


def nm_wifi(ssid: str, passphrase: str, interface: str) -> str:
    """The uplink as a wifi client (STA) on the adapter that is not the AP."""
    return (
        _nm_header("the uplink as a wifi client on the adapter that is not the AP")
        + "[connection]\n"
        f"id={NM_WIFI_ID}\n"
        "type=wifi\n"
        f"interface-name={interface}\n"
        "autoconnect=true\n"
        "autoconnect-priority=20\n"
        "\n"
        "[wifi]\n"
        "mode=infrastructure\n"
        f"ssid={ssid}\n"
        "\n"
        "[wifi-security]\n"
        "key-mgmt=wpa-psk\n"
        f"psk={passphrase}\n"
        "\n"
        "[ipv4]\n"
        "method=auto\n"
        "\n"
        "[ipv6]\n"
        "method=disabled\n"
    )


def nm_tether() -> str:
    """The uplink as a phone on USB (RNDIS, iPhone) or a USB Ethernet adapter."""
    return (
        _nm_header("the uplink as a phone on USB tethering")
        + "[connection]\n"
        f"id={NM_TETHER_ID}\n"
        "type=ethernet\n"
        "autoconnect=true\n"
        "autoconnect-priority=20\n"
        "\n"
        "[match]\n"
        f"interface-name={TETHER_INTERFACES}\n"
        "\n"
        "[ethernet]\n"
        "\n"
        "[ipv4]\n"
        "method=auto\n"
        "\n"
        "[ipv6]\n"
        "method=disabled\n"
    )


def nm_lte(apn: str) -> str:
    """The uplink as an LTE modem through ModemManager."""
    return (
        _nm_header("the uplink as an LTE modem (ModemManager)")
        + "[connection]\n"
        f"id={NM_LTE_ID}\n"
        "type=gsm\n"
        "autoconnect=true\n"
        "autoconnect-priority=20\n"
        "\n"
        "[gsm]\n"
        f"apn={apn}\n"
        "\n"
        "[ipv4]\n"
        "method=auto\n"
        "\n"
        "[ipv6]\n"
        "method=disabled\n"
    )


def env_update(existing: str, values: dict) -> str:
    """KEY=value lines with the given keys set (a None value removes the key); every other line of
    the existing file, comments included, stays where it was. New keys are appended."""
    seen = set()
    out = []
    for line in existing.splitlines():
        stripped = line.strip()
        key = stripped.partition("=")[0].strip() if "=" in stripped and not stripped.startswith("#") else None
        if key in values:
            seen.add(key)
            if values[key] is not None:
                out.append(f"{key}={values[key]}")
            continue
        out.append(line)
    for key, value in values.items():
        if key not in seen and value is not None:
            out.append(f"{key}={value}")
    return "\n".join(out) + "\n"


def cert_env(existing: str, provider: str, token: str | None, email: str | None = None) -> str:
    """/data/box.env with the certificate provider and lego's token variable for it; the other
    providers' variables are removed. `manual` keeps no token. The ACME account's contact address
    is BOX_ACME_EMAIL when the configuration names one, and gone when it does not (box-cert then
    uses box@<domain>)."""
    values = {key: None for key in CERT_ENV_KEYS}
    values["BOX_CERT_PROVIDER"] = provider
    values["BOX_ACME_EMAIL"] = email
    if provider == "desec" and token is not None:
        values["DESEC_TOKEN"] = token
    if provider == "cloudflare" and token is not None:
        values["CLOUDFLARE_DNS_API_TOKEN"] = token
    return env_update(existing, values)


def mode_env(mode: str, box_name: str, domain: str) -> str:
    """/data/box/mode.env as compose and Caddy read it (box-data writes the setup one first)."""
    if mode == "operational":
        name = box_name
        url = f"https://{box_name}.box.{domain}"
    else:
        name = "box"
        url = f"http://{AP_ADDRESS}"
    return (
        "# Written by box-agent (box/agent): the box's mode as compose and Caddy read it. Operational\n"
        "# when a certificate for the box name exists under /data/cert, setup otherwise.\n"
        f"BOX_MODE={mode}\n"
        f"BOX_NAME={name}\n"
        f"BOX_PUBLIC_URL={url}\n"
    )


def hosts_file(existing: str, hostname: str) -> str:
    """/etc/hosts with the 127.0.1.1 line naming the box (hostnamectl leaves it alone)."""
    out = []
    done = False
    for line in existing.splitlines():
        if line.startswith("127.0.1.1"):
            out.append(f"127.0.1.1\t{hostname}")
            done = True
        else:
            out.append(line)
    if not done:
        out.append(f"127.0.1.1\t{hostname}")
    return "\n".join(out) + "\n"


def authorized_keys(key: str) -> str:
    """/data/ssh/authorized_keys: the one key the portal holds."""
    return "# Written by box-agent from /data/box.json (ssh.authorizedKey); box-ssh enable reads it.\n" + key + "\n"
