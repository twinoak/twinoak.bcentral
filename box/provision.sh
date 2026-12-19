#!/bin/bash
# box/provision.sh — turns a Raspberry Pi OS Lite (trixie, arm64) root into the box. One
# idempotent script (tasks/CONVENTIONS.md, Box): every step checks before it changes, so it can be
# run again after an edit. Two callers:
#   - the pi-gen stage (box/pi-gen/stage-bcentral) inside the build chroot: `provision.sh --image`
#     (no running systemd, no hardware; systemctl works offline);
#   - a human on a live Pi OS Lite install, as root, followed by a reboot.
# The files it installs are the ones beside it (box/...); box/check.sh validates every one of them
# without a Pi.
set -euo pipefail

SRC="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
MODE=live
for arg in "$@"; do
	case "$arg" in
	--image) MODE=image ;;
	-h | --help)
		echo "usage: provision.sh [--image]"
		exit 0
		;;
	*)
		echo "provision.sh: unknown argument $arg" >&2
		exit 2
		;;
	esac
done

if [ "$(id -u)" != 0 ]; then
	echo "provision.sh: run as root" >&2
	exit 1
fi
if [ "$MODE" = image ]; then
	# systemctl enable/disable/mask work on the unit files when told there is no running systemd.
	export SYSTEMD_OFFLINE=1
fi
export DEBIAN_FRONTEND=noninteractive

LIB=/usr/lib/bcentral
ETC=/etc/bcentral
BOOT=/boot/firmware
DOCKER_KEY_FINGERPRINT=9DC858229FC7DD38854AE2D88D81803C0EBFCD88
# Docker's packages, pinned to what the P4-19 image build recorded (P5-05; box/build.md has the
# table). Moving a pin is a deliberate change here; an empty value from the environment
# (DOCKER_CE_VERSION= provision.sh) takes the repository's current version for a trial build.
DOCKER_CE_VERSION=${DOCKER_CE_VERSION-5:29.10.1-1~debian.13~trixie}
DOCKER_COMPOSE_PLUGIN_VERSION=${DOCKER_COMPOSE_PLUGIN_VERSION-5.8.1-1~debian.13~trixie}
# box/compose/docker-compose.yml uses `env_file: … required: false`, which compose reads from 2.24.
COMPOSE_MIN_VERSION=2.24
# The kernel the image shipped with (linux-image-rpi-2712 and linux-image-rpi-v8, installed by
# pi-gen's stage0 from Raspberry Pi's archive, which keeps only its current version: the pin
# cannot be asked for, only checked). A root with another kernel is refused, so a kernel that
# moved under the box is a failed build and a deliberate change of this line, never a surprise
# on a box. Empty from the environment = no check.
KERNEL_PACKAGE_VERSION=${KERNEL_PACKAGE_VERSION-1:6.18.65-1+rpt1}
KERNEL_PACKAGES=(linux-image-rpi-2712 linux-image-rpi-v8)
# The Debian release the box is built on (P4-19: trixie). Docker's repository is picked by the
# root's own codename, so the script says so when run on the wrong release instead of mixing them.
EXPECTED_CODENAME=trixie
# cosign, the one program that decides whether an update is the repository's own (P5-11;
# box/agent/box_update.py, docs/security.md "On the box"): the release binary, pinned by version
# and by the SHA-256 of the file per architecture (the release's cosign_checksums.txt). The version
# is the one .github/workflows/release.yml signs with; box/check.sh compares the two.
COSIGN_VERSION=v3.1.5
COSIGN_SHA256_ARM64=516893301e9ec0f2594edfcf8f943ec3b3ba96f3aad2b507eff2b71e644e5fca
COSIGN_SHA256_AMD64=912502def4baf810eaf36b210a4f51e1da214f9f6d664e2a9a2154cfc67ee0d6
# The agent's Python modules, an explicit list (P5-18): the image carries the code that runs and
# none of its tests — no test_*.py, no fixtures/, golden/ or display-golden/. A new module is
# added here; box/check.sh holds the list against box/agent/, and box/verify-image.sh fails an
# image with a test_*.py under /usr/lib/bcentral.
AGENT_MODULES=(
	box_agent.py
	box_agent_config.py
	box_agent_parse.py
	box_agent_render.py
	box_backup.py
	box_display.py
	box_display_screens.py
	box_epd.py
	box_epd_waveshare_2in9_v2.py
	box_epd_waveshare_4in26.py
	box_epd_waveshare_5in.py
	box_presence.py
	box_update.py
)

