#!/bin/bash -e
# The box's pi-gen stage: copy box/ (box/build.sh put it in the stage's files/box, with image.env)
# and the hub image archive into the root, then run box/provision.sh inside the chroot — the same
# script a human runs on a live Pi OS Lite. Nothing is configured here that provision.sh does not
# also do. pi-gen runs this with the sub-stage directory as the working directory, so the stage's
# files are addressed through STAGE_DIR.
FILES="${STAGE_DIR}/files"

install -d -m 755 "${ROOTFS_DIR}/usr/lib/bcentral/src"
rsync -a --delete "${FILES}/box/" "${ROOTFS_DIR}/usr/lib/bcentral/src/"
install -D -m 644 "${FILES}/hub-image.tar" "${ROOTFS_DIR}/var/lib/bcentral/hub-image.tar"

on_chroot << EOF
/usr/lib/bcentral/src/provision.sh --image
EOF
