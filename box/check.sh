#!/bin/bash
# box/check.sh — every check of the box's files that runs without a Pi (P4-08; CI runs it on every
# push). Each configuration file gets its own program's syntax check; each hardware setting the
# image must get right gets one line that greps for it. Exits non-zero on the first failure.
#
# Where the tools are not on the PATH (a Windows or macOS workstation, the CI runner) the script
# builds box/check/Dockerfile and runs itself inside it, so the versions are the same everywhere:
#   box/check.sh            auto: native when nft, hostapd, dnsmasq, caddy and shellcheck exist
#   box/check.sh --docker   always in the container
#   box/check.sh --native   never in the container (fails on a missing tool)
# In the container the script runs twice (the two words below are for that, not for hand use):
#   --in-container          everything but the backup's loop mount, with NET_ADMIN only
#   --loop-mount            the backup's loop-mounted FAT image alone, in a --privileged container
#   --udev                  the udev rules through `udevadm test` (P5-34), --privileged, the host's
#                           network and kernel modules (mac80211_hwsim's radio is the host's)
#   --box-docker <store>    the box's own Docker started for real (P5-34), --privileged (Docker in
#                           Docker), once with the classic image store and once with containerd's:
#                           dockerd with box/docker/daemon.json, box-data, box-hub-image on the hub
#                           archive built from the checkout, box-hub up, the hub's health check and
#                           its setup login
# Only those tests are privileged, for least privilege and for a reason found in CI (2026-12-09):
# a privileged container is outside Docker's own AppArmor profile, so the host's profiles apply by
# program path. GitHub's runner has one for /usr/sbin/chronyd, and it refused `chronyd -p` the
# tree ("Permission denied") while every check ran privileged.
#
# The grep patterns below quote literal $ signs of nft defines and Caddy placeholders on purpose.
# shellcheck disable=SC2016
set -euo pipefail

BOX="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$BOX/.." && pwd)"
TOOLS=(shellcheck hostapd dnsmasq nft caddy chronyd systemd-analyze python3 docker openssl jq nmcli cosign mcopy mkfs.vfat sfdisk mke2fs xz age age-keygen losetup)
IMAGE=bcentral-box-check
# The hub image --box-docker loads: built from the checkout, tagged as a box's image is named.
HUB_CHECK_IMAGE=ghcr.io/twinoak/bcentral-hub:0.0.0-check

mode=auto
store=
case "${1:-}" in
--docker) mode=docker ;;
--native) mode=native ;;
--in-container) mode=in-container ;;
--loop-mount) mode=loop-mount ;;
--udev) mode=udev ;;
--udev-netns) mode=udev-netns ;;
--box-docker)
	mode=box-docker
	store=${2:-}
	case "$store" in
	classic | containerd) ;;
	*)
		echo "usage: box/check.sh --box-docker classic|containerd" >&2
		exit 2
		;;
	esac
	;;
'') ;;
*)
	echo "usage: box/check.sh [--docker|--native]" >&2
	exit 2
	;;
esac

have_tools() {
	local t
	for t in "${TOOLS[@]}"; do
		command -v "$t" > /dev/null 2>&1 || return 1
	done
	docker compose version > /dev/null 2>&1 || return 1
}

if [ "$mode" = docker ] || { [ "$mode" = auto ] && ! have_tools; }; then
	if ! command -v docker > /dev/null 2>&1; then
		echo "check: neither the tools nor docker are available" >&2
		exit 1
	fi
	echo "check: running in the $IMAGE container"
	# Git Bash on Windows rewrites POSIX paths in arguments; the mount source must be a native path.
	src=$REPO
	if command -v cygpath > /dev/null 2>&1; then
		src=$(cygpath -w "$REPO")
	fi
	docker build -q -t "$IMAGE" "$BOX/check" > /dev/null
	# Two containers, both with the tree read-only. The first runs everything but the loop mount:
	# nft -c opens a netlink socket even for a dry run, hence NET_ADMIN and nothing more. The
	# second runs the one test that attaches a FAT image to a loop device and mounts it (P5-12),
	# hence --privileged, and nothing else. Both always run; either failing fails the check.
	status=0
	MSYS_NO_PATHCONV=1 docker run --rm --cap-add NET_ADMIN -v "$src:/repo:ro" "$IMAGE" box/check.sh --in-container || status=1
	MSYS_NO_PATHCONV=1 docker run --rm --privileged -v "$src:/repo:ro" "$IMAGE" box/check.sh --loop-mount || status=1
	# P5-34: the udev rules through udevadm, in a privileged container with the host's network and
	# its kernel modules read-only: mac80211_hwsim, where the kernel has it, makes its radio in the
	# host's network namespace.
	modules=()
	if [ -d /lib/modules ]; then
		modules=(-v /lib/modules:/lib/modules:ro)
	fi
	MSYS_NO_PATHCONV=1 docker run --rm --privileged --network host "${modules[@]}" -v "$src:/repo:ro" "$IMAGE" box/check.sh --udev || status=1
	# P5-34: the box's own Docker. The hub image is built from the checkout with this host's Docker
	# (and its build cache; amd64 on the runner), saved as the box carries it (docker save | gzip),
	# and handed read-only to two privileged containers, one per image store; each starts the box's
	# dockerd (Docker in Docker) and runs the box's scripts against the archive.
	hub_dir=$(mktemp -d)
	trap 'rm -rf "$hub_dir"' EXIT
	hub_src=$hub_dir
	if command -v cygpath > /dev/null 2>&1; then
		hub_src=$(cygpath -w "$hub_dir")
	fi
	echo "check: building the hub image from the checkout and saving it as the box carries it"
	if docker build -q -t "$HUB_CHECK_IMAGE" -f "$REPO/hub/Dockerfile" "$REPO" > /dev/null \
		&& docker save "$HUB_CHECK_IMAGE" | gzip -n -6 > "$hub_dir/hub-image.tar.gz"; then
		docker image rm "$HUB_CHECK_IMAGE" > /dev/null 2>&1 || true
		for s in classic containerd; do
			MSYS_NO_PATHCONV=1 docker run --rm --privileged -v "$src:/repo:ro" -v "$hub_src:/hub-archive:ro" "$IMAGE" box/check.sh --box-docker "$s" || status=1
		done
	else
		echo "  FAIL the hub image from the checkout (docker build -f hub/Dockerfile, docker save | gzip)"
		status=1
	fi
	if [ "$status" -ne 0 ]; then
		echo "check: FAILED (see the FAIL lines above)"
	fi
	exit "$status"
fi

cd "$REPO"
failed=0
pass() { printf '  ok   %s\n' "$1"; }
fail() {
	printf '  FAIL %s\n' "$1"
	failed=1
}
check() {
	# check <label> <command...>: runs the command, prints its output only on failure.
	local label=$1
	shift
	local out
	if out=$("$@" 2>&1); then
		pass "$label"
	else
		fail "$label"
		printf '%s\n' "$out" | sed 's/^/       /'
	fi
}
grep_check() {
	# grep_check <label> <pattern> <file>
	if grep -qE -- "$2" "$3"; then
		pass "$1"
	else
		fail "$1 (expected /$2/ in $3)"
	fi
}
absent_check() {
	# absent_check <label> <pattern> <file>: the pattern must not appear.
	if grep -qE -- "$2" "$3"; then
		fail "$1 (/$2/ must not appear in $3)"
	else
		pass "$1"
	fi
}
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT

STICK_LOOP_LABEL="backup: a copy onto a loop-mounted FAT image, mounted nodev,nosuid,noexec, read back (real mount, real age)"
stick_loop_test() {
	# The one test that needs a real filesystem: a FAT image attached to a loop device and mounted
	# by the code under test, with its own options; the copy is made with the real age.
	local out image="$TMP/stick.img"
	truncate -s 64M "$image"
	mkfs.vfat -n BACKUP "$image" > /dev/null
	out=$(cd box/agent && env PYTHONDONTWRITEBYTECODE=1 BOX_STICK_IMAGE="$image" python3 -m unittest -v test_box_backup.LoopMounted 2>&1) || {
		printf '%s\n' "$out"
		return 1
	}
	if printf '%s\n' "$out" | grep -q 'skipped'; then
		printf '%s\n' "$out"
		return 1
	fi
}
if [ "$mode" = loop-mount ]; then
	echo "backups to a USB stick (P5-12): the loop mount, alone in its privileged container"
	check "$STICK_LOOP_LABEL" stick_loop_test
	if [ "$failed" -ne 0 ]; then
		echo "check: FAILED"
		exit 1
	fi
	echo "check: the loop mount passed"
	exit 0
fi

# ---- the udev rules, evaluated (P5-34) -----------------------------------------------------------
# 2026-12-19, on the real Pi: a line that imported ID_PATH and compared it never matched, because
# udev evaluates a line's match keys before its IMPORT. Here each rules file is installed alone and
# `udevadm test` runs it against a wifi netdev, once with each of the Pi 5's paths the rule files
# name, and the name it assigns is compared with the right one. path_id cannot give a Pi's path
# for a device in a container, so the one line `IMPORT{builtin}="path_id"` is installed as
# `IMPORT{file}=` of a file holding the Pi's ID_PATH: the same kind of key at the same place, which
# keeps the ordering that failed on the Pi (an import and a compare on one line still never match).
# The netdev: a mac80211_hwsim radio where the kernel offers the module (a real DEVTYPE=wlan
# device), and always a dummy netdev in a private network namespace, whose DEVTYPE=wlan is
# imported by a rule of the check's before the box's run.
UDEV_AP_PORT=platform-1f00200000.usb-usb-0:1:1.0
UDEV_UPLINK_PORT=platform-1f00300000.usb-usb-0:1:1.0
UDEV_SDIO=platform-1001100000.mmc
UDEV_RUN=/run/bcentral-check-udev
udev_name() {
	# udev_name <rules file> <ID_PATH> <netdev>: the name udevadm test gives the netdev with this
	# rules file installed alone; udevadm's whole log is left in $UDEV_RUN/last.
	local file=$1 rules
	rules=/etc/udev/rules.d/$(basename "$1")
	mkdir -p "$UDEV_RUN"
	echo "ID_PATH=$2" > "$UDEV_RUN/id_path"
	sed 's|IMPORT{builtin}="path_id"|IMPORT{file}="'"$UDEV_RUN"'/id_path"|' "$file" > "$rules"
	udevadm test --action=add "/sys/class/net/$3" > "$UDEV_RUN/last" 2>&1 || {
		rm -f "$rules"
		cat "$UDEV_RUN/last"
		return 1
	}
	rm -f "$rules"
	sed -n '/^Network interface name:$/{n;s/^ *//;p;}' "$UDEV_RUN/last"
}
udev_expect() {
	# udev_expect <rules file> <ID_PATH> <netdev> <name>: the rules file names the netdev <name>.
	local got
	got=$(udev_name "$1" "$2" "$3") || return 1
	if [ "$got" != "$4" ]; then
		echo "udevadm test named $3 '${got:-?}', not '$4' (ID_PATH=$2); what $1 did in udevadm's log:"
		grep -F "$(basename "$1")" "$UDEV_RUN/last" | grep -v 'Reading rules file' || echo "(none of its lines matched)"
		return 1
	fi
}
udev_untouched() {
	# udev_untouched <rules file> <ID_PATH> <netdev>: the rules file leaves the netdev's name as udev
	# gives it with no box rule at all. Not "the netdev's own name": on a kernel with mac80211_hwsim
	# the system's own rules name a radio on a USB path by its MAC (wlx…; GitHub's runner,
	# 2026-12-19), and that is the name the box's rule must leave alone.
	local base got baseline=$UDEV_RUN/72-bcentral-check-baseline.rules
	mkdir -p "$UDEV_RUN"
	printf '%s\n' 'SUBSYSTEM=="net", ACTION=="add", ENV{DEVTYPE}=="wlan", IMPORT{builtin}="path_id"' > "$baseline"
	base=$(udev_name "$baseline" "$2" "$3") || return 1
	got=$(udev_name "$1" "$2" "$3") || return 1
	if [ "$got" != "$base" ]; then
		echo "udevadm test named $3 '${got:-?}' with $1, '${base:-?}' without it (ID_PATH=$2); what $1 did in udevadm's log:"
		grep -F "$(basename "$1")" "$UDEV_RUN/last" | grep -v 'Reading rules file' || echo "(none of its lines matched)"
		return 1
	fi
}
udev_quiets() {
	# The built-in radio's rule also blocks it the moment it has its name.
	udev_expect box/udev/72-bcentral-wifi-builtin.rules "$UDEV_SDIO" "$1" wlan-builtin \
		&& grep -q '^  RUN{program} : /usr/lib/bcentral/box-ap-radio quiet$' "$UDEV_RUN/last"
}
udev_cases() {
	# udev_cases <netdev> <what>: every rules file against the netdev, with each Pi path.
	local dev=$1 what=$2
	check "udev ($what): 70-bcentral-wifi.rules names the adapter in the port labelled AP wlan-ap" udev_expect box/udev/70-bcentral-wifi.rules "$UDEV_AP_PORT" "$dev" wlan-ap
	check "udev ($what): 70-bcentral-wifi.rules names the adapter in the port labelled UPLINK wlan-up" udev_expect box/udev/70-bcentral-wifi.rules "$UDEV_UPLINK_PORT" "$dev" wlan-up
	check "udev ($what): 70-bcentral-wifi.rules leaves the built-in radio's name alone" udev_untouched box/udev/70-bcentral-wifi.rules "$UDEV_SDIO" "$dev"
	check "udev ($what): 72-bcentral-wifi-builtin.rules names the built-in radio wlan-builtin and runs box-ap-radio quiet" udev_quiets "$dev"
	check "udev ($what): 72-bcentral-wifi-builtin.rules leaves the adapter in the AP port alone" udev_untouched box/udev/72-bcentral-wifi-builtin.rules "$UDEV_AP_PORT" "$dev"
	check "udev ($what): 72-bcentral-wifi-builtin.rules leaves the adapter in the UPLINK port alone" udev_untouched box/udev/72-bcentral-wifi-builtin.rules "$UDEV_UPLINK_PORT" "$dev"
	check "udev ($what): 71-bcentral-meshcore.rules names no wifi device" udev_expect box/udev/71-bcentral-meshcore.rules "$UDEV_AP_PORT" "$dev" "$dev"
}
check_rules_present() {
	# Each wifi rules file has the one path_id import the test replaces, so the test runs the file.
	local f
	for f in box/udev/70-bcentral-wifi.rules box/udev/72-bcentral-wifi-builtin.rules; do
		[ "$(grep -c 'IMPORT{builtin}="path_id"' "$f")" = 1 ] || {
			echo "$f: not exactly one IMPORT{builtin}=\"path_id\""
			return 1
		}
	done
}
if [ "$mode" = udev-netns ]; then
	# Inside `unshare --net --mount` (below): this namespace's own sysfs, with one dummy netdev.
	mount -t sysfs sysfs /sys
	ip link add bcwtest0 type dummy
	mkdir -p "$UDEV_RUN"
	echo DEVTYPE=wlan > "$UDEV_RUN/devtype"
	echo 'SUBSYSTEM=="net", KERNEL=="bcwtest0", IMPORT{file}="'"$UDEV_RUN"'/devtype"' > /etc/udev/rules.d/00-bcentral-check-devtype.rules
	udev_cases bcwtest0 "a dummy netdev with DEVTYPE=wlan"
	rm -f /etc/udev/rules.d/00-bcentral-check-devtype.rules
	ip link del bcwtest0
	exit "$failed"
