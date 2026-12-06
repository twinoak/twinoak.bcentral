#!/bin/bash
# The box's certificate flow against Pebble (P4-11), run inside the "box" container of
# hub/dev/docker-compose.pebble.yml with the repository mounted read-only at /repo. It lays out a
# /data like the box's (box.env, applied.json, lego, cert), then runs the real box/bin/box-cert with
# its hooks and asserts, step by step:
#
#   1. the first issuance for test.box.bcentral.dk: an EC key, fullchain.pem for the name,
#      renewal.json ok, the hook's argument shape (present -- <fqdn.> <value>);
#   2. `run` again with 90 days left does nothing (renewal.json untouched);
#   3. Caddy serves the certificate from /data/cert with the box's operational Caddyfile;
#   4. `force` renews: a new serial, Caddy reloaded by the hook and serving the new one;
#   5. the manual provider: box-cert waits with the TXT record in pending-challenge.json, the
#      "admin" (this script) publishes it, lego's propagation check sees it, the certificate
#      arrives and the pending record is gone;
#   6. a provider that publishes nothing fails fast with the reason in renewal.json and exit 1;
#   7. a second `box-cert` while one runs says so and exits 0 (the lock).
#
# Exit 0 only when every step passed; compose returns this container's code (--exit-code-from).
#
# The single-quoted `bash -c` strings below keep their $(...) for the inner shell on purpose.
# shellcheck disable=SC2016
set -euo pipefail

