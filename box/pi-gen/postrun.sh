#!/bin/bash -e
# pi-gen's postrun hook (box/build.sh copies it to the pi-gen root): export-image has written a raw
# .img into deploy/ with two partitions, the boot FAT and the root ext4. This script lays them out
# as the box's disk (P5-11; box/build.md, "The layout") and makes the update bundle from the same
# two filesystems:
#
#   GPT   1 autoboot  FAT   autoboot.txt (the bootloader's A/B switch; box/bin/box-slot)
#         2 boot-a    FAT   pi-gen's boot partition, byte for byte
#         3 boot-b          empty until the first update
#         4 root-a    ext4  pi-gen's root filesystem, without the package lists and apt's caches
#                           its export step leaves (P5-37); byte for byte when there are none
#         5 root-b          empty until the first update
#         6 data      ext4  label `data`, 1 GiB here, grown to the disk by box-firstboot
#
#   bcentral-box-<version>.img.xz         the disk, to flash
#   bcentral-box-<version>.update.tar     manifest.json + boot.img.xz + root.img.xz: what a box
#                                         writes to its other slot (box/agent/box_update.py)
#   bcentral-box-<version>.update.json    the manifest again, so a box can read it before it
#                                         downloads the bundle
#
# The slot sizes are the disk's for life: a box keeps the partitions it was flashed with, and an
# update whose image is larger than the slot is refused by the installer. The root slot is more
# than twice the root of the image that introduced it (2.7 GiB).
#
# Runs inside pi-gen's build container, and in box/check.sh on a made-up image: no loop device is
# needed (dd, sfdisk and mke2fs work on the file; mtools writes into the FAT).
set -euo pipefail

DEPLOY_DIR=${DEPLOY_DIR:-deploy}
BOX_VERSION=${BOX_VERSION:?BOX_VERSION must be exported by the config}
AUTOBOOT_MIB=${BOX_AUTOBOOT_MIB:-64}
BOOT_SLOT_MIB=${BOX_BOOT_SLOT_MIB:-512}
ROOT_SLOT_MIB=${BOX_ROOT_SLOT_MIB:-6144}
DATA_MIB=${BOX_DATA_MIB:-1024}
HUB_DIGEST=${BOX_HUB_DIGEST:-unknown}
SCHEMA_VERSION=${BOX_SCHEMA_VERSION:-}
MIN_FROM_VERSION=${BOX_MIN_FROM_VERSION:-}
XZ_LEVEL=${BOX_XZ_LEVEL:-6}
# box-slot writes autoboot.txt on a box; the image's first one comes from the same lines.
BOX_SLOT=${BOX_SLOT:-stage-bcentral/files/box/bin/box-slot}
# A version a box can compare (box_update.py, TAG_PATTERN without the v): only such a build gets
# an update bundle.
VERSION_PATTERN='^(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})(-[0-9A-Za-z]+(\.[0-9A-Za-z]+){0,7})?$'
# GPT partition types: FAT partitions the bootloader reads, Linux filesystems.
TYPE_FAT=EBD0A0A2-B9E5-4433-87C0-68B6B72699C7
TYPE_LINUX=0FC63DAF-8483-4772-8E79-3D69D8477DE4

# mtools on an image file: no geometry check.
export MTOOLS_SKIP_CHECK=1

log() { echo "postrun: $*"; }
die() {
	echo "postrun: $*" >&2
	exit 1
}

for tool in sfdisk mke2fs debugfs dumpe2fs e2fsck dd xz sha256sum tar; do
	command -v "$tool" > /dev/null 2>&1 || die "$tool is not installed"
done
if ! command -v mcopy > /dev/null 2>&1 || ! command -v mkfs.vfat > /dev/null 2>&1; then
	# pi-gen's build container carries dosfstools but no mtools.
	log "installing mtools and dosfstools"
	apt-get update -q > /dev/null
	apt-get install -y -q --no-install-recommends mtools dosfstools > /dev/null
fi
[ -f "$BOX_SLOT" ] || die "$BOX_SLOT is not there (BOX_SLOT)"

img=$(find "$DEPLOY_DIR" -maxdepth 1 -name '*.img' -printf '%T@ %p\n' | sort -n | tail -1 | cut -d' ' -f2-)
if [ -z "$img" ]; then
	die "no .img in $DEPLOY_DIR (DEPLOY_COMPRESSION must be none)"
