#!/bin/bash
# box/verify-image.sh <bcentral-box-<version>.img.xz | .img> [sha256:<hub digest>] — mount a built
# image read-only and check what a box flashed from it will boot into (P4-19; the Box workflow runs
# it after every build, a workstation can run it in a privileged Debian container); with a digest,
# also that the hub image baked in was copied from it (P5-09):
#   - Debian trixie (/etc/os-release), the Raspberry Pi 6.18 kernel (the /lib/modules entries are
#     what `uname -r` will say: one for the Pi 5, one for the Pi 4 line) with the two wifi drivers
#     the box supports (rtw88_8821au for the AWUS036ACS, mt76x0u for the AWUS036ACHM) and their
#     firmware files;
#   - the six partitions of the A/B layout (P5-11: GPT; autoboot, boot-a, boot-b, root-a, root-b,
#     `data`, by partition label), autoboot.txt naming slot a, the command line (the slot's root
#     by label, the overlay root, the regulatory domain, no first-boot root resize) and
#     config.txt's include; the pinned cosign and the update units;
#   - the panel (P5-13): SPI and the panel LED's overlay in bcentral.txt, the overlay's file, the
#     display service with its Debian packages, gpioget for the power-loss pin;
#   - the box's packages present with their versions, and what Pi OS Lite ships that the box must
#     not run absent (cloud-init, Raspberry Pi Connect; netplan present but with no YAML);
#   - the box's units enabled, trixie's first-boot root growth not, the hub archive baked in;
#   - no test code (P5-18): no test_*.py under /usr/lib/bcentral, none of the tests' directories;
#     no __pycache__ there either, no package lists and no apt binary caches in the root (P5-37);
#   - the pins of box/provision.sh (P5-05): Docker's two packages and the kernel at exactly the
#     pinned versions, a compose that reads `env_file: required: false`; and held (P5-33), with the
#     versioned kernels and the compose plugin, so no later apt-get moves them;
#   - the hub archive gzip-compressed and the image image.env names (P5-33); the root's size and
#     its 15 largest directories printed;
#   - under the overlay every boot is a first boot to systemd (P5-05): every unit that carries
#     ConditionFirstBoot is found and must be masked, and a preset pass — what PID 1 runs on a
#     first boot — over a copy of the image's unit directories must not enable a single unit;
#   - nothing that could turn swap on (`swapon --show` on the box itself is the agent's
#     `system.swapBytes`).
# Needs root (mount, losetup), xz, util-linux, e2fsprogs, dpkg and systemctl (the preset pass runs
# on a copy, with --root). Exits 1 when a check failed; the image is never written to.
set -euo pipefail

BOX="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

IMG=${1:-}
HUB_DIGEST=${2:-}
if [ -z "$IMG" ] || [ ! -f "$IMG" ]; then
	echo "usage: box/verify-image.sh <bcentral-box-<version>.img.xz | .img> [sha256:<hub digest>]" >&2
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
PRESENT=(docker-ce docker-ce-cli containerd.io docker-compose-plugin hostapd dnsmasq nftables iptables caddy chrony network-manager modemmanager lego overlayroot firmware-realtek firmware-mediatek iw wireless-regdb raspi-config raspi-firmware rpi-eeprom python3 openssl nvme-cli age gpiod python3-spidev python3-libgpiod python3-pil python3-qrcode fonts-dejavu-core)
ABSENT=(cloud-init rpi-cloud-init-mods rpi-connect-lite rpi-connect dphys-swapfile raspberrypi-net-mods rpi-usb-gadget)
# The pins, read from the script that applies them (one place to move a pin).
pin() {
	sed -n "s/^$1=\${$1-\(.*\)}$/\1/p" "$BOX/provision.sh"
}
PIN_DOCKER_CE=$(pin DOCKER_CE_VERSION)
PIN_COMPOSE=$(pin DOCKER_COMPOSE_PLUGIN_VERSION)
PIN_KERNEL=$(pin KERNEL_PACKAGE_VERSION)
PIN_COSIGN_ARM64=$(sed -n 's/^COSIGN_SHA256_ARM64=//p' "$BOX/provision.sh")
COMPOSE_MIN=$(sed -n 's/^COMPOSE_MIN_VERSION=//p' "$BOX/provision.sh")
if [ -z "$PIN_DOCKER_CE" ] || [ -z "$PIN_COMPOSE" ] || [ -z "$PIN_KERNEL" ] || [ -z "$COMPOSE_MIN" ] || [ -z "$PIN_COSIGN_ARM64" ]; then
	echo "verify-image: could not read the pins from $BOX/provision.sh" >&2
	exit 1