export BOX_DATA=/data
export BOX_LIB=/repo/box/bin
export BOX_CERT_LOCK=/tmp/box-cert.lock
NAME="test"
DOMAIN=bcentral.dk
FQDN=$NAME.box.$DOMAIN
CHALLTESTSRV=${CHALLTESTSRV:-http://challtestsrv:8055}
export HOOK_LOG=/data/hook.log
# --force: the Caddyfile's text is unchanged when only the certificate files behind it changed,
# and Caddy skips a reload of an unchanged configuration (Debian's caddy.service passes it too).
export BOX_CERT_RELOAD="caddy reload --config /data/caddy/Caddyfile --adapter caddyfile --force"

failed=0
pass() { printf '  ok   %s\n' "$1"; }
fail() {
	printf '  FAIL %s\n' "$1"
	failed=1
}
expect() {
	# expect <label> <command...>: the command must succeed; its output is shown on failure.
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
expect_fail() {
	local label=$1
	shift
	local out
	if out=$("$@" 2>&1); then
		fail "$label (succeeded, expected failure)"
		printf '%s\n' "$out" | sed 's/^/       /'
	else
		pass "$label"
	fi
}

write_env() {
	# write_env <provider>: /data/box.env as the agent writes it (box/agent/box_agent_render.py).
	{
		echo "# Written by the Pebble test; the box's agent writes this file on the box."
		echo "BOX_SETUP_PASSPHRASE=bcentral-setup"
		echo "BOX_DOMAIN=$DOMAIN"
		echo "BOX_ACME_EMAIL=box-test@example.org"
		echo "BOX_CERT_PROVIDER=$1"
	} > /data/box.env
	chmod 600 /data/box.env
}

serial_served() {
	# The serial of the certificate Caddy presents for the box name on :443.
	openssl s_client -connect 127.0.0.1:443 -servername "$FQDN" < /dev/null 2> /dev/null | openssl x509 -noout -serial 2> /dev/null | sed 's/^serial=//'
}

serial_on_disk() {
	openssl x509 -in /data/cert/fullchain.pem -noout -serial | sed 's/^serial=//'
}

wait_for() {
	# wait_for <seconds> <command...>: polls once a second.
	local seconds=$1
	shift
	local i
	for ((i = 0; i < seconds; i++)); do
		if "$@" > /dev/null 2>&1; then
			return 0
		fi
		sleep 1
	done
	return 1
}

echo "box-cert-test: lego $(dpkg-query -W -f='${Version}' lego), caddy $(dpkg-query -W -f='${Version}' caddy), $(openssl version)"

# ---- the box's /data ----------------------------------------------------------------------------
install -d -m 700 /data/box /data/lego
install -d -m 750 /data/cert /data/caddy
printf '{"association":{"name":"Test association","boxName":"%s"},"wifi":{"ssid":"BCentral-TEST","passphrase":"korrekt-hest-batteri-7"},"uplink":{"kind":"ethernet"},"certificate":{"provider":"desec"},"timezone":"Europe/Copenhagen"}\n' "$NAME" > /data/box/applied.json
chmod 600 /data/box/applied.json
# Pebble's ACME API answers with a certificate from its own test root, which lego must trust.
[ -s "${LEGO_CA_CERTIFICATES:?}" ]

echo "waiting for pebble and challtestsrv"
wait_for 60 curl -fsS --cacert "$LEGO_CA_CERTIFICATES" "${BOX_ACME_SERVER:?}" || {
	echo "pebble did not answer at $BOX_ACME_SERVER"
	exit 1
}
wait_for 30 curl -fsS -X POST "$CHALLTESTSRV/clear-txt" -H 'Content-Type: application/json' --data '{"host":"_acme-challenge.probe."}' || {
	echo "challtestsrv did not answer at $CHALLTESTSRV"
	exit 1
}

# ---- 1. first issuance with the exec provider (the hook posts the record, as a real provider would)
echo "1. first issuance"
write_env exec
export BOX_CERT_EXEC_PATH=/repo/hub/dev/pebble/challtestsrv-hook.sh
expect "box-cert run issues the first certificate" "$BOX_LIB/box-cert" run
expect "fullchain.pem and privkey.pem are under /data/cert" bash -c '[ -s /data/cert/fullchain.pem ] && [ -s /data/cert/privkey.pem ]'
expect "the certificate is for $FQDN" bash -c "openssl x509 -in /data/cert/fullchain.pem -noout -ext subjectAltName | grep -q 'DNS:$FQDN'"
expect "the key is EC256 (lego --key-type ec256)" bash -c "openssl pkey -in /data/cert/privkey.pem -noout -text | grep -qE 'ASN1 OID: prime256v1|NIST CURVE: P-256'"
expect "the key never left /data: lego's copy is under /data/lego" bash -c "[ -s '/data/lego/certificates/$FQDN.key' ] && cmp -s '/data/lego/certificates/$FQDN.key' /data/cert/privkey.pem"
expect "the certificate files are 640" bash -c '[ "$(stat -c %a /data/cert/privkey.pem)" = 640 ] && [ "$(stat -c %a /data/cert/fullchain.pem)" = 640 ]'
expect "renewal.json says ok" bash -c '[ "$(jq -r .result /data/cert/renewal.json)" = ok ] && jq -e .at /data/cert/renewal.json > /dev/null'
expect "the hook was called as present -- <fqdn.> <value> then cleanup" bash -c "grep -qE '^present _acme-challenge\.$FQDN\. [A-Za-z0-9_-]{40,}\$' /data/hook.log && grep -qE '^cleanup _acme-challenge\.$FQDN\. ' /data/hook.log"
expect "the ACME account is one per box under /data/lego/accounts" bash -c 'ls /data/lego/accounts/*/box-test@example.org/account.json > /dev/null'
first_at=$(jq -r .at /data/cert/renewal.json)
serial1=$(serial_on_disk)
echo "       serial $serial1, issued $first_at"

# ---- 2. a second run with 90 days left does nothing --------------------------------------------
echo "2. run again"
sleep 1
# The run's output is shown: lego's "no renewal" line is the fact this step rests on.
if "$BOX_LIB/box-cert" run > /data/run2.log 2>&1; then
	pass "box-cert run with 90 days left exits 0"
else
	fail "box-cert run with 90 days left exits 0"
fi
sed 's/^/       /' /data/run2.log
expect "renewal.json is untouched" bash -c "[ \"\$(jq -r .at /data/cert/renewal.json)\" = '$first_at' ]"
expect "the serial is unchanged" bash -c "[ \"\$(openssl x509 -in /data/cert/fullchain.pem -noout -serial | sed 's/^serial=//')\" = '$serial1' ]"

# ---- 3. Caddy serves it with the box's operational Caddyfile ----------------------------------
echo "3. caddy"
install -m 644 /repo/box/caddy/captive.caddy /data/caddy/captive.caddy
install -m 644 /repo/box/caddy/Caddyfile.operational /data/caddy/Caddyfile
export BOX_NAME=$NAME BOX_DOMAIN=$DOMAIN BOX_CERT_DIR=/data/cert
expect "the operational Caddyfile validates with the issued certificate" caddy validate --config /data/caddy/Caddyfile --adapter caddyfile
caddy start --config /data/caddy/Caddyfile --adapter caddyfile > /data/caddy.log 2>&1
expect "caddy serves https://$FQDN with the issued certificate" wait_for 15 bash -c "[ \"\$(openssl s_client -connect 127.0.0.1:443 -servername $FQDN < /dev/null 2> /dev/null | openssl x509 -noout -serial | sed 's/^serial=//')\" = '$serial1' ]"

# ---- 4. a forced renewal: new serial, Caddy reloaded by the hook -------------------------------
echo "4. forced renewal"
expect "box-cert force renews" "$BOX_LIB/box-cert" force
serial2=$(serial_on_disk)
expect "a new certificate is on disk" bash -c "[ '$serial2' != '$serial1' ]"
expect "renewal.json moved on" bash -c "[ \"\$(jq -r .result /data/cert/renewal.json)\" = ok ] && [ \"\$(jq -r .at /data/cert/renewal.json)\" != '$first_at' ]"
expect "caddy serves the renewed certificate after the hook's reload" wait_for 15 bash -c "[ \"\$(openssl s_client -connect 127.0.0.1:443 -servername $FQDN < /dev/null 2> /dev/null | openssl x509 -noout -serial | sed 's/^serial=//')\" = '$serial2' ]"
echo "       serial $serial1 -> $serial2"

# ---- 5. the manual provider: the record is shown, the admin publishes it ------------------------
echo "5. manual provider"
write_env manual
export EXEC_PROPAGATION_TIMEOUT=120 EXEC_POLLING_INTERVAL=2
"$BOX_LIB/box-cert" force > /data/manual.log 2>&1 &
manual_pid=$!
expect "box-cert writes the TXT record to publish while it waits" wait_for 30 test -s /data/cert/pending-challenge.json
if [ -s /data/cert/pending-challenge.json ]; then
	expect "the pending record names _acme-challenge.$FQDN" bash -c "[ \"\$(jq -r .name /data/cert/pending-challenge.json)\" = '_acme-challenge.$FQDN' ] && [ \"\$(jq -r .type /data/cert/pending-challenge.json)\" = TXT ] && jq -e .since /data/cert/pending-challenge.json > /dev/null"
	# The admin creates the record at their DNS provider; here that is challtestsrv.
	value=$(jq -r .value /data/cert/pending-challenge.json)
	curl -fsS -X POST "$CHALLTESTSRV/set-txt" -H 'Content-Type: application/json' --data "$(jq -cn --arg host "_acme-challenge.$FQDN." --arg value "$value" '{host: $host, value: $value}')"
fi
if wait "$manual_pid"; then
	pass "box-cert finished once the record was published"
else
	fail "box-cert with the manual provider failed"
	sed 's/^/       /' /data/manual.log
fi
serial3=$(serial_on_disk)
expect "a third certificate is on disk" bash -c "[ '$serial3' != '$serial2' ]"
expect "the pending record is gone" bash -c '[ ! -e /data/cert/pending-challenge.json ]'
curl -fsS -X POST "$CHALLTESTSRV/clear-txt" -H 'Content-Type: application/json' --data "{\"host\":\"_acme-challenge.$FQDN.\"}"
unset EXEC_PROPAGATION_TIMEOUT EXEC_POLLING_INTERVAL

# ---- 6. a failing run leaves the reason in renewal.json ----------------------------------------
echo "6. a failing run"
write_env exec
export BOX_CERT_EXEC_PATH=/bin/true EXEC_PROPAGATION_TIMEOUT=3 EXEC_POLLING_INTERVAL=1
before=$(jq -r .at /data/cert/renewal.json)
sleep 1
expect_fail "box-cert force with a hook that publishes nothing fails" "$BOX_LIB/box-cert" force
expect "renewal.json carries the failure" bash -c "jq -r .result /data/cert/renewal.json | grep -q '^failed: ' && [ \"\$(jq -r .at /data/cert/renewal.json)\" != '$before' ]"
expect "the certificate on disk is still the good one" bash -c "[ \"\$(openssl x509 -in /data/cert/fullchain.pem -noout -serial | sed 's/^serial=//')\" = '$serial3' ]"
echo "       result: $(jq -r .result /data/cert/renewal.json)"
unset EXEC_PROPAGATION_TIMEOUT EXEC_POLLING_INTERVAL

# ---- 7. one run at a time ------------------------------------------------------------------------
echo "7. the lock"
exec 9> "$BOX_CERT_LOCK"
flock 9
expect "a second box-cert while one holds the lock exits 0 and says so" bash -c "'$BOX_LIB/box-cert' run | grep -q 'in progress'"
flock -u 9

echo "8. status"
# Pebble's certificates (like Let's Encrypt's) carry the name in the SAN and no subject CN.
expect "box-cert status prints the certificate's name and serial" bash -c "'$BOX_LIB/box-cert' status | grep -q 'DNS:$FQDN' && '$BOX_LIB/box-cert' status | grep -q 'serial=$serial3'"

caddy stop > /dev/null 2>&1 || true
if [ "$failed" -ne 0 ]; then
	echo "box-cert-test: FAILED"
	exit 1
fi
echo "box-cert-test: all passed"