fi
log "image $img ($(du -h "$img" | cut -f1))"

WORK=$(mktemp -d "$DEPLOY_DIR/.postrun.XXXXXX")
trap 'rm -rf "$WORK"' EXIT

# ---- pi-gen's two filesystems, out of its image ------------------------------------------------
partition() {
	# partition <number>: its start and its length in sectors
	sfdisk -l -o Device,Start,Sectors "$img" | awk -v d="${img}$1" '$1 == d {print $2, $3}'
}
count=$(sfdisk -l -o Device "$img" | grep -cE "^${img}[0-9]+$" || true)
[ "$count" = 2 ] || die "$img has $count partitions; pi-gen's export makes two (boot, root)"
read -r boot_start boot_sectors < <(partition 1)
read -r root_start root_sectors < <(partition 2)
if [ -z "${boot_sectors:-}" ] || [ -z "${root_sectors:-}" ]; then
	die "could not read the partition table of $img"
fi
dd if="$img" of="$WORK/boot.img" bs=1M iflag=skip_bytes,count_bytes skip=$((boot_start * 512)) count=$((boot_sectors * 512)) conv=sparse status=none
dd if="$img" of="$WORK/root.img" bs=1M iflag=skip_bytes,count_bytes skip=$((root_start * 512)) count=$((root_sectors * 512)) conv=sparse status=none
rm -f "$img"
boot_bytes=$((boot_sectors * 512))
root_bytes=$((root_sectors * 512))
log "boot filesystem $((boot_bytes / 1048576)) MiB, root filesystem $((root_bytes / 1048576)) MiB"
if [ "$boot_bytes" -gt $((BOOT_SLOT_MIB * 1048576)) ]; then
	die "the boot filesystem does not fit the $BOOT_SLOT_MIB MiB boot slot"
fi
if [ "$root_bytes" -gt $((ROOT_SLOT_MIB * 1048576)) ]; then
	die "the root filesystem does not fit the $ROOT_SLOT_MIB MiB root slot"
fi
if [ $((root_bytes * 2)) -gt $((ROOT_SLOT_MIB * 1048576)) ]; then
	log "note: the root filesystem is more than half the root slot ($ROOT_SLOT_MIB MiB); boxes in the field keep the slot they were flashed with"
fi
# The image is slot a, by partition label (box/provision.sh replaced pi-gen's placeholders): the
# two files the installer rewrites for the other slot must say so, or no slot would ever boot.
if ! mtype -i "$WORK/boot.img" ::cmdline.txt | head -1 | grep -qw 'root=PARTLABEL=root-a'; then
	die "cmdline.txt on the boot filesystem does not say root=PARTLABEL=root-a"
fi
fstab=$(debugfs -R 'cat /etc/fstab' "$WORK/root.img" 2> /dev/null)
for label in boot-a root-a autoboot; do
	if ! grep -qE "^PARTLABEL=${label}[[:space:]]" <<< "$fstab"; then
		die "/etc/fstab on the root filesystem has no PARTLABEL=$label line"
	fi
done

# ---- what pi-gen's export step leaves in the root (P5-37) --------------------------------------
# export-image fetches the package lists and dist-upgrades after it has sized the root, and its
# finalise step writes apt's two binary caches again after its own clean (P5-33: about 150 MiB of
# lists and 133 MiB of caches, in a root that provision.sh had already emptied of both). A box
# fetches the lists itself before any install (`box-apt update`, box/build.md) and apt rebuilds
# its caches then. They are taken out of root.img here, with debugfs on the file, and e2fsck checks
# the filesystem afterwards and hands the freed blocks back as holes (`-E discard` on a file punches
# them), so they compress to nothing. The filesystem's size does not change (pi-gen fixed it); its
# used size does, and the log says both. An image without them (box/check.sh's) is left alone, byte
# for byte.
used_mib() {
	# used_mib <ext4 image>: the MiB in use, from the superblock
	dumpe2fs -h "$1" 2> /dev/null | awk -F: '
		/^Block count/ { blocks = $2 } /^Free blocks/ { free = $2 } /^Block size/ { size = $2 }
		END { printf "%d", (blocks - free) * size / 1048576 }'
}
leftovers() {
	# leftovers <ext4 image>: the regular files under apt's lists (except its lock) and apt's binary
	# caches, one absolute path a line
	local dir
	for dir in /var/lib/apt/lists /var/lib/apt/lists/partial; do
		debugfs -R "ls -p $dir" "$1" 2> /dev/null | awk -F/ -v dir="$dir" '$3 ~ /^1[0-9]*$/ && $6 != "lock" && $6 != "" { print dir "/" $6 }'
	done
	debugfs -R "ls -p /var/cache/apt" "$1" 2> /dev/null | awk -F/ '$3 ~ /^1[0-9]*$/ && $6 ~ /\.bin$/ { print "/var/cache/apt/" $6 }'
}
mapfile -t leftover < <(leftovers "$WORK/root.img")
if [ "${#leftover[@]}" -eq 0 ]; then
	log "root filesystem: no package lists and no apt caches to take out ($(used_mib "$WORK/root.img") MiB used)"