fi
if [ "$mode" = udev ]; then
	echo "the udev rules, evaluated (P5-34: udevadm test against a wifi netdev, ID_PATH as on the Pi 5)"
	check "udev: each wifi rules file imports ID_PATH once (the line the test replaces)" check_rules_present
	hwsim_dev=
	hwsim_loaded=0
	if [ -d /sys/module/mac80211_hwsim ]; then
		hwsim_reason="mac80211_hwsim is loaded already, with radios that are not this check's"
	elif modprobe mac80211_hwsim radios=1 > "$TMP/modprobe" 2>&1; then
		hwsim_loaded=1
		for _ in $(seq 1 20); do
			for d in /sys/class/net/*; do
				case "$(readlink -f "$d")" in */mac80211_hwsim/*) hwsim_dev=$(basename "$d") ;; esac
			done
			[ -n "$hwsim_dev" ] && break
			sleep 0.5
		done
		hwsim_reason="mac80211_hwsim loaded, but no netdev of it appeared"
	else
		hwsim_reason="the kernel $(uname -r) offers no mac80211_hwsim ($(head -1 "$TMP/modprobe"))"
	fi
	if [ -n "$hwsim_dev" ]; then
		echo "  note a mac80211_hwsim radio: $hwsim_dev"
		check "udev (mac80211_hwsim): $hwsim_dev is a wifi netdev (DEVTYPE=wlan)" grep -qx DEVTYPE=wlan "/sys/class/net/$hwsim_dev/uevent"
		udev_cases "$hwsim_dev" "mac80211_hwsim"
	else
		printf '  skip the mac80211_hwsim radio: %s; the rules run on the dummy netdev below, and the static\n' "$hwsim_reason"
		printf '       check (no line imports and compares) runs with the others\n'
	fi
	if [ "$hwsim_loaded" = 1 ]; then
		modprobe -r mac80211_hwsim || true
	fi
	unshare --net --mount --propagation private bash box/check.sh --udev-netns || failed=1
	if [ "$failed" -ne 0 ]; then
		echo "check: FAILED (udev)"
		exit 1
	fi
	echo "check: the udev rules passed"
	exit 0
fi

# ---- the box's own Docker, started for real (P5-34) ----------------------------------------------
# 2026-12-19, on the real Pi, three faults no check had seen: Docker 29's containerd store gave
# box-hub-image another id, docker0 took the hub network's subnet from daemon.json's pool, and
# compose read the `$` of the setup hash in hub.env as a variable. Here the box's dockerd (the
# check image carries the box's pinned docker-ce and compose) starts with box/docker/daemon.json,
# its data root /data/docker on a tmpfs /data, and the box's own scripts run in their units' order
# at their installed paths: box-data, dockerd, box-hub-image, box-hub up. No stand-in for a script;
# what a container cannot have: systemd (the scripts are run in order by hand), the box's dnsmasq
# (the hub's `dns:` points at nothing), the agent (the presence window it would write into
# status.json is computed by its own function), the radio and the AP.
BOX_DOCKER_LOG=/run/bcentral-check-dockerd.log
dockerd_pid=
box_docker_down() {
	docker rm --force bcentral-hub > /dev/null 2>&1 || true
	if [ -n "$dockerd_pid" ]; then
		kill "$dockerd_pid" 2> /dev/null || true
		wait "$dockerd_pid" 2> /dev/null || true
		dockerd_pid=
	fi
}
step() {
	# step <label> <command...>: like check, but the steps build on each other, so the first
	# failure ends the mode with the step's name.
	local label=$1
	shift
	local out
	if out=$("$@" 2>&1); then
		pass "$label"
	else
		fail "$label"
		printf '%s\n' "$out" | sed 's/^/       /'
		box_docker_down
		echo "check: FAILED (the box's Docker, $store store, at: $label)"
		exit 1
	fi
}
note_lines() {
	# note_lines <file> <pattern>: the file's lines that match, as notes.
	grep -E -- "$2" "$1" | sed 's/^/  note /' || true
}
dind_cgroups() {
	# Docker in Docker on cgroup v2, as docker:dind's entrypoint does it: this container's processes
	# move into a child group, so the root group may hand its controllers down to dockerd's.
	[ -f /sys/fs/cgroup/cgroup.controllers ] || return 0
	mkdir -p /sys/fs/cgroup/init
	xargs -rn1 < /sys/fs/cgroup/cgroup.procs > /sys/fs/cgroup/init/cgroup.procs 2> /dev/null || true
	sed -e 's/ / +/g' -e 's/^/+/' < /sys/fs/cgroup/cgroup.controllers > /sys/fs/cgroup/cgroup.subtree_control
}
box_install() {
	# The box's files at their installed paths (box/provision.sh's), the archive where the image has
	# it, and image.env with the id build.sh reads off the archive (its own function).
	local id
	install -d -m 755 /usr/lib/bcentral /etc/bcentral/compose /var/lib/bcentral /etc/docker
	install -m 755 box/bin/* /usr/lib/bcentral/
	install -m 644 box/compose/docker-compose.yml box/compose/docker-compose.radio.yml /etc/bcentral/compose/
	if [ "$store" = containerd ]; then
		jq '.features["containerd-snapshotter"] = true' box/docker/daemon.json > /etc/docker/daemon.json
	else
		install -m 644 box/docker/daemon.json /etc/docker/daemon.json
	fi
	[ -s /hub-archive/hub-image.tar.gz ] || {
		echo "no /hub-archive/hub-image.tar.gz (box/check.sh --docker builds it)"
		return 1
	}
	install -m 644 /hub-archive/hub-image.tar.gz /var/lib/bcentral/hub-image.tar.gz
	sed -n '/^archive_image_id() {$/,/^}$/p' box/build.sh > "$TMP/archive_image_id.sh"
	# shellcheck disable=SC1091
	. "$TMP/archive_image_id.sh"
	id=$(archive_image_id /var/lib/bcentral/hub-image.tar.gz)
	[[ "$id" =~ ^sha256:[0-9a-f]{64}$ ]] || {
		echo "build.sh's archive_image_id read '$id' off the archive"
		return 1
	}
	{
		echo "# What box/build.sh writes (box/check.sh --box-docker)."
		echo "BOX_IMAGE_VERSION=0.0.0-check"
		echo "BOX_DOMAIN=bcentral.dk"
		echo "BCENTRAL_HUB_IMAGE=$HUB_CHECK_IMAGE"
		echo "BCENTRAL_HUB_IMAGE_DIGEST=unknown"
		echo "BCENTRAL_HUB_IMAGE_ID=$id"
	} > /etc/bcentral/image.env
	mkdir -p /data
	mount -t tmpfs -o size=6g,mode=755 tmpfs /data
}
dockerd_up() {
	# dockerd answers, with its data root on /data and the image store asked for.
	local info
	for _ in $(seq 1 60); do
		docker info > /dev/null 2>&1 && break
		kill -0 "$dockerd_pid" 2> /dev/null || break
		sleep 1
	done
	info=$(docker info --format '{{.ServerVersion}} {{.DockerRootDir}} {{.DriverStatus}}' 2>&1) || {
		tail -n 30 "$BOX_DOCKER_LOG"
		return 1
	}
	echo "$info"
	case "$info" in *' /data/docker '*) ;; *) return 1 ;; esac
	if [ "$store" = containerd ]; then
		case "$info" in *io.containerd.snapshotter*) ;; *) return 1 ;; esac
	else
		case "$info" in *io.containerd.snapshotter*) return 1 ;; esac
	fi
}
docker0_apart() {
	# docker0 takes the first network of daemon.json's pool; the hub's is 172.30.0.0/24.
	local net
	net=$(ip -4 -o addr show docker0 | awk '{print $4}')
	echo "docker0: ${net:-none}"
	[ -n "$net" ] && case "$net" in 172.30.*) false ;; *) true ;; esac
}
tamper() {
	# tamper <archive> <copy> config|layer: the archive with one byte changed, in its config blob
	# or in its largest layer, and nothing else.
	python3 - "$@" << 'EOF'
import gzip
import io
import json
import os
import sys
import tarfile

source, copy, which = sys.argv[1:4]
with tarfile.open(source, "r:gz") as tar:
    members = tar.getmembers()
    config = os.path.normpath(json.loads(tar.extractfile("manifest.json").read())[0]["Config"])
    if which == "config":
        target = config
    else:
        target = os.path.normpath(max((m for m in members if m.isfile() and os.path.normpath(m.name) != config), key=lambda m: m.size).name)
    with gzip.open(copy, "wb") as packed, tarfile.open(fileobj=packed, mode="w|") as out:
        for member in members:
            data = tar.extractfile(member).read() if member.isfile() else None
            if data is not None and os.path.normpath(member.name) == target:
                changed = bytearray(data)
                changed[len(changed) // 2] ^= 0x01
                data = bytes(changed)
            out.addfile(member, io.BytesIO(data) if data is not None else None)
print(f"changed one byte of {target}")
EOF
}
hub_image_refuses() {
	# hub_image_refuses config|layer: box-hub-image refuses the tampered archive and Docker has no
	# image afterwards.
	local good=/var/lib/bcentral/hub-image.tar.gz out
	cp "$good" "$TMP/good.tar.gz"
	tamper "$TMP/good.tar.gz" "$good" "$1" || return 1
	if out=$(/usr/lib/bcentral/box-hub-image 2>&1); then
		cp "$TMP/good.tar.gz" "$good"
		printf '%s\n' "$out" "box-hub-image accepted it"
		return 1
	fi
	cp "$TMP/good.tar.gz" "$good"
	printf '%s\n' "$out"
	if [ -n "$(docker image ls --all --quiet)" ]; then
		docker image ls --all
		echo "an image is in Docker after the refusal"
		return 1
	fi
	[ ! -e /data/box/hub-image.loaded ] || {
		echo "a record was written"
		return 1
	}
}
hub_image_loads() {
	/usr/lib/bcentral/box-hub-image > "$TMP/hub-image-1.out" 2>&1 || {
		cat "$TMP/hub-image-1.out"
		return 1
	}
	cat "$TMP/hub-image-1.out"
	grep -q 'loaded and verified' "$TMP/hub-image-1.out"
}
hub_image_present() {
	/usr/lib/bcentral/box-hub-image > "$TMP/hub-image-2.out" 2>&1 || {
		cat "$TMP/hub-image-2.out"
		return 1
	}
	cat "$TMP/hub-image-2.out"
	grep -q ' present ' "$TMP/hub-image-2.out" && ! grep -q 'loading' "$TMP/hub-image-2.out"
}
hub_env_raw() {
	# The hash box-hub wrote holds $ (pbkdf2-sha256$…), which compose must not interpolate.
	grep -E '^BCENTRAL_SETUP_PASSWORD_HASH=.*\$' /data/box/hub.env
}
hub_healthy() {
	local i health=
	for i in $(seq 1 90); do
		health=$(docker inspect --format '{{.State.Health.Status}}' bcentral-hub 2> /dev/null || true)
		case "$health" in
		healthy) return 0 ;;
		unhealthy) break ;;
		esac
		sleep 2
	done
	echo "health: ${health:-none} after $((i * 2)) s"
	docker logs --tail 40 bcentral-hub 2>&1
	return 1
}
hub_stop_grace() {
	[ "$(docker inspect --format '{{.Config.StopTimeout}}' bcentral-hub)" = 30 ]
}
setup_login() {
	# setup_login <status> <code|cookie>: POST /auth/login with the setup passphrase box-data wrote.
	local passphrase status
	passphrase=$(sed -n 's/^BOX_SETUP_PASSPHRASE=//p' /data/box.env)
	status=$(curl -sS -o "$TMP/login.body" -D "$TMP/login.headers" -w '%{http_code}' -X POST \
		-H 'Content-Type: application/json' -H 'X-BCentral-Request: 1' \
		--data "{\"setupPassword\":\"$passphrase\"}" http://127.0.0.1:8080/auth/login) || return 1
	echo "HTTP $status: $(cat "$TMP/login.body")"
	[ "$status" = "$1" ] || return 1
	case "$2" in
	cookie) grep -qi '^set-cookie: bcentral_setup=' "$TMP/login.headers" ;;
	*) [ "$(jq -r .code "$TMP/login.body")" = "$2" ] ;;
	esac
}
presence_window() {
	# A press on the box's button: its time in /data/presence (box-presence), and the window the
	# agent derives from it, by the agent's own function, in status.json where the hub reads it.
	date +%s > /data/presence
	(cd box/agent && env PYTHONDONTWRITEBYTECODE=1 python3 -c '
import json, sys, time
import box_agent
agent = box_agent.Agent.__new__(box_agent.Agent)
agent.system = box_agent.System()
json.dump({"presence": agent.presence(time.time())}, sys.stdout)
') > /data/hub/status.json
	cat /data/hub/status.json
	grep -q '"open": true' /data/hub/status.json
}
if [ "$mode" = box-docker ]; then
	echo "the box's own Docker, started for real (P5-34): the $store image store"
	trap 'box_docker_down; rm -rf "$TMP"' EXIT
	step "the box's files at their installed paths, the hub archive, image.env by build.sh's function" box_install
	step "box-data lays out the tmpfs /data" /usr/lib/bcentral/box-data
	dind_cgroups
	dockerd --config-file /etc/docker/daemon.json > "$BOX_DOCKER_LOG" 2>&1 &
	dockerd_pid=$!
	step "dockerd starts with box/docker/daemon.json (data root /data/docker, the $store store)" dockerd_up
	note_lines "$BOX_DOCKER_LOG" 'level=(error|fatal)'
	step "docker0 is not in the hub network's 172.30.0.0/24" docker0_apart
	step "box-hub-image refuses the archive with one byte of its config changed, before any load" hub_image_refuses config
	step "box-hub-image refuses the archive with one byte of a layer changed (docker load), nothing loaded" hub_image_refuses layer
	step "box-hub-image loads the archive: loaded and verified" hub_image_loads
	note_lines "$TMP/hub-image-1.out" 'loaded and verified'
	step "box-hub-image again: present, not loaded again" hub_image_present
	step "box-hub up: the hash written, the compose project up" /usr/lib/bcentral/box-hub up
	step "hub.env's setup hash holds \$ (compose reads it raw)" hub_env_raw
	step "the hub's health check passes" hub_healthy
	step "the hub's stop grace period is 30 s" hub_stop_grace
	step "setup login without the presence window: 403 presence_required" setup_login 403 presence_required
	step "the presence window open (/data/presence, the agent's status.json)" presence_window
	step "setup login with the presence window: 200 and a bcentral_setup session" setup_login 200 cookie
	step "box-hub stop" /usr/lib/bcentral/box-hub stop
	box_docker_down
	echo "check: the box's Docker passed ($store store)"
	exit 0
fi

echo "shell scripts (shellcheck)"
mapfile -t scripts < <(
	find box -type f \( -name '*.sh' -o -path 'box/bin/*' -o -path 'box/networkmanager/dispatcher.d/*' -o -path 'box/pi-gen/*' \) \
		-not -path 'box/build/*' -not -name '*.md' -not -name '*.txt' -not -name '*.yml' -not -name '*.env' -not -name 'config' -not -name 'EXPORT_IMAGE' | sort
)
for s in "${scripts[@]}"; do
	check "$s" shellcheck -x -S style "$s"
done
check "box/pi-gen/config (bash fragment)" bash -n box/pi-gen/config
check "every script is LF-only" bash -c '! grep -rlI $'"'"'\r'"'"' box --exclude-dir=build'

echo "hostapd"
hostapd_check() {
	# hostapd has no pure syntax check: it reads the configuration first and fails on the missing
	# interface afterwards, so a configuration error is any "Line N" complaint before that.
	local out
	out=$(timeout 10 hostapd -t -dd "$1" 2>&1 || true)
	if printf '%s\n' "$out" | grep -qiE 'Line [0-9]+:|invalid|unknown configuration|Failed to parse|not supported'; then
		printf '%s\n' "$out" | grep -iE 'Line [0-9]+:|invalid|unknown configuration|Failed to parse|not supported'
		return 1
	fi
	printf '%s\n' "$out" | grep -q "Completing interface initialization\|Could not read interface\|nl80211: Could not\|Could not open\|Driver initialization failed\|Could not connect to kernel driver" || {
		printf '%s\n' "$out"
		return 1
	}
}
# The built-in radio's shapes (P5-32) beside the adapter's: the setup file and the agent's two.
HOSTAPD_FILES=(box/hostapd/hostapd-setup.conf box/hostapd/hostapd-operational.conf box/agent/golden/hostapd-5ghz.conf box/agent/golden/hostapd-2ghz.conf
	box/hostapd/hostapd-setup-builtin.conf box/agent/golden/hostapd-builtin-5ghz.conf box/agent/golden/hostapd-builtin-2ghz.conf)
for f in "${HOSTAPD_FILES[@]}"; do
	check "$f parses" hostapd_check "$f"
done
for f in box/hostapd/hostapd-setup-builtin.conf box/agent/golden/hostapd-builtin-5ghz.conf box/agent/golden/hostapd-builtin-2ghz.conf; do
	grep_check "$f: at most 8 clients (the built-in radio's firmware)" '^max_num_sta=8$' "$f"
done
for f in box/hostapd/hostapd-setup.conf box/hostapd/hostapd-operational.conf box/agent/golden/hostapd-5ghz.conf box/agent/golden/hostapd-2ghz.conf; do
	grep_check "$f: an adapter's 32 clients, unchanged" '^max_num_sta=32$' "$f"
done
grep_check "agent built-in AP: 5 GHz channel 36" '^channel=36$' box/agent/golden/hostapd-builtin-5ghz.conf
grep_check "agent built-in AP 2.4 GHz: channel 6" '^channel=6$' box/agent/golden/hostapd-builtin-2ghz.conf
check "setup AP on the built-in radio: the setup file but for max_num_sta" bash -c "diff <(grep -v '^#' box/hostapd/hostapd-setup.conf | grep -v '^max_num_sta=') <(grep -v '^#' box/hostapd/hostapd-setup-builtin.conf | grep -v '^max_num_sta=')"
check "operational AP: the P4-08 sample is the agent's rendering, byte for byte" cmp box/hostapd/hostapd-operational.conf box/agent/golden/hostapd-5ghz.conf
grep_check "agent AP 2.4 GHz: hw_mode g channel 6" '^channel=6$' box/agent/golden/hostapd-2ghz.conf
grep_check "setup AP: SSID BCentral-setup" '^ssid=BCentral-setup$' box/hostapd/hostapd-setup.conf
grep_check "setup AP: 2.4 GHz channel 6" '^channel=6$' box/hostapd/hostapd-setup.conf
grep_check "setup AP: hw_mode g" '^hw_mode=g$' box/hostapd/hostapd-setup.conf
grep_check "operational AP: 5 GHz channel 36" '^channel=36$' box/hostapd/hostapd-operational.conf
grep_check "operational AP: hw_mode a" '^hw_mode=a$' box/hostapd/hostapd-operational.conf
grep_check "operational AP: 20 MHz" '^vht_oper_chwidth=0$' box/hostapd/hostapd-operational.conf
for f in "${HOSTAPD_FILES[@]}"; do
	grep_check "$f: country_code=DK" '^country_code=DK$' "$f"
	grep_check "$f: ieee80211d=1" '^ieee80211d=1$' "$f"
	grep_check "$f: ap_isolate=1" '^ap_isolate=1$' "$f"
	grep_check "$f: WPA2-PSK" '^wpa=2$' "$f"
	grep_check "$f: CCMP only" '^rsn_pairwise=CCMP$' "$f"
	grep_check "$f: interface wlan-ap" '^interface=wlan-ap$' "$f"
	# P4-19: one file for both supported adapters — nl80211 and nothing a driver would reject
	# (rtw88_8821au and mt76x0u are both mac80211 drivers; 20 MHz, no vht_capab, no 80 MHz).
	grep_check "$f: driver nl80211 (both adapters)" '^driver=nl80211$' "$f"
	absent_check "$f: no driver-specific option (vht_capab, 80 MHz, a second driver=)" '^vht_capab=|^vht_oper_chwidth=[1-9]|^driver=(rtl|mt76|rtw)' "$f"
	absent_check "$f: ht_capab is SHORT-GI-20 only" '^ht_capab=.*(HT40|40-INTOLERANT|LDPC|TX-STBC|RX-STBC|DSSS_CCK-40|MAX-AMSDU)' "$f"
done

echo "dnsmasq"
check "box/dnsmasq/dnsmasq.conf (dnsmasq --test)" dnsmasq --test -C box/dnsmasq/dnsmasq.conf
grep_check "dnsmasq: stop-dns-rebind" '^stop-dns-rebind$' box/dnsmasq/dnsmasq.conf
grep_check "dnsmasq: rebind-domain-ok for the box zone" '^rebind-domain-ok=/box\.bcentral\.dk/$' box/dnsmasq/dnsmasq.conf
grep_check "dnsmasq: only wlan-ap" '^interface=wlan-ap$' box/dnsmasq/dnsmasq.conf
grep_check "dnsmasq: local answers from hosts.d only" '^hostsdir=/run/bcentral/hosts\.d$' box/dnsmasq/dnsmasq.conf
grep_check "dnsmasq: no /etc/hosts" '^no-hosts$' box/dnsmasq/dnsmasq.conf
grep_check "dnsmasq: upstream from the uplink only" '^resolv-file=/run/bcentral/resolv\.conf$' box/dnsmasq/dnsmasq.conf
absent_check "dnsmasq: no static address= answers" '^address=' box/dnsmasq/dnsmasq.conf
grep_check "dnsmasq: the agent's name file answers the box name with the AP address" '^192\.168\.4\.1 [a-z0-9-]+\.box\.bcentral\.dk$' box/agent/golden/hosts.d-box
check "dnsmasq: the agent's name file holds nothing else" bash -c "! grep -v '^#' box/agent/golden/hosts.d-box | grep -v '^192\.168\.4\.1 ' | grep -q ."
captive_hosts() {
	# The hosts file, the Caddy sites and the README name the same five hosts.
	local a b c
	a=$(grep -v '^#' box/captive/hosts | awk 'NF {print $2}' | sort)
	b=$(sed -n 's/^http:\/\/\([a-z0-9.-]*\) {$/\1/p' box/caddy/captive.caddy | sort)
	c=$(sed -n 's/^| `\([a-z0-9.-]*\)` | .*/\1/p' box/captive/README.md | sort)
	if [ "$a" != "$b" ] || [ "$a" != "$c" ] || [ "$(printf '%s\n' "$a" | wc -l)" != 5 ]; then
		printf 'hosts:\n%s\ncaddy:\n%s\nreadme:\n%s\n' "$a" "$b" "$c"
		return 1
	fi
	printf '%s\n' "$a" | grep -qx 'captive.apple.com' \
		&& printf '%s\n' "$a" | grep -qx 'connectivitycheck.gstatic.com' \
		&& printf '%s\n' "$a" | grep -qx 'www.msftconnecttest.com' \
		&& printf '%s\n' "$a" | grep -qx 'nmcheck.gnome.org' \
		&& printf '%s\n' "$a" | grep -qx 'detectportal.firefox.com'
}
check "captive probes: hosts, Caddy sites and README agree on the five hosts" captive_hosts
check "captive hosts answer with the box address only" bash -c "! grep -v '^#' box/captive/hosts | grep -v '^192\.168\.4\.1 ' | grep -q ."

echo "nftables"
check "box/nftables/bcentral.nft (nft -c -f)" nft -c -f box/nftables/bcentral.nft
absent_check "nftables: never flushes the whole ruleset (Docker's tables)" '^\s*flush ruleset' box/nftables/bcentral.nft
grep_check "nftables: input policy drop" 'hook input priority filter; policy drop;' box/nftables/bcentral.nft
grep_check "nftables: forward policy drop" 'hook forward priority filter; policy drop;' box/nftables/bcentral.nft
grep_check "nftables: output policy drop" 'hook output priority filter; policy drop;' box/nftables/bcentral.nft
grep_check "nftables: AP never forwarded into private ranges" 'iifname \$ap oifname @uplink ip daddr \$never_forward counter drop' box/nftables/bcentral.nft
grep_check "nftables: containers never forwarded into private ranges" 'iifname \$containers oifname @uplink ip daddr \$never_forward counter drop' box/nftables/bcentral.nft
grep_check "nftables: the active uplink is a set the agent fills" '^\s*set uplink \{$' box/nftables/bcentral.nft
absent_check "nftables: nothing is forwarded to the static uplink list" 'oifname \$uplinks accept|oifname \$uplinks tcp dport 443 accept|oifname \$uplinks masquerade' box/nftables/bcentral.nft
for g in uplink-wifi uplink-none; do
	# The agent's rendered set file applies on top of the ruleset: both in one dry run.
	cat box/nftables/bcentral.nft "box/agent/golden/$g.nft" > "$TMP/$g.nft"
	check "agent $g.nft applies to the ruleset (nft -c -f)" nft -c -f "$TMP/$g.nft"
done
grep_check "agent uplink-wifi.nft: one element, the uplink interface" '^add element inet bcentral uplink \{ "wlan-up" \}$' box/agent/golden/uplink-wifi.nft
absent_check "agent uplink-none.nft: no element at all" '^add element' box/agent/golden/uplink-none.nft
for range in '10\.0\.0\.0/8' '172\.16\.0\.0/12' '192\.168\.0\.0/16' '169\.254\.0\.0/16' '100\.64\.0\.0/10'; do
	check "nftables: $range in the never-forward set" bash -c "sed -n '/^define never_forward/,/}/p' box/nftables/bcentral.nft | grep -q '$range'"
done
grep_check "nftables: the box's own outbound 53/123" 'oifname \$uplinks udp dport \{ 53, 123 \} accept' box/nftables/bcentral.nft
grep_check "nftables: the box's own outbound 53/443" 'oifname \$uplinks tcp dport \{ 53, 443 \} accept' box/nftables/bcentral.nft
# P5-05: outbound port 80 (the plain-HTTP package mirrors) only while box-apt runs.
absent_check "nftables: outbound port 80 is not open on the uplinks" 'oifname \$uplinks tcp dport (80|\{[^}]*[ ,]80[ ,][^}]*\}) accept' box/nftables/bcentral.nft
grep_check "nftables: the apt chain, empty in the file" '^\s*chain apt \{$' box/nftables/bcentral.nft
check "nftables: the apt chain holds no rule" bash -c "[ \"\$(sed -n '/^\tchain apt {\$/,/^\t}\$/p' box/nftables/bcentral.nft | grep -cvE '^\s*(#|chain apt \{\$|\}\$|\$)')\" = 0 ]"
grep_check "nftables: output on the uplinks jumps to the apt chain" '^\s*oifname \$uplinks jump apt$' box/nftables/bcentral.nft
# P5-18: apt-get runs in a transient unit, and the port is the unit's: ExecStartPre opens it,
# ExecStopPost empties the chain however the unit ends (kill -9 of box-apt included: the unit's
# terminal hangs up). The script itself adds no rule and sets no trap.
grep_check "box-apt: the unit's name" '^UNIT=box-apt\.service$' box/bin/box-apt
grep_check "box-apt: nft by its path (a unit has no PATH of the caller's)" '^NFT=/usr/sbin/nft$' box/bin/box-apt
grep_check "box-apt: becomes the systemd-run of the transient unit" '^exec systemd-run --unit="\$UNIT" --description="[^"]*" \\$' box/bin/box-apt
grep_check "box-apt: the unit is waited for and collected, the terminal passed through" '^\s--wait --collect --pty --quiet --same-dir --setenv=DEBIAN_FRONTEND \\$' box/bin/box-apt
grep_check "box-apt: the unit starts from an empty chain" '^\s--property=ExecStartPre="\$NFT flush chain inet bcentral apt" \\$' box/bin/box-apt
grep_check "box-apt: the unit opens port 80 in the apt chain" '^\s--property=ExecStartPre="\$NFT add rule inet bcentral apt tcp dport 80 accept" \\$' box/bin/box-apt
grep_check "box-apt: the unit's ExecStopPost empties the chain" '^\s--property=ExecStopPost="\$NFT flush chain inet bcentral apt" \\$' box/bin/box-apt
grep_check "box-apt: the unit runs apt-get with the arguments" '^\s/usr/bin/apt-get "\$@"$' box/bin/box-apt
grep_check "box-apt: one run at a time" '^flock 9$' box/bin/box-apt
box_apt_outside_the_unit() {
	# Every line of the script that is not a comment and names nft or a rule: the path's
	# definition and the unit's three properties, nothing else.
	local lines
	lines=$(grep -vE '^\s*#' box/bin/box-apt | grep -E 'nft|NFT|add rule|insert rule|add element|flush chain' | grep -vE '^NFT=/usr/sbin/nft$' | grep -vE '^\s--property=Exec(StartPre|StopPost)="\$NFT (flush chain inet bcentral apt|add rule inet bcentral apt tcp dport 80 accept)" \\$')
	if [ -n "$lines" ]; then
		printf '%s\n' "$lines"
		return 1
	fi
	[ "$(grep -c -- '--property=Exec' box/bin/box-apt)" = 3 ]
}
check "box-apt: the script adds no rule outside the unit (three properties, no nft line of its own)" box_apt_outside_the_unit
absent_check "box-apt: no shell trap stands in for the unit" '^\s*trap ' box/bin/box-apt
{
	cat box/nftables/bcentral.nft
	sed -n 's/^\t--property=Exec[A-Za-z]*="\$NFT \(.*\)" \\$/\1/p' box/bin/box-apt
} > "$TMP/apt.nft"
check "box-apt: the unit's three nft commands are read off the script" bash -c "[ \"\$(grep -cE '^(flush chain|add rule) inet bcentral apt' '$TMP/apt.nft')\" = 3 ]"
check "box-apt's rule and its flushes apply to the ruleset (nft -c -f)" nft -c -f "$TMP/apt.nft"
grep_check "provision: box-apt on the admin's PATH" 'for f in box-ssh box-overlay box-eeprom box-factory-reset box-apt box-slot; do' box/provision.sh
# P5-24: provision.sh's own apt-get runs on a live, provisioned box go through box-apt — the
# transient unit owns port 80 there too; the script opens nothing itself and sets no trap.
grep_check "provision: its apt-get runs that fetch go through box-apt on a live box" '^\s*bash "\$SRC/bin/box-apt" "\$@"$' box/provision.sh
absent_check "provision: no apt-get update or install outside apt_net" '^\s*apt-get (update|install)' box/provision.sh
absent_check "provision: no shell trap stands in for box-apt's unit" '^\s*trap ' box/provision.sh
absent_check "provision: the script puts no rule into the firewall itself" '^\s*nft (add|insert|flush|delete) ' box/provision.sh
apt_net_runs() {
	# apt_net as provision.sh defines it, with stand-ins on the PATH that say who ran. $1: the
	# exit code of `nft list chain inet bcentral apt` (0: the chain is there), $2: MODE.
	local dir="$TMP/apt-net"
	rm -rf "$dir"
	mkdir -p "$dir/bin" "$dir/src/bin"
	printf '%s\n' '#!/bin/bash' "exit $1" > "$dir/bin/nft"
	printf '%s\n' '#!/bin/bash' 'echo "apt-get $*"' > "$dir/bin/apt-get"
	printf '%s\n' '#!/bin/bash' 'echo "box-apt $*"' > "$dir/src/bin/box-apt"
	chmod +x "$dir/bin/nft" "$dir/bin/apt-get"
	sed -n '/^apt_net() {$/,/^}$/p' box/provision.sh > "$dir/apt_net.sh"
	echo 'apt_net install -y -q curl' >> "$dir/apt_net.sh"
	env PATH="$dir/bin:$PATH" MODE="$2" SRC="$dir/src" bash "$dir/apt_net.sh"
}
apt_net_is() { [ "$(apt_net_runs "$1" "$2")" = "$3" ]; }
check "provision: on a provisioned live box apt-get runs in box-apt's unit" apt_net_is 0 live "box-apt install -y -q curl"
check "provision: in the build chroot apt-get runs as it is" apt_net_is 0 image "apt-get install -y -q curl"
check "provision: on a root without the firewall's apt chain apt-get runs as it is" apt_net_is 1 live "apt-get install -y -q curl"
grep_check "nftables: every uplink name" '"wlan-up", "eth0", "usb0", "wwan0"' box/nftables/bcentral.nft
grep_check "nftables: SSH chain empty by default" '^\s*chain ssh \{$' box/nftables/bcentral.nft
grep_check "nftables: masquerade from the AP network only, behind the active uplink" 'ip saddr \$ap_net oifname @uplink masquerade' box/nftables/bcentral.nft

