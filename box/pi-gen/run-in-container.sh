#!/bin/bash
# What box/build.sh runs inside pi-gen's build container (copied to /pi-gen/run-in-container.sh):
# register the arm64 binfmt handler with the container's own qemu-user-static, make sure binfmt_misc
# is mounted, and run pi-gen. One file instead of a multi-line `bash -c` argument, which does not
# survive every Docker CLI on the way (WSL interop, Git Bash).
set -e -o pipefail
dpkg-reconfigure qemu-user-static
mount binfmt_misc -t binfmt_misc /proc/sys/fs/binfmt_misc 2> /dev/null || true
cd /pi-gen
./build.sh