log() { echo "provision: $*"; }

# install_file <src> <dst> <mode> [owner:group]
install_file() {
	local src=$1 dst=$2 mode=$3 owner=${4:-root:root}
	install -D -m "$mode" -o "${owner%%:*}" -g "${owner##*:}" "$src" "$dst"
}

codename() {
	# shellcheck disable=SC1091
	(. /etc/os-release && echo "${VERSION_CODENAME:-}")
}

installed_version() {
	# The version of an installed package; nothing when it is not installed. The ${…} are
	# dpkg-query's own fields.
	# shellcheck disable=SC2016
	dpkg-query -W -f '${db:Status-Status} ${Version}\n' "$1" 2> /dev/null | sed -n 's/^installed //p'
}

# apt_net <apt-get arguments>: an apt-get run of this script that fetches from the mirrors.
# On a box that is already provisioned the firewall lets no plain HTTP out (the chain `apt` of
# box/nftables/bcentral.nft is empty outside box-apt), so a re-provision on a live box runs each
# of them through box-apt — the one beside this script, the version being installed: apt-get in
# the transient unit box-apt.service, which opens outbound port 80 when it starts and whose
# ExecStopPost closes it however the run ends, this script killed included (P5-24; a shell trap
# here promised that before and cannot keep it against kill -9). This script adds no rule and
# sets no trap. In the build chroot, and on a root that has no such chain yet (a first provision,
# where nothing is closed), there is no unit to run and no port to open: plain apt-get.
apt_net() {
	if [ "$MODE" = live ] && nft list chain inet bcentral apt > /dev/null 2>&1; then
		bash "$SRC/bin/box-apt" "$@"
	else
		apt-get "$@"
	fi
}

# The pinned packages (P5-33): Docker's three, the two kernel packages and the versioned kernels
# they depend on (linux-image-<version>-rpi-*), as installed in this root.
pinned_packages() {
	local p
	for p in docker-ce docker-ce-cli docker-compose-plugin; do
		[ -z "$(installed_version "$p")" ] || echo "$p"
	done
	# The ${…} is dpkg-query's own field.
	# shellcheck disable=SC2016
	dpkg-query -W -f '${db:Status-Status} ${Package}\n' 'linux-image-*' 2> /dev/null | sed -n 's/^installed //p'
}

# The pins hold after this script (P5-33): a pinned install is only true until the next apt-get
# run, and pi-gen's export step runs `apt-get dist-upgrade` on the image after this stage (the
# first Release run's image came out with Docker 29.10.2 for a pin of 29.10.1). `apt-mark hold`
# is dpkg's own selection, kept in /var/lib/dpkg/status on the root: every later apt-get —
# dist-upgrade included — leaves a held package where it is, and box-apt on a box refuses a
# command that would move one. Only this script moves a pin: it releases Docker's holds just
# before its pinned install (unhold_pins) and holds again here.
hold_pins() {
	local held
	mapfile -t held < <(pinned_packages)
	if [ "${#held[@]}" -gt 0 ]; then
		apt-mark hold "${held[@]}" > /dev/null
		log "held: ${held[*]}"
	fi
}

unhold_pins() {
	local p
	for p in docker-ce docker-ce-cli docker-compose-plugin; do
		if [ -n "$(installed_version "$p")" ]; then
			apt-mark unhold "$p" > /dev/null
		fi
	done
}

