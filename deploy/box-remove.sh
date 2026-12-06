#!/bin/bash
# deploy/box-remove.sh <short> [--dry-run] (P4-11): a box leaves the association, or is lost — the
# procedure of docs/security.md's lost-box row, run on the admin workstation. It
#
#   1. deletes the box's deSEC token (box-<short>): the box can no longer touch DNS;
#   2. deletes A <short>.box.<domain> and a leftover _acme-challenge.<short> TXT;
#   3. revokes the box's hub device on the internet hub (`ssh <hub-host> sudo bcentral box revoke
#      <short>`): its sessions die, nothing it signs is accepted, it is no longer a peer;
#   4. tries to revoke the box's certificates: every unexpired certificate for the name is fetched
#      from the public CT logs (crt.sh), a fresh ACME account on this workstation proves DNS-01
#      control of the name with the management token (RFC 8555 §7.6 lets an account that holds
#      authorizations for every name in a certificate revoke it), and lego revokes each. If the CA
#      refuses, or lego is not installed here, the remaining exposure is the certificate's
#      lifetime — at most 90 days — and the staff guide's "a box is lost" page says so.
#
# Then, by hand, from the remaining box's portal: rotate the staff and wifi passphrases and the
# admin password, and re-pair the remaining boxes (app/README.md, "A box is lost"). --dry-run
# prints every request and command instead of running it.
#
#   DESEC_MANAGE_TOKEN   required (not for --dry-run)
#   BCENTRAL_DOMAIN      default bcentral.dk        BCENTRAL_HUB_HOST   default hub.<domain>
#   DESEC_API            default https://desec.io/api/v1
#   ACME_SERVER          default Let's Encrypt production;  ACME_EMAIL  default box-admin@<domain>
set -euo pipefail

usage() {
	echo "usage: box-remove.sh <short> [--dry-run]" >&2
	exit 2
}

short=""
dry_run=0
for arg in "$@"; do
	case "$arg" in
	--dry-run) dry_run=1 ;;
	-h | --help) usage ;;
	-*) usage ;;
	*)
		[ -z "$short" ] || usage
		short=$arg
		;;
	esac
done
[ -n "$short" ] || usage
if ! [[ "$short" =~ ^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?$ ]]; then
	echo "box-remove.sh: '$short' is not a box name" >&2
	exit 1
fi