echo "NetworkManager keyfiles (P5-05: nmcli --offline reads each as NetworkManager would)"
nm_keyfile_check() {
	# nmcli --offline loads the keyfile from stdin through NetworkManager's own reader, checks the
	# connection and prints it again; no daemon. It refuses a broken file and a property value
	# NetworkManager does not know, but drops a key it does not know without a word — so every
	# line of the file must also come out again, bar the one our files spell out although it is
	# NetworkManager's default (autoconnect=true; a default is not written back). The
	# modification is the id set to itself: nmcli wants one.
	local file=$1 id out line
	id=$(sed -n 's/^id=//p' "$file")
	[ -n "$id" ] || {
		echo "no id= in $file"
		return 1
	}
	out=$(nmcli --offline connection modify connection.id "$id" < "$file") || return 1
	while IFS= read -r line; do
		case "$line" in '' | '#'* | 'autoconnect=true') continue ;; esac
		# A list comes back with its closing semicolon (interface-name=usb*;eth1;enx*;).
		printf '%s\n' "$out" | grep -qxF -e "$line" -e "$line;" || {
			echo "NetworkManager did not keep: $line"
			return 1
		}
	done < "$file"
}
for f in box/agent/golden/box-uplink-wifi.nmconnection box/agent/golden/box-uplink-tether.nmconnection box/agent/golden/box-uplink-lte.nmconnection box/networkmanager/system-connections/box-eth0.nmconnection; do
	check "$f (nmcli --offline, every line kept)" nm_keyfile_check "$f"
done
# The validator bites: a value NetworkManager does not know, a misspelt key, a file that is no keyfile.
sed 's/^method=auto$/method=bogus/' box/agent/golden/box-uplink-wifi.nmconnection > "$TMP/bad-value.nmconnection"
sed 's/^key-mgmt=/key-mgnt=/' box/agent/golden/box-uplink-wifi.nmconnection > "$TMP/bad-key.nmconnection"
sed 's/^\[wifi-security\]$/wifi-security/' box/agent/golden/box-uplink-wifi.nmconnection > "$TMP/bad-file.nmconnection"
nm_keyfile_refused() { ! nm_keyfile_check "$1" > /dev/null 2>&1; }
for bad in bad-value bad-key bad-file; do
	check "keyfile validator refuses $bad" nm_keyfile_refused "$TMP/$bad.nmconnection"
done

echo "caddy"
check "box/caddy/Caddyfile.setup (caddy validate)" env BOX_NAME=box BOX_DOMAIN=bcentral.dk caddy validate --config box/caddy/Caddyfile.setup --adapter caddyfile
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -subj '/CN=gvf.box.bcentral.dk' -days 1 \
	-keyout "$TMP/privkey.pem" -out "$TMP/fullchain.pem" > /dev/null 2>&1
check "box/caddy/Caddyfile.operational (caddy validate, throwaway certificate)" env BOX_NAME=gvf BOX_DOMAIN=bcentral.dk BOX_CERT_DIR="$TMP" caddy validate --config box/caddy/Caddyfile.operational --adapter caddyfile
grep_check "caddy setup: plain HTTP on any host" '^:80 \{$' box/caddy/Caddyfile.setup
grep_check "caddy setup: no automatic HTTPS" '^\s*auto_https off$' box/caddy/Caddyfile.setup
grep_check "caddy operational: the certificate from /data/cert" 'tls \{\$BOX_CERT_DIR:/data/cert\}/fullchain\.pem \{\$BOX_CERT_DIR:/data/cert\}/privkey\.pem' box/caddy/Caddyfile.operational
grep_check "caddy operational: HTTPS for the box name" '^https://\{\$BOX_NAME\}\.box\.\{\$BOX_DOMAIN\} \{$' box/caddy/Caddyfile.operational
for f in box/caddy/Caddyfile.setup box/caddy/Caddyfile.operational; do
	grep_check "$f: proxies the hub with SSE settings" 'flush_interval -1' "$f"
	grep_check "$f: imports the captive sites" '^import captive\.caddy$' "$f"
done

echo "docker compose"
compose_check() {
	docker compose --project-name bcentral --env-file box/compose/check.env \
		-f box/compose/docker-compose.yml -f box/compose/docker-compose.radio.yml config --quiet
}
check "box/compose (docker compose config, with the radio file)" compose_check
rendered="$TMP/compose.yml"
docker compose --project-name bcentral --env-file box/compose/check.env -f box/compose/docker-compose.yml -f box/compose/docker-compose.radio.yml config > "$rendered" 2> /dev/null || true
grep_check "compose: read_only" '^\s*read_only: true$' "$rendered"
grep_check "compose: tmpfs for /tmp" '^\s*- /tmp:size=64m' "$rendered"
grep_check "compose: cap_drop ALL" '^\s*- ALL$' "$rendered"
grep_check "compose: no-new-privileges" '^\s*- no-new-privileges:true$' "$rendered"
grep_check "compose: non-root user" '^\s*user: 10001:10001$' "$rendered"
grep_check "compose: group_add dialout" '^\s*- dialout$' "$rendered"
grep_check "compose: /dev/meshcore passed through" '/dev/meshcore' "$rendered"
grep_check "compose: /data/hub the only writable mount" 'source: /data/hub$' "$rendered"
check "compose: exactly one bind mount" bash -c "[ \"\$(grep -c 'type: bind' '$rendered')\" = 1 ]"
absent_check "compose: no docker socket" 'docker\.sock' "$rendered"
grep_check "compose: restart unless-stopped" '^\s*restart: unless-stopped$' "$rendered"
grep_check "compose: json-file logs with max-size" 'max-size: 10m' "$rendered"
grep_check "compose: never pulls" '^\s*pull_policy: never$' "$rendered"
grep_check "compose: the hub bound to loopback only" 'host_ip: 127\.0\.0\.1$' "$rendered"
grep_check "compose: BCENTRAL_ROLE=box" 'BCENTRAL_ROLE: box$' "$rendered"
grep_check "compose: the radio by its stable name" 'BCENTRAL_RADIO: serial:/dev/meshcore$' "$rendered"
grep_check "compose: the image by the pinned reference" 'image: ghcr\.io/twinoak/bcentral-hub:' "$rendered"
grep_check "compose: a fixed bridge name for nftables" 'com\.docker\.network\.bridge\.name: bcentral0$' "$rendered"
check "box/docker/daemon.json is JSON" python3 -m json.tool box/docker/daemon.json
grep_check "docker daemon: data root on /data" '"data-root": "/data/docker"' box/docker/daemon.json
grep_check "docker daemon: capped logs" '"max-size": "10m"' box/docker/daemon.json
# 2026-12-19, on the real Pi: Docker 29's containerd image store reports a manifest digest as the
# image id, so box-hub-image's pin (the config digest, read from the archive by build.sh) never
# matched and the hub never started. The box keeps the classic image store.
grep_check "docker daemon: the classic image store (the image id is the config digest)" '"containerd-snapshotter": false' box/docker/daemon.json
# 2026-12-19, on the real Pi: docker0 takes the first network of the daemon's pool, so the pool
# must not contain the hub's fixed 172.30.0.0/24 (box/compose/docker-compose.yml), or compose
# cannot create the hub's network.
absent_check "docker daemon: the address pool leaves the hub's 172.30.0.0/24 alone" '"base": "172\.30\.' box/docker/daemon.json
grep_check "compose: hub.env is read raw (the setup hash holds \$)" '^        format: raw$' box/compose/docker-compose.yml
# P5-31's follow-up: Docker's default 10 s would cut the inbox's last try and its report line.
grep_check "compose: the hub's stop grace period is 30 s" '^\s*stop_grace_period: 30s$' "$rendered"
docker_pins_agree() {
	# P5-34: the check image's Docker is the box's (box/check/Dockerfile's ARGs, provision.sh's pins).
	local v a b
	for v in DOCKER_CE_VERSION DOCKER_COMPOSE_PLUGIN_VERSION DOCKER_KEY_FINGERPRINT; do
		a=$(sed -n "s/^$v=//p" box/provision.sh | sed "s/^\${$v-\(.*\)}\$/\1/")
		b=$(sed -n "s/^ARG $v=//p" box/check/Dockerfile)
		if [ -z "$a" ] || [ "$a" != "$b" ]; then
			echo "$v: box/provision.sh '$a', box/check/Dockerfile '$b'"
			return 1
		fi
	done
}
check "check container: docker-ce, its CLI and compose at box/provision.sh's pins, the same key" docker_pins_agree
grep_check "box-hub-image: the archive is verified before the load" '^if ! why=\$\(verify_archive 2>&1\); then$' box/bin/box-hub-image
grep_check "box-hub-image: later boots compare with the record of the verified load" '^RECORD=/data/box/hub-image\.loaded$' box/bin/box-hub-image
absent_check "box-hub-image: Docker's id is never compared with the config digest (the store decides what it is)" '"\$id" !?= "\$BCENTRAL_HUB_IMAGE_ID"' box/bin/box-hub-image

echo "chrony"
check "box/chrony/bcentral.conf (chronyd -p)" chronyd -p -f box/chrony/bcentral.conf
grep_check "chrony: RTC kept in step" '^rtcsync$' box/chrony/bcentral.conf
grep_check "chrony: serves the AP network from the RTC when alone" '^local stratum 10 orphan$' box/chrony/bcentral.conf
grep_check "chrony: the companion's GNSS clock as a SOCK refclock (P4-15)" '^refclock SOCK /run/chrony\.meshcore\.sock refid GNSS precision 1e-1 offset 0 poll 6 filter 1$' box/chrony/bcentral.conf
absent_check "chrony: the GNSS refclock is selectable" 'noselect' box/chrony/bcentral.conf
grep_check "agent: feeds the same socket" '^CHRONY_SOCK = "/run/chrony\.meshcore\.sock"$' box/agent/box_agent.py
grep_check "agent: an unknown fix is believed within 2 s only" '^GNSS_AGREEMENT_SECONDS = 2\.0$' box/agent/box_agent.py