fi
ENABLED=(box-data box-firstboot box-hub-image box-hub box-ap-radio box-hostapd box-uplink box-docker-forward box-led box-presence box-agent box-display box-update-commit nftables dnsmasq caddy docker chrony NetworkManager ModemManager)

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
	mountpoint -q "$TMP/autoboot" && umount "$TMP/autoboot"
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
if [ "$parts" = 6 ]; then pass "six partitions (autoboot, two boot, two root, data)"; else fail "six partitions expected, $parts found"; fi
if sfdisk -l "$raw" | grep -qx 'Disklabel type: gpt'; then pass "the partition table is GPT"; else fail "the partition table is not GPT"; fi
# The partition labels are what the box mounts and what box-slot writes by: number, name, size.
names=$(sfdisk --dump "$raw" | sed -n 's/^.*[^0-9]\([0-9]\+\) : .*size= *\([0-9]\+\),.*name="\([^"]*\)".*$/\1 \3 \2/p')
printf '%s\n' "$names" | while read -r line; do echo "       $line"; done
want=(autoboot boot-a boot-b root-a root-b data)
for i in 1 2 3 4 5 6; do
	name=$(echo "$names" | awk -v n="$i" '$1 == n {print $2}')
	if [ "$name" = "${want[$((i - 1))]}" ]; then pass "partition $i is ${want[$((i - 1))]}"; else fail "partition $i is '$name', expected ${want[$((i - 1))]}"; fi
done
size_of() { echo "$names" | awk -v n="$1" '$1 == n {print $3}'; }
if [ "$(size_of 2)" = "$(size_of 3)" ] && [ "$(size_of 4)" = "$(size_of 5)" ]; then pass "the two slots are the same size (boot $(($(size_of 2) / 2048)) MiB, root $(($(size_of 4) / 2048)) MiB)"; else fail "the two slots differ in size"; fi
# Inside a container /dev is static: the loop device and its partitions get no nodes by themselves,
# so they are made from the kernel's numbers (pi-gen's ensure_next_loopdev / ensure_loopdev_partitions).
next=$(losetup -f)
[ -b "$next" ] || mknod "$next" b 7 "${next##*[!0-9]}"
LOOP=$(losetup --find --show --partscan --read-only "$raw")
udevadm settle -t 10 2> /dev/null || sleep 1
lsblk -r -n -o NAME,MAJ:MIN "$LOOP" | grep -v "^${LOOP#/dev/} " | while read -r name majmin; do
	[ -b "/dev/$name" ] || mknod "/dev/$name" b "${majmin%:*}" "${majmin#*:}"
done
for i in 1 2 3 4 5 6; do
	[ -b "${LOOP}p$i" ] || { fail "${LOOP}p$i missing (partscan)"; exit 1; }
done
label=$(e2label "${LOOP}p6" 2> /dev/null || true)
if [ "$label" = data ]; then pass "partition 6 is ext4, label data"; else fail "partition 6 label is '$label', expected data"; fi
# The root filesystem is smaller than its slot (it is pi-gen's, byte for byte): twice must fit.
root_fs_blocks=$(dumpe2fs -h "${LOOP}p4" 2> /dev/null | sed -n 's/^Block count: *//p')
root_fs_block=$(dumpe2fs -h "${LOOP}p4" 2> /dev/null | sed -n 's/^Block size: *//p')
root_fs_mib=$((root_fs_blocks * root_fs_block / 1048576))
if [ $((root_fs_mib * 2)) -le $(($(size_of 4) / 2048)) ]; then pass "the root slot is at least twice the root filesystem ($root_fs_mib MiB)"; else fail "the root filesystem ($root_fs_mib MiB) is more than half its slot"; fi
if [ "$(blkid -o value -s TYPE "${LOOP}p3" 2> /dev/null)" = "" ] && [ "$(blkid -o value -s TYPE "${LOOP}p5" 2> /dev/null)" = "" ]; then pass "slot b is empty (boot-b, root-b)"; else fail "slot b holds a filesystem in a fresh image"; fi
mkdir -p "$MNT" "$TMP/autoboot"
mount -o ro "${LOOP}p4" "$MNT"
mkdir -p "$MNT/boot/firmware" 2> /dev/null || true
mount -o ro "${LOOP}p2" "$MNT/boot/firmware"
mount -o ro "${LOOP}p1" "$TMP/autoboot"