else
	before=$(used_mib "$WORK/root.img")
	printf 'rm %s\n' "${leftover[@]}" > "$WORK/leftovers.debugfs"
	debugfs -w -f "$WORK/leftovers.debugfs" "$WORK/root.img" > /dev/null 2> "$WORK/leftovers.err" || die "debugfs could not take the leftovers out: $(cat "$WORK/leftovers.err")"
	if [ -n "$(leftovers "$WORK/root.img")" ]; then
		die "the package lists or apt's caches are still in the root filesystem after debugfs"
	fi
	# 0: clean. Anything else (even "errors corrected") stops the build: the root is shipped as is.
	e2fsck -f -y -E discard "$WORK/root.img" > "$WORK/e2fsck.log" 2>&1 || die "e2fsck after taking the leftovers out: $(cat "$WORK/e2fsck.log")"
	log "root filesystem: ${#leftover[@]} package lists and apt caches taken out, $before MiB used before, $(used_mib "$WORK/root.img") MiB after (of $((root_bytes / 1048576)) MiB)"
fi

# ---- the disk ----------------------------------------------------------------------------------
disk="$WORK/disk.img"
sectors() { echo $(($1 * 2048)); }
autoboot_at=1
boot_a_at=$((autoboot_at + AUTOBOOT_MIB))
boot_b_at=$((boot_a_at + BOOT_SLOT_MIB))
root_a_at=$((boot_b_at + BOOT_SLOT_MIB))
root_b_at=$((root_a_at + ROOT_SLOT_MIB))
data_at=$((root_b_at + ROOT_SLOT_MIB))
# One more MiB behind the data partition for the GPT's backup table.
truncate -s "$((data_at + DATA_MIB + 1))M" "$disk"
sfdisk --quiet --no-reread --no-tell-kernel "$disk" << EOF
label: gpt
unit: sectors
first-lba: 2048
start=$(sectors "$autoboot_at"), size=$(sectors "$AUTOBOOT_MIB"), type=$TYPE_FAT, name="autoboot"
start=$(sectors "$boot_a_at"), size=$(sectors "$BOOT_SLOT_MIB"), type=$TYPE_FAT, name="boot-a"
start=$(sectors "$boot_b_at"), size=$(sectors "$BOOT_SLOT_MIB"), type=$TYPE_FAT, name="boot-b"
start=$(sectors "$root_a_at"), size=$(sectors "$ROOT_SLOT_MIB"), type=$TYPE_LINUX, name="root-a"
start=$(sectors "$root_b_at"), size=$(sectors "$ROOT_SLOT_MIB"), type=$TYPE_LINUX, name="root-b"
start=$(sectors "$data_at"), size=$(sectors "$DATA_MIB"), type=$TYPE_LINUX, name="data"
EOF

# 1: the bootloader's partition, with the one file that names slot a as the default.
bash "$BOX_SLOT" autoboot a > "$WORK/autoboot.txt"
mkfs.vfat -n AUTOBOOT -C "$WORK/autoboot.img" $((AUTOBOOT_MIB * 1024)) > /dev/null
mcopy -i "$WORK/autoboot.img" "$WORK/autoboot.txt" ::autoboot.txt
dd if="$WORK/autoboot.img" of="$disk" bs=1M seek="$autoboot_at" conv=notrunc,sparse status=none
# 2 and 4: slot a. 3 and 5 stay empty.
dd if="$WORK/boot.img" of="$disk" bs=1M seek="$boot_a_at" conv=notrunc,sparse status=none
dd if="$WORK/root.img" of="$disk" bs=1M seek="$root_a_at" conv=notrunc,sparse status=none
# 6: data.
mke2fs -q -F -t ext4 -L data -E offset=$((data_at * 1048576)) -m 1 "$disk" "$(sectors "$DATA_MIB")s"
sfdisk -l "$disk"
sfdisk --verify "$disk"