echo "systemd"
systemd_verify() {
	# A staged root with the units and the scripts at their installed paths, so the verifier can
	# check every ExecStart= and the drop-ins against the units they extend.
	local root="$TMP/root" f
	install -d -m 755 "$root/etc/systemd/system" "$root/usr/lib/bcentral/agent" "$root/usr/bin" "$root/usr/sbin"
	for f in box/systemd/*.service box/systemd/*.timer; do
		install -m 644 "$f" "$root/etc/systemd/system/$(basename "$f")"
	done
	for f in box/bin/*; do
		install -m 755 "$f" "$root/usr/lib/bcentral/$(basename "$f")"
	done
	install -m 644 box/agent/*.py "$root/usr/lib/bcentral/agent/"
	install -m 755 box/agent/box-agent box/agent/box-update box/agent/box-backup box/agent/box-display "$root/usr/lib/bcentral/agent/"
	install -m 755 /dev/null "$root/usr/bin/python3"
	systemd-analyze verify --root="$root" --recursive-errors=no --man=no "$root"/etc/systemd/system/box-*.service "$root"/etc/systemd/system/box-*.timer
}
check "box/systemd/*.service and *.timer (systemd-analyze verify, staged root)" systemd_verify
remount_fs_skips_on_overlay() {
	# P5-37: the drop-in against the real unit of the Debian here, and its ExecCondition run as
	# written: exit 1 (skip) when / is an overlay — this container's root is one under Docker —
	# and 0 (run) when it is not.
	local root="$TMP/remount-root" unit=/usr/lib/systemd/system/systemd-remount-fs.service condition want
	install -d -m 755 "$root/usr/lib/systemd/system" "$root/etc/systemd/system/systemd-remount-fs.service.d" "$root/usr/bin" "$root/usr/lib/systemd"
	install -m 644 "$unit" "$root/usr/lib/systemd/system/"
	install -m 644 box/systemd/systemd-remount-fs.service.d/bcentral.conf "$root/etc/systemd/system/systemd-remount-fs.service.d/"
	install -m 755 /usr/bin/findmnt "$root/usr/bin/findmnt"
	install -m 755 /usr/lib/systemd/systemd-remount-fs "$root/usr/lib/systemd/systemd-remount-fs"
	systemd-analyze verify --root="$root" --recursive-errors=no --man=no "$root/usr/lib/systemd/system/systemd-remount-fs.service" || return 1
	condition=$(sed -n 's/^ExecCondition=//p' box/systemd/systemd-remount-fs.service.d/bcentral.conf)
	[ -n "$condition" ] || return 1
	want=0
	[ "$(findmnt --noheadings --output FSTYPE --mountpoint /)" = overlay ] && want=1
	local got=0
	$condition > /dev/null || got=$?
	echo "/ is $(findmnt --noheadings --output FSTYPE --mountpoint /): the condition exits $got (want $want)"
	[ "$got" = "$want" ]
}
check "systemd-remount-fs: skipped on the overlay root, where its remount of / fails, run on the plain root (P5-37)" remount_fs_skips_on_overlay
grep_check "provision: installs the systemd-remount-fs drop-in" 'systemd/systemd-remount-fs\.service\.d/bcentral\.conf" /etc/systemd/system/systemd-remount-fs\.service\.d/bcentral\.conf 644$' box/provision.sh
grep_check "box-cert.timer: daily" '^OnCalendar=\*-\*-\* ' box/systemd/box-cert.timer
grep_check "box-cert.timer: persistent (a box that was off runs it at boot)" '^Persistent=true$' box/systemd/box-cert.timer
grep_check "box-cert.service: runs box-cert run" '^ExecStart=/usr/lib/bcentral/box-cert run$' box/systemd/box-cert.service
grep_check "box-cert-force.service: runs box-cert force (the portal's renew now, P4-18)" '^ExecStart=/usr/lib/bcentral/box-cert force$' box/systemd/box-cert-force.service
grep_check "agent: starts box-cert-force.service on the hub's cert-renew.flag" '^CERT_FORCE_SERVICE = "box-cert-force\.service"$' box/agent/box_agent.py
grep_check "agent: the renew flag is the hub's cert-renew.flag" '^CERT_RENEW_FLAG = HUB_DATA \+ "/cert-renew\.flag"$' box/agent/box_agent.py
absent_check "provision: box-cert-force.service is never enabled" 'enable box-cert-force' box/provision.sh
grep_check "box-cert: lego renews at 30 days" '^RENEW_DAYS=30$' box/bin/box-cert
grep_check "box-cert: EC256 keys, one account per box under /data/lego" '--path "\$LEGO_DIR" --key-type ec256' box/bin/box-cert
absent_check "box-cert: no fixed sleep anywhere (lego's propagation check decides)" '^\s*sleep ' box/bin/box-cert
grep_check "box-cert-hook: renewal.json in the agent's shape" "'\{at: \\\$at, result: \"ok\"\}'" box/bin/box-cert-hook
grep_check "provision: box-cert.timer enabled" 'systemctl enable box-cert\.timer' box/provision.sh
grep_check "watchdog: RuntimeWatchdogSec" '^RuntimeWatchdogSec=15s$' box/systemd/system.conf.d/bcentral.conf
grep_check "journald: persistent on /data with a cap" '^SystemMaxUse=200M$' box/systemd/journald.conf.d/bcentral.conf
grep_check "logind: the power key is the presence button" '^HandlePowerKey=ignore$' box/systemd/logind.conf.d/bcentral.conf
grep_check "box-hostapd: falls back on failure" '^OnFailure=box-fallback\.service$' box/systemd/box-hostapd.service
grep_check "box-presence: runs the Python reader" 'box_presence\.py$' box/systemd/box-presence.service
grep_check "box-agent: runs the agent" '^ExecStart=/usr/lib/bcentral/agent/box-agent$' box/systemd/box-agent.service
grep_check "box-agent: after the network and the firewall" '^After=.*NetworkManager\.service.*nftables\.service' box/systemd/box-agent.service
check "every unit file is referenced by provision.sh" bash -c '
	for u in box/systemd/*.service; do
		n=$(basename "$u" .service)
		case "$n" in box-fallback) continue ;; esac
		grep -q "$n" box/provision.sh || { echo "$n not enabled by provision.sh"; exit 1; }
	done'

echo "python (agent, presence)"
check "python3 syntax (ast.parse; the tree may be read-only)" python3 -c 'import ast, sys
for f in sys.argv[1:]:
    with open(f, encoding="utf-8") as h:
        ast.parse(h.read(), f)' box/agent/box-agent box/agent/box_agent.py box/agent/box_agent_config.py box/agent/box_agent_parse.py box/agent/box_agent_render.py box/agent/box_presence.py box/agent/test_box_agent.py box/agent/box-update box/agent/box_update.py box/agent/test_box_update.py box/agent/box-backup box/agent/box_backup.py box/agent/test_box_backup.py box/agent/box-display box/agent/box_display.py box/agent/box_display_screens.py box/agent/box_epd.py box/agent/box_epd_waveshare_4in26.py box/agent/box_epd_waveshare_5in.py box/agent/box_epd_waveshare_2in9_v2.py box/agent/test_box_display.py
check "python3 -m unittest (the contract's patterns, hostile inputs, goldens, parsers, apply, status, the loop; P5-11: the release list, the decision table, the verifier, the install)" env PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s box/agent -p 'test_*.py' -q
check "agent: no shell=True, no os.system, no string-built command" bash -c "! grep -nE 'shell=True|os\.system|os\.popen|subprocess\.(call|check_output|Popen)\(\"' box/agent/*.py"
check "agent: the full status golden is JSON" python3 -m json.tool box/agent/golden/status-full.json
check "agent: every golden ends with a newline" bash -c 'for f in box/agent/golden/*; do [ "$(tail -c1 "$f" | od -An -c | tr -d " ")" = "\\n" ] || { echo "$f"; exit 1; }; done'
grep_check "provision: the agent installed executable" 'install_file "\$SRC/agent/box-agent" "\$LIB/agent/box-agent" 755' box/provision.sh
grep_check "box-data: /data/box.json is the hub's file" '^ln -sfn hub/box\.json "\$DATA/box\.json"$' box/bin/box-data
grep_check "agent: the driver behind each interface is reported (P4-19)" '"driver": self\.driver_of\(entry\["name"\]\)' box/agent/box_agent.py
grep_check "agent: the driver is read off the sysfs link" 'readlink\(f"\{SYS_NET\}/\{iface\}/device/driver"\)' box/agent/box_agent.py
grep_check "agent golden: the AP's driver" '"driver": "rtw88_8821au"' box/agent/golden/status-full.json
grep_check "agent golden: the uplink's driver" '"driver": "mt76x0u"' box/agent/golden/status-full.json
grep_check "contract: BoxStatus.interfaces[].driver" '^              driver:$' contract/sync-api.openapi.yaml

echo "adversarial (P4-17, docs/threat-model.md: hostile box.json values are refused before rendering)"
# The P4-09 hostile cases and the threat model's own, each through the agent's validator and its
# apply against a fake system: one line per case, from the script itself; a case that got through
# fails the section.
if out=$(env PYTHONDONTWRITEBYTECODE=1 python3 box/check/adversarial.py 2>&1); then
	printf '%s\n' "$out"
else
	printf '%s\n' "$out"
	fail "adversarial: a hostile box.json got through (see the lines above)"
fi

echo "hardware settings (docs/box-hardware.md)"
B=box/boot/bcentral.txt
# P5-32: the built-in wifi is on (the staff AP when no adapter is in the AP port); Bluetooth is off.
absent_check "config.txt: the built-in wifi is not switched off (it may be the AP, P5-32)" '^dtoverlay=disable-wifi' $B
grep_check "config.txt: onboard bluetooth off" '^dtoverlay=disable-bt$' $B
grep_check "config.txt: usb_max_current_enable=1" '^usb_max_current_enable=1$' $B
grep_check "config.txt: PCIe for the NVMe" '^dtparam=pciex1$' $B
grep_check "config.txt: pciex1_gen=3 documented as optional" 'pciex1_gen=3' $B
grep_check "config.txt: watchdog on" '^dtparam=watchdog=on$' $B
grep_check "config.txt: RTC battery trickle charge" '^dtparam=rtc_bbat_vchg=3000000$' $B
grep_check "config.txt: I2C for the UPS HAT" '^dtparam=i2c_arm=on$' $B
grep_check "cmdline: overlay root (raspi-config's mechanism, /data left writable)" '^overlayroot=tmpfs:recurse=0$' box/boot/cmdline-extra.txt
grep_check "cmdline: regulatory domain DK" '^cfg80211\.ieee80211_regdom=DK$' box/boot/cmdline-extra.txt
grep_check "fstab: the data partition by label, fsck'ed" '^LABEL=data  /data  ext4  .* 0  2$' box/fstab
grep_check "udev: wlan-ap by USB port path" 'ENV\{ID_PATH\}=="platform-[0-9a-f]+\.usb-usb-0:[0-9.]+:1\.0", NAME="wlan-ap"' box/udev/70-bcentral-wifi.rules
grep_check "udev: wlan-up by USB port path" 'ENV\{ID_PATH\}=="platform-[0-9a-f]+\.usb-usb-0:[0-9.]+:1\.0", NAME="wlan-up"' box/udev/70-bcentral-wifi.rules
grep_check "udev: the ports are named in a comment" 'labelled "AP"' box/udev/70-bcentral-wifi.rules
check "udev: wlan-ap and wlan-up are different ports" bash -c "[ \"\$(sed -n 's/.*ID_PATH}==\"\([^\"]*\)\".*/\1/p' box/udev/70-bcentral-wifi.rules | sort -u | wc -l)\" = 2 ]"
grep_check "udev: /dev/meshcore by vendor id, no serial" 'ATTRS\{idVendor\}=="[0-9a-f]{4}", ENV\{ID_MM_DEVICE_IGNORE\}="1", SYMLINK\+="meshcore"' box/udev/71-bcentral-meshcore.rules
absent_check "udev: no serial match for the companion" 'ATTRS\{serial\}' box/udev/71-bcentral-meshcore.rules
grep_check "udev: ModemManager ignores the companion's USB device" 'ENV\{DEVTYPE\}=="usb_device".*ENV\{ID_MM_DEVICE_IGNORE\}="1"' box/udev/71-bcentral-meshcore.rules
grep_check "NetworkManager: wlan-ap unmanaged" 'unmanaged-devices=interface-name:wlan-ap' box/networkmanager/conf.d/bcentral.conf
grep_check "NetworkManager: never writes resolv.conf" '^dns=none$' box/networkmanager/conf.d/bcentral.conf
grep_check "NetworkManager: eth0 falls back to link-local (4 is the keyfile's spelling of fallback)" '^link-local=4$' box/networkmanager/system-connections/box-eth0.nmconnection
grep_check "box-hostapd: rfkill unblocked, the built-in radio left blocked unless it is the AP (P5-32)" '^/usr/lib/bcentral/box-ap-radio unblock ' box/bin/box-hostapd
absent_check "box-hostapd: no rfkill unblock of every radio (it would wake the built-in one)" 'rfkill unblock wifi' box/bin/box-hostapd
grep_check "box-hostapd: regulatory domain set" 'iw reg set DK' box/bin/box-hostapd
grep_check "box-hostapd: the built-in radio's own file" '^LIVE_CONF_BUILTIN=/data/box/hostapd-builtin\.conf$' box/bin/box-hostapd
grep_check "box-hostapd: starts after the radio is chosen" '^After=.*box-ap-radio\.service' box/systemd/box-hostapd.service
grep_check "box-agent: starts after the radio is chosen" '^After=.*box-ap-radio\.service' box/systemd/box-agent.service
grep_check "box-ap-radio: a oneshot that runs the choice" '^ExecStart=/usr/lib/bcentral/box-ap-radio choose$' box/systemd/box-ap-radio.service
# P5-37: systemd-udev-settle is deprecated and logged as such at every boot; the units wait for
# what they need themselves (box-ap-radio and box-hostapd for wlan-ap, box-presence for its key).
check "systemd: no unit of the box orders after or pulls in systemd-udev-settle (P5-37)" bash -c "! grep -l 'systemd-udev-settle' box/systemd/*"
grep_check "box-ap-radio: after udev has been told of the boot's devices" '^After=systemd-udev-trigger\.service$' box/systemd/box-ap-radio.service

echo "the built-in wifi (P5-32): named by its path, never an uplink, never NetworkManager's"
# 2026-12-19, on the real Pi: within one udev line the match keys are evaluated before
# IMPORT{builtin}, so ID_PATH is imported on a line of its own and only compared on later ones.
for f in box/udev/70-bcentral-wifi.rules box/udev/72-bcentral-wifi-builtin.rules; do
	grep_check "$f: ID_PATH imported on a line of its own" '^SUBSYSTEM=="net", ACTION=="add", ENV\{DEVTYPE\}=="wlan", IMPORT\{builtin\}="path_id"$' "$f"
	absent_check "$f: no line imports ID_PATH and compares it" 'IMPORT\{builtin\}="path_id".*ENV\{ID_PATH\}==' "$f"
done
W=box/udev/72-bcentral-wifi-builtin.rules
grep_check "udev: the built-in radio is wlan-builtin by its platform path" 'ENV\{ID_PATH\}=="platform-[0-9a-f]+\.mmc", NAME="wlan-builtin"' $W
grep_check "udev: the platform path is to be verified on the real Pi, with the command" 'VERIFY ON THE REAL PI.*|udevadm info -q property /sys/class/net/wlan-builtin' $W
grep_check "udev: the built-in radio is blocked the moment it has its name" 'NAME="wlan-builtin", RUN\+="/usr/lib/bcentral/box-ap-radio quiet"$' $W
absent_check "udev: the built-in radio by its path, never by driver, chipset or MAC" 'DRIVERS|ATTRS\{|ATTR\{address\}|idVendor' $W
absent_check "udev: the built-in rule names no USB port" 'usb-usb' $W
absent_check "udev: the built-in rule never names wlan-ap or wlan-up" 'NAME="wlan-(ap|up)"' $W
absent_check "udev: the USB ports' rule never names the built-in radio" 'wlan-builtin' box/udev/70-bcentral-wifi.rules
check "nftables: the built-in radio is not in the uplink list" bash -c "! grep -E '^define uplinks' box/nftables/bcentral.nft | grep -q wlan-builtin"
grep_check "NetworkManager: the built-in radio is unmanaged" '^unmanaged-devices=.*interface-name:wlan-builtin(;|$)' box/networkmanager/conf.d/bcentral.conf
check "NetworkManager: no profile in the tree names the built-in radio" bash -c "! grep -l wlan-builtin box/networkmanager/system-connections/* box/agent/golden/*.nmconnection"
grep_check "box-uplink: never acts on the built-in radio" '^wlan-ap \| wlan-builtin \| lo ' box/bin/box-uplink
grep_check "agent: the wifi uplink is the UPLINK port's adapter only" '^        return render\.UPLINK_WIFI_INTERFACE$' box/agent/box_agent.py
grep_check "agent: the uplink kind wifi is refused without that adapter" 'if kind == "wifi" and not self\.wifi_adapter_present\(\):' box/agent/box_agent.py
grep_check "agent: the built-in radio's client limit, a named constant" '^BUILTIN_MAX_STA = 8$' box/agent/box_agent_render.py
grep_check "contract: BoxStatus.ap.radio" '^              enum: \[adapter, built-in\]$' contract/sync-api.openapi.yaml
grep_check "contract: BoxStatus.uplink.wifiAdapter" '^            wifiAdapter:$' contract/sync-api.openapi.yaml
grep_check "agent golden: the AP's radio" '"radio": "adapter"' box/agent/golden/status-full.json
ap_radio_case() {
	# box-ap-radio on a fake sysfs, with ip and rfkill as stand-ins that log what they were asked
	# (ip's rename moves the fake interface). $1: the interfaces there at the start (a = the AP
	# adapter, b = the built-in radio, u = the uplink adapter); $2: one that appears 1 s into the
	# wait ("" for none); $3: the choice expected; $4: a pattern the log must hold ("" for none);
	# $5: one it must not.
	local dir="$TMP/ap-radio" out choice
	rm -rf "$dir"
	mkdir -p "$dir/bin" "$dir/net" "$dir/rfkill"
	printf '%s\n' '#!/bin/bash' 'echo "ip $*" >> "$LOG"' \
		'if [ "$1 $2 ${4:-}" = "link set name" ]; then mv "$BOX_AP_SYS_NET/$3" "$BOX_AP_SYS_NET/$5"; fi' > "$dir/bin/ip"
	printf '%s\n' '#!/bin/bash' 'echo "rfkill $*" >> "$LOG"' > "$dir/bin/rfkill"
	chmod +x "$dir/bin/ip" "$dir/bin/rfkill"
	ap_radio_iface() {
		# The interface's radio with an rfkill switch: index 0 the built-in, 1 the AP's, 2 the uplink's.
		local name=$1 index=$2
		mkdir -p "$dir/net/$name/phy80211/rfkill$index" "$dir/rfkill/rfkill$index"
		echo "$index" > "$dir/net/$name/phy80211/rfkill$index/index"
		echo "$index" > "$dir/rfkill/rfkill$index/index"
		echo wlan > "$dir/rfkill/rfkill$index/type"
	}
	ap_radio_add() {
		case "$1" in
		a) ap_radio_iface wlan-ap 1 ;;
		b) ap_radio_iface wlan-builtin 0 ;;
		u) ap_radio_iface wlan-up 2 ;;
		esac
	}
	local c
	for c in $(echo "$1" | grep -o .); do ap_radio_add "$c"; done
	export LOG="$dir/log" BOX_AP_SYS_NET="$dir/net" BOX_AP_SYS_RFKILL="$dir/rfkill" BOX_AP_RADIO_FILE="$dir/ap-radio" BOX_AP_WAIT_SECONDS=3
	: > "$LOG"
	if [ -n "$2" ]; then
		(
			sleep 1
			ap_radio_add "$2"
		) &
	fi
	out=$(PATH="$dir/bin:$PATH" bash box/bin/box-ap-radio choose 2>&1)
	wait
	choice=$(cat "$dir/ap-radio")
	if [ "$choice" != "$3" ]; then
		printf 'chose %s, expected %s\n%s\n' "$choice" "$3" "$out"
		cat "$LOG"
		return 1
	fi
	if [ -n "$4" ] && ! grep -qE -- "$4" "$LOG"; then
		printf 'the log lacks /%s/:\n' "$4"
		cat "$LOG"
		return 1
	fi
	if [ -n "$5" ] && grep -qE -- "$5" "$LOG"; then
		printf 'the log holds /%s/:\n' "$5"
		cat "$LOG"
		return 1
	fi
}
check "box-ap-radio: an adapter in the AP port is the AP; the built-in radio is blocked and down" ap_radio_case ab "" adapter '^rfkill block 0$' 'name wlan-ap'
check "box-ap-radio: an adapter alone is the AP, nothing is blocked" ap_radio_case a "" adapter '' 'rfkill block'
check "box-ap-radio: no adapter: the built-in radio is renamed wlan-ap" ap_radio_case bu "" built-in '^ip link set wlan-builtin name wlan-ap$' 'rfkill'
check "box-ap-radio: neither: none, as before P5-32" ap_radio_case u "" none '' 'ip link set'
check "box-ap-radio: the built-in radio first and the adapter 1 s later: the adapter (the order decides nothing)" ap_radio_case b a adapter '^rfkill block 0$' 'name wlan-ap'
check "box-ap-radio: the adapter first and the built-in radio 1 s later: the adapter" ap_radio_case a b adapter '' 'name wlan-ap'
ap_radio_after() {
	# The choice made, then: the built-in radio's udev rule (quiet) blocks it; a second choice in the
	# same boot changes nothing; box-hostapd's unblock wakes every radio but the built-in one, or
	# the built-in one too once it is wlan-ap.
	local dir="$TMP/ap-radio"
	ap_radio_case au "" adapter '' 'rfkill' || return 1
	ap_radio_add b
	PATH="$dir/bin:$PATH" bash box/bin/box-ap-radio quiet
	grep -qx 'rfkill block 0' "$LOG" || return 1
	: > "$LOG"
	PATH="$dir/bin:$PATH" bash box/bin/box-ap-radio unblock
	[ "$(sort "$LOG" | tr '\n' ' ')" = "rfkill unblock 1 rfkill unblock 2 " ] || { cat "$LOG"; return 1; }
	rm -rf "$dir/net/wlan-ap"
	PATH="$dir/bin:$PATH" bash box/bin/box-ap-radio choose > /dev/null
	[ "$(cat "$dir/ap-radio")" = adapter ] || return 1
	ap_radio_case bu "" built-in '' '' || return 1
	: > "$LOG"
	PATH="$dir/bin:$PATH" bash box/bin/box-ap-radio unblock
	[ "$(sort "$LOG" | tr '\n' ' ')" = "rfkill unblock 0 rfkill unblock 2 " ] || { cat "$LOG"; return 1; }
}
check "box-ap-radio: quiet, a second choice, and box-hostapd's unblock" ap_radio_after
grep_check "sshd: no passwords" '^PasswordAuthentication no$' box/ssh/sshd_config.d/bcentral.conf
grep_check "sshd: no root" '^PermitRootLogin no$' box/ssh/sshd_config.d/bcentral.conf
grep_check "sshd: keys from /data" '^AuthorizedKeysFile /data/ssh/authorized_keys$' box/ssh/sshd_config.d/bcentral.conf
grep_check "sshd: host key on /data" '^HostKey /data/ssh/host/' box/ssh/sshd_config.d/bcentral.conf
grep_check "box-ssh: opens wlan-ap only by default" "iifname '\"wlan-ap\"' tcp dport 22 accept" box/bin/box-ssh
absent_check "box-ssh: never an uplink" 'wlan-up|usb0|wwan0' box/bin/box-ssh
grep_check "provision: SSH disabled" '^\s*for u in ssh ' box/provision.sh
grep_check "provision: sshswitch masked" 'for u in hostapd sshswitch userconfig' box/provision.sh
grep_check "provision: the box user has no password" "usermod --password '\*' box" box/provision.sh
grep_check "provision: no pi user" 'deluser --remove-home pi' box/provision.sh
grep_check "provision: lego preinstalled (P4-11)" '^lego$' box/packages.txt
grep_check "provision: every named package" '^(hostapd|dnsmasq|nftables|caddy|chrony|network-manager|iw|overlayroot)$' box/packages.txt
for p in openssl nvme-cli python3 i2c-tools; do
	grep_check "provision: $p for the agent" "^$p\$" box/packages.txt
done
grep_check "sysctl: forwarding on" '^net\.ipv4\.ip_forward = 1$' box/sysctl/90-bcentral.conf

echo "the trixie base (P4-19: Raspberry Pi OS trixie, kernel 6.18)"
grep_check "pi-gen: the arm64 (trixie 64-bit) branch" '^PI_GEN_BRANCH=arm64$' box/build.sh
grep_check "pi-gen: pinned to a commit" '^PI_GEN_REF=[0-9a-f]{40}$' box/build.sh
check "pi-gen: the pin is named with its date" bash -c "grep -B2 '^PI_GEN_REF=' box/build.sh | grep -qE '20[0-9]{2}-[0-9]{2}-[0-9]{2}'"
grep_check "pi-gen: the build container is Debian trixie" '^PIGEN_BASE_IMAGE=debian:trixie$' box/build.sh
grep_check "pi-gen: RELEASE=trixie" '^RELEASE=trixie$' box/pi-gen/config
grep_check "pi-gen: no cloud-init" '^ENABLE_CLOUD_INIT=0$' box/pi-gen/config
grep_check "pi-gen: the cloud-init sub-stage is skipped" 'touch "\$PIGEN/stage2/04-cloud-init/SKIP"' box/build.sh
grep_check "pi-gen: Pi OS Lite stages plus ours" '^STAGE_LIST="stage0 stage1 stage2 stage-bcentral"$' box/pi-gen/config
grep_check "pi-gen: the data partition is made after export" 'mke2fs .* -L data' box/pi-gen/postrun.sh
grep_check "pi-gen: the container registers qemu-aarch64 itself when the host's entry fails in a chroot" 'arch-test -c "\$probe" arm64' box/pi-gen/run-in-container.sh
absent_check "pi-gen: no qemu-user-static (trixie's image has qemu-user)" 'dpkg-reconfigure qemu-user-static' box/pi-gen/run-in-container.sh
grep_check "provision: refuses a root that is not trixie" '^EXPECTED_CODENAME=trixie$' box/provision.sh
grep_check "provision: Docker's repository by the root's codename" 'https://download.docker.com/linux/debian \$release stable' box/provision.sh
absent_check "provision: no bookworm left" 'bookworm' box/provision.sh
grep_check "provision: trixie's first-boot root resize word removed" "sed -i -E '1 s/ resize\( \|\\$\)/\\\\1/' \"\\\$BOOT/cmdline\.txt\"" box/provision.sh
grep_check "provision: rpi-resize disabled (the box grows its data partition, not the root)" '^\s*for u in ssh rpi-resize ' box/provision.sh
grep_check "provision: Raspberry Pi Connect, cloud-init, net-mods and the USB gadget removed (P5-05)" 'for p in rpi-connect-lite rpi-connect cloud-init rpi-cloud-init-mods raspberrypi-net-mods rpi-usb-gadget; do' box/provision.sh
absent_check "provision: netplan is never purged (Pi's network-manager depends on it)" 'apt-get purge.*netplan|netplan\.io; do' box/provision.sh
grep_check "provision: no netplan YAML describes an interface" '^\s*rm -f /etc/netplan/\*\.yaml$' box/provision.sh
grep_check "provision: no swap (rpi-swap drop-in installed)" 'install_file "\$SRC/rpi/swap\.conf\.d/bcentral\.conf" /etc/rpi/swap\.conf\.d/bcentral\.conf 644' box/provision.sh
grep_check "rpi-swap: Mechanism=none" '^Mechanism=none$' box/rpi/swap.conf.d/bcentral.conf
grep_check "check container: Debian trixie" '^FROM debian:trixie-slim@sha256:[0-9a-f]{64}$' box/check/Dockerfile
grep_check "workflow: the release artefact is an .img.xz" 'img\.xz' .github/workflows/box.yml
grep_check "workflow: the built image is mounted and checked (verify-image.sh)" 'sudo box/verify-image\.sh box/build/out/bcentral-box-\*\.img\.xz "\$\{HUB_IMAGE#\*@\}" \| tee' .github/workflows/box.yml
check "workflow: a failed verify-image.sh fails its step (shell: bash is pipefail)" bash -c "grep -A1 'name: Verify the image' .github/workflows/box.yml | grep -q 'shell: bash'"
grep_check "verify-image: trixie" '^EXPECTED_CODENAME=trixie$' box/verify-image.sh
grep_check "verify-image: kernel 6.18" "^EXPECTED_KERNEL='6\\\\\.18\\\\\.'$" box/verify-image.sh
grep_check "verify-image: both wifi drivers' modules" '^for module in rtw88_8821au mt76x0u; do$' box/verify-image.sh
grep_check "verify-image: both firmware files" '^for fw in rtw88/rtw8821a_fw\.bin mediatek/mt7610u\.bin; do$' box/verify-image.sh

echo "the image under the overlay, and its pins (P5-05)"
# Every boot of the overlay root is a first boot to systemd: no unit may run because of it, and no
# preset pass may enable one.
grep_check "provision: first-boot units are found by their condition" "grep -qE '\^ConditionFirstBoot=\(yes\|true\|on\|1\)\\$' \"\\\$f\"" box/provision.sh
grep_check "provision: each of them is masked" '^\s*done < <\(first_boot_units\)$' box/provision.sh
grep_check "provision: the preset file is installed" 'install_file "\$SRC/systemd/system-preset/00-bcentral\.preset" /etc/systemd/system-preset/00-bcentral\.preset 644' box/provision.sh
check "preset: disable * and nothing else" bash -c "[ \"\$(grep -vE '^\s*(#|\$)' box/systemd/system-preset/00-bcentral.preset)\" = 'disable *' ]"
grep_check "verify-image: finds the first-boot units in the image" "ConditionFirstBoot=" box/verify-image.sh
grep_check "verify-image: a first boot's preset pass on a copy adds nothing" 'systemctl --root="\$SIM" preset-all --preset-mode=enable-only' box/verify-image.sh
grep_check "verify-image: no swap in fstab" "absent_check \"fstab: no swap line\"" box/verify-image.sh
grep_check "verify-image: the two removed packages" '^ABSENT=\(.*raspberrypi-net-mods rpi-usb-gadget\)$' box/verify-image.sh
grep_check "agent: swap as a number in the status (swapon --show as a check)" '^SWAPS_FILE = "/proc/swaps"$' box/agent/box_agent.py
grep_check "agent golden: no swap" '"swapBytes": 0,' box/agent/golden/status-full.json
# The pins: Docker's two packages by full version, the kernel package by full version, compose's
# floor; the same strings in box/build.md.
grep_check "provision: docker-ce pinned" '^DOCKER_CE_VERSION=\$\{DOCKER_CE_VERSION-5:29\.10\.1-1~debian\.13~trixie\}$' box/provision.sh
grep_check "provision: docker-compose-plugin pinned" '^DOCKER_COMPOSE_PLUGIN_VERSION=\$\{DOCKER_COMPOSE_PLUGIN_VERSION-5\.8\.1-1~debian\.13~trixie\}$' box/provision.sh
grep_check "provision: the kernel package version pinned" '^KERNEL_PACKAGE_VERSION=\$\{KERNEL_PACKAGE_VERSION-1:6\.18\.[0-9]+-[0-9]+\+rpt[0-9]+\}$' box/provision.sh
grep_check "provision: compose 2.24 or newer is asserted" '^COMPOSE_MIN_VERSION=2\.24$' box/provision.sh
grep_check "provision: the assertion compares the installed version" 'dpkg --compare-versions "\$\{v:-0\}" ge "\$COMPOSE_MIN_VERSION"' box/provision.sh
pins_agree() {
	# Each pin of provision.sh is in build.md, verbatim; the compose pin is at or over the floor.
	local name value floor
	for name in DOCKER_CE_VERSION DOCKER_COMPOSE_PLUGIN_VERSION KERNEL_PACKAGE_VERSION; do
		value=$(sed -n "s/^$name=\${$name-\(.*\)}\$/\1/p" box/provision.sh)
		[ -n "$value" ] || {
			echo "$name has no default in box/provision.sh"
			return 1
		}
		grep -qF -- "$value" box/build.md || {
			echo "$name=$value is not in box/build.md"
			return 1
		}
	done
	floor=$(sed -n 's/^COMPOSE_MIN_VERSION=//p' box/provision.sh)
	value=$(sed -n 's/^DOCKER_COMPOSE_PLUGIN_VERSION=${DOCKER_COMPOSE_PLUGIN_VERSION-\(.*\)}$/\1/p' box/provision.sh)
	dpkg --compare-versions "$value" ge "$floor" || {
		echo "the compose pin $value is under $floor"
		return 1
	}
}
check "pins: provision.sh and build.md agree; the compose pin is 2.24 or newer" pins_agree
grep_check "verify-image: the pins are read from provision.sh and compared with the image" '^pin\(\) \{$' box/verify-image.sh