# What the root holds (P5-33): pi-gen sizes the root filesystem from the apparent size of the
# stage's root plus 20 % and 200 MiB, so the half rule above is a rule on these numbers. Printed for
# the log, so the next image that grows says where.
echo "the root filesystem: $root_fs_mib MiB, $(df -m --output=used "$MNT" | tail -1 | tr -d ' ') MiB used; the 15 largest directories (apparent size, MiB, three levels deep)"
du -x --apparent-size -m --max-depth=3 "$MNT" 2> /dev/null | sort -rn | head -15 | sed "s|$MNT||; s|\t\$|\t/|" | sed 's/^/       /' || true

echo "the bootloader's partition"
if [ -f "$TMP/autoboot/autoboot.txt" ]; then
	sed 's/^/       /' "$TMP/autoboot/autoboot.txt"
	if [ "$(cat "$TMP/autoboot/autoboot.txt")" = "$(bash "$BOX/bin/box-slot" autoboot a)" ]; then pass "autoboot.txt is box-slot's file for slot a (tryboot_a_b=1, boot 2, trial 3)"; else fail "autoboot.txt is not what box-slot writes for slot a"; fi
	if [ "$(BOX_SLOT_AUTOBOOT_DIR="$TMP/autoboot" bash "$BOX/bin/box-slot" default)" = a ]; then pass "box-slot reads the default slot off it: a"; else fail "box-slot does not read slot a off autoboot.txt"; fi
else
	fail "no autoboot.txt on partition 1"
fi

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
grep_check "cmdline: the root by the slot's partition label" '(^| )root=PARTLABEL=root-a( |$)' "$CMDLINE"
absent_check "cmdline: no placeholder and no PARTUUID left" 'ROOTDEV|root=PARTUUID' "$CMDLINE"
if [ "$(BOX_SLOT_CMDLINE="$CMDLINE" bash "$BOX/bin/box-slot" current)" = a ]; then pass "box-slot reads the running slot off it: a"; else fail "box-slot does not read slot a off cmdline.txt"; fi
absent_check "cmdline: no first-boot root resize (trixie's resize word removed)" '(^| )resize( |$)' "$CMDLINE"
grep_check "config.txt includes bcentral.txt" '^include bcentral\.txt$' "$MNT/boot/firmware/config.txt"
# The built-in wifi is on since P5-32 (the staff AP when no adapter is in the AP port); Bluetooth
# stays off. The radio's name, its place outside the uplinks and outside NetworkManager are checked
# on the installed files below.
grep_check "bcentral.txt: Bluetooth off" '^dtoverlay=disable-bt$' "$MNT/boot/firmware/bcentral.txt"
absent_check "bcentral.txt: the built-in wifi is not switched off (P5-32)" '^dtoverlay=disable-wifi' "$MNT/boot/firmware/bcentral.txt"
# The panel (P5-13): SPI for the display, the panel LED's overlay with its file on the partition.
grep_check "bcentral.txt: SPI on (the e-paper display)" '^dtparam=spi=on$' "$MNT/boot/firmware/bcentral.txt"
grep_check "bcentral.txt: the panel LED on GPIO13" '^dtoverlay=gpio-led,gpio=13,label=bcentral-panel$' "$MNT/boot/firmware/bcentral.txt"
if [ -f "$MNT/boot/firmware/overlays/gpio-led.dtbo" ]; then pass "overlays/gpio-led.dtbo is on the boot partition"; else fail "overlays/gpio-led.dtbo missing from the boot partition"; fi
grep_check "fstab: the data partition by label" '^LABEL=data  /data  ext4' "$MNT/etc/fstab"
grep_check "fstab: the root by the slot's partition label" '^PARTLABEL=root-a[[:space:]]+/[[:space:]]' "$MNT/etc/fstab"
grep_check "fstab: the boot partition by the slot's partition label" '^PARTLABEL=boot-a[[:space:]]+/boot/firmware[[:space:]]' "$MNT/etc/fstab"
grep_check "fstab: the bootloader's partition, read-only" '^PARTLABEL=autoboot[[:space:]]+/boot/autoboot[[:space:]]+vfat[[:space:]]+ro,' "$MNT/etc/fstab"
absent_check "fstab: no placeholder and no PARTUUID left" 'BOOTDEV|ROOTDEV|^PARTUUID=' "$MNT/etc/fstab"
if [ -d "$MNT/boot/autoboot" ]; then pass "/boot/autoboot exists"; else fail "/boot/autoboot missing"; fi

