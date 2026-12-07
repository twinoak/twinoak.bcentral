#!/bin/bash
# deploy/restore.sh <backup.sqlite.age> --identity <age key file> [--volume <name>] [--dry-run]
# (P4-11): restores a backup deploy/backup.sh took (deploy/README.md, "Restore"). It decrypts the
# file with the backup key's private half — brought to the host for the occasion, never kept on
# it — and puts it in place as the store, following hub/README.md's restore steps:
#
#   - into the running deployment (the default): the hub is stopped, the backup is copied into the
#     volume, bcentral.sqlite and its -wal/-shm are moved aside as *.before-restore-<stamp>, the
#     copy becomes bcentral.sqlite, the hub is started and prints its identity (the same deviceId as before: it is in the file);
#   - into another volume (--volume <name>): for the restore drill the README asks for — a second
#     container on that volume proves the backup is whole without touching the live hub.
#
# The copy runs inside the hub image itself (its user owns /data), so no other image is needed.
# Run as root: the decrypted file is handed to that user, and to nobody else.
# --dry-run prints every command instead of running it.
set -euo pipefail

usage() {
	echo "usage: bcentral-restore <backup.sqlite.age> --identity <age key file> [--volume <name>] [--dry-run]" >&2
	exit 2
}

file=""
identity=""
volume=""
dry_run=0
while [ $# -gt 0 ]; do
	case "$1" in
	--identity)
		[ $# -ge 2 ] || usage
		identity=$2
		shift 2
		;;
	--volume)
		[ $# -ge 2 ] || usage
		volume=$2
		shift 2
		;;
	--dry-run)
		dry_run=1
		shift
		;;
	-h | --help) usage ;;
	-*) usage ;;
	*)
		[ -z "$file" ] || usage
		file=$1
		shift
		;;
	esac
done
if [ -z "$file" ] || [ -z "$identity" ]; then
	usage
fi

DEPLOY_DIR=${BCENTRAL_DEPLOY_DIR:-/opt/bcentral}
# The image the deployment runs (.env); the restore container is the same image.
image=""
if [ -f "$DEPLOY_DIR/.env" ]; then
	image=$(sed -n 's/^BCENTRAL_HUB_IMAGE=//p' "$DEPLOY_DIR/.env" | head -1)
fi
image=${BCENTRAL_HUB_IMAGE:-$image}
if [ -z "$image" ]; then
	if [ "$dry_run" -eq 1 ]; then
		image="ghcr.io/twinoak/bcentral-hub@sha256:<digest>"
	else
		echo "bcentral-restore: BCENTRAL_HUB_IMAGE is not in $DEPLOY_DIR/.env" >&2
		exit 1
	fi
fi
if [ "$dry_run" -eq 0 ]; then
	for tool in docker age; do
		if ! command -v "$tool" > /dev/null 2>&1; then
			echo "bcentral-restore: $tool is required" >&2
			exit 1
		fi
	done
	[ -s "$file" ] || {
		echo "bcentral-restore: $file is missing or empty" >&2
		exit 1
	}
	[ -s "$identity" ] || {
		echo "bcentral-restore: the identity file $identity is missing or empty" >&2
		exit 1
	}
fi

log() { echo "bcentral-restore: $*"; }
run() {
	if [ "$dry_run" -eq 1 ]; then
		echo "DRY-RUN $*"
		return 0
	fi
	"$@"
}

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
chmod 700 "$work"
run age -d -i "$identity" -o "$work/bcentral.sqlite" "$file"
# The container reads $work as 10001; a directory of root's, mode 700, is closed to it (P5-09).
run chown -R 10001:10001 "$work"
log "decrypted $(basename "$file")"

stamp=$(date -u +%Y%m%d-%H%M%S)
# What runs inside the container as the hub's user: the backup into the volume, and only when that
# worked the old store aside and the backup in its place. The
# single quotes are the point: $f expands in the container's shell, $stamp here.
# shellcheck disable=SC2016
place='cd /data && cp /restore/bcentral.sqlite restoring.sqlite && chmod 600 restoring.sqlite && for f in bcentral.sqlite bcentral.sqlite-wal bcentral.sqlite-shm; do if [ -e "$f" ]; then mv "$f" "$f.before-restore-'"$stamp"'"; fi; done && mv restoring.sqlite bcentral.sqlite && echo restored'

if [ -n "$volume" ]; then
	run docker volume create "$volume" > /dev/null
	run docker run --rm --user 10001:10001 -v "$volume:/data" -v "$work:/restore:ro" --entrypoint sh "$image" -c "$place"
	log "the backup is bcentral.sqlite in volume $volume; a hub on it: docker run --rm -v $volume:/data $image identity"
	exit 0
fi

run docker compose --project-directory "$DEPLOY_DIR" stop hub
run docker compose --project-directory "$DEPLOY_DIR" run --rm --no-deps -v "$work:/restore:ro" --entrypoint sh hub -c "$place"
run docker compose --project-directory "$DEPLOY_DIR" start hub
log "the hub is up on the restored store; the old files are /data/*.before-restore-$stamp in the volume"
run docker compose --project-directory "$DEPLOY_DIR" exec -T hub dotnet bcentral.dll identity