# The pins hold: the kernel the image is built on and a compose that reads the compose file.
check_pins() {
	local p v seen=0
	for p in "${KERNEL_PACKAGES[@]}"; do
		v=$(installed_version "$p")
		[ -n "$v" ] || continue
		seen=1
		if [ -n "$KERNEL_PACKAGE_VERSION" ] && [ "$v" != "$KERNEL_PACKAGE_VERSION" ]; then
			echo "provision: $p is $v, the box is pinned to $KERNEL_PACKAGE_VERSION (KERNEL_PACKAGE_VERSION in box/provision.sh, box/build.md)" >&2
			exit 1
		fi
		log "kernel $p $v"
	done
	if [ "$seen" = 0 ]; then
		log "no Raspberry Pi kernel package here; the kernel pin is not checked (not a Pi root?)"
	fi
	for p in docker-ce docker-ce-cli; do
		v=$(installed_version "$p")
		if [ -n "$DOCKER_CE_VERSION" ] && [ "$v" != "$DOCKER_CE_VERSION" ]; then
			echo "provision: $p is '${v:-not installed}', the box is pinned to $DOCKER_CE_VERSION (DOCKER_CE_VERSION in box/provision.sh, box/build.md)" >&2
			exit 1
		fi
	done
	v=$(installed_version docker-compose-plugin)
	if [ -n "$DOCKER_COMPOSE_PLUGIN_VERSION" ] && [ "$v" != "$DOCKER_COMPOSE_PLUGIN_VERSION" ]; then
		echo "provision: docker-compose-plugin is '${v:-not installed}', the box is pinned to $DOCKER_COMPOSE_PLUGIN_VERSION (DOCKER_COMPOSE_PLUGIN_VERSION in box/provision.sh, box/build.md)" >&2
		exit 1
	fi
	if ! dpkg --compare-versions "${v:-0}" ge "$COMPOSE_MIN_VERSION"; then
		echo "provision: docker-compose-plugin is '${v:-not installed}'; the compose file needs $COMPOSE_MIN_VERSION or newer (env_file: required: false)" >&2
		exit 1
	fi
	log "docker-ce $(installed_version docker-ce), docker-compose-plugin $v (>= $COMPOSE_MIN_VERSION)"
}

