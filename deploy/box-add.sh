#!/bin/bash
# deploy/box-add.sh <short> [--no-pairing] [--dry-run] (P4-11): adding a box, run on the admin
# workstation — never on a hub. Needs bash, curl, jq, ssh and DESEC_MANAGE_TOKEN (the deSEC
# account's management token; it lives on this workstation and nowhere else). It
#
#   1. creates A <short>.box.<domain> → 192.168.4.1 in the zone box.<domain>, which is delegated by
#      NS records to deSEC (the box's AP address: harmless publicly, and what a client that ignores
#      the AP's DNS resolves);
#   2. creates a deSEC token named box-<short> whose default policy denies writing anything and
#      whose one policy allows writing the TXT record _acme-challenge.<short> — all the box's lego
#      ever needs for DNS-01, and all a stolen box's token can do;
#   3. asks the internet hub for a pairing code: `ssh <hub-host> sudo bcentral box add <short>`
#      (an invitation of role hub, 16 base32 characters, 24 h, single use).
#
# It prints the token and the code once, for the wizard, and writes nothing to a file. --dry-run
# prints every request instead of sending it (box/check.sh compares that with a golden file).
#
# --no-pairing (P5-37, docs/open-questions.md 4.55): steps 1 and 2 only, for a box set up before
# the internet hub exists. No ssh and no code; the wizard's pairing field is left empty, and the
# box is paired later under Settings → Box with a code from `ssh <hub-host> sudo bcentral box add
# <short>` (step 3 by hand; running this script again would make a second token).
#
#   DESEC_MANAGE_TOKEN   required (not for --dry-run)
#   BCENTRAL_DOMAIN      default bcentral.dk        BCENTRAL_HUB_HOST   default hub.<domain> (the ssh target)
#   DESEC_API            default https://desec.io/api/v1
set -euo pipefail

usage() {
	echo "usage: box-add.sh <short> [--no-pairing] [--dry-run]" >&2
	echo "  DESEC_MANAGE_TOKEN in the environment; BCENTRAL_DOMAIN, BCENTRAL_HUB_HOST, DESEC_API optional" >&2
	exit 2
}

short=""
dry_run=0
pairing=1
for arg in "$@"; do
	case "$arg" in
	--dry-run) dry_run=1 ;;
	--no-pairing) pairing=0 ;;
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
	echo "box-add.sh: '$short' is not a box name (^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?$, BoxName in the contract)" >&2
	exit 1
fi

