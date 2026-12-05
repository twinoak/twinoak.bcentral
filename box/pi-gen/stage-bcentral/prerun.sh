#!/bin/bash -e
# pi-gen stage prerun: start from the previous stage's root (Pi OS Lite, stage2).
if [ ! -d "${ROOTFS_DIR}" ]; then
	copy_previous
fi
