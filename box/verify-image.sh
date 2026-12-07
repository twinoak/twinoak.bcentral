#!/bin/bash
# box/verify-image.sh <bcentral-box-<version>.img.xz | .img> — mount a built image read-only and
# check what a box flashed from it will boot into (P4-19; the Box workflow runs it after every
# build, a workstation can run it in a privileged Debian container):
#   - Debian trixie (/etc/os-release), the Raspberry Pi 6.18 kernel (the /lib/modules entries are
#     what `uname -r` will say: one for the Pi 5, one for the Pi 4 line) with the two wifi drivers
#     the box supports (rtw88_8821au for the AWUS036ACS, mt76x0u for the AWUS036ACHM) and their
#     firmware files;
#   - the three partitions (boot, root, `data`), the command line (the overlay root, the
#     regulatory domain, no first-boot root resize) and config.txt's include;
#   - the box's packages present with their versions, and what Pi OS Lite ships that the box must
#     not run absent (cloud-init, Raspberry Pi Connect; netplan present but with no YAML);
#   - the box's units enabled, trixie's first-boot root growth not, the hub archive baked in.
# Needs root (mount, losetup), xz, util-linux, e2fsprogs. Exits 1 on the first failure; the image
# is never written to.
set -euo pipefail

IMG=${1:-}
if [ -z "$IMG" ] || [ ! -f "$IMG" ]; then
	echo "usage: box/verify-image.sh <bcentral-box-<version>.img.xz | .img>" >&2
	exit 2
fi
if [ "$(id -u)" != 0 ]; then
	echo "verify-image: run as root (mount and losetup)" >&2
	exit 1
fi

EXPECTED_CODENAME=trixie
EXPECTED_KERNEL='6\.18\.'
# `uname -r` on a Pi 5 and on the Pi 4 line: Raspberry Pi's two arm64 kernel packages.
EXPECTED_FLAVOURS=(rpi-2712 rpi-v8)
PRESENT=(docker-ce docker-ce-cli containerd.io docker-compose-plugin hostapd dnsmasq nftables iptables caddy chrony network-manager modemmanager lego overlayroot firmware-realtek firmware-mediatek iw wireless-regdb raspi-config raspi-firmware rpi-eeprom python3 openssl nvme-cli)
ABSENT=(cloud-init rpi-cloud-init-mods rpi-connect-lite rpi-connect dphys-swapfile)
ENABLED=(box-data box-firstboot box-hub-image box-hub box-hostapd box-uplink box-docker-forward box-led box-presence box-agent nftables dnsmasq caddy docker chrony NetworkManager ModemManager)

failed=0
pass() { printf '  ok   %s\n' "$1"; }
fail() {
	printf '  FAIL %s\n' "$1"
	failed=1
}
grep_check() {
	# grep_check <label> <pattern> <file>
	if grep -qE -- "$2" "$3"; then pass "$1"; else fail "$1 (expected /$2/ in ${3#"$MNT"})"; fi
}
absent_check() {
	if grep -qE -- "$2" "$3"; then fail "$1 (/$2/ must not appear in ${3#"$MNT"})"; else pass "$1"; fi
}

TMP=$(mktemp -d)
MNT="$TMP/root"
LOOP=""
cleanup() {
	set +e
	mountpoint -q "$MNT/boot/firmware" && umount "$MNT/boot/firmware"
	mountpoint -q "$MNT" && umount "$MNT"
	[ -n "$LOOP" ] && losetup -d "$LOOP"
	rm -rf "$TMP"
}
trap cleanup EXIT

raw=$IMG
case "$IMG" in
*.xz)
	echo "verify-image: decompressing $IMG"
	raw="$TMP/image.img"
	xz --decompress --stdout "$IMG" > "$raw"
	;;
esac
echo "verify-image: $(basename "$IMG"), raw $(du -h "$raw" | cut -f1)"