DOMAIN=${BCENTRAL_DOMAIN:-bcentral.dk}
ZONE="box.$DOMAIN"
HUB_HOST=${BCENTRAL_HUB_HOST:-hub.$DOMAIN}
API=${DESEC_API:-https://desec.io/api/v1}
AP_ADDRESS=192.168.4.1
FQDN="$short.$ZONE"

# jq builds every request body, a dry run included; curl and ssh only send.
if ! command -v jq > /dev/null 2>&1; then
	echo "box-add.sh: jq is required" >&2
	exit 1
fi
tools=(curl)
[ "$pairing" -eq 0 ] || tools+=(ssh)
for tool in "${tools[@]}"; do
	if [ "$dry_run" -eq 0 ] && ! command -v "$tool" > /dev/null 2>&1; then
		echo "box-add.sh: $tool is required" >&2
		exit 1
	fi
done
if [ "$dry_run" -eq 0 ] && [ -z "${DESEC_MANAGE_TOKEN:-}" ]; then
	echo "box-add.sh: DESEC_MANAGE_TOKEN is not set (the deSEC management token of the admin workstation)" >&2
	exit 1
fi

# desec <method> <path> [json body]: the request, or its description in a dry run. The response
# body is printed; the token never appears in any output. The dry run's lines go to the script's
# own stdout (fd 3), so a caller that discards the response body does not discard them.
exec 3>&1
desec() {
	local method=$1 path=$2 body=${3:-}
	if [ "$dry_run" -eq 1 ]; then
		if [ -n "$body" ]; then
			echo "DRY-RUN $method $API$path $(jq -c . <<< "$body")" >&3
		else
			echo "DRY-RUN $method $API$path" >&3
		fi
		return 0
	fi
	local -a args=(-fsS -X "$method" "$API$path" -H "Authorization: Token $DESEC_MANAGE_TOKEN" -H 'Accept: application/json')
	if [ -n "$body" ]; then
		args+=(-H 'Content-Type: application/json' --data "$body")
	fi
	curl "${args[@]}"
}

if [ "$pairing" -eq 1 ]; then
	echo "Adding box $short ($FQDN) to $ZONE at deSEC and to the internet hub $HUB_HOST"
else
	echo "Adding box $short ($FQDN) to $ZONE at deSEC; no pairing code (--no-pairing)"
fi

# 1. The A record (PUT creates or replaces the RRset: running this twice is harmless).
desec PUT "/domains/$ZONE/rrsets/$short/A/" "$(jq -cn --arg ip "$AP_ADDRESS" '{ttl: 3600, records: [$ip]}')" > /dev/null
echo "  A $FQDN -> $AP_ADDRESS"

# 2. The box's token: a token that can neither manage tokens nor domains, with a default policy
# that denies every write, then the one policy for its own challenge record.
token_json=$(desec POST "/auth/tokens/" "$(jq -cn --arg name "box-$short" '{name: $name, perm_manage_tokens: false, perm_create_domain: false, perm_delete_domain: false}')")
if [ "$dry_run" -eq 1 ]; then
	token_id="<token-id>"
	token_secret="<token>"
else
	token_id=$(jq -er .id <<< "$token_json")
	token_secret=$(jq -er .token <<< "$token_json")
fi
desec POST "/auth/tokens/$token_id/policies/rrsets/" '{"domain": null, "subname": null, "type": null, "perm_write": false}' > /dev/null
desec POST "/auth/tokens/$token_id/policies/rrsets/" "$(jq -cn --arg domain "$ZONE" --arg subname "_acme-challenge.$short" '{domain: $domain, subname: $subname, type: "TXT", perm_write: true}')" > /dev/null
echo "  deSEC token box-$short ($token_id): may write _acme-challenge.$short TXT in $ZONE and nothing else"

# 3. The pairing code from the internet hub's CLI (deploy/bcentral on the host).
if [ "$pairing" -eq 0 ]; then
	cat << EOF

Type these into the box's setup wizard (certificate provider: deSEC). They are shown once and
written to no file:

  box name       $short            -> https://$FQDN
  DNS token      $token_secret
  pairing code   (none: --no-pairing; leave the wizard's field empty)

The box runs on its own until it is paired. When the internet hub exists, mint its code with
  ssh $HUB_HOST sudo bcentral box add $short
and type it under Settings -> Box (valid 24 h, single use).

deploy/box-remove.sh $short reverses all of it.
EOF
	exit 0
fi
if [ "$dry_run" -eq 1 ]; then
	echo "DRY-RUN ssh $HUB_HOST sudo bcentral box add $short"
	code="<pairing-code>"
else
	# The name expands here, on purpose: it was validated above and the hub validates it again.
	# shellcheck disable=SC2029
	code=$(ssh "$HUB_HOST" sudo bcentral box add "$short")
	if ! [[ "$code" =~ ^[A-Z2-7]{16}$ ]]; then
		echo "box-add.sh: the hub did not answer with a pairing code" >&2
		exit 1
	fi
fi

cat << EOF

Type these into the box's setup wizard (certificate provider: deSEC). They are shown once and
written to no file:

  box name       $short            -> https://$FQDN
  DNS token      $token_secret
  pairing code   $code             (internet hub https://$HUB_HOST, valid 24 h, single use)

deploy/box-remove.sh $short reverses all of it.
EOF
