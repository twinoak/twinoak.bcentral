#!/bin/bash -e
# The box's pi-gen stage: copy box/ (box/build.sh put it in the stage's files/box, with image.env)
# and the hub image archive into the root, then run box/provision.sh inside the chroot — the same
# script a human runs on a live Pi OS Lite. Nothing is configured here that provision.sh does not
# also do. pi-gen runs this with the sub-stage directory as the working directory, so the stage's
# files are addressed through STAGE_DIR.
FILES="${STAGE_DIR}/files"

install -d -m 755 "${ROOTFS_DIR}/usr/lib/bcentral/src"
rsync -a --delete "${FILES}/box/" "${ROOTFS_DIR}/usr/lib/bcentral/src/"
# The hub image goes into the root gzip-compressed (P5-33): `docker load` reads gzip itself, and the
# docker-archive skopeo writes for a release holds every layer uncompressed (272 MB for 96 MB of
# gzip). gzip -n: no name or time in the header, so the same archive gives the same file.
install -d -m 755 "${ROOTFS_DIR}/var/lib/bcentral"
rm -f "${ROOTFS_DIR}/var/lib/bcentral/hub-image.tar"
gzip -n -6 -c "${FILES}/hub-image.tar" > "${ROOTFS_DIR}/var/lib/bcentral/hub-image.tar.gz"
chmod 644 "${ROOTFS_DIR}/var/lib/bcentral/hub-image.tar.gz"

on_chroot << EOF
/usr/lib/bcentral/src/provision.sh --image
EOF
