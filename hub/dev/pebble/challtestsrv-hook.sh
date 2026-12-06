#!/bin/bash
# The Pebble test's DNS hook (P4-11): lego's exec provider calls it as
#   present -- <fqdn.> <value>   /   cleanup -- <fqdn.> <value>
# and it posts the TXT record to pebble-challtestsrv's management API — the same hook shape a real
# provider has (create the one TXT record, remove it afterwards). The call is logged so the test
# can assert the argument shape box-cert-manual relies on.
set -euo pipefail

action=${1:-}
shift || true
if [ "${1:-}" = "--" ]; then
	shift
fi
fqdn=${1:-}
value=${2:-}
server=${CHALLTESTSRV:-http://challtestsrv:8055}
log=${HOOK_LOG:-/data/hook.log}

echo "$action $fqdn $value" >> "$log"
case "$action" in
present)
	curl -fsS -X POST "$server/set-txt" -H 'Content-Type: application/json' \
		--data "$(jq -cn --arg host "$fqdn" --arg value "$value" '{host: $host, value: $value}')"
	;;
cleanup)
	curl -fsS -X POST "$server/clear-txt" -H 'Content-Type: application/json' \
		--data "$(jq -cn --arg host "$fqdn" '{host: $host}')"
	;;
*)
	echo "challtestsrv-hook: unknown action '$action'" >&2
	exit 2
	;;
esac