echo "the pins are held, the root carries less (P5-33)"
# pi-gen's export step runs apt-get dist-upgrade after the box's stage: the first Release run's image
# came out with Docker 29.10.2 for a pin of 29.10.1. The pinned packages are held (dpkg's own
# selection), released by provision.sh only for its own pinned install.
grep_check "provision: the pinned packages are held" '^\s*apt-mark hold "\$\{held\[@\]\}" > /dev/null$' box/provision.sh
grep_check "provision: the versioned kernels are held with the two kernel packages" "dpkg-query -W -f '\\$\\{db:Status-Status\\} \\$\\{Package\\}\\\\n' 'linux-image-\\*'" box/provision.sh
grep_check "provision: Docker's holds are released only for the pinned install" '^\s*apt-mark unhold "\$p" > /dev/null$' box/provision.sh
pin_steps_in_order() {
	# The calls in packages(), in file order: release, the pinned install, check, hold, slim.
	local order
	order=$(grep -oE '^\s*(unhold_pins|check_pins|hold_pins|slim)$|^\s*"docker-ce\$\{DOCKER_CE_VERSION' box/provision.sh | tr -d '\t "' | sed 's/\${DOCKER_CE_VERSION$//' | tr '\n' ' ')
	[ "$order" = 'unhold_pins docker-ce check_pins hold_pins slim ' ] || {
		echo "$order"
		return 1
	}
}
check "provision: unhold, the pinned install, then check, hold and slim" pin_steps_in_order
grep_check "provision: Docker's packages are checked against their pins" 'the box is pinned to \$DOCKER_CE_VERSION' box/provision.sh
grep_check "verify-image: dpkg's held packages count as installed" "\\\$0 ~ /\\^Status: \\(install\\|hold\\) ok installed\\\$/" box/verify-image.sh
grep_check "verify-image: every pinned package is held" 'pass "\$p held"' box/verify-image.sh
grep_check "box-apt: a command is held against the holds before it runs" '^held_guard "\$@" \|\| exit 1$' box/bin/box-apt
held_guard_runs() {
	# held_guard as box-apt defines it, with apt-mark and apt-get stand-ins: $1 the held packages
	# (one per line), $2 what `apt-get -s` prints; the rest are box-apt's arguments. A stand-in
	# apt-get that is asked for anything but a simulation fails the test.
	local dir="$TMP/held-guard" held=$1 sim=$2
	shift 2
	rm -rf "$dir"
	mkdir -p "$dir/bin"
	printf '%s\n' "$held" > "$dir/held"
	printf '%s\n' "$sim" > "$dir/sim"
	printf '%s\n' '#!/bin/bash' "[ \"\$1\" = showhold ] && grep . '$dir/held'; exit 0" > "$dir/bin/apt-mark"
	printf '%s\n' '#!/bin/bash' "[ \"\$1\" = -s ] || exit 99" "cat '$dir/sim'" > "$dir/bin/apt-get"
	chmod +x "$dir/bin/apt-mark" "$dir/bin/apt-get"
	{
		echo 'log() { echo "box-apt: $*" >&2; }'
		sed -n '/^held_guard() {$/,/^}$/p' box/bin/box-apt
		echo 'held_guard "$@"'
	} > "$dir/guard.sh"
	env PATH="$dir/bin:$PATH" bash "$dir/guard.sh" "$@"
}
held_guard_is() {
	# held_guard_is <0|1> <held> <simulation> <arguments...>
	local want=$1 rc=0
	shift
	held_guard_runs "$@" > "$TMP/held-guard.out" 2>&1 || rc=$?
	[ "$rc" = "$want" ] || {
		cat "$TMP/held-guard.out"
		return 1
	}
}
HELD=$'docker-ce\ndocker-ce-cli\nlinux-image-rpi-2712'
check "box-apt: an upgrade that leaves the holds alone runs" held_guard_is 0 "$HELD" 'Inst curl [8.14.1-2] (8.14.1-2+deb13u1 Debian-Security:13/stable-security [arm64])' upgrade -y
check "box-apt: an install that would move a held package is refused" held_guard_is 1 "$HELD" 'Inst docker-ce [5:29.10.1-1~debian.13~trixie] (5:29.10.2-1~debian.13~trixie Docker CE:trixie [arm64])' install -y docker-ce=5:29.10.2-1~debian.13~trixie
check "box-apt: a removal of a held package is refused" held_guard_is 1 "$HELD" 'Remv docker-ce-cli [5:29.10.1-1~debian.13~trixie]' remove docker-ce-cli
check "box-apt: a purge that takes a held kernel along is refused" held_guard_is 1 "$HELD" $'Purg raspi-firmware [1:1.20251201-1]\nPurg linux-image-rpi-2712:arm64 [1:6.18.65-1+rpt1]' purge raspi-firmware
check "box-apt: --allow-change-held-packages is refused" held_guard_is 1 "$HELD" '' install --allow-change-held-packages docker-ce
check "box-apt: APT::Ignore-Hold is refused" held_guard_is 1 "$HELD" '' -o APT::Ignore-Hold=true dist-upgrade
check "box-apt: update is not simulated (it moves no package)" held_guard_is 0 "$HELD" '' update
check "box-apt: an -o value is not taken for the command" held_guard_is 0 "$HELD" 'Inst jq (1.7.1-6 Debian:13 [arm64])' -o Debug::NoLocking=1 install jq
check "box-apt: with nothing held nothing is simulated" held_guard_is 0 '' '' install docker-ce=5:29.10.2-1~debian.13~trixie
held_guard_names_it() {
	if held_guard_runs "$HELD" 'Inst docker-ce [1] (2 x [arm64])' install docker-ce > "$TMP/held-guard.out" 2>&1; then
		return 1
	fi
	grep -q "'apt-get install docker-ce' would move the held package(s) docker-ce; refused" "$TMP/held-guard.out"
}
check "box-apt: the refusal names the command and the held package" held_guard_names_it
# The hub image is carried gzip-compressed: docker load reads gzip itself (P5-33).
grep_check "stage: the hub archive goes into the root gzip-compressed" '^gzip -n -6 -c "\$\{FILES\}/hub-image\.tar" > "\$\{ROOTFS_DIR\}/var/lib/bcentral/hub-image\.tar\.gz"$' box/pi-gen/stage-bcentral/00-install/00-run.sh
absent_check "stage: no uncompressed hub archive in the root" 'install .*hub-image\.tar"' box/pi-gen/stage-bcentral/00-install/00-run.sh
grep_check "box-hub-image: loads the compressed archive" '^ARCHIVE=/var/lib/bcentral/hub-image\.tar\.gz$' box/bin/box-hub-image
grep_check "verify-image: the compressed archive is the image image.env names" "the archive's config is image.env's BCENTRAL_HUB_IMAGE_ID" box/verify-image.sh
# No documentation but the copyright files, no manual pages, no translations, no apt caches.
grep_check "slim: copyright files stay" '^path-include=/usr/share/doc/\*/copyright$' box/dpkg/dpkg.cfg.d/bcentral-slim
for p in '/usr/share/doc/\*' '/usr/share/man/\*' '/usr/share/info/\*' '/usr/share/locale/\*'; do
	grep_check "slim: dpkg leaves out $p" "^path-exclude=$p\$" box/dpkg/dpkg.cfg.d/bcentral-slim
done
grep_check "provision: the dpkg file is installed" 'install_file "\$SRC/dpkg/dpkg\.cfg\.d/bcentral-slim" /etc/dpkg/dpkg\.cfg\.d/bcentral-slim 644' box/provision.sh
grep_check "provision: apt's binary caches are removed" '^\s*rm -f /var/cache/apt/pkgcache\.bin /var/cache/apt/srcpkgcache\.bin$' box/provision.sh
grep_check "provision: the package lists are removed" '^\s*find /var/lib/apt/lists -mindepth 1 -maxdepth 1 -type f -delete$' box/provision.sh
grep_check "provision: documentation goes, copyright files stay" "^\s*find /usr/share/doc -mindepth 2 \\\\\( -type f -o -type l \\\\\) ! -name copyright -delete$" box/provision.sh
grep_check "verify-image: the root's 15 largest directories are printed" 'du -x --apparent-size -m --max-depth=3 "\$MNT"' box/verify-image.sh
grep_check "compose: the feature the floor is for (env_file required: false)" 'required: false' box/compose/docker-compose.yml

echo "the agent's loop, the LED and the settings file (P5-05)"
grep_check "agent: the uplink reconciled every 60 s" '^RECONCILE_SECONDS = 60$' box/agent/box_agent.py
grep_check "agent: the reconcile never waits on nmcli" '^RECONCILE_UP_WAIT_SECONDS = 0$' box/agent/box_agent.py
grep_check "agent: nmcli up only on a profile that is not active" '^\s*if chosen is not None and chosen not in active:$' box/agent/box_agent.py
grep_check "agent golden: the reconcile counter with its reason" '"reconcileCount": 1,' box/agent/golden/status-full.json
grep_check "agent: the settings file" '^AGENT_ENV = DATA \+ "/box/agent\.env"$' box/agent/box_agent.py
grep_check "box-data: agent.env written once with the default" '^\s*echo "BOX_POWER_OFF_PERCENT=10"$' box/bin/box-data
absent_check "agent golden: box.env holds no setting of the agent" 'BOX_POWER_OFF_PERCENT' box/agent/golden/box.env.golden
grep_check "agent: BOX_ACME_EMAIL is the certificate's" '"BOX_ACME_EMAIL"' box/agent/box_agent_render.py
grep_check "agent: the scan only with a client on the AP" 'ap\.get\("clients"\)|\["clients"\]' box/agent/box_agent.py
grep_check "box-led: reads the agent's word" "jq -r '\.led // \"setup\"' \"\\\$STATUS\"" box/bin/box-led
check "box-led: reads no other field of the status" bash -c "[ \"\$(grep -c 'jq ' box/bin/box-led)\" = 1 ] && ! grep -nE '\.(mode|presence|power|cert|uplink)\b' box/bin/box-led | grep -v '^[0-9]*:#' | grep -q ."
led_words() {
	# The agent's tuple, the contract's enum and box-led's patterns: the same eight words.
	local a c l
	a=$(sed -n 's/^LED_STATES = (\(.*\))$/\1/p' box/agent/box_agent.py | tr -d '" ' | tr ',' '\n' | sort)
	c=$(sed -n '/^        led:$/,/^          description:/s/^          enum: \[\(.*\)\]$/\1/p' contract/sync-api.openapi.yaml | tr -d ' ' | tr ',' '\n' | sort)
	l=$(sed -n 's/^\t\([a-z_]*\)) echo "[01]*" ;;$/\1/p' box/bin/box-led | sort)
	if [ -z "$a" ] || [ "$a" != "$c" ] || [ "$a" != "$l" ] || [ "$(printf '%s\n' "$a" | wc -l)" != 8 ]; then
		printf 'agent:\n%s\ncontract:\n%s\nbox-led:\n%s\n' "$a" "$c" "$l"
		return 1
	fi
}
check "LED: the agent, the contract and box-led name the same eight words" led_words
grep_check "contract: BoxStatus.uplink.reconcileCount" '^            reconcileCount:$' contract/sync-api.openapi.yaml
grep_check "contract: BoxStatus.system.swapBytes" '^            swapBytes:$' contract/sync-api.openapi.yaml
check "box_presence.py: no shebang (run by python3 from its unit, mode 644 like the agent's modules)" bash -c "! head -1 box/agent/box_presence.py | grep -q '^#!'"
echo "the agent, second round (P5-18)"
grep_check "agent: the firewall's live uplink set is asked for as JSON" '^NFT_LIST_UPLINK_SET = \["nft", "-j", "list", "set", \*NFT_UPLINK_SET\]$' box/agent/box_agent.py
grep_check "agent: the set is the firewall file's" '^NFT_UPLINK_SET = \(\*render\.NFT_TABLE\.split\(\), render\.NFT_UPLINK_SET\)$' box/agent/box_agent.py
grep_check "nftables: the set the agent asks for" '^\sset uplink \{$' box/nftables/bcentral.nft
grep_check "agent: a differing set is a counted round named 'firewall set'" 'actions\.append\(f"firewall set: held ' box/agent/box_agent.py
check "agent: nft's answer is parsed as JSON, never matched as text" bash -c "grep -q 'json.loads' box/agent/box_agent_parse.py && sed -n '/^def nft_set_elements/,/^def /p' box/agent/box_agent_parse.py | grep -q 'json\.loads' && ! sed -n '/^def nft_set_elements/,/^def /p' box/agent/box_agent_parse.py | grep -qE 're\.(search|match|findall)'"
grep_check "agent: chronyc once for sources and tracking" '^CHRONYC = \["chronyc", "-c", "-m", "sources", "tracking"\]$' box/agent/box_agent.py
check "agent: chronyc is run through that one command only" bash -c "[ \"\$(grep -c '\"chronyc\"' box/agent/box_agent.py)\" = 1 ] && grep -q 'self\.system\.run(CHRONYC)' box/agent/box_agent.py"
check "agent: the LED's word is watched on every tick, before the interval" bash -c "sed -n '/^    def tick/,/^    def /p' box/agent/box_agent.py | grep -n 'self\.watch_led(now)\|>= STATUS_SECONDS' | cut -d: -f2- | tr -s ' ' | tr '\n' '|' | grep -q '^ self\.watch_led(now)| if now - self\.last_status_at >= STATUS_SECONDS:|\$'"
check "agent: the word unknown is no fix" bash -c "! grep -nE 'gnssFix.*\"unknown\"|\"unknown\".*gnssFix' box/agent/box_agent_parse.py box/agent/box_agent.py | grep -v '^[^:]*:[0-9]*:\s*#' | grep -q ."
grep_check "agent: the display's rotations" '^DISPLAY_ROTATIONS = \(0, 180\)$' box/agent/box_agent_config.py
grep_check "agent: the display's languages" '^DISPLAY_LANGUAGES = \("da", "en"\)$' box/agent/box_agent_config.py
check "contract: BoxConfig.display.language is da or en, default da" bash -c "grep -A3 '^            language:\$' contract/sync-api.openapi.yaml | tr -d '\r' | tr '\n' '|' | grep -q '^            language:|              type: string|              enum: \[da, en\]|              default: da|\$'"
check "contract: BoxConfig.display.rotation is 0 or 180, default 0" bash -c "grep -A3 '^            rotation:\$' contract/sync-api.openapi.yaml | tr -d '\r' | tr '\n' '|' | grep -q '^            rotation:|              type: integer|              enum: \[0, 180\]|              default: 0|\$'"
check "drivers: all three turn the finished picture just before the RAM is packed" bash -c "grep -q 'turned(image.convert(\"1\"), self.rotation)' box/agent/box_epd_waveshare_4in26.py && grep -q 'turned(image.convert(\"1\"), self.rotation)' box/agent/box_epd_waveshare_5in.py && grep -q 'turned(image.convert(\"1\"), self.rotation)' box/agent/box_epd_waveshare_2in9_v2.py"
agent_modules() {
	# provision.sh installs the agent's modules by name: every module in the tree, no test.
	local listed tree
	listed=$(sed -n '/^AGENT_MODULES=($/,/^)$/s/^\t\(.*\.py\)$/\1/p' box/provision.sh | sort)
	tree=$(find box/agent -maxdepth 1 -name '*.py' ! -name 'test_*' -printf '%f\n' | sort)
	if [ -z "$listed" ] || [ "$listed" != "$tree" ] || printf '%s\n' "$listed" | grep -q '^test_'; then
		printf 'provision.sh:\n%s\nbox/agent:\n%s\n' "$listed" "$tree"
		return 1
	fi
}
check "provision: AGENT_MODULES is every module of the agent and no test" agent_modules
grep_check "provision: the modules are installed from the list" '^\sfor f in "\$\{AGENT_MODULES\[@\]\}"; do$' box/provision.sh
absent_check "provision: no glob over the agent's directory" 'agent/\*\.py|agent/\*' box/provision.sh
grep_check "provision: a test file an earlier run left is removed" "^\sfind \"\\\$LIB\" -name 'test_\*\.py' -delete\$" box/provision.sh
grep_check "verify-image: no test_*.py under /usr/lib/bcentral" "find \"\\\$MNT/usr/lib/bcentral\" -name 'test_\*\.py'" box/verify-image.sh
grep_check "verify-image: test code fails the image" 'fail "test code in the image: \$tests_found"' box/verify-image.sh

echo "updates (P5-11: two slots, the signed bundle, the trial boot)"
# The verifier: one cosign, pinned in three places that must agree — the workflow that signs, the
# image that verifies (provision.sh, by the binary's SHA-256) and this container.
cosign_pins() {
	local workflow image container
	workflow=$(sed -n 's/^ *cosign-release: //p' .github/workflows/release.yml | sort -u)
	image=$(sed -n 's/^COSIGN_VERSION=//p' box/provision.sh)
	container=$(sed -n 's|^COPY --from=ghcr\.io/sigstore/cosign/cosign:\(v[0-9.]*\)@sha256:[0-9a-f]\{64\} .*|\1|p' box/check/Dockerfile)
	if [ -z "$workflow" ] || [ "$workflow" != "$image" ] || [ "$workflow" != "$container" ]; then
		echo "release.yml signs with '$workflow', provision.sh installs '$image', box/check/Dockerfile carries '$container'"
		return 1
	fi
	cosign version 2>&1 | grep -qE "^GitVersion: +$workflow\$" || {
		echo "the cosign on the PATH is not $workflow:"
		cosign version 2>&1 | grep GitVersion
		return 1
	}
}
check "cosign: the workflow, the image and this container use one version" cosign_pins
grep_check "provision: cosign pinned by the arm64 binary's SHA-256" '^COSIGN_SHA256_ARM64=[0-9a-f]{64}$' box/provision.sh
grep_check "provision: a cosign with another hash fails the build" 'does not have the pinned SHA-256' box/provision.sh
grep_check "provision: cosign over https only" "curl -fsSL --proto '=https' --tlsv1\.2 -o \"\\\$tmp\" \"https://github\.com/sigstore/cosign/releases/download/\\\$COSIGN_VERSION/cosign-linux-\\\$arch\"" box/provision.sh
verifier_tests() {
	# The real cosign against the real signature (box/agent/fixtures): none of the seven may be
	# skipped (the seventh, P5-19: with no road to the trust root, cosign's words name it).
	local out
	out=$(cd box/agent && env PYTHONDONTWRITEBYTECODE=1 python3 -m unittest -v test_box_update.Verifier 2>&1) || {
		printf '%s\n' "$out"
		return 1
	}
	if ! printf '%s\n' "$out" | grep -q '^Ran 7 tests' || printf '%s\n' "$out" | grep -q 'skipped'; then
		printf '%s\n' "$out"
		return 1
	fi
}
check "verifier: a signed blob verifies; wrong identity, wrong tag, changed byte, missing signature, no log entry are refused; no trust root is said as that" verifier_tests
grep_check "agent: the signer is the repository's release workflow on the tag" 'return f"\{GITHUB\}/\{repository\}/\.github/workflows/\{RELEASE_WORKFLOW\}@refs/tags/\{tag\}"$' box/agent/box_update.py
grep_check "agent: the issuer is GitHub Actions'" '^OIDC_ISSUER = "https://token\.actions\.githubusercontent\.com"$' box/agent/box_update.py
check "agent: the workflow it trusts is the one in this repository" bash -c '[ -f ".github/workflows/$(sed -n "s/^RELEASE_WORKFLOW = \"\(.*\)\"$/\1/p" box/agent/box_update.py)" ]'
absent_check "agent: cosign is never told to skip a check" '"--insecure|-regexp"|--private-infrastructure' box/agent/box_update.py
grep_check "agent: the release list at most once an hour" '^CHECK_SECONDS = 3600$' box/agent/box_update.py
grep_check "agent: the default repository" '^DEFAULT_REPOSITORY = "twinoak/twinoak\.bcentral"$' box/agent/box_update.py
absent_check "agent: no credentials are ever sent to GitHub" 'Authorization|GITHUB_TOKEN|GH_TOKEN' box/agent/box_update.py
grep_check "agent: the trial is one boot (the bootloader's one-shot flag)" '\["systemctl", "reboot", "--reboot-argument=0 tryboot"\]' box/agent/box_update.py
grep_check "agent: the store is backed up right before the reboot" '\["docker", "exec", HUB_CONTAINER, "dotnet", "bcentral\.dll", "backup"\]' box/agent/box_update.py
grep_check "box-update.service: runs the install" '^ExecStart=/usr/lib/bcentral/agent/box-update install$' box/systemd/box-update.service
grep_check "box-update-check.service: runs the check" '^ExecStart=/usr/lib/bcentral/agent/box-update check$' box/systemd/box-update-check.service
check "box-update and box-update-check: no [Install], no timer (the agent starts them)" bash -c '! grep -l "^\[Install\]" box/systemd/box-update.service box/systemd/box-update-check.service && ! ls box/systemd/box-update*.timer 2> /dev/null | grep -q .'
absent_check "provision: neither is ever enabled" 'enable box-update(-check)?\.service' box/provision.sh
grep_check "provision: the commit unit is enabled" '^\s*systemctl enable box-update-commit\.service ' box/provision.sh
grep_check "box-update-commit.service: after the hub and the agent" '^After=.*box-hub\.service box-agent\.service$' box/systemd/box-update-commit.service
grep_check "box-update-commit: five minutes" '^WAIT_SECONDS=\$\{BOX_COMMIT_WAIT_SECONDS:-300\}$' box/bin/box-update-commit
grep_check "box-data: /data/update is root's" '^install -d -m 700 -o root -g root "\$DATA/update"$' box/bin/box-data
grep_check "fstab: the slot's root by partition label" '^PARTLABEL=root-a  /  ' box/fstab
grep_check "fstab: the slot's boot partition by partition label" '^PARTLABEL=boot-a  /boot/firmware  ' box/fstab
grep_check "fstab: the bootloader's partition read-only" '^PARTLABEL=autoboot  /boot/autoboot  vfat  ro,' box/fstab
grep_check "provision: the image's root is slot a, by label" "sed -i '1 s/root=ROOTDEV/root=PARTLABEL=root-a/' \"\\\$BOOT/cmdline\.txt\"" box/provision.sh
grep_check "build: box/ goes into the image as git tracks it, nothing untracked (P5-37)" "^git -C \"\\\$REPO\" ls-files -z -- box ':!:box/build' ':!:box/pi-gen' \\| while IFS= read -r -d '' path; do$" box/build.sh
absent_check "build: no copy of box/ by find (it took __pycache__ along)" 'find \. -mindepth 1 -maxdepth 1 ! -name build' box/build.sh
grep_check "build: the store schema version goes into the image" '^\s*BCENTRAL_HUB_SCHEMA_VERSION=\$schema_version$' box/build.sh
grep_check "workflow: the bundle and its manifest are kept with the image" '^\s*box/build/out/bcentral-box-\*\.update\.tar$' .github/workflows/box.yml
grep_check "release: the update bundle is signed" '^\s*cosign sign-blob --yes --bundle "\$bundle\.sigstore\.json" "\$bundle"$' .github/workflows/release.yml
grep_check "release: and verified as a box will verify it (identity, issuer, repository, tag)" '^\s*cosign verify-blob --bundle "\$bundle\.sigstore\.json" --certificate-identity "\$IDENTITY" --certificate-oidc-issuer "\$ISSUER" --certificate-github-workflow-repository "\$GITHUB_REPOSITORY" --certificate-github-workflow-ref "\$GITHUB_REF" "\$bundle"$' .github/workflows/release.yml
grep_check "release: the identity is this workflow on the tag" '^\s*IDENTITY: \$\{\{ github\.server_url \}\}/\$\{\{ github\.workflow_ref \}\}$' .github/workflows/release.yml