# ---- the update bundle -------------------------------------------------------------------------
bundle=""
if [[ ! "$BOX_VERSION" =~ $VERSION_PATTERN ]]; then
	log "no update bundle: '$BOX_VERSION' is not a version a box can compare (x.y.z or x.y.z-pre)"
elif [[ ! "$SCHEMA_VERSION" =~ ^[1-9][0-9]*$ ]]; then
	log "no update bundle: the hub's store schema version is not known (BOX_SCHEMA_VERSION)"
elif [ -n "$MIN_FROM_VERSION" ] && [[ ! "$MIN_FROM_VERSION" =~ $VERSION_PATTERN ]]; then
	die "BOX_MIN_FROM_VERSION '$MIN_FROM_VERSION' is not a version"
elif [ "$HUB_DIGEST" != unknown ] && [[ ! "$HUB_DIGEST" =~ ^sha256:[0-9a-f]{64}$ ]]; then
	die "BOX_HUB_DIGEST '$HUB_DIGEST' is not a digest"
else
	bundle="$DEPLOY_DIR/bcentral-box-${BOX_VERSION}.update.tar"
	part() {
		# part <name>: the image compressed, and its entry of the manifest
		local name=$1
		xz --compress --threads=0 --memlimit-compress=50% "-$XZ_LEVEL" --stdout "$WORK/$name.img" > "$WORK/$name.img.xz"
		printf '"%s":{"file":"%s.img.xz","size":%s,"sha256":"%s","rawSize":%s,"rawSha256":"%s"}' "$name" "$name" \
			"$(stat -c %s "$WORK/$name.img.xz")" "$(sha256sum "$WORK/$name.img.xz" | cut -d' ' -f1)" \
			"$(stat -c %s "$WORK/$name.img")" "$(sha256sum "$WORK/$name.img" | cut -d' ' -f1)"
	}
	min_from=null
	if [ -n "$MIN_FROM_VERSION" ]; then
		min_from="\"$MIN_FROM_VERSION\""
	fi
	log "compressing the two parts of the update bundle"
	printf '{"version":"%s","imageVersion":"%s","hubDigest":"%s","schemaVersion":%s,"minFromVersion":%s,"parts":{%s,%s}}\n' \
		"$BOX_VERSION" "$BOX_VERSION" "$HUB_DIGEST" "$SCHEMA_VERSION" "$min_from" "$(part boot)" "$(part root)" > "$WORK/manifest.json"
	tar --create --file "$bundle" --owner=0 --group=0 --numeric-owner --mtime=@0 -C "$WORK" manifest.json boot.img.xz root.img.xz
	cp "$WORK/manifest.json" "$DEPLOY_DIR/bcentral-box-${BOX_VERSION}.update.json"
	rm -f "$WORK/boot.img.xz" "$WORK/root.img.xz"
	log "update bundle $bundle ($(du -h "$bundle" | cut -f1)): $(cat "$WORK/manifest.json")"
fi
rm -f "$WORK/boot.img" "$WORK/root.img"

# ---- the image ---------------------------------------------------------------------------------
out="$DEPLOY_DIR/bcentral-box-${BOX_VERSION}.img.xz"
log "compressing to $out"
xz --compress --threads=0 --memlimit-compress=50% "-$XZ_LEVEL" --stdout "$disk" > "$out"
rm -f "$disk"
(
	cd "$DEPLOY_DIR"
	sha256sum "$(basename "$out")" > "$(basename "$out").sha256"
	if [ -n "$bundle" ]; then
		sha256sum "$(basename "$bundle")" > "$(basename "$bundle").sha256"
	fi
)
# pi-gen's own artefacts carry a date-stamped name (<date>-bcentral-box.info); the box's files
# carry the version. Only the date-stamped ones are renamed, so a second run leaves the first
# run's names alone.
for f in "$DEPLOY_DIR"/[0-9]*-bcentral-box*.info "$DEPLOY_DIR"/[0-9]*-bcentral-box*.os.json; do
	[ -e "$f" ] || continue
	mv -f "$f" "$DEPLOY_DIR/bcentral-box-${BOX_VERSION}${f##*bcentral-box}"
done
ls -la "$DEPLOY_DIR"
log "done: $(du -h "$out" | cut -f1)"