echo "packages (/var/lib/dpkg/status)"
pkg_version() {
	awk -v p="$1" '
		$1 == "Package:" {pkg = $2; ver = ""; ok = 0}
		$1 == "Version:" {ver = $2}
		$1 == "Status:" && $0 ~ /^Status: (install|hold) ok installed$/ {ok = 1}
		/^$/ {if (pkg == p && ok) {print ver; exit}}
	' "$MNT/var/lib/dpkg/status"
}
# pkg_want <package>: dpkg's selection (the first word of Status:) — `hold` for a held package.
pkg_want() {
	awk -v p="$1" '
		$1 == "Package:" {pkg = $2; want = ""}
		$1 == "Status:" {want = $2}
		/^$/ {if (pkg == p) {print want; exit}}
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

echo "pins (box/provision.sh)"
pin_check() {
	# pin_check <package> <pinned version>
	local v
	v=$(pkg_version "$1")
	if [ "$v" = "$2" ]; then pass "$1 is the pinned $2"; else fail "$1 is '${v:-not installed}', pinned to $2"; fi
}
pin_check docker-ce "$PIN_DOCKER_CE"
pin_check docker-ce-cli "$PIN_DOCKER_CE"
pin_check docker-compose-plugin "$PIN_COMPOSE"
pin_check linux-image-rpi-2712 "$PIN_KERNEL"
pin_check linux-image-rpi-v8 "$PIN_KERNEL"
# Held (P5-33): pi-gen's export step runs a dist-upgrade after the box's stage, and a later apt-get on
# the box is box-apt's; a hold is what keeps both off the pins. The versioned kernels the two kernel
# packages depend on are held as well.
held_list=(docker-ce docker-ce-cli docker-compose-plugin)
while read -r p; do
	held_list+=("$p")
done < <(awk '$1 == "Package:" && $2 ~ /^linux-image-/ {print $2}' "$MNT/var/lib/dpkg/status" | sort -u)
for p in "${held_list[@]}"; do
	[ -n "$(pkg_version "$p")" ] || continue
	if [ "$(pkg_want "$p")" = hold ]; then pass "$p held"; else fail "$p is not held (apt-mark hold in box/provision.sh)"; fi
done
compose_v=$(pkg_version docker-compose-plugin)
if dpkg --compare-versions "${compose_v:-0}" ge "$COMPOSE_MIN"; then pass "docker-compose-plugin ${compose_v} >= $COMPOSE_MIN (env_file: required: false)"; else fail "docker-compose-plugin '${compose_v}' is older than $COMPOSE_MIN"; fi

echo "the box's files and units"
for f in /etc/bcentral/image.env /var/lib/bcentral/hub-image.tar.gz /etc/nftables.conf /etc/dnsmasq.conf /etc/bcentral/hostapd/hostapd-setup.conf /etc/rpi/swap.conf.d/bcentral.conf /etc/udev/rules.d/70-bcentral-wifi.rules /usr/lib/bcentral/agent/box-agent \
	/etc/bcentral/hostapd/hostapd-setup-builtin.conf /etc/udev/rules.d/72-bcentral-wifi-builtin.rules /usr/lib/bcentral/box-ap-radio /etc/systemd/system/box-ap-radio.service \
	/usr/lib/bcentral/agent/box-update /usr/lib/bcentral/agent/box_update.py /usr/lib/bcentral/box-slot /usr/lib/bcentral/box-update-commit /usr/lib/bcentral/cosign \
	/etc/systemd/system/box-update.service /etc/systemd/system/box-update-check.service \
	/usr/lib/bcentral/agent/box-backup /usr/lib/bcentral/agent/box_backup.py /etc/systemd/system/box-backup.service /etc/systemd/system/box-backup.timer /usr/bin/age /usr/bin/age-keygen \
	/usr/lib/bcentral/agent/box-display /usr/lib/bcentral/agent/box_display.py /usr/lib/bcentral/agent/box_display_screens.py /usr/lib/bcentral/agent/box_epd.py \
	/usr/lib/bcentral/agent/box_epd_waveshare_4in26.py /usr/lib/bcentral/agent/box_epd_waveshare_5in.py /usr/lib/bcentral/agent/box_epd_waveshare_2in9_v2.py /etc/systemd/system/box-display.service \
	/usr/bin/gpioget /usr/bin/gpiodetect /usr/share/fonts/truetype/dejavu/DejaVuSans.ttf /usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf \
	/etc/systemd/system/systemd-remount-fs.service.d/bcentral.conf; do
	if [ -e "$MNT$f" ]; then pass "$f"; else fail "$f missing"; fi
done
# What pi-gen's export step leaves (P5-37): postrun.sh takes its package lists and apt's binary
# caches out of the root; box/build.sh copies only the files git tracks (no __pycache__).
leftover_lists=$(find "$MNT/var/lib/apt/lists" -type f ! -name lock 2> /dev/null | wc -l)
if [ "$leftover_lists" = 0 ]; then pass "no package lists in the root (box-apt update fetches them)"; else fail "$leftover_lists package lists in the root (postrun.sh takes them out)"; fi
leftover_caches=$(find "$MNT/var/cache/apt" -maxdepth 1 -name '*.bin' 2> /dev/null | sed "s|^$MNT||" | tr '\n' ' ')
if [ -z "$leftover_caches" ]; then pass "no apt binary caches in the root"; else fail "apt's binary caches in the root: $leftover_caches"; fi
pycache_found=$(find "$MNT/usr/lib/bcentral" -name '__pycache__' -o -name '*.pyc' | sed "s|^$MNT||" | head -5 | tr '\n' ' ')
if [ -z "$pycache_found" ]; then pass "no __pycache__ or .pyc under /usr/lib/bcentral"; else fail "compiled Python in the image (build.sh copies git's files only): $pycache_found"; fi
# The built-in radio (P5-32): named by its platform path, never an uplink, never NetworkManager's.
grep_check "udev: the built-in radio is wlan-builtin by its platform path" 'ENV\{ID_PATH\}=="platform-[0-9a-f]+\.mmc", NAME="wlan-builtin"' "$MNT/etc/udev/rules.d/72-bcentral-wifi-builtin.rules"
if grep -E '^define uplinks' "$MNT/etc/nftables.conf" | grep -q wlan-builtin; then fail "nftables: the built-in radio is in the uplink list"; else pass "nftables: the built-in radio is not in the uplink list"; fi
grep_check "NetworkManager: the built-in radio is unmanaged" '^unmanaged-devices=.*interface-name:wlan-builtin(;|$)' "$MNT/etc/NetworkManager/conf.d/bcentral.conf"
if grep -rqs wlan-builtin "$MNT/etc/NetworkManager/system-connections"; then fail "NetworkManager: a profile names the built-in radio"; else pass "NetworkManager: no profile names the built-in radio"; fi
# No test code in the image (P5-18): provision.sh installs the agent's modules from a list, and
# nothing that tests them — no test_*.py, no fixture, no golden file — lies beside them.
tests_found=$(find "$MNT/usr/lib/bcentral" -name 'test_*.py' | sed "s|^$MNT||" | tr '\n' ' ')
if [ -z "$tests_found" ]; then pass "no test_*.py under /usr/lib/bcentral"; else fail "test code in the image: $tests_found"; fi
for d in fixtures golden display-golden; do
	if [ -e "$MNT/usr/lib/bcentral/agent/$d" ]; then fail "/usr/lib/bcentral/agent/$d is in the image (the tests' files)"; else pass "no /usr/lib/bcentral/agent/$d"; fi
done
agent_modules=$(find "$MNT/usr/lib/bcentral/agent" -maxdepth 1 -name '*.py' -printf '%f\n' | sort | tr '\n' ' ')
echo "       the agent's modules: $agent_modules"
grep_check "image.env: the version" '^BOX_IMAGE_VERSION=' "$MNT/etc/bcentral/image.env"
grep_check "image.env: the hub's store schema version" '^BCENTRAL_HUB_SCHEMA_VERSION=[1-9][0-9]*$' "$MNT/etc/bcentral/image.env"
# The verifier of every update: the file in the image is the pinned release binary.
if echo "$PIN_COSIGN_ARM64  $MNT/usr/lib/bcentral/cosign" | sha256sum --check --status 2> /dev/null; then pass "cosign is the pinned binary (SHA-256 $PIN_COSIGN_ARM64)"; else fail "/usr/lib/bcentral/cosign does not have the SHA-256 pinned in box/provision.sh"; fi
for u in box-update box-update-check; do
	if compgen -G "$MNT/etc/systemd/system/*.wants/$u.service" > /dev/null; then fail "$u.service is enabled (the agent starts it)"; else pass "$u.service not enabled (the agent starts it)"; fi
done
grep -E '^(BOX_IMAGE_VERSION|BOX_GIT_SHA|BCENTRAL_HUB_IMAGE.*)=' "$MNT/etc/bcentral/image.env" | sed 's/^/       /'
# The hub image is carried gzip-compressed (P5-33; `docker load` reads gzip itself), and the archive
# is the image image.env names: its manifest's config is BCENTRAL_HUB_IMAGE_ID.
HUB_ARCHIVE="$MNT/var/lib/bcentral/hub-image.tar.gz"
if [ -f "$HUB_ARCHIVE" ]; then
	echo "       hub-image.tar.gz: $(stat -c %s "$HUB_ARCHIVE") bytes"
	if gzip -t "$HUB_ARCHIVE" 2> /dev/null; then pass "the hub archive is gzip and whole"; else fail "the hub archive is not a whole gzip file"; fi
	hub_config=$(tar -xzOf "$HUB_ARCHIVE" manifest.json 2> /dev/null | sed -n 's/.*"Config":"\([^"]*\)".*/\1/p' | head -1)
	hub_config=${hub_config##*/}
	hub_config=${hub_config%.json}
	hub_id=$(sed -n 's/^BCENTRAL_HUB_IMAGE_ID=//p' "$MNT/etc/bcentral/image.env")
	if [ -n "$hub_config" ] && [ "sha256:${hub_config#sha256:}" = "$hub_id" ]; then pass "the archive's config is image.env's BCENTRAL_HUB_IMAGE_ID"; else fail "the archive's config '${hub_config}' is not image.env's '$hub_id'"; fi
fi
if [ -e "$MNT/var/lib/bcentral/hub-image.tar" ]; then fail "an uncompressed hub-image.tar is in the image as well"; else pass "no uncompressed hub-image.tar"; fi
# What the root does not carry (P5-33; provision.sh's slim): documentation but the copyright files,
# manual pages, translations; and the dpkg file that keeps later installs from bringing them back.
if [ -f "$MNT/etc/dpkg/dpkg.cfg.d/bcentral-slim" ]; then pass "/etc/dpkg/dpkg.cfg.d/bcentral-slim"; else fail "/etc/dpkg/dpkg.cfg.d/bcentral-slim missing"; fi
docs=$(find "$MNT/usr/share/doc" -mindepth 2 -type f ! -name copyright | wc -l)
copyrights=$(find "$MNT/usr/share/doc" -mindepth 2 -name copyright | wc -l)
if [ "$docs" = 0 ] && [ "$copyrights" -gt 0 ]; then pass "/usr/share/doc: $copyrights copyright files and nothing else"; else fail "/usr/share/doc: $docs files that are not a copyright file, $copyrights copyright files"; fi
man=$(find "$MNT/usr/share/man" "$MNT/usr/share/info" -mindepth 1 -type f 2> /dev/null | wc -l)
if [ "$man" = 0 ]; then pass "no manual or info pages"; else fail "$man manual or info pages"; fi
locales=$(find "$MNT/usr/share/locale" -mindepth 1 -maxdepth 1 ! -name locale.alias | wc -l)
if [ "$locales" = 0 ]; then pass "no translations under /usr/share/locale"; else fail "$locales entries under /usr/share/locale besides locale.alias"; fi
if [ -n "$HUB_DIGEST" ]; then
	grep_check "image.env: the hub image is $HUB_DIGEST" "^BCENTRAL_HUB_IMAGE_DIGEST=$HUB_DIGEST\$" "$MNT/etc/bcentral/image.env"
fi
grep_check "swap.conf.d: no swap" '^Mechanism=none$' "$MNT/etc/rpi/swap.conf.d/bcentral.conf"
for u in "${ENABLED[@]}"; do
	if compgen -G "$MNT/etc/systemd/system/*.wants/$u.service" > /dev/null; then pass "$u.service enabled"; else fail "$u.service not enabled"; fi
done
if compgen -G "$MNT/etc/systemd/system/*.wants/rpi-resize.service" > /dev/null; then fail "rpi-resize.service enabled (the box must not grow its root)"; else pass "rpi-resize.service not enabled"; fi
if compgen -G "$MNT/etc/systemd/system/*.wants/box-cert.timer" > /dev/null; then pass "box-cert.timer enabled"; else fail "box-cert.timer not enabled"; fi
if compgen -G "$MNT/etc/systemd/system/*.wants/box-backup.timer" > /dev/null; then pass "box-backup.timer enabled"; else fail "box-backup.timer not enabled"; fi
if compgen -G "$MNT/etc/systemd/system/*.wants/box-backup.service" > /dev/null; then fail "box-backup.service is enabled (the timer and the agent start it)"; else pass "box-backup.service not enabled (the timer and the agent start it)"; fi
for u in hostapd sshswitch userconfig; do
	if [ -L "$MNT/etc/systemd/system/$u.service" ] && [ "$(readlink "$MNT/etc/systemd/system/$u.service")" = /dev/null ]; then pass "$u.service masked"; else fail "$u.service not masked"; fi
done
for f in /usr/lib/bcentral/box-apt /usr/local/sbin/box-apt; do
	if [ -e "$MNT$f" ] || [ -L "$MNT$f" ]; then pass "$f"; else fail "$f missing"; fi
done
# The two patterns quote the literal $ of an nft define.
# shellcheck disable=SC2016
grep_check "nftables: no plain HTTP out except through the chain box-apt fills" 'oifname \$uplinks jump apt' "$MNT/etc/nftables.conf"
# shellcheck disable=SC2016
absent_check "nftables: port 80 is not open on the uplinks" 'oifname \$uplinks tcp dport \{[^}]*\b80\b' "$MNT/etc/nftables.conf"

echo "every boot is a first boot (machine-id '$(tr -d '\n' < "$MNT/etc/machine-id" 2> /dev/null)', overlay root)"
masked() {
	[ -L "$MNT/etc/systemd/system/$1" ] && [ "$(readlink "$MNT/etc/systemd/system/$1")" = /dev/null ]
}
first_boot_units=()
for f in "$MNT"/usr/lib/systemd/system/*; do
	if [ -f "$f" ] && grep -qE '^ConditionFirstBoot=(yes|true|on|1)$' "$f"; then
		first_boot_units+=("$(basename "$f")")
	fi
done
echo "       units with ConditionFirstBoot: ${first_boot_units[*]:-none}"
for u in "${first_boot_units[@]}"; do
	if masked "$u"; then pass "$u masked"; else fail "$u carries ConditionFirstBoot and is not masked (it would run at every boot)"; fi
done
case " ${first_boot_units[*]} " in
*" systemd-firstboot.service "*) pass "the scan found systemd-firstboot.service (it sees the base's units)" ;;
*) fail "the scan did not find systemd-firstboot.service; is /usr/lib/systemd/system where the units are?" ;;
esac
grep_check "preset: the box's file disables everything" '^disable \*$' "$MNT/etc/systemd/system-preset/00-bcentral.preset"
# What PID 1 does on a first boot, on a copy: `preset-all` in enable-only mode. It may add nothing.
SIM="$TMP/preset"
mkdir -p "$SIM/etc/systemd" "$SIM/usr/lib/systemd"
cp -a "$MNT/etc/systemd/system" "$SIM/etc/systemd/"
cp -a "$MNT/etc/systemd/system-preset" "$SIM/etc/systemd/" 2> /dev/null || true
cp -a "$MNT/usr/lib/systemd/system" "$MNT/usr/lib/systemd/system-preset" "$SIM/usr/lib/systemd/"
ln -s usr/lib "$SIM/lib"
(cd "$SIM" && find etc/systemd/system -type l | sort) > "$TMP/links-before.txt"
if systemctl --root="$SIM" preset-all --preset-mode=enable-only > "$TMP/preset.log" 2>&1; then
	(cd "$SIM" && find etc/systemd/system -type l | sort) > "$TMP/links-after.txt"
	added=$(comm -13 "$TMP/links-before.txt" "$TMP/links-after.txt")
	if [ -z "$added" ]; then
		pass "a first-boot preset pass enables nothing ($(wc -l < "$TMP/links-before.txt") links before and after)"
	else
		fail "a first-boot preset pass would enable: $(echo "$added" | sed 's|.*/||' | tr '\n' ' ')"
	fi
else
	fail "systemctl --root preset-all did not run: $(tail -1 "$TMP/preset.log")"
fi

echo "swap"
absent_check "fstab: no swap line" '^[^#]*[[:space:]]swap[[:space:]]' "$MNT/etc/fstab"
if compgen -G "$MNT/etc/systemd/system/*.swap" > /dev/null || compgen -G "$MNT/etc/systemd/system/*.wants/*.swap" > /dev/null; then fail "a swap unit is in /etc/systemd/system"; else pass "no swap unit in /etc/systemd/system"; fi
if [ -e "$MNT/usr/lib/systemd/system-generators/zram-generator" ]; then
	# rpi-swap depends on systemd-zram-generator; its own drop-in keeps zram0 off unless rpi-swap
	# asks for it, and Mechanism=none (above) never does.
	grep_check "zram: rpi-swap's drop-in keeps zram0 off (host-memory-limit=0)" '^host-memory-limit=0$' "$MNT/usr/lib/systemd/zram-generator.conf.d/20-rpi-swap-zram0-ctrl.conf"
	if [ -e "$MNT/etc/systemd/zram-generator.conf" ] || compgen -G "$MNT/etc/systemd/zram-generator.conf.d/*" > /dev/null; then fail "a zram-generator configuration under /etc (it would override the drop-in)"; else pass "zram: no configuration under /etc"; fi
else
	pass "zram: no zram-generator in the image"
fi

if [ -L "$MNT/var/log/journal" ]; then pass "/var/log/journal → $(readlink "$MNT/var/log/journal")"; else fail "/var/log/journal is not a link to /data"; fi
if [ ! -e "$MNT/home/pi" ] && ! grep -q '^pi:' "$MNT/etc/passwd"; then pass "no pi user"; else fail "a pi user exists"; fi
if grep -qE '^box:\*:' "$MNT/etc/shadow"; then pass "the box user has no password"; else fail "the box user has a password"; fi
if ! compgen -G "$MNT/etc/ssh/ssh_host_*_key" > /dev/null; then pass "no SSH host key shipped"; else fail "an SSH host key is in the image"; fi

if [ "$failed" -ne 0 ]; then
	echo "verify-image: FAILED"
	exit 1
fi
echo "verify-image: all passed"