# The slots, against a fake bootloader directory: the command line, autoboot.txt and the device
# tree are files under $TMP.
SLOTS="$TMP/slots"
mkdir -p "$SLOTS/autoboot" "$SLOTS/dt" "$SLOTS/by-partlabel"
slot() {
	env BOX_SLOT_CMDLINE="$SLOTS/cmdline" BOX_SLOT_AUTOBOOT_DIR="$SLOTS/autoboot" BOX_SLOT_DEVICE_TREE="$SLOTS/dt" BOX_SLOT_PARTLABEL_DIR="$SLOTS/by-partlabel" bash box/bin/box-slot "$@"
}
slot_is() {
	# slot_is <expected output> <box-slot arguments…>
	local want=$1 got
	shift
	got=$(slot "$@" 2>&1) || {
		echo "box-slot $* failed: $got"
		return 1
	}
	[ "$got" = "$want" ] || {
		echo "box-slot $*: '$got', expected '$want'"
		return 1
	}
}
slot_fails() {
	! slot "$@" > /dev/null 2>&1
}
echo "console=serial0,115200 console=tty1 root=PARTLABEL=root-a rootfstype=ext4 rootwait overlayroot=tmpfs:recurse=0" > "$SLOTS/cmdline"
slot autoboot a > "$SLOTS/autoboot/autoboot.txt"
check "box-slot: autoboot.txt for slot a is the bootloader's A/B file" bash -c "[ \"\$(cat '$SLOTS/autoboot/autoboot.txt')\" = \"\$(printf '[all]\ntryboot_a_b=1\nboot_partition=2\n[tryboot]\nboot_partition=3')\" ]"
check "box-slot: the running slot is read off the kernel command line" slot_is a current
check "box-slot: the default slot is read off autoboot.txt" slot_is a default
check "box-slot: the other slot" slot_is b other
check "box-slot: a boot from the default slot is no trial" slot_fails trial
check "box-slot: the partitions of slot b, by label" slot_is "$SLOTS/by-partlabel/boot-b
$SLOTS/by-partlabel/root-b" devices b
check "box-slot: no slot c" slot_fails devices c
check "box-slot: the tryboot flag is unknown without a device tree" slot_is unknown tryboot-flag
printf '\000\000\000\001' > "$SLOTS/dt/tryboot"
check "box-slot: the tryboot flag is a 32-bit big-endian 1" slot_is 1 tryboot-flag
printf '\000\000\000\000' > "$SLOTS/dt/tryboot"
check "box-slot: … or 0" slot_is 0 tryboot-flag
check "box-slot: a commit on the default slot changes nothing" bash -c "$(declare -f slot); SLOTS='$SLOTS'; before=\$(cat \"\$SLOTS/autoboot/autoboot.txt\"); slot commit > /dev/null && [ \"\$(cat \"\$SLOTS/autoboot/autoboot.txt\")\" = \"\$before\" ]"
# The trial: the bootloader took [tryboot], so the kernel runs from slot b while [all] still says a.
sed -i 's/root-a/root-b/' "$SLOTS/cmdline"
check "box-slot: running b with a as the default is a trial" slot trial
check "box-slot: the default is still a (a reset now returns to it)" slot_is a default
check "box-slot: commit makes the running slot the default" slot commit
check "box-slot: autoboot.txt now boots 3 and tries 2" bash -c "$(declare -f slot); SLOTS='$SLOTS'; [ \"\$(cat \"\$SLOTS/autoboot/autoboot.txt\")\" = \"\$(slot autoboot b)\" ] && grep -qx 'boot_partition=3' \"\$SLOTS/autoboot/autoboot.txt\""
check "box-slot: the commit left no half-written file" bash -c "[ \"\$(ls -A '$SLOTS/autoboot')\" = autoboot.txt ]"
check "box-slot: after the commit the boot is no trial" slot_fails trial
printf '[all]\r\ntryboot_a_b=1\r\nboot_partition=2\r\n[tryboot]\r\nboot_partition=3\r\n' > "$SLOTS/autoboot/autoboot.txt"
check "box-slot: an autoboot.txt saved with CRLF is read all the same" slot_is a default
printf '[tryboot]\nboot_partition=3\n[all]\ntryboot_a_b=1\n' > "$SLOTS/autoboot/autoboot.txt"
check "box-slot: an autoboot.txt that names no default is an error, never a guess" slot_fails default
echo "console=tty1 root=PARTUUID=0a1b2c3d-02 rootwait" > "$SLOTS/cmdline"
check "box-slot: an image that is not A/B has no slot" slot_fails current
check "box-slot: … and no other slot to install into" slot_fails other

# The commit unit, against the same fake bootloader directory, a fake curl for /healthz and a
# file for the reboot.
COMMIT="$TMP/commit"
mkdir -p "$COMMIT/bin" "$COMMIT/hub"
cat > "$COMMIT/bin/curl" << 'FAKE_CURL'
#!/bin/bash
# A fake curl for box/check.sh: answers /healthz with the content of $FAKE_HEALTHZ, or fails.
[ -f "${FAKE_HEALTHZ:-/nonexistent}" ] || exit 7
cat "$FAKE_HEALTHZ"
FAKE_CURL
cat > "$COMMIT/bin/box-slot" << FAKE_SLOT
#!/bin/bash
# box-slot with the fake bootloader directory of box/check.sh.
export BOX_SLOT_CMDLINE="$SLOTS/cmdline" BOX_SLOT_AUTOBOOT_DIR="$SLOTS/autoboot" BOX_SLOT_DEVICE_TREE="$SLOTS/dt" BOX_SLOT_PARTLABEL_DIR="$SLOTS/by-partlabel"
exec bash "$REPO/box/bin/box-slot" "\$@"
FAKE_SLOT
chmod 755 "$COMMIT/bin/curl" "$COMMIT/bin/box-slot"
echo "BOX_IMAGE_VERSION=1.1.0" > "$COMMIT/image.env"
echo '{"status":"ok","ok":true}' > "$COMMIT/healthz"
commit_unit() {
	# commit_unit [KEY=VALUE…]: one run of box-update-commit in the fake box.
	env PATH="$COMMIT/bin:$PATH" BOX_SLOT="$COMMIT/bin/box-slot" BOX_UPDATE_DIR="$COMMIT/update" BOX_IMAGE_ENV="$COMMIT/image.env" \
		BOX_COMMIT_STATUS="$COMMIT/hub/status.json" BOX_COMMIT_COMPANION_CLOCK="$COMMIT/hub/companion-clock.json" BOX_COMMIT_RADIO_DEVICE="$COMMIT/meshcore" \
		BOX_COMMIT_WAIT_SECONDS=2 BOX_COMMIT_POLL_SECONDS=1 BOX_COMMIT_BOOT_EPOCH="$(($(date +%s) - 60))" BOX_COMMIT_REBOOT="touch $COMMIT/rebooted" \
		FAKE_HEALTHZ="$COMMIT/healthz" "$@" bash box/bin/box-update-commit
}
trial_boot() {
	# The box as the installer left it and the bootloader started it: a as the default, b running.
	rm -rf "$COMMIT/update" "$COMMIT/rebooted" "$COMMIT/meshcore" "$COMMIT/hub/companion-clock.json"
	mkdir -p "$COMMIT/update"
	slot autoboot a > "$SLOTS/autoboot/autoboot.txt"
	echo "console=tty1 root=PARTLABEL=root-b rootwait" > "$SLOTS/cmdline"
	echo '{"tag":"v1.1.0","version":"1.1.0","fromVersion":"1.0.0","fromSlot":"a","toSlot":"b","at":"2026-01-01T00:00:00Z"}' > "$COMMIT/update/state.json"
	echo '{"mode":"operational"}' > "$COMMIT/hub/status.json"
}
trial_boot
echo "console=tty1 root=PARTLABEL=root-a rootwait" > "$SLOTS/cmdline"
check "box-update-commit: a boot that is no trial does nothing" bash -c "$(declare -f commit_unit); COMMIT='$COMMIT'; commit_unit | grep -q 'not a trial boot' && [ -f '$COMMIT/update/state.json' ] && [ ! -e '$COMMIT/update/last.json' ]"
trial_boot
check "box-update-commit: a healthy trial is committed" commit_unit
check "box-update-commit: … the slot is the default" slot_is b default
check "box-update-commit: … the outcome is recorded for the portal" bash -c "[ \"\$(jq -c '[.tag, .version, .fromVersion, .slot, .result, .message]' '$COMMIT/update/last.json')\" = '[\"v1.1.0\",\"1.1.0\",\"1.0.0\",\"b\",\"installed\",null]' ]"
check "box-update-commit: … the trial's state is gone and nothing rebooted" bash -c "[ ! -e '$COMMIT/update/state.json' ] && [ ! -e '$COMMIT/rebooted' ]"
trial_boot
commit_fails() {
	! commit_unit "$@" > "$COMMIT/out.txt" 2>&1
}
check "box-update-commit: a hub that does not answer /healthz is given up on" commit_fails FAKE_HEALTHZ="$COMMIT/absent"
check "box-update-commit: … with a reboot" test -e "$COMMIT/rebooted"
check "box-update-commit: … the default slot untouched (the bootloader returns to it)" slot_is a default
check "box-update-commit: … and the reason left for the old slot's agent" bash -c "[ \"\$(jq -r '.failure' '$COMMIT/update/state.json')\" = 'the hub does not answer /healthz' ] && [ ! -e '$COMMIT/update/last.json' ]"
trial_boot
echo '{"status":"degraded","ok":false}' > "$COMMIT/unhealthy"
check "box-update-commit: a hub that answers not-ok is given up on" commit_fails FAKE_HEALTHZ="$COMMIT/unhealthy"
trial_boot
touch -d '2 hours ago' "$COMMIT/hub/status.json"
check "box-update-commit: a status from before the boot is no status" commit_fails
check "box-update-commit: … said in words" bash -c "[ \"\$(jq -r '.failure' '$COMMIT/update/state.json')\" = 'the agent has written no status since the boot' ]"
trial_boot
touch "$COMMIT/meshcore"
check "box-update-commit: a plugged-in radio the hub has not connected to is given up on" commit_fails
check "box-update-commit: … said in words" bash -c "[ \"\$(jq -r '.failure' '$COMMIT/update/state.json')\" = 'the radio is plugged in and the hub has not connected to it' ]"
trial_boot
touch "$COMMIT/meshcore" "$COMMIT/hub/companion-clock.json"
check "box-update-commit: with the radio connected the trial is committed" commit_unit
check "box-update-commit: … the slot is the default" slot_is b default
# P5-19: the reason as a code beside the words (the first thing that was missing), and the
# update's record — which the hub writes its audit rows from — ended by the unit that commits.
update_record() {
	# update_record <tag>: the record as the agent began it when the install was accepted.
	# The $ word is jq's own variable.
	# shellcheck disable=SC2016
	jq -n -c --arg tag "$1" '{id: "01JEFG00000000000000000REQ", tag: $tag, fromVersion: "1.0.0", toVersion: "1.1.0", deviceId: null, state: "started", reasonCode: null, startedAt: "2026-01-01T00:00:00Z", endedAt: null}' > "$COMMIT/update/record.json"
}
failure_code_is() {
	[ "$(jq -r '.failureCode' "$COMMIT/update/state.json")" = "$1" ]
}
record_is() {
	# record_is <state>: the record's state, with an end time exactly when it has ended.
	[ "$(jq -r '[.id, .state, (.reasonCode | tostring), (.endedAt != null | tostring)] | join(" ")' "$COMMIT/update/record.json")" = "01JEFG00000000000000000REQ $1" ]
}
trial_boot
update_record v1.1.0
check "box-update-commit: no /healthz: given up on" commit_fails FAKE_HEALTHZ="$COMMIT/absent"
check "box-update-commit: … the code trial_hub_unhealthy beside the words" failure_code_is trial_hub_unhealthy
check "box-update-commit: … and the record still says started (the old slot's agent ends it)" record_is "started null false"
trial_boot
touch -d '2 hours ago' "$COMMIT/hub/status.json"
touch "$COMMIT/meshcore"
check "box-update-commit: no status and no radio: given up on" commit_fails
check "box-update-commit: … the code of the first thing missing, trial_agent_silent" failure_code_is trial_agent_silent
check "box-update-commit: … the words say both" bash -c "[ \"\$(jq -r '.failure' '$COMMIT/update/state.json')\" = 'the agent has written no status since the boot; the radio is plugged in and the hub has not connected to it' ]"
trial_boot
touch "$COMMIT/meshcore"
check "box-update-commit: a radio the hub has not connected to: given up on" commit_fails
check "box-update-commit: … the code trial_radio_silent" failure_code_is trial_radio_silent
trial_boot
update_record v1.1.0
check "box-update-commit: a healthy trial with its record is committed" commit_unit
check "box-update-commit: … the record says committed, with its end time and no reason" record_is "committed null true"
check "box-update-commit: … the outcome carries no reason code" bash -c "[ \"\$(jq -c '[.result, .reasonCode]' '$COMMIT/update/last.json')\" = '[\"installed\",null]' ]"
trial_boot
update_record v9.9.9
check "box-update-commit: a healthy trial beside another update's record is committed" commit_unit
check "box-update-commit: … and the other update's record is left as it was" record_is "started null false"
grep_check "agent: the reasons of a refused or failed update are one table" '^REASONS = \{$' box/agent/box_update.py
grep_check "agent: a trust root that cannot be fetched has its own code, with the host" '^    "trust_root_unreachable": \("signature", "Sigstore.s root of trust could not be fetched from \{host\}; ' box/agent/box_update.py
grep_check "contract: the reason codes are one enum" '^    UpdateReasonCode:$' contract/sync-api.openapi.yaml
grep_check "contract: the update's audit events" '^            - box_update_rolled_back$' contract/sync-api.openapi.yaml
grep_check "contract: an update that never reached the trial boot is its own event" '^            - box_update_failed$' contract/sync-api.openapi.yaml
grep_check "agent: an update record ends committed, rolled back or failed" '^RECORD_ENDS = \("committed", "rolled_back", "failed"\)$' box/agent/box_update.py

# The layout and the bundle: box/pi-gen/postrun.sh on a made-up pi-gen image (a FAT with a
# cmdline.txt, an ext4 with an fstab), small sizes, no loop device.
LAYOUT="$TMP/layout"
# mtools on an image file: no geometry check.
export MTOOLS_SKIP_CHECK=1
mkdir -p "$LAYOUT/deploy" "$LAYOUT/rootfs/etc" "$LAYOUT/work"
pigen_image() {
	# pigen_image <cmdline word for the root>: deploy/2026-01-01-bcentral-box.img as pi-gen exports it.
	local img="$LAYOUT/deploy/2026-01-01-bcentral-box.img"
	rm -rf "$LAYOUT/deploy" && mkdir -p "$LAYOUT/deploy"
	echo "console=serial0,115200 console=tty1 root=$1 rootfstype=ext4 rootwait overlayroot=tmpfs:recurse=0" > "$LAYOUT/work/cmdline.txt"
	cp box/fstab "$LAYOUT/rootfs/etc/fstab"
	rm -f "$LAYOUT/work/boot.img" "$LAYOUT/work/root.img"
	mkfs.vfat -n BOOTFS -C "$LAYOUT/work/boot.img" 8192 > /dev/null
	mcopy -i "$LAYOUT/work/boot.img" "$LAYOUT/work/cmdline.txt" ::cmdline.txt
	truncate -s 12M "$LAYOUT/work/root.img"
	mke2fs -q -F -t ext4 -L rootfs -d "$LAYOUT/rootfs" "$LAYOUT/work/root.img"
	truncate -s 24M "$img"
	printf 'label: dos\nunit: sectors\nstart=8192, size=16384, type=c\nstart=24576, size=24576, type=83\n' | sfdisk --quiet --no-reread --no-tell-kernel "$img"
	dd if="$LAYOUT/work/boot.img" of="$img" bs=1M seek=4 conv=notrunc status=none
	dd if="$LAYOUT/work/root.img" of="$img" bs=1M seek=12 conv=notrunc status=none
}
postrun() {
	# postrun <version> [KEY=VALUE…]
	local version=$1
	shift
	env DEPLOY_DIR="$LAYOUT/deploy" BOX_VERSION="$version" BOX_SLOT="$REPO/box/bin/box-slot" BOX_AUTOBOOT_MIB=8 BOX_BOOT_SLOT_MIB=8 BOX_ROOT_SLOT_MIB=24 BOX_DATA_MIB=16 \
		BOX_HUB_DIGEST="sha256:$(printf '%064d' 0)" BOX_SCHEMA_VERSION=5 BOX_XZ_LEVEL=0 "$@" bash box/pi-gen/postrun.sh
}
pigen_image PARTLABEL=root-a
check "postrun: runs on a pi-gen image" postrun 1.1.0
xz --decompress --stdout "$LAYOUT/deploy/bcentral-box-1.1.0.img.xz" > "$LAYOUT/disk.img" 2> /dev/null || true
check "layout: GPT" bash -c "sfdisk -l '$LAYOUT/disk.img' | grep -qx 'Disklabel type: gpt'"
check "layout: six partitions, by label: autoboot, boot-a, boot-b, root-a, root-b, data" bash -c "[ \"\$(sfdisk --dump '$LAYOUT/disk.img' | sed -n 's/.*name=\"\([^\"]*\)\".*/\1/p' | tr '\n' ' ')\" = 'autoboot boot-a boot-b root-a root-b data ' ]"
check "layout: the two boot slots and the two root slots are the same size" bash -c "[ \"\$(sfdisk --dump '$LAYOUT/disk.img' | sed -n 's/.*size= *\([0-9]*\),.*/\1/p' | tr '\n' ' ')\" = '16384 16384 16384 49152 49152 32768 ' ]"
part_of() {
	# part_of <number> <file>: the partition's bytes
	local start size
	read -r start size < <(sfdisk --dump "$LAYOUT/disk.img" | sed -n "s/.*disk\.img$1 : start= *\([0-9]*\), size= *\([0-9]*\),.*/\1 \2/p")
	dd if="$LAYOUT/disk.img" of="$2" bs=512 skip="$start" count="$size" status=none
}
for n in 1 2 3 4 5 6; do
	part_of "$n" "$LAYOUT/p$n.img" || true
done
check "layout: autoboot.txt on partition 1 is box-slot's file for slot a" bash -c "[ \"\$(mtype -i '$LAYOUT/p1.img' ::autoboot.txt)\" = \"\$(bash box/bin/box-slot autoboot a)\" ]"
check "layout: boot-a is pi-gen's boot filesystem, byte for byte" cmp "$LAYOUT/p2.img" "$LAYOUT/work/boot.img"
check "layout: root-a starts with pi-gen's root filesystem, byte for byte" cmp -n "$(stat -c %s "$LAYOUT/work/root.img")" "$LAYOUT/p4.img" "$LAYOUT/work/root.img"
check "layout: slot b is empty" bash -c "! tr -d '\000' < '$LAYOUT/p3.img' | head -c 1 | grep -q . && ! tr -d '\000' < '$LAYOUT/p5.img' | head -c 1 | grep -q ."
check "layout: data is ext4, label data" bash -c "[ \"\$(e2label '$LAYOUT/p6.img')\" = data ]"
check "layout: the image has its .sha256" bash -c "cd '$LAYOUT/deploy' && sha256sum --check --status bcentral-box-1.1.0.img.xz.sha256"
bundle_check() {
	# The bundle through the installer's own rules: the manifest validates, each part has the
	# manifest's size and hash, and decompresses to the image that lies in slot a.
	env PYTHONDONTWRITEBYTECODE=1 python3 - "$LAYOUT/deploy/bcentral-box-1.1.0.update.tar" "$LAYOUT/deploy/bcentral-box-1.1.0.update.json" "$LAYOUT/p2.img" "$LAYOUT/p4.img" << 'BUNDLE_PY'
import hashlib, json, lzma, sys, tarfile
sys.path.insert(0, "box/agent")
import box_update
bundle, manifest_file, boot_slot, root_slot = sys.argv[1:5]
with tarfile.open(bundle, "r:") as tar:
    assert tar.getnames() == ["manifest.json", "boot.img.xz", "root.img.xz"], tar.getnames()
    manifest = box_update.validate_manifest(json.load(tar.extractfile("manifest.json")))
    assert manifest == json.load(open(manifest_file)), "the manifest beside the bundle is the one inside it"
    assert (manifest["version"], manifest["schemaVersion"], manifest["minFromVersion"]) == ("1.1.0", 5, None), manifest
    for name, slot in (("boot", boot_slot), ("root", root_slot)):
        part = manifest["parts"][name]
        packed = tar.extractfile(part["file"]).read()
        assert len(packed) == part["size"] and hashlib.sha256(packed).hexdigest() == part["sha256"], name
        raw = lzma.decompress(packed)
        assert len(raw) == part["rawSize"] and hashlib.sha256(raw).hexdigest() == part["rawSha256"], name
        assert open(slot, "rb").read(len(raw)) == raw, f"slot a's {name} is the bundle's {name}"
        if name == "boot":
            assert b"root=PARTLABEL=root-a" in raw
print("ok")
BUNDLE_PY
}
check "bundle: manifest.json, boot.img.xz, root.img.xz; sizes and hashes hold; the parts are slot a's" bundle_check
check "bundle: its .sha256" bash -c "cd '$LAYOUT/deploy' && sha256sum --check --status bcentral-box-1.1.0.update.tar.sha256"
pigen_image PARTLABEL=root-a
check "bundle: minFromVersion from the build" bash -c "$(declare -f postrun); LAYOUT='$LAYOUT' REPO='$REPO'; postrun 2.0.0 BOX_MIN_FROM_VERSION=1.1.0 > /dev/null 2>&1 && [ \"\$(jq -r '.minFromVersion' '$LAYOUT/deploy/bcentral-box-2.0.0.update.json')\" = 1.1.0 ]"
pigen_image PARTLABEL=root-a
check "bundle: a version a box cannot compare gets an image and no bundle" bash -c "$(declare -f postrun); LAYOUT='$LAYOUT' REPO='$REPO'; postrun 0.5.0+local > /dev/null 2>&1 && [ -f '$LAYOUT/deploy/bcentral-box-0.5.0+local.img.xz' ] && ! ls '$LAYOUT/deploy' | grep -q 'update'"
pigen_image PARTUUID=0a1b2c3d-02
check "postrun: an image whose root is not named by the slot's label is refused" bash -c "$(declare -f postrun); LAYOUT='$LAYOUT' REPO='$REPO'; ! postrun 1.1.0 > '$LAYOUT/out.txt' 2>&1 && grep -q 'does not say root=PARTLABEL=root-a' '$LAYOUT/out.txt'"
pigen_image PARTLABEL=root-a
check "postrun: a root filesystem larger than the slot is refused" bash -c "$(declare -f postrun); LAYOUT='$LAYOUT' REPO='$REPO'; ! postrun 1.1.0 BOX_ROOT_SLOT_MIB=8 > '$LAYOUT/out.txt' 2>&1 && grep -q 'does not fit the 8 MiB root slot' '$LAYOUT/out.txt'"
# What pi-gen's export step leaves (P5-37): package lists and apt's binary caches in the root are
# taken out of root-a, the lock and the directories stay, the filesystem checks clean, and the log
# gives the used size before and after.
leftovers_taken_out() {
	local lists="$LAYOUT/rootfs/var/lib/apt/lists" caches="$LAYOUT/rootfs/var/cache/apt"
	mkdir -p "$lists/partial" "$caches/archives/partial"
	head -c 1048576 /dev/urandom > "$lists/deb.debian.org_debian_dists_trixie_main_binary-arm64_Packages"
	head -c 1048576 /dev/urandom > "$lists/archive.raspberrypi.com_debian_dists_trixie_main_binary-armhf_Packages"
	head -c 65536 /dev/urandom > "$lists/partial/deb.debian.org_debian_dists_trixie_InRelease"
	: > "$lists/lock"
	head -c 1048576 /dev/urandom > "$caches/pkgcache.bin"
	head -c 1048576 /dev/urandom > "$caches/srcpkgcache.bin"
	pigen_image PARTLABEL=root-a
	rm -rf "$LAYOUT/rootfs/var"
	postrun 1.1.0 > "$LAYOUT/out.txt" 2>&1 || {
		cat "$LAYOUT/out.txt"
		return 1
	}
	xz --decompress --stdout "$LAYOUT/deploy/bcentral-box-1.1.0.img.xz" > "$LAYOUT/disk.img"
	part_of 4 "$LAYOUT/p4.img"
	grep -E 'root filesystem: 5 package lists and apt caches taken out, [0-9]+ MiB used before, [0-9]+ MiB after \(of 12 MiB\)' "$LAYOUT/out.txt" || {
		echo "no line with the used size before and after:"
		cat "$LAYOUT/out.txt"
		return 1
	}
	local before after
	read -r before after < <(sed -n 's/.*taken out, \([0-9]*\) MiB used before, \([0-9]*\) MiB after.*/\1 \2/p' "$LAYOUT/out.txt")
	[ "$((before - after))" -ge 3 ] || {
		echo "used $before MiB before, $after after: less than the 4 MiB written was freed"
		return 1
	}
	[ "$(debugfs -R 'ls -p /var/lib/apt/lists' "$LAYOUT/p4.img" 2> /dev/null | awk -F/ '$6 != "" && $6 != "." && $6 != ".." { print $6 }' | sort | tr '\n' ' ')" = "lock partial " ] || {
		echo "apt's lists directory still holds more than its lock and partial/"
		return 1
	}
	[ -z "$(debugfs -R 'ls -p /var/lib/apt/lists/partial' "$LAYOUT/p4.img" 2> /dev/null | awk -F/ '$6 != "" && $6 != "." && $6 != ".." { print $6 }')" ] || {
		echo "apt's lists/partial is not empty"
		return 1
	}
	[ "$(debugfs -R 'ls -p /var/cache/apt' "$LAYOUT/p4.img" 2> /dev/null | awk -F/ '$6 != "" && $6 != "." && $6 != ".." { print $6 }')" = archives ] || {
		echo "/var/cache/apt holds more than archives/"
		return 1
	}
	debugfs -R 'cat /etc/fstab' "$LAYOUT/p4.img" 2> /dev/null | grep -q '^PARTLABEL=root-a' || {
		echo "the fstab went with the leftovers"
		return 1
	}
	e2fsck -f -n "$LAYOUT/p4.img"
}
check "postrun: pi-gen's package lists and apt's caches are taken out of root-a, the root checks clean, the log gives the used size before and after (P5-37)" leftovers_taken_out
check "postrun: a root without them is left alone (the byte-for-byte check above)" grep -q 'no package lists and no apt caches to take out' box/pi-gen/postrun.sh
grep_check "postrun: the root slot is 6 GiB (more than twice the 2.7 GiB root)" '^ROOT_SLOT_MIB=\$\{BOX_ROOT_SLOT_MIB:-6144\}$' box/pi-gen/postrun.sh
grep_check "postrun: each slot has its own 512 MiB boot partition" '^BOOT_SLOT_MIB=\$\{BOX_BOOT_SLOT_MIB:-512\}$' box/pi-gen/postrun.sh
grep_check "verify-image: six partitions by label" '^want=\(autoboot boot-a boot-b root-a root-b data\)$' box/verify-image.sh
grep_check "verify-image: the root slot is at least twice the root filesystem" 'the root slot is at least twice the root filesystem' box/verify-image.sh
grep_check "verify-image: cosign is the pinned binary" 'cosign is the pinned binary' box/verify-image.sh
grep_check "contract: BoxStatus.update" '^        update:$' contract/sync-api.openapi.yaml
grep_check "contract: GET /box/updates" '^  /box/updates:$' contract/sync-api.openapi.yaml
grep_check "contract: POST /box/updates/install" '^  /box/updates/install:$' contract/sync-api.openapi.yaml
grep_check "agent golden: the update block" '"update": \{' box/agent/golden/status-full.json

