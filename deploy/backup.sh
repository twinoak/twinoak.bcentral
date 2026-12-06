#!/bin/bash
# deploy/backup.sh (P4-11): the internet hub's nightly backup, run on the host as
# /usr/local/bin/bcentral-backup by bcentral-backup.timer (deploy/README.md, "Backups"). It
#
#   1. takes a consistent copy of the store inside the running container (`bcentral backup`,
#      SQLite's online backup; hub/README.md) and copies the file out;
#   2. encrypts it with age to the association's backup public key — the private half is on no
#      host of this system (docs/security.md): it lives with the person who keeps the kit's
#      paper — into BACKUP_DIR;
#   3. ships the encrypted file off the host with rclone (BACKUP_REMOTE) or scp (BACKUP_SCP);
#   4. removes the copies older than RETENTION_DAYS: the encrypted ones here and at the
#      destination, and the plain ones inside the hub's volume (kept 7 days there, for a quick
#      restore without the key).
#
# Configuration, /etc/bcentral/backup.env (mode 600; BCENTRAL_BACKUP_ENV names another file):
#   BCENTRAL_DEPLOY_DIR=/opt/bcentral             where docker-compose.yml and .env are
#   AGE_RECIPIENT=age1...                        the backup public key (age-keygen on the workstation)
#   BACKUP_DIR=/var/backups/bcentral              the encrypted copies on this host
#   BACKUP_REMOTE=remote:bucket/bcentral          an rclone destination (rclone config, as root), or
#   BACKUP_SCP=backup@host:/srv/bcentral-backups  an scp destination (root's key in its authorized_keys)
#   RETENTION_DAYS=30
#
# --dry-run prints every command instead of running it and needs no configuration file (the
# defaults above are shown); box/check.sh runs that. Nothing this script prints is a secret: the
# recipient is a public key, the paths are paths.
set -euo pipefail

dry_run=0
case "${1:-}" in
'') ;;
--dry-run) dry_run=1 ;;
-h | --help)
	echo "usage: bcentral-backup [--dry-run]"
	exit 0
	;;
*)
	echo "bcentral-backup: unknown argument $1" >&2
	exit 2
	;;
esac

env_file=${BCENTRAL_BACKUP_ENV:-/etc/bcentral/backup.env}
if [ -f "$env_file" ]; then
	# shellcheck disable=SC1090
	. "$env_file"
elif [ "$dry_run" -eq 0 ]; then
	echo "bcentral-backup: $env_file is missing (deploy/README.md, Backups)" >&2
	exit 1
fi
DEPLOY_DIR=${BCENTRAL_DEPLOY_DIR:-/opt/bcentral}
BACKUP_DIR=${BACKUP_DIR:-/var/backups/bcentral}
RETENTION_DAYS=${RETENTION_DAYS:-30}
PLAIN_DAYS=7
AGE_RECIPIENT=${AGE_RECIPIENT:-}
BACKUP_REMOTE=${BACKUP_REMOTE:-}
BACKUP_SCP=${BACKUP_SCP:-}
if [ "$dry_run" -eq 1 ]; then
	AGE_RECIPIENT=${AGE_RECIPIENT:-age1<recipient>}
	if [ -z "$BACKUP_REMOTE" ] && [ -z "$BACKUP_SCP" ]; then
		BACKUP_REMOTE="remote:bucket/bcentral"
	fi
fi

log() { echo "bcentral-backup: $*"; }

# run <command...>: the command, or its text in a dry run.
run() {
	if [ "$dry_run" -eq 1 ]; then
		echo "DRY-RUN $*"
		return 0
	fi
	"$@"
}

if [ -z "$AGE_RECIPIENT" ]; then
	echo "bcentral-backup: AGE_RECIPIENT is not set in $env_file" >&2
	exit 1
fi
if [ -z "$BACKUP_REMOTE" ] && [ -z "$BACKUP_SCP" ]; then
	echo "bcentral-backup: neither BACKUP_REMOTE (rclone) nor BACKUP_SCP (scp) is set in $env_file" >&2
	exit 1
fi
if [ "$dry_run" -eq 0 ]; then
	for tool in docker age; do
		if ! command -v "$tool" > /dev/null 2>&1; then
			echo "bcentral-backup: $tool is required" >&2
			exit 1
		fi
	done
fi

compose() {
	run docker compose --project-directory "$DEPLOY_DIR" "$@"
}

# 1. The copy inside the container; its path comes back on stdout (/data/backups/bcentral-<stamp>.sqlite).
if [ "$dry_run" -eq 1 ]; then
	inside="/data/backups/bcentral-<yyyyMMdd-HHmmss>.sqlite"
	compose exec -T hub dotnet bcentral.dll backup
else
	inside=$(docker compose --project-directory "$DEPLOY_DIR" exec -T hub dotnet bcentral.dll backup | tail -1)
	case "$inside" in
	/data/backups/bcentral-*.sqlite) ;;
	*)
		echo "bcentral-backup: the hub did not answer with a backup path: $inside" >&2
		exit 1
		;;
	esac
fi
name=$(basename "$inside")
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
compose cp "hub:$inside" "$work/$name"
log "took $name"

# 2. Encrypted to the backup key; the plain copy in $work goes with the trap.
run install -d -m 700 "$BACKUP_DIR"
run age -r "$AGE_RECIPIENT" -o "$BACKUP_DIR/$name.age" "$work/$name"
run chmod 600 "$BACKUP_DIR/$name.age"
log "encrypted to $BACKUP_DIR/$name.age"

# 3. Off the host.
if [ -n "$BACKUP_REMOTE" ]; then
	run rclone copy "$BACKUP_DIR/$name.age" "$BACKUP_REMOTE"
	log "copied to $BACKUP_REMOTE"
else
	run scp -q "$BACKUP_DIR/$name.age" "$BACKUP_SCP/"
	log "copied to $BACKUP_SCP"
fi

# 4. Retention: here, at the destination, and the plain copies inside the volume.
run find "$BACKUP_DIR" -name 'bcentral-*.sqlite.age' -type f -mtime "+$RETENTION_DAYS" -delete
if [ -n "$BACKUP_REMOTE" ]; then
	run rclone delete --min-age "${RETENTION_DAYS}d" --include 'bcentral-*.sqlite.age' "$BACKUP_REMOTE"
else
	# user@host:/path → the find runs over ssh on the destination host.
	run ssh "${BACKUP_SCP%%:*}" find "${BACKUP_SCP#*:}" -name "'bcentral-*.sqlite.age'" -type f -mtime "+$RETENTION_DAYS" -delete
fi
compose exec -T hub find /data/backups -name 'bcentral-*.sqlite' -type f -mtime "+$PLAIN_DAYS" -delete
log "kept $RETENTION_DAYS days of encrypted copies, $PLAIN_DAYS days of plain ones in the volume"