# ---- packages ----------------------------------------------------------------------------------
packages() {
	local arch list release
	arch=$(dpkg --print-architecture)
	release=$(codename)
	if [ "$release" != "$EXPECTED_CODENAME" ]; then
		echo "provision: this root is Debian '$release', the box is built on $EXPECTED_CODENAME (box/build.md)" >&2
		exit 1
	fi
	apt_net update -q

	# The packages of box/packages.txt (trixie's own).
	mapfile -t list < <(sed -e 's/#.*//' -e '/^[[:space:]]*$/d' "$SRC/packages.txt")
	apt_net install -y -q --no-install-recommends "${list[@]}"

	# Docker Engine and the compose plugin from Docker's repository, key fingerprint checked.
	install -d -m 755 /etc/apt/keyrings
	if [ ! -s /etc/apt/keyrings/docker.asc ]; then
		curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc
	fi
	if ! gpg --show-keys --with-colons /etc/apt/keyrings/docker.asc | grep -q "^fpr:*${DOCKER_KEY_FINGERPRINT}:"; then
		echo "provision: Docker's apt key does not have the expected fingerprint" >&2
		exit 1
	fi
	echo "deb [arch=$arch signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/debian $release stable" \
		> /etc/apt/sources.list.d/docker.list
	apt_net update -q
	# A re-run with a moved pin: the hold of the last run is released for this one install, and
	# hold_pins sets it again below.
	unhold_pins
	apt_net install -y -q --no-install-recommends \
		"docker-ce${DOCKER_CE_VERSION:+=$DOCKER_CE_VERSION}" \
		"docker-ce-cli${DOCKER_CE_VERSION:+=$DOCKER_CE_VERSION}" \
		containerd.io \
		"docker-compose-plugin${DOCKER_COMPOSE_PLUGIN_VERSION:+=$DOCKER_COMPOSE_PLUGIN_VERSION}"

	# What Pi OS Lite (trixie) ships and the box must not run: Raspberry Pi Connect (a remote-access
	# agent that phones home once a user signs in) and cloud-init (the box is configured by its
	# portal and agent, and NetworkManager's files are the agent's). The image build never installs
	# cloud-init (box/build.sh skips the sub-stage); on a live install both are purged here. netplan
	# stays: Raspberry Pi's network-manager package depends on netplan.io (1.52.1-1+rpt4), it ships
	# no NetworkManager configuration of its own, and with no YAML under /etc/netplan its generator
	# renders nothing — the only netplan file Pi OS writes comes from cloud-init.
	# Two more that serve no box (P5-05): raspberrypi-net-mods (a login-shell hint about the wifi
	# country and a NetworkManager setting the box's own conf.d repeats) and rpi-usb-gadget (the Pi
	# as a USB network gadget, with a unit a preset pass would enable). Nothing depends on either.
	local unwanted=()
	for p in rpi-connect-lite rpi-connect cloud-init rpi-cloud-init-mods raspberrypi-net-mods rpi-usb-gadget; do
		if dpkg -s "$p" > /dev/null 2>&1; then
			unwanted+=("$p")
		fi
	done
	if [ "${#unwanted[@]}" -gt 0 ]; then
		log "removing ${unwanted[*]}"
		apt-get purge -y -q "${unwanted[@]}"
		apt-get autoremove -y -q
	fi
	# No netplan configuration may describe an interface: the agent's NetworkManager files are the
	# only network configuration on the box (a live install may carry cloud-init's leftover file).
	rm -f /etc/netplan/*.yaml
	check_pins
	hold_pins
	slim
}

# ---- what the root does not carry (P5-33) ------------------------------------------------------
# The root slot is 6144 MiB for a box's life and an image's root may fill at most half of it
# (box/build.md). pi-gen sizes the root filesystem from everything in the stage's root plus 20 % and
# 200 MiB, so a cache left here is paid for 1.2 times over. Gone after this, measured on the P5-33
# build: apt's two binary caches (133 MiB; apt-mark above writes them again after any clean, so
# this runs last), the package lists (150 MiB; pi-gen's export step fetches them again for the
# image, and box-apt update does on a box), the documentation but the copyright files (32 MiB), the
# manual and info pages (17 MiB) and the translations (134 MiB). box/dpkg/dpkg.cfg.d/bcentral-slim
# keeps a later install from bringing the last three back.
slim() {
	install_file "$SRC/dpkg/dpkg.cfg.d/bcentral-slim" /etc/dpkg/dpkg.cfg.d/bcentral-slim 644
	apt-get clean
	rm -f /var/cache/apt/pkgcache.bin /var/cache/apt/srcpkgcache.bin
	find /var/lib/apt/lists -mindepth 1 -maxdepth 1 -type f -delete
	# Below each package's directory: every file and link but the copyright file. The directories
	# themselves stay (some are links to another package's, which holds the copyright).
	find /usr/share/doc -mindepth 2 \( -type f -o -type l \) ! -name copyright -delete
	find /usr/share/man /usr/share/info /usr/share/lintian -mindepth 1 -delete 2> /dev/null || true
	find /usr/share/locale -mindepth 1 -maxdepth 1 ! -name locale.alias -exec rm -rf {} +
	log "no apt caches or lists, no documentation but the copyright files, no manual pages, no translations"
}

# ---- cosign ------------------------------------------------------------------------------------
# The pinned cosign at $LIB/cosign. A file that is already there with the pinned hash is kept; a
# download whose hash differs is removed and the script fails — an image is never built with a
# verifier nobody checked.
cosign_binary() {
	local arch want tmp
	arch=$(dpkg --print-architecture)
	case "$arch" in
	arm64) want=$COSIGN_SHA256_ARM64 ;;
	amd64) want=$COSIGN_SHA256_AMD64 ;;
	*)
		echo "provision: no cosign pin for the architecture $arch" >&2
		exit 1
		;;
	esac
	install -d -m 755 "$LIB"
	if [ -f "$LIB/cosign" ] && echo "$want  $LIB/cosign" | sha256sum --check --status; then
		log "cosign $COSIGN_VERSION already in place"
		return 0
	fi
	tmp=$(mktemp)
	curl -fsSL --proto '=https' --tlsv1.2 -o "$tmp" "https://github.com/sigstore/cosign/releases/download/$COSIGN_VERSION/cosign-linux-$arch"
	if ! echo "$want  $tmp" | sha256sum --check --status; then
		rm -f "$tmp"
		echo "provision: the downloaded cosign $COSIGN_VERSION ($arch) does not have the pinned SHA-256" >&2
		exit 1
	fi
	install -m 755 -o root -g root "$tmp" "$LIB/cosign"
	rm -f "$tmp"
	log "cosign $COSIGN_VERSION ($arch) installed, SHA-256 $want"
}

# ---- files -------------------------------------------------------------------------------------
files() {
	local f
	install -d -m 755 "$LIB" "$LIB/agent" "$ETC" "$ETC/hostapd" "$ETC/caddy" "$ETC/compose" "$ETC/captive"

	for f in "$SRC"/bin/*; do
		install_file "$f" "$LIB/$(basename "$f")" 755
	done
	# The agent's modules, by name (AGENT_MODULES above): what runs on a box and nothing else. A
	# test file an earlier image or an earlier run of this script left there is removed.
	for f in "${AGENT_MODULES[@]}"; do
		install_file "$SRC/agent/$f" "$LIB/agent/$f" 644
	done
	find "$LIB" -name 'test_*.py' -delete
	install_file "$SRC/agent/box-agent" "$LIB/agent/box-agent" 755
	# The two commands of an update (P5-11): box-update-check.service and box-update.service.
	install_file "$SRC/agent/box-update" "$LIB/agent/box-update" 755
	# One run of the backup to the USB stick (P5-12): box-backup.service.
	install_file "$SRC/agent/box-backup" "$LIB/agent/box-backup" 755
	# The e-paper panel (P5-13): box-display.service.
	install_file "$SRC/agent/box-display" "$LIB/agent/box-display" 755
	# Admin commands on the PATH.
	for f in box-ssh box-overlay box-eeprom box-factory-reset box-apt box-slot; do
		ln -sfn "$LIB/$f" "/usr/local/sbin/$f"
	done

	install_file "$SRC/hostapd/hostapd-setup.conf" "$ETC/hostapd/hostapd-setup.conf" 600
	install_file "$SRC/hostapd/hostapd-setup-builtin.conf" "$ETC/hostapd/hostapd-setup-builtin.conf" 600
	install_file "$SRC/hostapd/hostapd-operational.conf" "$ETC/hostapd/hostapd-operational.conf" 600
	install_file "$SRC/caddy/Caddyfile.setup" "$ETC/caddy/Caddyfile.setup" 644
	install_file "$SRC/caddy/Caddyfile.operational" "$ETC/caddy/Caddyfile.operational" 644
	install_file "$SRC/caddy/captive.caddy" "$ETC/caddy/captive.caddy" 644
	install_file "$SRC/compose/docker-compose.yml" "$ETC/compose/docker-compose.yml" 644
	install_file "$SRC/compose/docker-compose.radio.yml" "$ETC/compose/docker-compose.radio.yml" 644
	install_file "$SRC/captive/hosts" "$ETC/captive/hosts" 644

	install_file "$SRC/udev/70-bcentral-wifi.rules" /etc/udev/rules.d/70-bcentral-wifi.rules 644
	install_file "$SRC/udev/71-bcentral-meshcore.rules" /etc/udev/rules.d/71-bcentral-meshcore.rules 644
	install_file "$SRC/udev/72-bcentral-wifi-builtin.rules" /etc/udev/rules.d/72-bcentral-wifi-builtin.rules 644
	install_file "$SRC/dnsmasq/dnsmasq.conf" /etc/dnsmasq.conf 644
	install_file "$SRC/dnsmasq/default" /etc/default/dnsmasq 644
	install_file "$SRC/nftables/bcentral.nft" /etc/nftables.conf 755
	install_file "$SRC/chrony/bcentral.conf" /etc/chrony/conf.d/bcentral.conf 644
	install_file "$SRC/networkmanager/conf.d/bcentral.conf" /etc/NetworkManager/conf.d/bcentral.conf 644
	install_file "$SRC/networkmanager/dispatcher.d/50-bcentral-uplink" /etc/NetworkManager/dispatcher.d/50-bcentral-uplink 755
	install_file "$SRC/networkmanager/system-connections/box-eth0.nmconnection" /etc/NetworkManager/system-connections/box-eth0.nmconnection 600
	install_file "$SRC/ssh/sshd_config.d/bcentral.conf" /etc/ssh/sshd_config.d/bcentral.conf 644
	install_file "$SRC/sudoers/bcentral" /etc/sudoers.d/bcentral 440
	visudo -c -q -f /etc/sudoers.d/bcentral
	install_file "$SRC/sysctl/90-bcentral.conf" /etc/sysctl.d/90-bcentral.conf 644
	install_file "$SRC/tmpfiles/bcentral.conf" /etc/tmpfiles.d/bcentral.conf 644
	install_file "$SRC/docker/daemon.json" /etc/docker/daemon.json 644
	# No swap (rpi-swap's generator reads this at every boot; trixie's replacement for dphys-swapfile).
	install_file "$SRC/rpi/swap.conf.d/bcentral.conf" /etc/rpi/swap.conf.d/bcentral.conf 644

	for f in "$SRC"/systemd/*.service "$SRC"/systemd/*.timer; do
		install_file "$f" "/etc/systemd/system/$(basename "$f")" 644
	done
	install_file "$SRC/systemd/system.conf.d/bcentral.conf" /etc/systemd/system.conf.d/bcentral.conf 644
	install_file "$SRC/systemd/journald.conf.d/bcentral.conf" /etc/systemd/journald.conf.d/bcentral.conf 644
	install_file "$SRC/systemd/logind.conf.d/bcentral.conf" /etc/systemd/logind.conf.d/bcentral.conf 644
	install_file "$SRC/systemd/caddy.service.d/bcentral.conf" /etc/systemd/system/caddy.service.d/bcentral.conf 644
	install_file "$SRC/systemd/dnsmasq.service.d/bcentral.conf" /etc/systemd/system/dnsmasq.service.d/bcentral.conf 644
	install_file "$SRC/systemd/docker.service.d/bcentral.conf" /etc/systemd/system/docker.service.d/bcentral.conf 644
	# Not on the overlay root, where it failed at every boot (P5-37; the file says why).
	install_file "$SRC/systemd/systemd-remount-fs.service.d/bcentral.conf" /etc/systemd/system/systemd-remount-fs.service.d/bcentral.conf 644
	# Every boot of the overlay root is a first boot to systemd; no preset pass may enable a unit.
	install_file "$SRC/systemd/system-preset/00-bcentral.preset" /etc/systemd/system-preset/00-bcentral.preset 644

	# The box resolves through its own dnsmasq. box-data writes /etc/resolv.conf from the copy under
	# /etc/bcentral at every boot (the root is an overlay, and pi-gen's export step ships its own
	# resolv.conf after this stage), so that copy is the one that counts. On a live Pi it is put in
	# place now as well; in the build chroot it is left alone, because pi-gen's export still needs to
	# resolve the mirrors after this stage.
	install_file "$SRC/resolv.conf" "$ETC/resolv.conf" 644
	if [ "$MODE" = live ]; then
		rm -f /etc/resolv.conf 2> /dev/null || true
		cat "$SRC/resolv.conf" > /etc/resolv.conf
	fi
	# The journal lives on /data.
	if [ ! -L /var/log/journal ]; then
		rm -rf /var/log/journal
		ln -s /data/log/journal /var/log/journal
	fi

	# The image's facts (box/build.sh writes image.env next to this script for the stage).
	if [ -f "$SRC/image.env" ]; then
		install_file "$SRC/image.env" "$ETC/image.env" 644
	fi

	# A Pi OS Lite install has no /data yet; the mount point must exist for fstab.
	install -d -m 755 /data
}

# ---- boot partition ----------------------------------------------------------------------------
boot_config() {
	local word
	if [ ! -f "$BOOT/config.txt" ]; then
		log "no $BOOT/config.txt here; skipping the boot configuration (not a Pi root?)"
		return 0
	fi
	install_file "$SRC/boot/bcentral.txt" "$BOOT/bcentral.txt" 644
	if ! grep -qx 'include bcentral.txt' "$BOOT/config.txt"; then
		printf '\n# BCentral box (box/boot/bcentral.txt)\ninclude bcentral.txt\n' >> "$BOOT/config.txt"
	fi
	# Pi OS trixie puts `resize` on the command line so the first boot grows the root partition to
	# the disk. The box's root is never grown: the data partition sits right behind it and is the
	# one box-firstboot grows (box/pi-gen/postrun.sh, box/bin/box-firstboot).
	if grep -qwE 'resize' "$BOOT/cmdline.txt"; then
		sed -i -E '1 s/ resize( |$)/\1/' "$BOOT/cmdline.txt"
	fi
	# The image has two slots (P5-11; box/build.md, "The layout"): the root is named by its GPT
	# partition label, so the same files boot from either slot once the installer has changed the
	# one letter. pi-gen's ROOTDEV placeholder is replaced here, before its export step looks for
	# it; the image is built as slot a. A live Pi OS Lite install keeps the root it has (and can
	# not update itself: it has one slot).
	if [ "$MODE" = image ]; then
		sed -i '1 s/root=ROOTDEV/root=PARTLABEL=root-a/' "$BOOT/cmdline.txt"
		if ! grep -qw 'root=PARTLABEL=root-a' "$BOOT/cmdline.txt"; then
			echo "provision: $BOOT/cmdline.txt carries no root=ROOTDEV to name the slot's root with" >&2
			exit 1
		fi
	fi
	while read -r word; do
		case "$word" in
		'' | '#'*) continue ;;
		esac
		if ! grep -qw -- "$word" "$BOOT/cmdline.txt"; then
			sed -i "1 s/\$/ $word/" "$BOOT/cmdline.txt"
		fi
	done < "$SRC/boot/cmdline-extra.txt"
}

# The slot's own two partitions and the bootloader's partition in fstab (P5-11), then the data
# partition. In the image pi-gen's BOOTDEV/ROOTDEV placeholders become the partition labels of
# slot a (box/fstab is the result; box/pi-gen/postrun.sh gives the partitions those labels).
fstab_data() {
	local label
	if [ "$MODE" = image ]; then
		sed -i -e 's/^BOOTDEV\([[:space:]]\)/PARTLABEL=boot-a\1/' -e 's/^ROOTDEV\([[:space:]]\)/PARTLABEL=root-a\1/' /etc/fstab
		for label in boot-a root-a; do
			if ! grep -q "^PARTLABEL=${label}[[:space:]]" /etc/fstab; then
				echo "provision: /etc/fstab carries no line to name PARTLABEL=$label with" >&2
				exit 1
			fi
		done
		install -d -m 755 /boot/autoboot
		if ! grep -q '^PARTLABEL=autoboot' /etc/fstab; then
			{
				echo "# The bootloader's own partition: autoboot.txt names the slot to boot (box/bin/box-slot)."
				echo "PARTLABEL=autoboot  /boot/autoboot  vfat  ro,nofail,x-systemd.device-timeout=15  0  2"
			} >> /etc/fstab
		fi
	fi
	if ! grep -q '^LABEL=data' /etc/fstab; then
		{
			echo "# The data partition: the only writable one (box/fstab)."
			echo "LABEL=data  /data  ext4  defaults,noatime,nofail,x-systemd.device-timeout=15  0  2"
		} >> /etc/fstab
	fi
}

# ---- users -------------------------------------------------------------------------------------
users() {
	if ! id box > /dev/null 2>&1; then
		adduser --disabled-password --gecos "" box
	fi
	for grp in adm dialout sudo netdev plugdev input gpio i2c; do
		if getent group "$grp" > /dev/null; then
			adduser box "$grp" > /dev/null 2>&1 || true
		fi
	done
	# No password at all: SSH key only, sudo through that key (box/sudoers/bcentral).
	usermod --password '*' box
	usermod --password '*' root
	if id pi > /dev/null 2>&1; then
		deluser --remove-home pi > /dev/null 2>&1 || true
	fi
	rm -f /etc/sudoers.d/010_pi-nopasswd
	# The root ships no SSH host key; box-ssh makes one under /data when SSH is enabled.
	rm -f /etc/ssh/ssh_host_*_key /etc/ssh/ssh_host_*_key.pub
}

# ---- services ----------------------------------------------------------------------------------
unit_exists() {
	[ -e "/lib/systemd/system/$1" ] || [ -e "/usr/lib/systemd/system/$1" ] || [ -e "/etc/systemd/system/$1" ] || [ -e "/etc/init.d/${1%.service}" ]
}

services() {
	local u
	hostnamectl_or_file bcentral-box

	for u in nftables box-data box-firstboot box-hub-image box-hub box-ap-radio box-hostapd box-uplink box-docker-forward \
		box-led box-presence box-agent box-display dnsmasq caddy docker containerd chrony NetworkManager ModemManager; do
		systemctl enable "$u.service" > /dev/null 2>&1 || systemctl enable "$u.service"
	done
	# The daily certificate renewal check (P4-11); the service itself is started by the timer and
	# by the agent, never enabled. box-cert-force.service (the portal's "renew now", P4-18) is
	# started by the agent on the hub's cert-renew.flag and never enabled either.
	systemctl enable box-cert.timer > /dev/null 2>&1 || systemctl enable box-cert.timer
	# Updates (P5-11). box-update-commit.service runs at every boot and does something only on a
	# trial boot: it makes the new slot permanent once the box is healthy, or reboots into the old
	# one. box-update-check.service (the release list) and box-update.service (the install) are
	# started by the agent — the first once an hour, the second on the admin's request — and never
	# enabled.
	systemctl enable box-update-commit.service > /dev/null 2>&1 || systemctl enable box-update-commit.service
	# Backups to the USB stick (P5-12): the timer looks five minutes after boot and every hour;
	# box-backup.service itself is started by it, by the agent ("Back up now") and by box-update
	# (before an update), never enabled.
	systemctl enable box-backup.timer > /dev/null 2>&1 || systemctl enable box-backup.timer
	# rpi-resize is trixie's first-boot root growth (raspberrypi-sys-mods; the `resize` command-line
	# word, removed above, is its trigger): the box grows its data partition instead.
	for u in ssh rpi-resize regenerate_ssh_host_keys avahi-daemon bluetooth hciuart \
		apt-daily.timer apt-daily-upgrade.timer man-db.timer apt-listchanges.timer; do
		case "$u" in
		*.timer) ;;
		*) u=$u.service ;;
		esac
		if unit_exists "$u"; then
			systemctl disable "$u" > /dev/null 2>&1 || true
		fi
	done
	# Debian's hostapd unit is replaced by box-hostapd; a file on the boot partition must not turn
	# SSH on (sshswitch); the first-boot user wizard never runs.
	for u in hostapd sshswitch userconfig; do
		systemctl mask "$u.service" > /dev/null 2>&1 || true
	done
	# The first-boot-only units (P5-05). pi-gen's trixie export leaves /etc/machine-id
	# "uninitialized" and the root is an overlay, so ConditionFirstBoot holds at every boot of a
	# box: every unit that carries it would run every time. They are found, not listed, so a unit
	# the base gains is masked too; box/verify-image.sh finds them the same way in the built image
	# and fails on one that is not masked. On the P4-19 image: first-boot-complete.target,
	# regenerate_ssh_host_keys.service, rpi-resize.service, sshd-keygen.service,
	# systemd-firstboot.service. What a first boot must do on a box is box-firstboot's.
	while read -r u; do
		systemctl mask "$u" > /dev/null
		log "masked $u (ConditionFirstBoot)"
	done < <(first_boot_units)
	if [ "$MODE" = live ]; then
		systemctl daemon-reload
	fi
}

# The unit files under /usr/lib/systemd/system that carry ConditionFirstBoot=yes, by name.
first_boot_units() {
	local f
	for f in /usr/lib/systemd/system/*; do
		if [ -f "$f" ] && grep -qE '^ConditionFirstBoot=(yes|true|on|1)$' "$f"; then
			basename "$f"
		fi
	done
}

hostnamectl_or_file() {
	echo "$1" > /etc/hostname
	if grep -q '^127\.0\.1\.1' /etc/hosts; then
		sed -i "s/^127\.0\.1\.1.*/127.0.1.1\t$1/" /etc/hosts
	else
		printf '127.0.1.1\t%s\n' "$1" >> /etc/hosts
	fi
}

# ---- run ---------------------------------------------------------------------------------------
log "mode $MODE, source $SRC"
packages
cosign_binary
files
boot_config
fstab_data
users
services
log "done"
if [ "$MODE" = live ]; then
	log "reboot to run as the box (the overlay root and the data partition need it)"
fi