DOMAIN=${BCENTRAL_DOMAIN:-bcentral.dk}
ZONE="box.$DOMAIN"
HUB_HOST=${BCENTRAL_HUB_HOST:-hub.$DOMAIN}
API=${DESEC_API:-https://desec.io/api/v1}
FQDN="$short.$ZONE"
ACME_SERVER=${ACME_SERVER:-https://acme-v02.api.letsencrypt.org/directory}
ACME_EMAIL=${ACME_EMAIL:-box-admin@$DOMAIN}
CRTSH=${CRTSH:-https://crt.sh}

# jq builds every request body, a dry run included; curl and ssh only send.
if ! command -v jq > /dev/null 2>&1; then
	echo "box-remove.sh: jq is required" >&2
	exit 1
fi
for tool in curl ssh; do
	if [ "$dry_run" -eq 0 ] && ! command -v "$tool" > /dev/null 2>&1; then
		echo "box-remove.sh: $tool is required" >&2
		exit 1
	fi
done
if [ "$dry_run" -eq 0 ] && [ -z "${DESEC_MANAGE_TOKEN:-}" ]; then
	echo "box-remove.sh: DESEC_MANAGE_TOKEN is not set" >&2
	exit 1
fi

failed=0
# The dry run's lines go to the script's own stdout (fd 3), so a caller that discards the
# response body does not discard them.
exec 3>&1
desec() {
	# desec <method> <path> [json body]: the request, or its description in a dry run.
	local method=$1 path=$2 body=${3:-}
	if [ "$dry_run" -eq 1 ]; then
		if [ -n "$body" ]; then
			echo "DRY-RUN $method $API$path $(jq -c . <<< "$body")" >&3
		else
			echo "DRY-RUN $method $API$path" >&3
		fi
		return 0
	fi
	local -a args=(-sS -X "$method" "$API$path" -H "Authorization: Token $DESEC_MANAGE_TOKEN" -H 'Accept: application/json' -o /dev/stdout -w '\n%{http_code}')
	if [ -n "$body" ]; then
		args+=(-H 'Content-Type: application/json' --data "$body")
	fi
	# The status code comes last; 404 is fine here (already gone), anything else above 299 is not.
	local out status
	out=$(curl "${args[@]}")
	status=${out##*$'\n'}
	out=${out%$'\n'*}
	case "$status" in
	2?? | 404) printf '%s' "$out" ;;
	*)
		echo "box-remove.sh: $method $path answered $status: $out" >&2
		return 1
		;;
	esac
}

echo "Removing box $short ($FQDN): token and records at deSEC, the hub device on $HUB_HOST, the certificates"

# 1. The token, found by its name.
tokens=$(desec GET "/auth/tokens/")
if [ "$dry_run" -eq 1 ]; then
	token_id="<id of token box-$short>"
else
	token_id=$(jq -r --arg name "box-$short" '.[] | select(.name == $name) | .id' <<< "$tokens" | head -1)
fi
if [ -n "$token_id" ]; then
	desec DELETE "/auth/tokens/$token_id/" > /dev/null
	echo "  deSEC token box-$short deleted"
else
	echo "  no deSEC token named box-$short (already gone)"
fi

# 2. The records.
desec DELETE "/domains/$ZONE/rrsets/$short/A/" > /dev/null
desec DELETE "/domains/$ZONE/rrsets/_acme-challenge.$short/TXT/" > /dev/null
echo "  A $FQDN and _acme-challenge.$short TXT deleted"

# 3. The hub device.
if [ "$dry_run" -eq 1 ]; then
	echo "DRY-RUN ssh $HUB_HOST sudo bcentral box revoke $short"
else
	# The name expands here, on purpose: validated above, validated again by the hub.
	# shellcheck disable=SC2029
	if ssh "$HUB_HOST" sudo bcentral box revoke "$short"; then
		echo "  hub device revoked on $HUB_HOST"
	else
		echo "  box-remove.sh: the hub could not revoke box $short (not paired?); check with: ssh $HUB_HOST sudo bcentral box list" >&2
		failed=1
	fi
fi

# 4. The certificates: proof of control first, then one revocation per unexpired certificate.
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
if [ "$dry_run" -eq 1 ]; then
	echo "DRY-RUN lego --accept-tos --email $ACME_EMAIL --path <workdir>/lego --server $ACME_SERVER --dns desec --domains $FQDN run   (DESEC_TOKEN=\$DESEC_MANAGE_TOKEN; proves control of the name)"
	echo "DRY-RUN GET $CRTSH/?q=$FQDN&output=json   (every unexpired certificate for the name)"
	echo "DRY-RUN GET $CRTSH/?d=<id>   (each certificate, PEM)"
	echo "DRY-RUN lego --accept-tos --email $ACME_EMAIL --path <workdir>/lego --server $ACME_SERVER --domains $FQDN revoke --reason 0   (each certificate, in turn, as <workdir>/lego/certificates/$FQDN.crt)"
elif ! command -v lego > /dev/null 2>&1; then
	echo "  lego is not installed on this workstation: the certificates were not revoked; the exposure is their lifetime (at most 90 days). Install lego and run this again, or accept it." >&2
	failed=1
else
	install -d -m 700 "$work/lego"
	export DESEC_TOKEN="$DESEC_MANAGE_TOKEN"
	if lego --accept-tos --email "$ACME_EMAIL" --path "$work/lego" --server "$ACME_SERVER" --dns desec --domains "$FQDN" run > "$work/lego-run.log" 2>&1; then
		echo "  DNS-01 control of $FQDN proven with a fresh ACME account"
		curl -fsS "$CRTSH/?q=$FQDN&output=json" > "$work/crt.json"
		now=$(date -u +%Y-%m-%dT%H:%M:%S)
		mapfile -t ids < <(jq -r --arg now "$now" '[.[] | select(.not_after > $now)] | unique_by(.serial_number) | .[].id' "$work/crt.json")
		if [ "${#ids[@]}" -eq 0 ]; then
			echo "  no unexpired certificate for $FQDN in the CT logs"
		fi
		for id in "${ids[@]}"; do
			curl -fsS "$CRTSH/?d=$id" > "$work/lego/certificates/$FQDN.crt"
			if lego --accept-tos --email "$ACME_EMAIL" --path "$work/lego" --server "$ACME_SERVER" --domains "$FQDN" revoke --reason 0 >> "$work/lego-revoke.log" 2>&1; then
				echo "  revoked certificate crt.sh id $id ($(openssl x509 -in "$work/lego/certificates/$FQDN.crt" -noout -serial 2> /dev/null || echo "serial unknown"))"
			else
				echo "  box-remove.sh: the CA refused to revoke crt.sh id $id: $(tail -1 "$work/lego-revoke.log")" >&2
				failed=1
			fi
		done
	else
		echo "  box-remove.sh: could not prove control of $FQDN (lego run failed): $(tail -1 "$work/lego-run.log")" >&2
		failed=1
	fi
	unset DESEC_TOKEN
fi

cat << EOF

Now, from the remaining box's portal (Settings -> Box): change the staff password, the admin
password and the wifi passphrase, and pair the remaining boxes again (app/README.md, "A box is lost").
EOF
if [ "$failed" -ne 0 ]; then
	echo "box-remove.sh: finished with the failures above; the certificate's lifetime is the remaining exposure" >&2
	exit 1
fi