echo "partitions"
sfdisk -l "$raw"
parts=$(sfdisk -l -o Device "$raw" | grep -cE "^${raw}[0-9]+$" || true)
if [ "$parts" = 3 ]; then pass "three partitions (boot, root, data)"; else fail "three partitions expected, $parts found"; fi
# Inside a container /dev is static: the loop device and its partitions get no nodes by themselves,
# so they are made from the kernel's numbers (pi-gen's ensure_next_loopdev / ensure_loopdev_partitions).
next=$(losetup -f)
[ -b "$next" ] || mknod "$next" b 7 "${next##*[!0-9]}"
LOOP=$(losetup --find --show --partscan --read-only "$raw")
udevadm settle -t 10 2> /dev/null || sleep 1
lsblk -r -n -o NAME,MAJ:MIN "$LOOP" | grep -v "^${LOOP#/dev/} " | while read -r name majmin; do
	[ -b "/dev/$name" ] || mknod "/dev/$name" b "${majmin%:*}" "${majmin#*:}"
done
for i in 1 2 3; do
	[ -b "${LOOP}p$i" ] || { fail "${LOOP}p$i missing (partscan)"; exit 1; }
done
label=$(e2label "${LOOP}p3" 2> /dev/null || true)
if [ "$label" = data ]; then pass "partition 3 is ext4, label data"; else fail "partition 3 label is '$label', expected data"; fi
mkdir -p "$MNT"
mount -o ro "${LOOP}p2" "$MNT"
mkdir -p "$MNT/boot/firmware" 2> /dev/null || true
mount -o ro "${LOOP}p1" "$MNT/boot/firmware"

