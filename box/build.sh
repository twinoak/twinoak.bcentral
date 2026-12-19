#!/bin/bash
# box/build.sh — build bcentral-box-<version>.img.xz with pi-gen in Docker. Runs on any Docker host
# (Linux, Docker Desktop on Windows or macOS; the CI runner): nothing is mounted from the host and
# no qemu is needed on it — pi-gen's build container carries qemu-user-static and registers the
# arm64 binfmt handler itself, the same steps as pi-gen's build-docker.sh without its host checks.
#
#   box/build.sh --version 0.5.0 --hub-image ghcr.io/twinoak/bcentral-hub:0.5.0@sha256:<digest>
#   box/build.sh --version 0.0.0-dev --hub-archive hub-arm64.tar      # a local arm64 build
#   … --keep                 keep the build container (and its work tree) after the run
#   … --keep --continue      run again in that work tree: finished stages are not rebuilt
#   … --apt-proxy URL        an apt cache for repeated builds
#   … --min-from-version V   the update bundle's minFromVersion: the oldest version a box may
#                            run to install this one (default: none)
#
# Steps: clone pi-gen (the arm64 branch — Raspberry Pi OS trixie, 64-bit — pinned) into box/build/,
# copy the hub image for arm64 by digest into a docker-archive (skopeo, via its container when not
# installed), lay the stage out (box/ + the archive + image.env), write the config, build the
# pi-gen image, run the build privileged, copy deploy/ out, print size and time. box/build.md has
# the rest. Beside the image the build leaves bcentral-box-<version>.update.tar, the bundle a box
# updates itself from (P5-11; box/pi-gen/postrun.sh makes both from the same two filesystems).
set -euo pipefail

BOX="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$BOX/.." && pwd)"
WORK="$BOX/build"
PI_GEN_REPO=https://github.com/RPi-Distro/pi-gen
# pi-gen has no "trixie" branch: since the trixie release its `master` is trixie (32-bit) and
# `arm64` is trixie 64-bit (RELEASE=trixie, ARCH=arm64 hard-wired there); `bookworm-arm64` is the
# frozen branch P4-08 built from. P4-19 moved the pin to:
PI_GEN_BRANCH=arm64
# Merge branch 'master' into arm64, 2026-11-30 (master: "Build the full image again, with the
# recommended software metapackage", 2026-11-30).
PI_GEN_REF=ac7da68984dee90bee0e581a3dd2af067ec824bd
# The Debian the build container runs: the same release as the image, as pi-gen's build-docker.sh
# does (debootstrap and the e2fsprogs/dosfstools that make the filesystems come from here).
PIGEN_BASE_IMAGE=debian:trixie
# quay.io/skopeo/stable, used when skopeo is not installed.
SKOPEO_IMAGE=quay.io/skopeo/stable:v1.17.0
CONTAINER=bcentral-pigen
PIGEN_IMAGE=bcentral-pigen

VERSION=""
HUB_IMAGE=""
HUB_ARCHIVE=""
KEEP=0
CONTINUE=0
APT_PROXY_ARG=""
MIN_FROM_VERSION=""

usage() {
	sed -n '2,19p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

while [ $# -gt 0 ]; do
	case "$1" in
	--version) VERSION=$2; shift 2 ;;
	--hub-image) HUB_IMAGE=$2; shift 2 ;;
	--hub-archive) HUB_ARCHIVE=$2; shift 2 ;;
	--apt-proxy) APT_PROXY_ARG=$2; shift 2 ;;
	--min-from-version) MIN_FROM_VERSION=$2; shift 2 ;;
	--keep) KEEP=1; shift ;;
	--continue) CONTINUE=1; shift ;;
	-h | --help) usage; exit 0 ;;
	*) echo "build.sh: unknown argument $1" >&2; usage; exit 2 ;;
	esac
done
if [ -z "$VERSION" ]; then
	echo "build.sh: --version is required (e.g. 0.5.0, or 0.0.0-dev)" >&2
	exit 2
fi
if [ -z "$HUB_IMAGE" ] && [ -z "$HUB_ARCHIVE" ]; then
	echo "build.sh: one of --hub-image <ref> or --hub-archive <docker-archive.tar> is required" >&2
	exit 2
