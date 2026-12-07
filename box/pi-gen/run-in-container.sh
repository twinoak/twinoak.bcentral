#!/bin/bash
# What box/build.sh runs inside pi-gen's build container (copied to /pi-gen/run-in-container.sh):
# make sure arm64 binaries run in every chroot the build makes, then run pi-gen. One file instead of
# a multi-line `bash -c` argument, which does not survive every Docker CLI on the way (WSL interop,
# Git Bash).
#
# The binfmt step is pi-gen's own (build-docker.sh on the trixie branches): the container image
# carries Debian trixie's qemu-user, whose interpreters are static, and arch-test. The host's arm64
# registration is used when it works inside an empty chroot; otherwise — a host entry without the
# F flag resolves its interpreter in the caller's filesystem, so it works in the container's root
# and fails in every chroot — the container registers its own qemu-aarch64 with the F flag for the
# duration of the build, replacing a stale entry of ours. The newest entry is the one the kernel
# matches. (P4-08's bookworm container reconfigured the static qemu package instead; trixie's
# pi-gen image no longer carries it.) The register line is written literally: binfmt_misc parses
# the \x escapes itself.
set -e -o pipefail
mount -t binfmt_misc binfmt_misc /proc/sys/fs/binfmt_misc 2> /dev/null || true
probe=$(mktemp -d)
if ! arch-test -c "$probe" arm64; then
	echo "run-in-container: registering the container's qemu-aarch64 for the build"
	[ ! -e /proc/sys/fs/binfmt_misc/qemu-aarch64-rpi ] || echo -1 > /proc/sys/fs/binfmt_misc/qemu-aarch64-rpi
	printf '%s\n' ':qemu-aarch64-rpi:M::\x7fELF\x02\x01\x01\x00\x00\x00\x00\x00\x00\x00\x00\x00\x02\x00\xb7\x00:\xff\xff\xff\xff\xff\xff\xff\x00\xff\xff\xff\xff\xff\xff\xff\xff\xfe\xff\xff\xff:/usr/bin/qemu-aarch64:F' > /proc/sys/fs/binfmt_misc/register
	trap 'echo -1 > /proc/sys/fs/binfmt_misc/qemu-aarch64-rpi' EXIT
fi
rmdir "$probe"
cd /pi-gen
./build.sh