echo "supported adapters (docs/box-hardware.md: AWUS036ACS 0bda:0811, AWUS036ACHM 0e8d:7610)"
grep_check "hardware: AWUS036ACS, RTL8811AU, USB id 0bda:0811" 'AWUS036ACS.*0bda:0811|0bda:0811.*AWUS036ACS' docs/box-hardware.md
grep_check "hardware: AWUS036ACHM, MT7610U, USB id 0e8d:7610" 'AWUS036ACHM.*0e8d:7610|0e8d:7610.*AWUS036ACHM' docs/box-hardware.md
grep_check "hardware: the ACS driver rtw88_8821au" 'rtw88_8821au' docs/box-hardware.md
grep_check "hardware: the ACHM driver mt76x0u" 'mt76x0u' docs/box-hardware.md
grep_check "hardware: the kernel requirement" '6\.18' docs/box-hardware.md
grep_check "hardware: the chipset check at delivery" 'lsusb' docs/box-hardware.md
grep_check "firmware: rtw88 for the AWUS036ACS" '^firmware-realtek$' box/packages.txt
grep_check "firmware: mt7610u for the AWUS036ACHM (trixie: firmware-mediatek, not firmware-misc-nonfree)" '^firmware-mediatek$' box/packages.txt
absent_check "firmware: the bookworm package is gone" '^firmware-misc-nonfree$' box/packages.txt
absent_check "udev: wlan-ap/wlan-up match the port, never a chipset" 'idVendor|idProduct|ATTRS\{' box/udev/70-bcentral-wifi.rules
grep_check "udev: the rule says both adapters are welcome" 'AWUS036ACS.*AWUS036ACHM' box/udev/70-bcentral-wifi.rules

echo "deploy (the internet hub and the admin workstation's scripts, P4-11)"
for s in deploy/*.sh deploy/bcentral hub/dev/pebble/*.sh .github/scripts/*.sh; do
	check "$s" shellcheck -x -S style "$s"
done
check "deploy/nftables.conf (nft -c -f)" nft -c -f deploy/nftables.conf
absent_check "deploy/nftables: never flushes the whole ruleset (Docker's tables)" '^\s*flush ruleset' deploy/nftables.conf
grep_check "deploy/nftables: input policy drop" 'hook input priority filter; policy drop;' deploy/nftables.conf
grep_check "deploy/nftables: SSH rate-limited" '^\s*tcp dport 22 ct state new limit rate' deploy/nftables.conf
grep_check "deploy/nftables: 80 and 443" '^\s*tcp dport \{ 80, 443 \} accept$' deploy/nftables.conf
check "deploy/nftables: no other TCP port is open" bash -c "! grep -E 'tcp dport' deploy/nftables.conf | grep -vE 'dport 22 |dport \{ 80, 443 \}' | grep -q ."
for f in deploy/apt/*; do
	check "$f (apt-config -c … dump)" apt-config -c "$f" dump
done
grep_check "deploy/apt: unattended upgrades on" '^APT::Periodic::Unattended-Upgrade "1";$' deploy/apt/20auto-upgrades
grep_check "deploy/apt: security origin" 'label=Debian-Security' deploy/apt/50unattended-upgrades
check "box-add.sh --dry-run matches deploy/golden/box-add.dry-run.txt" bash -c "deploy/box-add.sh gvf --dry-run | diff -u deploy/golden/box-add.dry-run.txt -"
check "box-remove.sh --dry-run matches deploy/golden/box-remove.dry-run.txt" bash -c "deploy/box-remove.sh gvf --dry-run | diff -u deploy/golden/box-remove.dry-run.txt -"
# P5-37 (docs/open-questions.md 4.55): the deSEC part alone, for a box set up before the internet hub.
check "box-add.sh --no-pairing --dry-run matches deploy/golden/box-add.no-pairing.dry-run.txt" bash -c "deploy/box-add.sh gvf --no-pairing --dry-run | diff -u deploy/golden/box-add.no-pairing.dry-run.txt -"
check "box-add.sh --no-pairing: no ssh to the hub, the same two deSEC steps" bash -c "! deploy/box-add.sh gvf --no-pairing --dry-run | grep -q '^DRY-RUN ssh ' &&[ \"\$(deploy/box-add.sh gvf --no-pairing --dry-run | grep '^DRY-RUN ')\" = \"\$(deploy/box-add.sh gvf --dry-run | grep '^DRY-RUN ' | grep -v '^DRY-RUN ssh ')\" ]"
check "box-add.sh refuses a name that is not a BoxName" bash -c "! deploy/box-add.sh 'Not Valid' --dry-run > /dev/null 2>&1"
check "box-add.sh --dry-run: the token policy is one TXT record, default deny" bash -c "deploy/box-add.sh gvf --dry-run | grep -q '\"subname\":\"_acme-challenge.gvf\",\"type\":\"TXT\",\"perm_write\":true' && deploy/box-add.sh gvf --dry-run | grep -q '\"perm_write\":false'"
check "backup.sh --dry-run runs without a configuration file" bash -c "deploy/backup.sh --dry-run | grep -q '^DRY-RUN age -r '"
check "restore.sh --dry-run runs" bash -c "deploy/restore.sh backup.sqlite.age --identity key.txt --volume bcentral-restore --dry-run | grep -q '^DRY-RUN docker run '"
check "restore.sh: the decrypted copy is the container user's to read" bash -c "deploy/restore.sh backup.sqlite.age --identity key.txt --dry-run | grep -q '^DRY-RUN chown -R 10001:10001 '"
deploy_systemd_verify() {
	local root="$TMP/deploy-root"
	install -d -m 755 "$root/etc/systemd/system" "$root/usr/local/bin"
	install -m 644 deploy/bcentral-backup.service deploy/bcentral-backup.timer "$root/etc/systemd/system/"
	install -m 755 deploy/backup.sh "$root/usr/local/bin/bcentral-backup"
	systemd-analyze verify --root="$root" --recursive-errors=no --man=no "$root"/etc/systemd/system/bcentral-backup.service "$root"/etc/systemd/system/bcentral-backup.timer
}
check "deploy/bcentral-backup.service and .timer (systemd-analyze verify, staged root)" deploy_systemd_verify
grep_check "bcentral-backup.timer: nightly and persistent" '^Persistent=true$' deploy/bcentral-backup.timer
# The compose file, with the example variables (hub.env and .env are never committed).
cp -r deploy "$TMP/deploy"
cp "$TMP/deploy/hub.env.example" "$TMP/deploy/hub.env"
cp "$TMP/deploy/env.example" "$TMP/deploy/.env"
check "deploy/docker-compose.yml (docker compose config)" docker compose --project-directory "$TMP/deploy" config --quiet
docker compose --project-directory "$TMP/deploy" config > "$TMP/deploy-rendered.yml" 2> /dev/null || true
grep_check "deploy compose: the hub image by digest" 'image: ghcr\.io/twinoak/bcentral-hub@sha256:' "$TMP/deploy-rendered.yml"
grep_check "deploy compose: caddy by digest, with the tag Dependabot follows" 'image: caddy:[0-9][0-9.]*@sha256:[0-9a-f]{64}$' "$TMP/deploy-rendered.yml"
# Service-level keys sit at four spaces in the rendered file (the Caddyfile bind mount's own
# read_only is deeper).
check "deploy compose: both containers read-only, without capabilities, no new privileges" bash -c "[ \"\$(grep -c '^    read_only: true$' '$TMP/deploy-rendered.yml')\" = 2 ] && [ \"\$(grep -c '^\s*- ALL$' '$TMP/deploy-rendered.yml')\" = 2 ] && [ \"\$(grep -c '^\s*- no-new-privileges:true$' '$TMP/deploy-rendered.yml')\" = 2 ]"
grep_check "deploy compose: the hub as the image's non-root user" '^\s*user: 10001:10001$' "$TMP/deploy-rendered.yml"
grep_check "deploy compose: BCENTRAL_ROLE=internet" 'BCENTRAL_ROLE: internet$' "$TMP/deploy-rendered.yml"
check "deploy compose: only Caddy publishes ports (80, 443, 443/udp)" bash -c "[ \"\$(grep -c '^\s*published: \"' '$TMP/deploy-rendered.yml')\" = 3 ]"
grep_check "deploy compose: the hub's data volume" 'target: /data$' "$TMP/deploy-rendered.yml"
absent_check "deploy compose: no docker socket" 'docker\.sock' "$TMP/deploy-rendered.yml"
absent_check "deploy compose: no image by tag" 'image: [a-z./-]+:[a-z0-9.-]+$' "$TMP/deploy-rendered.yml"
check "deploy/Caddyfile (caddy validate)" env BCENTRAL_HOST=hub.bcentral.dk caddy validate --config deploy/Caddyfile --adapter caddyfile
check "the Pebble compose (docker compose config)" docker compose -f hub/dev/docker-compose.pebble.yml config --quiet
# P5-28: Pebble and its DNS by a release's version tag and that release's digest, never :latest.
grep_check "Pebble compose: pebble by a release tag and digest" 'image: ghcr\.io/letsencrypt/pebble:[0-9]+\.[0-9]+\.[0-9]+@sha256:[0-9a-f]{64}$' hub/dev/docker-compose.pebble.yml
grep_check "Pebble compose: pebble-challtestsrv by a release tag and digest" 'image: ghcr\.io/letsencrypt/pebble-challtestsrv:[0-9]+\.[0-9]+\.[0-9]+@sha256:[0-9a-f]{64}$' hub/dev/docker-compose.pebble.yml
absent_check "Pebble compose: no image by :latest" ':latest@sha256:' hub/dev/docker-compose.pebble.yml
# P5-25 (P5-22's follow-up): an image pinned by digest carries the tag it was taken from as well
# (name:tag@sha256:…), so Dependabot knows which tag to follow.
absent_check "deploy compose: no literal image by digest alone (the hub's comes from .env)" '^\s*image: [^ :$]+@sha256:' deploy/docker-compose.yml
absent_check "Pebble compose: no image by digest alone" '^\s*image: [^ :]+@sha256:' hub/dev/docker-compose.pebble.yml
grep_check "workflow: the Pebble job runs in CI" 'docker-compose\.pebble\.yml up --build --abort-on-container-exit --exit-code-from box' .github/workflows/hub.yml

echo "the repository (P4-20, SECURITY.md: the hooks, the workflows, the settings check)"
# The hooks are POSIX sh; .github/scripts/test-hooks.sh commits and pushes against them and checks
# the executable bit in the index (CI's hooks job — this container has no git — and by hand where
# gitleaks is installed).
check "shellcheck -s sh .githooks/pre-commit .githooks/pre-push" shellcheck -s sh .githooks/pre-commit .githooks/pre-push
for hook in pre-commit pre-push; do
	grep_check "$hook starts with #!/bin/sh" '^#!/bin/sh$' ".githooks/$hook"
done
grep_check "pre-commit: gitleaks over the staged changes with the repository's configuration" '^exec gitleaks git --pre-commit --staged --redact --no-banner --config \.gitleaks\.toml$' .githooks/pre-commit
grep_check "pre-push: gitleaks over every commit of the range" 'gitleaks git --redact --no-banner --config \.gitleaks\.toml --log-opts="\$range" \.' .githooks/pre-push
absent_check "gitleaks: the allowlist has no path entries" '^\s*paths\s*=' .gitleaks.toml
grep_check "gitleaks: the allowlist is the not-real shape" "'''not-real'''" .gitleaks.toml
# P4-21: a password hash is never a literal; the e2e stack reads its hashes from e2e/.env.
grep_check "gitleaks: the password-hash rule" '^id = "bcentral-password-hash"$' .gitleaks.toml
absent_check "e2e compose: no password hash literal" 'pbkdf2-sha256\$\$?600000\$\$?[A-Za-z0-9+/=]{8,}' e2e/docker-compose.e2e.yml
grep_check "e2e compose: the hashes come from e2e/.env" '^\s*BCENTRAL_SETUP_PASSWORD_HASH: \$\{E2E_SETUP_HASH\}$' e2e/docker-compose.e2e.yml
# Every action pinned to a commit with the tag beside it (the repository's own, by path, need no
# pin); permissions at the top of every workflow; gitleaks downloaded under its release name and checked against the release's checksums file.
check "workflows: every uses: is a 40-hex commit with the tag in a comment" bash -c '! grep -hE "^\s*-?\s*uses:" .github/workflows/*.yml | grep -vE "uses: \./\.github/(actions|workflows)/[a-z.-]+$" | grep -vE "uses: [A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+@[0-9a-f]{40} # v[0-9]+\.[0-9]+\.[0-9]+$" | grep -q .'
check "workflows: permissions: at the top of every workflow" bash -c 'for f in .github/workflows/*.yml; do grep -q "^permissions:" "$f" || { echo "$f"; exit 1; }; done'
absent_check "workflows: no Pages deployment" 'deploy-pages|upload-pages-artifact|pages: write' .github/workflows/app.yml
grep_check "workflows: the app job is check, lint, test, build, screenshots" '^\s*(- )?run: npm run screenshots$' .github/workflows/app.yml
grep_check "workflows: the hooks job runs the hook test" '^\s*- run: \.github/scripts/test-hooks\.sh$' .github/workflows/secrets.yml
check "workflows: gitleaks installed by the verified script in both jobs" bash -c '[ "$(grep -cE "^\s*- run: \.github/scripts/install-gitleaks\.sh$" .github/workflows/secrets.yml)" = 2 ]'
# P5-22 (docs/open-questions.md 4.27): a push of nothing but run logs builds nothing, and the secret
# scan runs on every push all the same — in a workflow of its own that has no path filter.
for wf in app hub box e2e; do
	check "workflows: $wf.yml skips a push of only run logs and attempt logs" bash -c "grep -qxF '      - \"tasks/phase-*/RUN-LOG.md\"' .github/workflows/$wf.yml && grep -qxF '      - \"tasks/phase-*/reports/*.log\"' .github/workflows/$wf.yml && grep -qx '    paths-ignore:' .github/workflows/$wf.yml"
done
check "workflows: the secret scan is in secrets.yml and nowhere else" bash -c '[ "$(grep -l "gitleaks git --config" .github/workflows/*.yml)" = .github/workflows/secrets.yml ]'
absent_check "workflows: no path filter on the workflow with the secret scan" '^\s*(paths|paths-ignore|branches-ignore):' .github/workflows/secrets.yml
grep_check "workflows: secrets.yml runs on a push to any branch" '^    branches: \["\*\*"\]$' .github/workflows/secrets.yml
check "workflows: secrets.yml has no job condition that could skip a push" bash -c '! grep -qE "^    if:" .github/workflows/secrets.yml'
grep_check "release: the secret scan and the hooks test pass before the hub is built" '^    needs: secrets$' .github/workflows/release.yml
# P5-22 (docs/open-questions.md 4.28): one Node version, the major in .node-version.
node_is_one() {
	local want from tag
	want=$(cat .node-version)
	[[ "$want" =~ ^[0-9]+$ ]] || {
		echo ".node-version is not a bare major: '$want'"
		return 1
	}
	from=$(sed -n 's/^FROM .* node:\([0-9][0-9]*\)-[^@ ]*@sha256:.*/\1/p' hub/Dockerfile)
	[ "$from" = "$want" ] || {
		echo "hub/Dockerfile builds the app on node '$from', .node-version says $want"
		return 1
	}
	tag=$(sed -n 's/^FROM .* node:\([^@ ]*\)@sha256:.*/\1/p' hub/Dockerfile)
	grep -qx "# node:$tag" hub/Dockerfile || {
		echo "the comment above hub/Dockerfile's node stage does not name node:$tag"
		return 1
	}
}
check "node: hub/Dockerfile builds the app on the major in .node-version, and its comment names the tag" node_is_one
setup_node_reads_the_file() {
	local files=(.github/workflows/*.yml .github/actions/*/action.yml) uses reads
	uses=$(awk '/uses: actions\/setup-node@/ { n++ } END { print n + 0 }' "${files[@]}")
	reads=$(awk '/^[ \t]*node-version-file: \.node-version$/ { n++ } END { print n + 0 }' "${files[@]}")
	if [ "$uses" -eq 0 ] || [ "$uses" -ne "$reads" ]; then
		echo "$uses setup-node steps, $reads read .node-version"
		return 1
	fi
	! grep -nE "^\s*node-version:" "${files[@]}"
}
check "node: every setup-node reads .node-version" setup_node_reads_the_file
# P5-22 (P5-09): Dependabot sees every pin. The directories come from the tree: a `docker` entry for
# every directory with a Dockerfile, `docker-compose` for every compose file that pins an image by
# digest, `npm` for every lockfile. The cosign digest in deploy/README.md and box/build.md is in no
# ecosystem; cosign_agrees below holds it to release.yml's version.
dependabot_sees_every_pin() {
	local entries missing=0 dir
	entries=$(awk '/^  - package-ecosystem:/ { e = $3 } /^    directory:/ { print e " " $2 }' .github/dependabot.yml)
	pin_dirs() {
		# pin_dirs <find predicates...>: the directories of the matching files, as Dependabot names them.
		find . \( -name .git -o -name node_modules -o -name dist -o -name bin -o -name obj -o -path ./app/dev-dist -o -path ./box/build -o -path ./e2e/test-results -o -path ./e2e/playwright-report \) -prune -o -type f "$@" -printf '%h\n' | sed 's|^\.||; s|^$|/|' | sort -u
	}
	while IFS= read -r dir; do
		grep -qx "docker $dir" <<< "$entries" || {
			echo "no docker entry for $dir"
			missing=1
		}
	done < <(pin_dirs -name '*Dockerfile*')
	while IFS= read -r dir; do
		grep -qx "docker-compose $dir" <<< "$entries" || {
			echo "no docker-compose entry for $dir"
			missing=1
		}
	done < <(pin_dirs -name '*compose*.yml' -exec grep -qE '^\s*image: [^ ]+@sha256:[0-9a-f]{64}' {} \;)
	while IFS= read -r dir; do
		grep -qx "npm $dir" <<< "$entries" || {
			echo "no npm entry for $dir"
			missing=1
		}
	done < <(pin_dirs -name package-lock.json)
	return "$missing"
}
check "dependabot: an entry for every directory with a Dockerfile, a digest-pinned compose file or a lockfile" dependabot_sees_every_pin
# P5-22 (P5-11): the box image job has room. Its first step frees what the build does not use and
# stops the job, with the number, below 30 GiB.
image_job_first_step() {
	local first
	first=$(awk '/^  image:/ { j = 1 } j && /^    steps:/ { s = 1; next } s && /^      - / { print; exit }' .github/workflows/box.yml)
	[ "$first" = "      - name: Free disk space" ] || {
		echo "the image job's first step is: $first"
		return 1
	}
}
check "box workflow: the image job's first step frees disk space" image_job_first_step
check "box workflow: df -h / before and after" bash -c '[ "$(grep -cE "^\s*df -h /$" .github/workflows/box.yml)" = 2 ]'
grep_check "box workflow: the preinstalled toolchains are removed" '^\s*sudo rm -rf /usr/share/dotnet /usr/local/lib/android /opt/ghc /opt/hostedtoolcache/CodeQL$' .github/workflows/box.yml
grep_check "box workflow: … and the runner's images" '^\s*docker image prune -af$' .github/workflows/box.yml
grep_check "box workflow: less than 30 GiB free stops the job" '^\s*if \[ "\$free_gib" -lt 30 \]; then$' .github/workflows/box.yml
grep_check "box workflow: … with an error that names the number" '^\s*echo "::error::only \$free_gib GiB free on /, the box image build needs 30 GiB"$' .github/workflows/box.yml
grep_check "install-gitleaks: the release's checksums file with --ignore-missing" 'sha256sum -c --ignore-missing "\$checksums"' .github/scripts/install-gitleaks.sh
grep_check "install-gitleaks: the tarball under its release name" '^asset="gitleaks_\$\{GITLEAKS_VERSION\}_linux_x64\.tar\.gz"$' .github/scripts/install-gitleaks.sh
grep_check "install-gitleaks: the digest pinned beside the version" '^GITLEAKS_SHA256=\$\{GITLEAKS_SHA256:-[0-9a-f]{64}\}$' .github/scripts/install-gitleaks.sh
grep_check "dependabot: github-actions keeps the pins moving" '^\s*- package-ecosystem: github-actions$' .github/dependabot.yml
# The release (P5-09, docs/release.md): one workflow on a version tag, signing both images.
check "release: only release.yml runs on a tag" bash -c '[ "$(grep -lE "^    tags: \[" .github/workflows/*.yml)" = .github/workflows/release.yml ]'
grep_check "release: the hub image is signed by digest" 'run: cosign sign --yes "\$IMAGE@\$DIGEST"$' .github/workflows/release.yml
grep_check "release: the box image is signed" '^\s*cosign sign-blob --yes --bundle ' .github/workflows/release.yml
grep_check "release: the box image carries the digest the hub job pushed" 'hub_image: .*@\$\{\{ needs\.hub\.outputs\.digest \}\}$' .github/workflows/release.yml
grep_check "release: no latest tag" '^\s*flavor: latest=false$' .github/workflows/hub.yml
cosign_agrees() {
	# One cosign version: what the workflow signs with is what the two documents verify with.
	local v f
	v=$(sed -n 's/^ *cosign-release: //p' .github/workflows/release.yml | sort -u)
	[[ "$v" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]] || {
		echo "release.yml names no single cosign version: $v"
		return 1
	}
	for f in deploy/README.md box/build.md; do
		grep -qE "ghcr\.io/sigstore/cosign/cosign:$v@sha256:[0-9a-f]{64}" "$f" || {
			echo "$f does not verify with cosign $v by digest"
			return 1
		}
	done
}
check "release: deploy/README.md and box/build.md verify with the workflow's cosign, by digest" cosign_agrees
# check-repo-settings.sh against a fake gh: the six calls it makes, answered on or off.
mkdir -p "$TMP/bin"
cat > "$TMP/bin/gh" << 'FAKE_GH'
#!/bin/bash
# A fake gh for box/check.sh: answers the calls deploy/check-repo-settings.sh makes; FAKE_GH_OFF
# names the one setting that is off (scanning, push, alerts, reporting, graph, codeql; or
# codeql-refused for a repository where code scanning cannot be asked about, codeql-odd for a
# state the script does not know, codeql-bare for a setup with no language).
args="$*"
off=${FAKE_GH_OFF:-}
case "$args" in
*/code-scanning/default-setup*)
	case "$off" in
	codeql) echo "not-configured " ;;
	codeql-refused) echo "gh: Advanced Security must be enabled for this repository to use code scanning. (HTTP 403)" >&2; exit 1 ;;
	codeql-odd) echo "pending csharp" ;;
	codeql-bare) echo "configured " ;;
	*) echo "configured csharp, javascript-typescript, python" ;;
	esac
	;;