fi
if [ -z "$HUB_ARCHIVE" ] && [[ ! "$HUB_IMAGE" =~ :[^:@/]+(@sha256:[0-9a-f]{64})?$ ]]; then
	echo "build.sh: --hub-image is <name>:<tag> or <name>:<tag>@sha256:<digest>" >&2
	exit 2
fi
if [[ ! "$VERSION" =~ ^[0-9A-Za-z.+-]+$ ]]; then
	echo "build.sh: the version may hold letters, digits, dots, plus and minus only" >&2
	exit 2
fi
if [[ ! "$MIN_FROM_VERSION" =~ ^[0-9A-Za-z.-]*$ ]]; then
	echo "build.sh: --min-from-version is a version (x.y.z)" >&2
	exit 2
fi

log() { echo "build: $*"; }
started=$(date +%s)

# ---- pi-gen checkout -----------------------------------------------------------------------------
PIGEN="$WORK/pi-gen"
mkdir -p "$WORK" "$WORK/out"
# The clone must stay LF whatever the host's core.autocrlf says: pi-gen's scripts run inside the
# container, and a CRLF shebang (`#!/bin/bash -e\r`) is an invalid option there.
if [ -d "$PIGEN/.git" ] && grep -q $'\r' "$PIGEN/build.sh"; then
	log "the pi-gen clone has CRLF line endings; recloning"
	rm -rf "$PIGEN"
fi
if [ ! -d "$PIGEN/.git" ]; then
	log "cloning pi-gen ($PI_GEN_BRANCH)"
	git -c core.autocrlf=false -c core.eol=lf clone --quiet --branch "$PI_GEN_BRANCH" "$PI_GEN_REPO" "$PIGEN"
	git -C "$PIGEN" config core.autocrlf false
	git -C "$PIGEN" config core.eol lf
fi
git -C "$PIGEN" fetch --quiet origin "$PI_GEN_BRANCH"
git -C "$PIGEN" checkout --quiet --force "$PI_GEN_REF"
git -C "$PIGEN" clean -fdxq -e work -e deploy
log "pi-gen at $(git -C "$PIGEN" rev-parse --short HEAD)"

# ---- the hub image for arm64 -------------------------------------------------------------------
STAGE="$PIGEN/stage-bcentral"
rm -rf "$STAGE"
cp -R "$BOX/pi-gen/stage-bcentral" "$STAGE"
mkdir -p "$STAGE/files"
archive="$STAGE/files/hub-image.tar"
digest=unknown

skopeo_run() {
	if command -v skopeo > /dev/null 2>&1; then
		skopeo "$@"
	else
		local src
		src=$STAGE/files
		if command -v cygpath > /dev/null 2>&1; then
			src=$(cygpath -w "$src")
		fi
		MSYS_NO_PATHCONV=1 docker run --rm -v "$src:/files" "$SKOPEO_IMAGE" "$@"
	fi
}

# A docker-archive's manifest.json is one JSON array with Config and RepoTags; it is read with tar
# and sed so the build needs no Python on the host.
if [ -n "$HUB_ARCHIVE" ]; then
	log "hub image from $HUB_ARCHIVE"
	cp "$HUB_ARCHIVE" "$archive"
	HUB_IMAGE=$(tar -xOf "$archive" manifest.json | sed -n 's/.*"RepoTags":\["\([^"]*\)".*/\1/p' | head -1)
	if [ -z "$HUB_IMAGE" ]; then
		echo "build.sh: the archive carries no RepoTags; save it with a tag (docker save <ref>)" >&2
		exit 1
	fi
else
	log "copying $HUB_IMAGE (linux/arm64) into a docker-archive"
	# The copy is always by digest, so the archive is exactly that image: the digest given with
	# the name (a release, P5-09), else the one the tag points at now. An archive cannot carry a
	# digest reference, so on the box the image has its tag for a name.
	case "$HUB_IMAGE" in
	*@*)
		digest=${HUB_IMAGE#*@}
		HUB_IMAGE=${HUB_IMAGE%%@*}
		;;
	*) digest=$(skopeo_run inspect --override-os linux --override-arch arm64 --format '{{.Digest}}' "docker://$HUB_IMAGE") ;;
	esac
	repo=${HUB_IMAGE%:*}
	if command -v skopeo > /dev/null 2>&1; then
		skopeo copy --override-os linux --override-arch arm64 "docker://$repo@$digest" "docker-archive:$archive:$HUB_IMAGE"
	else
		skopeo_run copy --override-os linux --override-arch arm64 "docker://$repo@$digest" "docker-archive:/files/hub-image.tar:$HUB_IMAGE"
	fi
