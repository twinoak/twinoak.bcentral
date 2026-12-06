#!/bin/bash
# box/provision.sh — turns a Raspberry Pi OS Lite (bookworm, arm64) root into the box. One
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
# Pin Docker's packages here once the first image build has recorded the versions (box/build.md);
# empty = the repository's current version.
DOCKER_CE_VERSION=${DOCKER_CE_VERSION:-}
DOCKER_COMPOSE_PLUGIN_VERSION=${DOCKER_COMPOSE_PLUGIN_VERSION:-}

log() { echo "provision: $*"; }

# install_file <src> <dst> <mode> [owner:group]
install_file() {
	local src=$1 dst=$2 mode=$3 owner=${4:-root:root}
	install -D -m "$mode" -o "${owner%%:*}" -g "${owner##*:}" "$src" "$dst"
}

# ---- packages ----------------------------------------------------------------------------------
packages() {
	local arch list
	arch=$(dpkg --print-architecture)
	apt-get update -q

	# The packages of box/packages.txt (bookworm's own).
	mapfile -t list < <(sed -e 's/#.*//' -e '/^[[:space:]]*$/d' "$SRC/packages.txt")
	apt-get install -y -q --no-install-recommends "${list[@]}"

	# Docker Engine and the compose plugin from Docker's repository, key fingerprint checked.
	install -d -m 755 /etc/apt/keyrings
	if [ ! -s /etc/apt/keyrings/docker.asc ]; then
		curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc
	fi
	if ! gpg --show-keys --with-colons /etc/apt/keyrings/docker.asc | grep -q "^fpr:*${DOCKER_KEY_FINGERPRINT}:"; then
		echo "provision: Docker's apt key does not have the expected fingerprint" >&2
		exit 1
	fi
	echo "deb [arch=$arch signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/debian bookworm stable" \
		> /etc/apt/sources.list.d/docker.list
	apt-get update -q
	apt-get install -y -q --no-install-recommends \
		"docker-ce${DOCKER_CE_VERSION:+=$DOCKER_CE_VERSION}" \
		"docker-ce-cli${DOCKER_CE_VERSION:+=$DOCKER_CE_VERSION}" \
		containerd.io \
		"docker-compose-plugin${DOCKER_COMPOSE_PLUGIN_VERSION:+=$DOCKER_COMPOSE_PLUGIN_VERSION}"
	apt-get clean
}

# ---- files -------------------------------------------------------------------------------------
files() {
	local f
	install -d -m 755 "$LIB" "$LIB/agent" "$ETC" "$ETC/hostapd" "$ETC/caddy" "$ETC/compose" "$ETC/captive"

	for f in "$SRC"/bin/*; do
		install_file "$f" "$LIB/$(basename "$f")" 755
	done
	for f in "$SRC"/agent/*.py; do
		install_file "$f" "$LIB/agent/$(basename "$f")" 644
	done
	install_file "$SRC/agent/box-agent" "$LIB/agent/box-agent" 755
	# Admin commands on the PATH.
	for f in box-ssh box-overlay box-eeprom box-factory-reset; do
		ln -sfn "$LIB/$f" "/usr/local/sbin/$f"
	done

	install_file "$SRC/hostapd/hostapd-setup.conf" "$ETC/hostapd/hostapd-setup.conf" 600
	install_file "$SRC/hostapd/hostapd-operational.conf" "$ETC/hostapd/hostapd-operational.conf" 600
	install_file "$SRC/caddy/Caddyfile.setup" "$ETC/caddy/Caddyfile.setup" 644
	install_file "$SRC/caddy/Caddyfile.operational" "$ETC/caddy/Caddyfile.operational" 644
	install_file "$SRC/caddy/captive.caddy" "$ETC/caddy/captive.caddy" 644
	install_file "$SRC/compose/docker-compose.yml" "$ETC/compose/docker-compose.yml" 644
	install_file "$SRC/compose/docker-compose.radio.yml" "$ETC/compose/docker-compose.radio.yml" 644
	install_file "$SRC/captive/hosts" "$ETC/captive/hosts" 644

	install_file "$SRC/udev/70-bcentral-wifi.rules" /etc/udev/rules.d/70-bcentral-wifi.rules 644
	install_file "$SRC/udev/71-bcentral-meshcore.rules" /etc/udev/rules.d/71-bcentral-meshcore.rules 644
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

	for f in "$SRC"/systemd/*.service "$SRC"/systemd/*.timer; do
		install_file "$f" "/etc/systemd/system/$(basename "$f")" 644
	done
	install_file "$SRC/systemd/system.conf.d/bcentral.conf" /etc/systemd/system.conf.d/bcentral.conf 644
	install_file "$SRC/systemd/journald.conf.d/bcentral.conf" /etc/systemd/journald.conf.d/bcentral.conf 644
	install_file "$SRC/systemd/logind.conf.d/bcentral.conf" /etc/systemd/logind.conf.d/bcentral.conf 644
	install_file "$SRC/systemd/caddy.service.d/bcentral.conf" /etc/systemd/system/caddy.service.d/bcentral.conf 644
	install_file "$SRC/systemd/dnsmasq.service.d/bcentral.conf" /etc/systemd/system/dnsmasq.service.d/bcentral.conf 644
	install_file "$SRC/systemd/docker.service.d/bcentral.conf" /etc/systemd/system/docker.service.d/bcentral.conf 644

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
	while read -r word; do
		case "$word" in
		'' | '#'*) continue ;;
		esac
		if ! grep -qw -- "$word" "$BOOT/cmdline.txt"; then
			sed -i "1 s/\$/ $word/" "$BOOT/cmdline.txt"
		fi
	done < "$SRC/boot/cmdline-extra.txt"
}

# The data partition in fstab (pi-gen's BOOTDEV/ROOTDEV placeholders stay for its export step).
fstab_data() {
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

	for u in nftables box-data box-firstboot box-hub-image box-hub box-hostapd box-uplink box-docker-forward \
		box-led box-presence box-agent dnsmasq caddy docker containerd chrony NetworkManager ModemManager; do
		systemctl enable "$u.service" > /dev/null 2>&1 || systemctl enable "$u.service"
	done
	# The daily certificate renewal check (P4-11); the service itself is started by the timer and
	# by the agent, never enabled. box-cert-force.service (the portal's "renew now", P4-18) is
	# started by the agent on the hub's cert-renew.flag and never enabled either.
	systemctl enable box-cert.timer > /dev/null 2>&1 || systemctl enable box-cert.timer
	for u in ssh resize2fs_once regenerate_ssh_host_keys dphys-swapfile avahi-daemon bluetooth hciuart \
		apt-daily.timer apt-daily-upgrade.timer man-db.timer; do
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
	rm -f /etc/init.d/resize2fs_once
	update-rc.d resize2fs_once remove > /dev/null 2>&1 || true
	if [ "$MODE" = live ]; then
		systemctl daemon-reload
	fi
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
files
boot_config
fstab_data
users
services
log "done"
if [ "$MODE" = live ]; then
	log "reboot to run as the box (the overlay root and the data partition need it)"
fi