"auth status") exit 0 ;;
*secret_scanning_push_protection.status*) if [ "$off" = push ]; then echo disabled; else echo enabled; fi ;;
*secret_scanning.status*) if [ "$off" = scanning ]; then echo disabled; else echo enabled; fi ;;
*/vulnerability-alerts*) if [ "$off" = alerts ]; then echo "gh: Not Found (HTTP 404)" >&2; exit 1; fi ;;
*/private-vulnerability-reporting*) if [ "$off" = reporting ]; then echo false; else echo true; fi ;;
*/dependency-graph/sbom*) if [ "$off" = graph ]; then echo "gh: Not Found (HTTP 404)" >&2; exit 1; else echo SPDXRef-DOCUMENT; fi ;;
*) echo "fake gh: unexpected call: $args" >&2; exit 2 ;;
esac
FAKE_GH
chmod 755 "$TMP/bin/gh"
check "check-repo-settings.sh: all six on is exit 0" env PATH="$TMP/bin:$PATH" deploy/check-repo-settings.sh twinoak/twinoak.bcentral
check "check-repo-settings.sh: six settings, and the last line says six" bash -c "out=\$(env PATH='$TMP/bin:$PATH' deploy/check-repo-settings.sh twinoak/twinoak.bcentral) && [ \"\$(printf '%s\n' \"\$out\" | grep -c '^  on   ')\" = 6 ] && [ \"\$(printf '%s\n' \"\$out\" | tail -n 1)\" = 'check-repo-settings: all six on' ]"
check "check-repo-settings.sh: the dependency graph is one of the six" bash -c "env PATH='$TMP/bin:$PATH' deploy/check-repo-settings.sh twinoak/twinoak.bcentral | grep -qx '  on   dependency graph'"
check "check-repo-settings.sh: a graph that is off says so, with GitHub's answer" bash -c "env PATH='$TMP/bin:$PATH' FAKE_GH_OFF=graph deploy/check-repo-settings.sh twinoak/twinoak.bcentral | grep -qxF '  OFF  dependency graph (off: gh: Not Found (HTTP 404))'"
check "check-repo-settings.sh: code scanning's default setup is the sixth" bash -c "env PATH='$TMP/bin:$PATH' deploy/check-repo-settings.sh twinoak/twinoak.bcentral | grep -qxF '  on   code scanning (default setup)'"
check "check-repo-settings.sh: the languages code scanning covers are printed" bash -c "env PATH='$TMP/bin:$PATH' deploy/check-repo-settings.sh twinoak/twinoak.bcentral | grep -qxF '       languages: csharp, javascript-typescript, python'"
check "check-repo-settings.sh: a default setup that is not configured says so" bash -c "env PATH='$TMP/bin:$PATH' FAKE_GH_OFF=codeql deploy/check-repo-settings.sh twinoak/twinoak.bcentral | grep -qxF '  OFF  code scanning (default setup) (off)'"
check "check-repo-settings.sh: code scanning refused says so, with GitHub's answer" bash -c "env PATH='$TMP/bin:$PATH' FAKE_GH_OFF=codeql-refused deploy/check-repo-settings.sh twinoak/twinoak.bcentral | grep -qxF '  OFF  code scanning (default setup) (off: gh: Advanced Security must be enabled for this repository to use code scanning. (HTTP 403))'"
check "check-repo-settings.sh: a state it does not know is not on" bash -c "env PATH='$TMP/bin:$PATH' FAKE_GH_OFF=codeql-odd deploy/check-repo-settings.sh twinoak/twinoak.bcentral | grep -qxF '  OFF  code scanning (default setup) (unknown: pending)'"
check "check-repo-settings.sh: a setup with no language says none" bash -c "env PATH='$TMP/bin:$PATH' FAKE_GH_OFF=codeql-bare deploy/check-repo-settings.sh twinoak/twinoak.bcentral | grep -qxF '       languages: none'"
for off in scanning push alerts reporting graph codeql codeql-refused codeql-odd; do
	check "check-repo-settings.sh: $off off is exit 1" bash -c "! env PATH='$TMP/bin:$PATH' FAKE_GH_OFF=$off deploy/check-repo-settings.sh twinoak/twinoak.bcentral > /dev/null"
done
check "check-repo-settings.sh: a name that is not owner/repo is refused" bash -c "! env PATH='$TMP/bin:$PATH' deploy/check-repo-settings.sh 'not a repo' > /dev/null 2>&1"

echo "backups to a USB stick (P5-12: the stick, age, the schedule, the takeover)"
grep_check "box-backup.timer: five minutes after boot" '^OnBootSec=5min$' box/systemd/box-backup.timer
grep_check "box-backup.timer: every hour" '^OnUnitActiveSec=1h$' box/systemd/box-backup.timer
grep_check "box-backup.service: runs box-backup run" '^ExecStart=/usr/lib/bcentral/agent/box-backup run$' box/systemd/box-backup.service
grep_check "provision: box-backup.timer enabled" 'systemctl enable box-backup\.timer' box/provision.sh
absent_check "provision: box-backup.service is never enabled (the timer and the agent start it)" 'enable box-backup\.service' box/provision.sh
grep_check "provision: the backup command installed executable" 'install_file "\$SRC/agent/box-backup" "\$LIB/agent/box-backup" 755' box/provision.sh
grep_check "provision: age preinstalled" '^age$' box/packages.txt
grep_check "agent: the stick is mounted nodev,nosuid,noexec" '^MOUNT_OPTIONS = \("nodev", "nosuid", "noexec"\)$' box/agent/box_backup.py
grep_check "agent: the stick is mounted under /run, for the run only" 'self\.mount = mount or run \+ "/stick"' box/agent/box_backup.py
grep_check "agent: FAT32 and exFAT, nothing else" '^FILESYSTEMS = \("vfat", "exfat"\)$' box/agent/box_backup.py
absent_check "agent: the box never formats, partitions or wipes a stick" 'mkfs|sfdisk|parted|wipefs|blkdiscard' box/agent/box_backup.py
grep_check "agent: every file is encrypted to the recipient before it reaches the stick" '\["age", "--encrypt", "--recipient", recipient, "--output", target, ' box/agent/box_backup.py
absent_check "agent: age is never given a passphrase or an identity of the backup key to keep" '"--passphrase"|"-p"' box/agent/box_backup.py
grep_check "agent: a weekly copy after seven days" '^WEEK_SECONDS = 7 \* 86400$' box/agent/box_backup.py
grep_check "agent: a before-update copy is kept 90 days" '^BEFORE_UPDATE_DAYS = 90$' box/agent/box_backup.py
grep_check "agent: a takeover's one-time key lives ten minutes" '^OFFER_SECONDS = 600$' box/agent/box_backup.py
grep_check "update: a before-update copy to the stick before the reboot" '\[paths\.backup_tool, "run", "--reason", "before-update"\]' box/agent/box_update.py
grep_check "agent golden: the backup block" '^  "backup": \{$' box/agent/golden/status-full.json
grep_check "contract: BoxStatus.backup" '^          \$ref: "#/components/schemas/BackupStatus"$' contract/sync-api.openapi.yaml
grep_check "contract: the takeover routes ask for no session" '^  /box/backups/takeover:$' contract/sync-api.openapi.yaml
grep_check "docs: the restore, step by step" '^# ' docs/restore.md
# P5-19: a stick at SuperSpeed, the takeover's switch, the old box on the wifi.
grep_check "agent: a stick at 5000 Mbit/s or more is refused" '^SUPERSPEED_MBPS = 5000$' box/agent/box_backup.py
grep_check "agent: the stick's speed is read from sysfs" '^SYS_BLOCK = "/sys/block"$' box/agent/box_backup.py
grep_check "agent golden: the stick's refusal in the status" '^      "refused": null$' box/agent/golden/status-full.json
grep_check "contract: a stick is refused for superspeed" '^          enum: \[filesystem, partitions, unreadable, superspeed, null\]$' contract/sync-api.openapi.yaml
grep_check "docs: the port rule says what the box does about a stick in a blue port" 'refused: superspeed' docs/box-hardware.md
grep_check "agent: the takeover's marker" '^TAKEOVER_MARKER = "\.takeover\.json"$' box/agent/box_backup.py
grep_check "box-data: a takeover's marker is looked for" '^if \[ -e "\$DATA/\.takeover\.json" \]; then$' box/bin/box-data
grep_check "box-data: … and its switch finished before the layout is made" '^	if ! "\$BACKUP_TOOL" takeover-finish --data "\$DATA"; then$' box/bin/box-data
grep_check "box-data: … with the agent's own command" '^BACKUP_TOOL=\$\{BOX_BACKUP_TOOL:-/usr/lib/bcentral/agent/box-backup\}$' box/bin/box-data
grep_check "agent: the old box is watched for on the wifi for 14 days" '^OLD_BOX_WATCH_SECONDS = 14 \* 86400$' box/agent/box_backup.py
grep_check "agent: … a scan every five minutes" '^OLD_BOX_SCAN_SECONDS = 300$' box/agent/box_backup.py
check "agent: the scan fixtures (the old address, another address with the same name, neither)" test -f box/agent/fixtures/iw-scan/old-bssid.txt -a -f box/agent/fixtures/iw-scan/other-bssid-same-ssid.txt -a -f box/agent/fixtures/iw-scan/own-bssid-only.txt -a -f box/agent/fixtures/iw-scan/other-ssid.txt
grep_check "docs: restore says what a power cut during a takeover leaves" 'power cut' docs/restore.md
grep_check "docs: security says what a power cut during a takeover leaves" '\.before-takeover-' docs/security.md
manual_p5_19() {
	[ "$(grep -c '\[P5-19\]' docs/manual-acceptance.md)" -ge 3 ]
}
check "docs: the manual list has the takeover's power cuts, the old box and the blue port" manual_p5_19
# The finisher box-data runs, on a made-up /data: a switch of one file, cut off after its first
# rename (the old file is aside, the marker still says nothing is finished).
SWITCH="$TMP/switch"
mkdir -p "$SWITCH/.takeover-20261209T101500Z" "$SWITCH/.before-takeover-20261209T101500Z"
echo "BOX_DOMAIN=old.example" > "$SWITCH/.before-takeover-20261209T101500Z/box.env"
echo "BOX_DOMAIN=bcentral.dk" > "$SWITCH/.takeover-20261209T101500Z/box.env"
jq -n -c '{version: 1, stamp: "20261209T101500Z", copy: "20261209T101500Z-weekly", box: "gvf", done: 0, steps: [
	{n: 1, kind: "out", from: "box.env", to: ".before-takeover-20261209T101500Z/box.env"},
	{n: 2, kind: "in", from: ".takeover-20261209T101500Z/box.env", to: "box.env"}]}' > "$SWITCH/.takeover.json"
switch_finished() {
	env PYTHONDONTWRITEBYTECODE=1 python3 box/agent/box-backup takeover-finish --data "$SWITCH" | grep -q "the takeover's switch is finished: 2 steps" \
		&& [ "$(cat "$SWITCH/box.env")" = "BOX_DOMAIN=bcentral.dk" ] \
		&& [ "$(cat "$SWITCH/.before-takeover-20261209T101500Z/box.env")" = "BOX_DOMAIN=old.example" ] \
		&& [ ! -e "$SWITCH/.takeover.json" ]
}
check "box-backup takeover-finish: a switch cut off after a rename is finished from its marker" switch_finished
switch_idle() {
	env PYTHONDONTWRITEBYTECODE=1 python3 box/agent/box-backup takeover-finish --data "$SWITCH" | grep -q "no takeover is under way"
}
check "box-backup takeover-finish: with no marker there is nothing to do" switch_idle
echo '{"stamp": "20261209T101500Z", "done": 0, "steps": [{"n": 1, "kind": "in", "from": ".takeover-20261209T101500Z/../../etc/passwd", "to": "box.env"}]}' > "$SWITCH/.takeover.json"
switch_refused() {
	! env PYTHONDONTWRITEBYTECODE=1 python3 box/agent/box-backup takeover-finish --data "$SWITCH" > /dev/null 2>&1 && [ "$(cat "$SWITCH/box.env")" = "BOX_DOMAIN=bcentral.dk" ]
}
check "box-backup takeover-finish: a marker that is no takeover's is not followed" switch_refused
if [ "$mode" = in-container ]; then
	printf '  note the loop-mounted FAT image runs next, alone, in a privileged container; then the udev\n'
	printf '       rules through udevadm and the box'"'"'s own Docker, each store in its own (P5-34)\n'
elif [ "$(id -u)" = 0 ]; then
	check "$STICK_LOOP_LABEL" stick_loop_test
else
	printf '  note the loop-mounted FAT image needs root: box/check.sh --docker runs it\n'
fi
if [ "$mode" != in-container ]; then
	printf '  note the udev rules through udevadm and the box'"'"'s own Docker run in privileged containers:\n'
	printf '       box/check.sh --docker (P5-34)\n'
fi

echo "the panel (P5-13: the display, the panel LED, the power-loss pin)"
grep_check "config.txt: SPI on for the e-paper display" '^dtparam=spi=on$' box/boot/bcentral.txt
grep_check "config.txt: the panel LED on GPIO13 as a kernel LED" '^dtoverlay=gpio-led,gpio=13,label=bcentral-panel$' box/boot/bcentral.txt
check "config.txt: both lines are in the [pi5] section, before [all]" bash -c "sed -n '/^\[pi5\]\$/,/^\[all\]\$/p' box/boot/bcentral.txt | grep -c -E '^(dtparam=spi=on|dtoverlay=gpio-led,gpio=13,label=bcentral-panel)\$' | grep -qx 2"
grep_check "verify-image: SPI on" "'\^dtparam=spi=on\\\$'" box/verify-image.sh
grep_check "verify-image: the panel LED's overlay line" "'\^dtoverlay=gpio-led,gpio=13,label=bcentral-panel\\\$'" box/verify-image.sh
grep_check "verify-image: the overlay's file is on the boot partition" 'overlays/gpio-led\.dtbo' box/verify-image.sh
grep_check "verify-image: box-display enabled" '^ENABLED=\(.* box-display .*\)$' box/verify-image.sh
for p in gpiod python3-spidev python3-libgpiod python3-pil python3-qrcode fonts-dejavu-core; do
	grep_check "provision: $p (Debian's package, no pip)" "^$p\$" box/packages.txt
	grep_check "verify-image: $p installed" "^PRESENT=\(.* ${p}[ )]" box/verify-image.sh
done
check "the display imports nothing from pip (no vendor library, no RPi.GPIO, gpiozero or lgpio)" bash -c "! grep -nE '^\s*(import|from) +(waveshare_epd|epdconfig|RPi|gpiozero|lgpio|pigpio)' box/agent/box-display box/agent/box_display.py box/agent/box_display_screens.py box/agent/box_epd.py box/agent/box_epd_waveshare_4in26.py box/agent/box_epd_waveshare_5in.py box/agent/box_epd_waveshare_2in9_v2.py"
absent_check "provision: nothing is installed with pip" '(^|[^a-z])pip3? +install' box/provision.sh
grep_check "box-led: the fixed list, the Pi's ACT LED and the panel LED" '^LED_PATHS=\(/sys/class/leds/ACT /sys/class/leds/bcentral-panel\)$' box/bin/box-led
grep_check "box-led: the same step to every LED that is there" '^	for led in "\$\{LEDS\[@\]\}"; do$' box/bin/box-led
check "box-led: no LED path outside the list" bash -c "[ \"\$(grep -c '/sys/class/leds/' box/bin/box-led | tr -d ' ')\" = \"\$(grep -cE '^(LED_PATHS=|.*\\\$led\" = /sys/class/leds/ACT )' box/bin/box-led | tr -d ' ')\" ]"
grep_check "box-display.service: runs box-display" '^ExecStart=/usr/lib/bcentral/agent/box-display$' box/systemd/box-display.service
grep_check "box-display.service: after the data partition and the agent" '^After=box-data\.service box-agent\.service$' box/systemd/box-display.service
grep_check "provision: box-display installed executable" 'install_file "\$SRC/agent/box-display" "\$LIB/agent/box-display" 755' box/provision.sh
grep_check "provision: box-display enabled" '^		box-led box-presence box-agent box-display ' box/provision.sh
grep_check "display: the default model is none" '^    return model if model in MODELS else MODEL_NONE$' box/agent/box_display.py
grep_check "display: three minutes between refreshes" '^MIN_REFRESH_SECONDS = 180$' box/agent/box_display.py
grep_check "display: one full refresh a day against ghosting" '^GHOSTING_SECONDS = 24 \* 3600$' box/agent/box_display.py
grep_check "display: the presence and the power-off screens do not wait" '^URGENT_SCREENS = \("presence", "powered_off"\)$' box/agent/box_display.py
grep_check "display: the wifi shows for 60 s after a press" '^PRESENCE_SCREEN_SECONDS = 60$' box/agent/box_display_screens.py
grep_check "display: the QR code's quiet zone is 4 modules" '^QR_QUIET_MODULES = 4$' box/agent/box_display_screens.py
grep_check "display: no QR code under 2 px a module" '^QR_MIN_MODULE_PX = 2$' box/agent/box_display_screens.py
absent_check "display: no vouching, enrolment or invite code is ever read" 'vouch|enrol|invite|staffPassword|adminPassword' box/agent/box_display_screens.py
absent_check "display: the service reads no code either" 'vouch|enrol|invite|staffPassword|adminPassword' box/agent/box_display.py
grep_check "display: the GPIO chip is found by its label" '^GPIO_CHIP_LABEL = "pinctrl-rp1"$' box/agent/box_epd.py
absent_check "display: no chip number or path is assumed" 'gpiochip[0-9]' box/agent/box_epd.py
check "display: a golden picture of every screen on all three displays in both languages, the Danish letters and the built-in radio's line (60)" bash -c '[ "$(find box/agent/display-golden -name "*.pbm" | wc -l | tr -d " ")" = 60 ]'
check "display: the Danish and the English golden sets are both there" bash -c '[ "$(find box/agent/display-golden -name "*-da-*.pbm" | wc -l | tr -d " ")" = 33 ] && [ "$(find box/agent/display-golden -name "*-en-*.pbm" | wc -l | tr -d " ")" = 27 ]'
check "display: the built-in radio's screen on all three displays in both languages (P5-32)" bash -c '[ "$(find box/agent/display-golden -name "*-operational-built-in.pbm" | wc -l | tr -d " ")" = 6 ]'
check "display: the 4.26\" goldens, every screen in both languages (P5-36)" bash -c '[ "$(find box/agent/display-golden -name "waveshare-4in26-*.pbm" | wc -l | tr -d " ")" = 20 ]'
grep_check "display: Danish without a word in the configuration" '^DEFAULT_LANGUAGE = "da"$' box/agent/box_display_screens.py
grep_check "agent: the power-loss pin's chip is found by its label" '^GPIO_CHIP_LABEL = "pinctrl-rp1"$' box/agent/box_agent.py
grep_check "agent: the pin is read with gpioget, as an argument list" '\["gpioget", "--numeric", "-c", self\.gpio_chip, str\(pin\)\]' box/agent/box_agent.py
grep_check "agent: the configuration's pin (or its null) over the image's default" 'if isinstance\(power, dict\) and "lossGpio" in power:$' box/agent/box_agent.py
grep_check "agent: the pin is watched every tick" '^        self\.watch_power_pin\(now\)$' box/agent/box_agent.py
grep_check "agent: the box's own pins are never the power-loss pin" '^GPIO_RESERVED = \(2, 3, 7, 8, 9, 10, 11, 13, 17, 18, 24, 25\)$' box/agent/box_agent_config.py
grep_check "box-data: the X1202's power-loss pin in a new agent.env" '^		echo "BOX_POWER_LOSS_GPIO=6"$' box/bin/box-data
grep_check "agent golden: the display block" '^  "display": \{$' box/agent/golden/status-full.json
grep_check "contract: BoxConfig.display.model" '^              enum: \[none, waveshare-4in26, waveshare-5in, waveshare-2in9-v2\]$' contract/sync-api.openapi.yaml
grep_check "contract: BoxStatus.display.qr" '^              enum: \[shown, off, too-long\]$' contract/sync-api.openapi.yaml
grep_check "contract: BoxConfig.power.lossGpio" '^            lossGpio:$' contract/sync-api.openapi.yaml
grep_check "docs: the power-loss pin and its polarity are recorded" 'GPIO ?6' docs/box-hardware.md
grep_check "docs: what the display may show" 'kit card' docs/security.md
display_tests() {
	# The pictures and the code read back: skipped where PIL, qrcode, the fonts or zbarimg are
	# missing, and a skip is a failure here — the check container has them all.
	local out
	out=$(cd box/agent && env PYTHONDONTWRITEBYTECODE=1 python3 -m unittest -v test_box_display 2>&1) || {
		printf '%s\n' "$out"
		return 1
	}
	if printf '%s\n' "$out" | grep -q 'skipped'; then
		printf '%s\n' "$out" | grep 'skipped'
		return 1
	fi
	printf '%s\n' "$out" | grep -q '^test_a_phone_would_read_the_code_off_every_display .* ok$'
}
check "display: every screen is its golden picture, and zbarimg reads the wifi code off every display (nothing skipped)" display_tests

if [ "$failed" -ne 0 ]; then
	echo "check: FAILED"
	exit 1
fi
echo "check: all passed"