fi

# The image id is the sha256 of the image's config, read off the name the manifest gives it (a
# docker-archive names it <hex>.json, an OCI-style one blobs/sha256/<hex>). box/check.sh runs this
# function on its own archive (P5-34); box-hub-image verifies the config's content on the box.
archive_image_id() {
	local config
	config=$(tar -xOf "$1" manifest.json | sed -n 's/.*"Config":"\([^"]*\)".*/\1/p' | head -1)
	config=${config##*/}
	config=${config%.json}
	echo "sha256:${config#sha256:}"
}
image_id=$(archive_image_id "$archive")
if [[ ! "$image_id" =~ ^sha256:[0-9a-f]{64}$ ]]; then
	echo "build.sh: could not read the image id from the archive's manifest ($image_id)" >&2
	exit 1
fi
log "hub image id $image_id, digest $digest"

# The store schema the hub of this checkout knows: the highest migration number (P5-11). It goes
# into the image and into the update bundle's manifest, where a box compares it with the schema of
# its own data before it offers the version. A release is built from the tag's checkout, so the
# hub image and these files are the same commit; a build that pairs another hub image with this
# checkout carries this checkout's number.
schema_version=$(find "$REPO/hub/BCentral.Hub.Core/Store/Migrations" -maxdepth 1 -name '[0-9][0-9][0-9][0-9]_*.sql' -printf '%f\n' 2> /dev/null | sort | tail -1 | cut -c1-4 | sed 's/^0*//')
if [[ ! "$schema_version" =~ ^[1-9][0-9]*$ ]]; then
	echo "build.sh: could not read the store schema version from hub/BCentral.Hub.Core/Store/Migrations" >&2
	exit 1
fi
log "store schema version $schema_version"

# ---- the stage's files -------------------------------------------------------------------------
mkdir -p "$STAGE/files/box"
# box/ as the repository tracks it, without the build tree and the pi-gen copies (provision.sh
# reads its siblings). Only tracked files (P5-37): a local build once carried box/agent/__pycache__
# into /usr/lib/bcentral/src, which CI's checkout never has. The contents are the working tree's,
# so a local build still takes an edit that is not committed yet.
git -C "$REPO" ls-files -z -- box ':!:box/build' ':!:box/pi-gen' | while IFS= read -r -d '' path; do
	rel=${path#box/}
	mkdir -p "$STAGE/files/box/$(dirname "$rel")"
	cp -P "$REPO/$path" "$STAGE/files/box/$rel"
done
[ -f "$STAGE/files/box/provision.sh" ] || {
	echo "build.sh: no tracked files of box/ were copied (is $REPO a git checkout?)" >&2
	exit 1
}
cat > "$STAGE/files/box/image.env" <<- EOF
	# The box image's facts, written by box/build.sh (read by compose, box-hub-image, the agent).
	BOX_IMAGE_VERSION=$VERSION
	BOX_DOMAIN=bcentral.dk
	BCENTRAL_HUB_IMAGE=$HUB_IMAGE
	BCENTRAL_HUB_IMAGE_DIGEST=$digest
	BCENTRAL_HUB_IMAGE_ID=$image_id
	BCENTRAL_HUB_SCHEMA_VERSION=$schema_version
	BOX_BUILT_AT=$(date -u +%Y-%m-%dT%H:%M:%SZ)
	BOX_GIT_SHA=$(git -C "$REPO" rev-parse HEAD 2> /dev/null || echo unknown)
EOF
chmod +x "$STAGE/prerun.sh" "$STAGE/00-install/00-run.sh" "$STAGE/files/box/provision.sh" "$STAGE/files/box/check.sh"
chmod +x "$STAGE"/files/box/bin/* "$STAGE/files/box/networkmanager/dispatcher.d/50-bcentral-uplink"

# ---- pi-gen config and hooks -------------------------------------------------------------------
{
	cat "$BOX/pi-gen/config"
	echo "# appended by box/build.sh"
	echo "FIRST_USER_PASS='$(head -c 24 /dev/urandom | base64 | tr -d '/+=')'"
	echo "export BOX_VERSION='$VERSION'"
	# What box/pi-gen/postrun.sh writes into the update bundle's manifest.
	echo "export BOX_HUB_DIGEST='$digest'"
	echo "export BOX_SCHEMA_VERSION='$schema_version'"
	echo "export BOX_MIN_FROM_VERSION='$MIN_FROM_VERSION'"
	echo "IMG_DATE='$(date -u +%Y-%m-%d)'"
	if [ -n "$APT_PROXY_ARG" ]; then
		echo "APT_PROXY='$APT_PROXY_ARG'"
	fi
} > "$PIGEN/config"
install -m 755 "$BOX/pi-gen/postrun.sh" "$PIGEN/postrun.sh"
install -m 755 "$BOX/pi-gen/run-in-container.sh" "$PIGEN/run-in-container.sh"
touch "$PIGEN/stage2/SKIP_IMAGES"
for s in stage3 stage4 stage5; do
	[ -d "$PIGEN/$s" ] && touch "$PIGEN/$s/SKIP" "$PIGEN/$s/SKIP_IMAGES"
done
# The trixie stage2 adds a cloud-init sub-stage (cloud-init + rpi-cloud-init-mods, seed files on
# the boot partition for Raspberry Pi Imager's customisation). The box is configured by its own
# portal and agent, never by cloud-init, so the whole sub-stage is skipped — ENABLE_CLOUD_INIT=0
# in box/pi-gen/config alone would still install the packages (a sub-stage's package list has no
# switch, only its run script has).
if [ -d "$PIGEN/stage2/04-cloud-init" ]; then
	touch "$PIGEN/stage2/04-cloud-init/SKIP"
fi

# ---- build ---------------------------------------------------------------------------------------
log "building the pi-gen container image"
docker build --quiet --build-arg BASE_IMAGE="$PIGEN_BASE_IMAGE" -t "$PIGEN_IMAGE" "$PIGEN" > /dev/null
# --continue reuses the work tree of a container kept by --keep (pi-gen's CONTINUE=1): the finished
# stages are not rebuilt, the changed stage runs again on the same root.
run_args=(--name "$CONTAINER")
log_container=$CONTAINER
if [ "$CONTINUE" = 1 ] && docker container inspect "$CONTAINER" > /dev/null 2>&1; then
	log "continuing in the work tree of $CONTAINER"
	run_args=(--rm --name "${CONTAINER}_cont" --volumes-from "$CONTAINER")
	log_container="${CONTAINER}_cont"
else
	docker rm -f "$CONTAINER" > /dev/null 2>&1 || true
fi
log "running pi-gen (this takes a while; the log is docker logs -f $log_container)"
set +e
# MSYS_NO_PATHCONV keeps Git Bash from rewriting the script's path inside the container.
MSYS_NO_PATHCONV=1 docker run "${run_args[@]}" --privileged \
	-e "GIT_HASH=$(git -C "$PIGEN" rev-parse HEAD)" \
	"$PIGEN_IMAGE" \
	bash /pi-gen/run-in-container.sh 2>&1 | tee "$WORK/out/build-docker.log"
rc=${PIPESTATUS[0]}
set -e
docker cp "$CONTAINER:/pi-gen/deploy/." "$WORK/out/" 2> /dev/null || true
if [ "$KEEP" != 1 ]; then
	docker rm -v "$CONTAINER" > /dev/null 2>&1 || true
fi
if [ "$rc" -ne 0 ]; then
	echo "build.sh: pi-gen failed ($rc); see $WORK/out/build-docker.log" >&2
	exit "$rc"
fi

elapsed=$(($(date +%s) - started))
log "done in $((elapsed / 60)) min $((elapsed % 60)) s"
ls -la "$WORK/out"