echo "the release and the kernel"
# shellcheck disable=SC1091
codename=$(. "$MNT/etc/os-release" && echo "${VERSION_CODENAME:-}")
# shellcheck disable=SC1091
pretty=$(. "$MNT/etc/os-release" && echo "${PRETTY_NAME:-}")
echo "       /etc/os-release: $pretty"
if [ "$codename" = "$EXPECTED_CODENAME" ]; then pass "/etc/os-release says $EXPECTED_CODENAME"; else fail "/etc/os-release says '$codename', expected $EXPECTED_CODENAME"; fi
kernels=$(find "$MNT/lib/modules" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' | sort)
echo "       uname -r will be one of: $(echo "$kernels" | tr '\n' ' ')"
if [ -n "$kernels" ] && ! echo "$kernels" | grep -vqE "^${EXPECTED_KERNEL}"; then pass "every kernel is ${EXPECTED_KERNEL//\\/}x"; else fail "a kernel that is not ${EXPECTED_KERNEL//\\/}x: $(echo "$kernels" | tr '\n' ' ')"; fi
for flavour in "${EXPECTED_FLAVOURS[@]}"; do
	if echo "$kernels" | grep -qE -- "-${flavour}$"; then pass "a $flavour kernel is installed"; else fail "no $flavour kernel"; fi
done
for module in rtw88_8821au mt76x0u; do
	hits=$(find "$MNT/lib/modules" -name "${module}.ko*" | wc -l)
	if [ "$hits" -ge 1 ]; then pass "$module module in every kernel ($hits found)"; else fail "$module module missing"; fi
done
for fw in rtw88/rtw8821a_fw.bin mediatek/mt7610u.bin; do
	if compgen -G "$MNT/lib/firmware/${fw}*" > /dev/null; then pass "firmware $fw present"; else fail "firmware $fw missing"; fi
done

echo "boot partition"
CMDLINE="$MNT/boot/firmware/cmdline.txt"
echo "       cmdline.txt: $(head -1 "$CMDLINE")"
grep_check "cmdline: the overlay root" 'overlayroot=tmpfs:recurse=0' "$CMDLINE"
grep_check "cmdline: regulatory domain DK" 'cfg80211\.ieee80211_regdom=DK' "$CMDLINE"
grep_check "cmdline: the root by PARTUUID" 'root=PARTUUID=[0-9a-f]{8}-02' "$CMDLINE"
absent_check "cmdline: no first-boot root resize (trixie's resize word removed)" '(^| )resize( |$)' "$CMDLINE"
grep_check "config.txt includes bcentral.txt" '^include bcentral\.txt$' "$MNT/boot/firmware/config.txt"
grep_check "bcentral.txt: onboard wifi off" '^dtoverlay=disable-wifi$' "$MNT/boot/firmware/bcentral.txt"
grep_check "fstab: the data partition by label" '^LABEL=data  /data  ext4' "$MNT/etc/fstab"
grep_check "fstab: the root by PARTUUID" '^PARTUUID=[0-9a-f]{8}-02  /' "$MNT/etc/fstab"

echo "packages (/var/lib/dpkg/status)"
pkg_version() {
	awk -v p="$1" '
		$1 == "Package:" {pkg = $2; ver = ""; ok = 0}
		$1 == "Version:" {ver = $2}
		$1 == "Status:" && $0 ~ /install ok installed/ {ok = 1}
		/^$/ {if (pkg == p && ok) {print ver; exit}}
	' "$MNT/var/lib/dpkg/status"
}
for p in "${PRESENT[@]}"; do
	v=$(pkg_version "$p")
	if [ -n "$v" ]; then pass "$p $v"; else fail "$p is not installed"; fi
done
for p in "${ABSENT[@]}"; do
	v=$(pkg_version "$p")
	if [ -z "$v" ]; then pass "$p absent"; else fail "$p $v is installed and must not be"; fi
done
# netplan stays (Pi's network-manager depends on it) but must describe nothing: the agent's
# NetworkManager files are the box's only network configuration.
if compgen -G "$MNT/etc/netplan/*.yaml" > /dev/null; then fail "a netplan YAML is in the image: $(ls "$MNT"/etc/netplan/*.yaml)"; else pass "no netplan YAML (netplan $(pkg_version netplan.io) inert)"; fi
kernel_pkg=$(pkg_version linux-image-rpi-2712)
echo "       linux-image-rpi-2712 ${kernel_pkg:-?}, raspi-firmware $(pkg_version raspi-firmware), rpi-eeprom $(pkg_version rpi-eeprom), raspi-config $(pkg_version raspi-config)"

echo "the box's files and units"
for f in /etc/bcentral/image.env /var/lib/bcentral/hub-image.tar /etc/nftables.conf /etc/dnsmasq.conf /etc/bcentral/hostapd/hostapd-setup.conf /etc/rpi/swap.conf.d/bcentral.conf /etc/udev/rules.d/70-bcentral-wifi.rules /usr/lib/bcentral/agent/box-agent; do
	if [ -e "$MNT$f" ]; then pass "$f"; else fail "$f missing"; fi
done
grep_check "image.env: the version" '^BOX_IMAGE_VERSION=' "$MNT/etc/bcentral/image.env"
grep_check "swap.conf.d: no swap" '^Mechanism=none$' "$MNT/etc/rpi/swap.conf.d/bcentral.conf"
for u in "${ENABLED[@]}"; do
	if compgen -G "$MNT/etc/systemd/system/*.wants/$u.service" > /dev/null; then pass "$u.service enabled"; else fail "$u.service not enabled"; fi
done
if compgen -G "$MNT/etc/systemd/system/*.wants/rpi-resize.service" > /dev/null; then fail "rpi-resize.service enabled (the box must not grow its root)"; else pass "rpi-resize.service not enabled"; fi
if compgen -G "$MNT/etc/systemd/system/*.wants/box-cert.timer" > /dev/null; then pass "box-cert.timer enabled"; else fail "box-cert.timer not enabled"; fi
for u in hostapd sshswitch userconfig; do
	if [ -L "$MNT/etc/systemd/system/$u.service" ] && [ "$(readlink "$MNT/etc/systemd/system/$u.service")" = /dev/null ]; then pass "$u.service masked"; else fail "$u.service not masked"; fi
done
if [ -L "$MNT/var/log/journal" ]; then pass "/var/log/journal → $(readlink "$MNT/var/log/journal")"; else fail "/var/log/journal is not a link to /data"; fi
if [ ! -e "$MNT/home/pi" ] && ! grep -q '^pi:' "$MNT/etc/passwd"; then pass "no pi user"; else fail "a pi user exists"; fi
if grep -qE '^box:\*:' "$MNT/etc/shadow"; then pass "the box user has no password"; else fail "the box user has a password"; fi
if ! compgen -G "$MNT/etc/ssh/ssh_host_*_key" > /dev/null; then pass "no SSH host key shipped"; else fail "an SSH host key is in the image"; fi

if [ "$failed" -ne 0 ]; then
	echo "verify-image: FAILED"
	exit 1
fi
echo "verify-image: all passed"
