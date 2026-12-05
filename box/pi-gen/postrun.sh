#!/bin/bash -e
# pi-gen's postrun hook (box/build.sh copies it to the pi-gen root): after export-image has written
# the raw .img into deploy/, add the third partition — `data`, ext4, label `data`, 1 GiB here and
# grown to the disk by box-firstboot — then compress to bcentral-box-<version>.img.xz and write the
# .sha256 beside it. Runs inside pi-gen's build container, where sfdisk and mke2fs exist; no loop
# device is needed (mke2fs writes at an offset into the image file).
set -euo pipefail

DEPLOY_DIR=${DEPLOY_DIR:-deploy}
BOX_VERSION=${BOX_VERSION:?BOX_VERSION must be exported by the config}
DATA_MIB=${BOX_DATA_MIB:-1024}

log() { echo "postrun: $*"; }

img=$(find "$DEPLOY_DIR" -maxdepth 1 -name '*.img' -printf '%T@ %p\n' | sort -n | tail -1 | cut -d' ' -f2-)
if [ -z "$img" ]; then
	echo "postrun: no .img in $DEPLOY_DIR (DEPLOY_COMPRESSION must be none)" >&2
	exit 1
fi
log "image $img ($(du -h "$img" | cut -f1))"

# Partition 3 after the root, taking the appended space. The start is given explicitly: without
# it sfdisk fills the first free gap, which is the 7 MiB before pi-gen's boot partition.
truncate -s +"${DATA_MIB}M" "$img"
last_end=$(sfdisk -l -o End "$img" | awk '$1 ~ /^[0-9]+$/ && $1 > m {m = $1} END {print m}')
if [ -z "$last_end" ]; then
	echo "postrun: could not read the partition table of $img" >&2
	exit 1
fi
start=$(((last_end + 1 + 2047) / 2048 * 2048))
echo "${start},,83" | sfdisk --quiet --append --no-reread --no-tell-kernel "$img"
read -r start sectors < <(sfdisk -l -o Device,Start,Sectors "$img" | awk -v d="${img}3" '$1 == d {print $2, $3}')
if [ -z "$start" ] || [ -z "$sectors" ]; then
	echo "postrun: could not read the new partition" >&2
	exit 1
fi
log "data partition: start sector $start, $sectors sectors"
mke2fs -q -F -t ext4 -L data -E offset=$((start * 512)) -m 1 "$img" "${sectors}s"
sfdisk -l "$img"

out="$DEPLOY_DIR/bcentral-box-${BOX_VERSION}.img.xz"
log "compressing to $out"
xz --compress --threads=0 --memlimit-compress=50% -6 --stdout "$img" > "$out"
rm -f "$img"
(cd "$DEPLOY_DIR" && sha256sum "$(basename "$out")" > "$(basename "$out").sha256")
# pi-gen's own artefacts carry a date-stamped name (<date>-bcentral-box.info); the box's files
# carry the version. Only the date-stamped ones are renamed, so a second run leaves the first
# run's names alone.
for f in "$DEPLOY_DIR"/[0-9]*-bcentral-box*.info "$DEPLOY_DIR"/[0-9]*-bcentral-box*.os.json; do
	[ -e "$f" ] || continue
	mv -f "$f" "$DEPLOY_DIR/bcentral-box-${BOX_VERSION}${f##*bcentral-box}"
done
ls -la "$DEPLOY_DIR"
log "done: $(du -h "$out" | cut -f1)"
