#!/bin/bash
# deploy/check-headers.sh <url> [--code <6 digits>] (P4-17): the post-deployment check of a running
# hub from the outside, with curl — for the reviewer to run against https://hub.<domain> and against
# a box (https://<short>.box.<domain>, from the box's wifi). It checks
#
#   1. the hub answers: GET /healthz is 200 {"ok":true}, GET /version names the contract;
#   2. the security headers on every kind of answer (the app, an API route, a 401, a 404):
#      X-Content-Type-Options, Referrer-Policy, Permissions-Policy, Cross-Origin-Opener-Policy, a
#      CSP with default-src 'self' and frame-ancestors 'none' and without unsafe-inline or
#      unsafe-eval, and Strict-Transport-Security over https;
#   3. the TLS redirect: plain http on the same host answers a redirect to https, or nothing;
#   4. nothing but /auth/*, /healthz, /version, /.well-known/bcentral-hub.json and the app answers
#      without a session: /admin/*, /box/*, /sync/*, /events, /radio/*, /peers are 401
#      session_required, a state-changing request without X-BCentral-Request is 403, an unknown
#      origin gets no CORS allowance, and no unauthenticated answer sets a cookie;
#   5. with --code (a fresh invitation read off a logged-in device): a throwaway device is enrolled
#      and logged out again, to read the cookie's flags off the wire — __Host-bcentral, Secure,
#      HttpOnly, SameSite=Strict, Path=/ — and the enrolment's 201. The device stays in the
#      association's device list under the name "check-headers <date>": revoke it in the portal
#      afterwards (the script prints its id). Without --code the cookie check is skipped.
#
# One line per check, `ok` or `FAIL`; exit 1 when anything failed. Needs curl and openssl (the
# throwaway key); nothing is written anywhere but a temporary directory.
set -euo pipefail

usage() {
	echo "usage: check-headers.sh <https://hub-or-box> [--code <6 digits>]" >&2
	exit 2
}

url=""
code=""
while [ $# -gt 0 ]; do
	case "$1" in
	--code)
		[ $# -ge 2 ] || usage
		code=$2
		shift 2
		;;
	-h | --help) usage ;;
	-*) usage ;;
	*)
		[ -z "$url" ] || usage
		url=${1%/}
		shift
		;;
	esac
done
[ -n "$url" ] || usage
if ! [[ "$url" =~ ^https?://[A-Za-z0-9.:-]+$ ]]; then
	echo "check-headers.sh: '$url' is not an origin (https://host[:port])" >&2
	exit 1
fi
if [ -n "$code" ] && ! [[ "$code" =~ ^[0-9]{6}$ ]]; then
	echo "check-headers.sh: the code is six digits" >&2
	exit 1
fi
for tool in curl openssl; do
	if ! command -v "$tool" > /dev/null 2>&1; then
		echo "check-headers.sh: $tool is required" >&2
		exit 1
	fi
done

failed=0
pass() { printf '  ok   %s\n' "$1"; }
fail() {
	printf '  FAIL %s\n' "$1"
	failed=1
}
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
ULID=01JEJ00000000000000000CHK1

# request <method> <path> [curl args...]: the status code on stdout, the headers in $TMP/headers
# and the body in $TMP/body. A connection failure is the status 000.
request() {
	local method=$1 path=$2
	shift 2
	curl -sS -o "$TMP/body" -D "$TMP/headers" -w '%{http_code}' -X "$method" --max-time 20 "$@" "$url$path" 2> /dev/null || echo 000
}
header() {
	# header <name>: the value of the header in the last answer, lower-cased name match, trimmed.
	tr -d '\r' < "$TMP/headers" | awk -v name="$(printf '%s' "$1" | tr '[:upper:]' '[:lower:]')" -F': ' 'tolower($1) == name { sub(/^[^:]*: /, ""); print; exit }'
}
has_header() {
	[ -n "$(header "$1")" ]
}

echo "the hub at $url"
status=$(request GET /healthz)
if [ "$status" = 200 ] && grep -q '"ok":true' "$TMP/body"; then
	pass "GET /healthz is 200 {\"ok\":true}"
else
	fail "GET /healthz answered $status: $(head -c 200 "$TMP/body")"
	echo "check-headers.sh: the hub does not answer; nothing else is checked" >&2
	exit 1
fi
status=$(request GET /version)
if [ "$status" = 200 ] && grep -q '"contractVersion"' "$TMP/body"; then
	pass "GET /version: $(tr -d '\n' < "$TMP/body" | head -c 160)"
else
	fail "GET /version answered $status"
fi

echo "security headers"
check_headers() {
	# check_headers <label> <method> <path> [curl args...]
	local label=$1 method=$2 path=$3
	shift 3
	local status csp
	status=$(request "$method" "$path" "$@")
	local problems=()
	[ "$(header X-Content-Type-Options)" = nosniff ] || problems+=("X-Content-Type-Options")
	[ "$(header Referrer-Policy)" = no-referrer ] || problems+=("Referrer-Policy")
	has_header Permissions-Policy || problems+=("Permissions-Policy")
	[ "$(header Cross-Origin-Opener-Policy)" = same-origin ] || problems+=("Cross-Origin-Opener-Policy")
	csp=$(header Content-Security-Policy)
	case "$csp" in
	"default-src 'self';"*) ;;
	*) problems+=("CSP default-src") ;;
	esac
	case "$csp" in *"frame-ancestors 'none'"*) ;; *) problems+=("CSP frame-ancestors") ;; esac
	case "$csp" in *unsafe-inline* | *unsafe-eval*) problems+=("CSP unsafe-*") ;; esac
	case "$url" in
	https://*)
		case "$(header Strict-Transport-Security)" in
		max-age=*) ;;
		*) problems+=("Strict-Transport-Security") ;;
		esac
		;;
	esac
	if [ ${#problems[@]} -eq 0 ]; then
		pass "$label ($method $path → $status): every header"
	else
		fail "$label ($method $path → $status): missing or wrong: ${problems[*]}"
	fi
}
check_headers "the app" GET /
check_headers "a public API route" GET /auth/me
check_headers "a 401" GET /sync/summary
check_headers "a 404" GET /sync/nope
check_headers "a static asset path" GET /manifest.webmanifest
check_headers "a refused POST" POST /auth/invitations -H 'X-BCentral-Request: 1' -H 'Content-Type: application/json' --data '{}'

echo "TLS"
case "$url" in
https://*)
	host=${url#https://}
	http_status=$(curl -sS -o /dev/null -D "$TMP/headers" -w '%{http_code}' --max-time 10 "http://$host/healthz" 2> /dev/null || echo 000)
	location=$(header Location)
	case "$http_status" in
	301 | 302 | 307 | 308)
		case "$location" in
		https://*) pass "plain http redirects to $location ($http_status)" ;;
		*) fail "plain http answers $http_status with Location '$location', not https" ;;
		esac
		;;
	000) pass "plain http is not answered at all (nothing listens on 80)" ;;
	*) fail "plain http answers $http_status instead of a redirect to https" ;;
	esac
	if openssl s_client -connect "${host/:/ }" -servername "${host%%:*}" < /dev/null > "$TMP/tls" 2>&1; then
		:
	fi
	if grep -q 'Verify return code: 0 (ok)' "$TMP/tls"; then
		pass "the certificate chain verifies ($(sed -n 's/^ *Protocol *: *//p' "$TMP/tls" | head -1))"
	else
		fail "the certificate chain does not verify: $(sed -n 's/^ *Verify return code: //p' "$TMP/tls" | head -1)"
	fi
	;;
*)
	pass "plain http origin given: the redirect and the chain are not checked (a box in setup mode, or a local run)"
	;;
esac

echo "unauthenticated"
expect() {
	# expect <label> <status> <code> <method> <path> [curl args...]
	local label=$1 want=$2 code_want=$3 method=$4 path=$5
	shift 5
	local status
	status=$(request "$method" "$path" "$@")
	if [ "$status" = "$want" ] && { [ -z "$code_want" ] || grep -q "\"code\":\"$code_want\"" "$TMP/body"; }; then
		pass "$label: $method $path → $status${code_want:+ $code_want}"
	else
		fail "$label: $method $path → $status (wanted $want${code_want:+ $code_want}): $(head -c 160 "$TMP/body")"
	fi
	if has_header Set-Cookie; then
		fail "$method $path set a cookie without a session"
	fi
}
CSRF=(-H 'X-BCentral-Request: 1' -H 'Content-Type: application/json')
expect "admin devices" 401 session_required GET /admin/devices
expect "admin audit" 401 session_required GET /admin/audit
expect "revoke a device" 401 session_required DELETE "/admin/devices/$ULID" "${CSRF[@]}"
expect "change a password" 401 session_required POST /admin/password "${CSRF[@]}" --data '{"role":"staff","newPassword":"check-headers-never-set"}'
expect "box status" 401 session_required GET /box/status
expect "box config" 401 session_required GET /box/config
expect "box config write" 401 session_required PUT /box/config "${CSRF[@]}" --data '{}'
expect "box apply" 401 session_required POST /box/apply "${CSRF[@]}"
expect "box reboot" 401 session_required POST /box/reboot "${CSRF[@]}"
expect "box factory reset" 401 session_required POST /box/factory-reset "${CSRF[@]}" --data '{"confirm":"factory reset"}'
expect "box verify" 401 session_required GET /box/verify-journal
expect "sync summary" 401 session_required GET /sync/summary
expect "sync since" 401 session_required GET "/sync/since?device=$ULID&seq=0"
expect "sync push" 401 session_required POST /sync/entries "${CSRF[@]}" --data '{}'
expect "the event stream" 401 session_required GET /events
expect "radio state" 401 session_required GET /radio/state
expect "radio send" 401 session_required POST /radio/send "${CSRF[@]}" --data '{}'
expect "peers" 401 session_required GET /peers
expect "an invitation" 401 session_required POST /auth/invitations "${CSRF[@]}"
expect "a forged cookie" 401 session_required GET /sync/summary -H "Cookie: __Host-bcentral=$ULID.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
expect "no CSRF header" 403 csrf_header_missing POST /auth/invitations -H 'Content-Type: application/json'
expect "a login for an unknown device" 403 device_not_enrolled POST /auth/login "${CSRF[@]}" --data "{\"deviceId\":\"$ULID\",\"unixTime\":1,\"nonce\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\",\"signature\":\"$(printf 'A%.0s' $(seq 1 86))\"}"
expect "an enrol body that claims a role" 403 role_not_claimable POST /auth/enroll "${CSRF[@]}" --data '{"code":"000000","deviceName":"x","role":"hub","publicKey":{"kty":"EC","crv":"P-256","x":"f83OJ3D2xF1Bg8vub9tLe1gHMzV76e8Tus9uPHvRVEU","y":"x_FEzRu9m36HLN_tue659LNpXW6pCyStikYjKIWI5a0"}}'
expect "a 2 MiB body" 413 body_too_large POST /sync/entries "${CSRF[@]}" -H 'Content-Length: 2097153' --data-binary "@/dev/null"
status=$(request GET /healthz -H 'Origin: https://evil.example')
if [ "$status" = 200 ] && ! has_header Access-Control-Allow-Origin; then
	pass "an unknown origin gets no CORS allowance"
else
	fail "an unknown origin: $status, Access-Control-Allow-Origin '$(header Access-Control-Allow-Origin)'"
fi
status=$(request GET /.well-known/bcentral-hub.json)
if [ "$status" = 200 ] && grep -q '"publicKey"' "$TMP/body"; then
	pass "the hub's identity is public: $(sed -n 's/.*"hubId":"\([0-9A-Z]*\)".*/hubId \1/p' "$TMP/body")"
else
	fail "GET /.well-known/bcentral-hub.json answered $status"
fi

echo "the session cookie"
if [ -z "$code" ]; then
	pass "skipped: no --code given (an invitation code enrols a throwaway device to read the cookie off the wire)"
else
	# A throwaway P-256 key: the JWK's x and y are the last 64 bytes of the DER public key.
	openssl ecparam -name prime256v1 -genkey -noout -out "$TMP/key.pem" 2> /dev/null
	openssl ec -in "$TMP/key.pem" -pubout -outform DER -out "$TMP/pub.der" 2> /dev/null
	b64url() { base64 | tr -d '\n' | tr '+/' '-_' | tr -d '='; }
	x=$(tail -c 64 "$TMP/pub.der" | head -c 32 | b64url)
	y=$(tail -c 32 "$TMP/pub.der" | b64url)
	name="check-headers $(date -u +%Y-%m-%dT%H:%MZ)"
	status=$(request POST /auth/enroll "${CSRF[@]}" --data "{\"code\":\"$code\",\"deviceName\":\"$name\",\"publicKey\":{\"kty\":\"EC\",\"crv\":\"P-256\",\"x\":\"$x\",\"y\":\"$y\"}}")
	if [ "$status" != 201 ]; then
		fail "POST /auth/enroll with the code answered $status: $(head -c 200 "$TMP/body")"
	else
		device=$(sed -n 's/.*"deviceId":"\([0-9A-Z]\{26\}\)".*/\1/p' "$TMP/body")
		cookie=$(header Set-Cookie)
		lower=$(printf '%s' "$cookie" | tr '[:upper:]' '[:lower:]')
		problems=()
		case "$lower" in __host-bcentral=*) ;; *) problems+=("name") ;; esac
		case "$lower" in *"; secure"*) ;; *) problems+=("Secure") ;; esac
		case "$lower" in *"; httponly"*) ;; *) problems+=("HttpOnly") ;; esac
		case "$lower" in *"samesite=strict"*) ;; *) problems+=("SameSite=Strict") ;; esac
		case "$lower" in *"path=/"*) ;; *) problems+=("Path=/") ;; esac
		case "$lower" in *domain=*) problems+=("a Domain attribute") ;; esac
		if [ ${#problems[@]} -eq 0 ]; then
			pass "enrolled device $device: the cookie is __Host-bcentral; Secure; HttpOnly; SameSite=Strict; Path=/"
		else
			fail "enrolled device $device: the cookie lacks ${problems[*]}: ${cookie%%=*}=…;${cookie#*;}"
		fi
		value=${cookie%%;*}
		status=$(request GET /auth/me -H "Cookie: $value")
		if [ "$status" = 200 ] && grep -q '"authenticated":true' "$TMP/body"; then
			pass "the cookie is a session: GET /auth/me is authenticated"
		else
			fail "GET /auth/me with the cookie answered $status"
		fi
		status=$(request POST /auth/logout "${CSRF[@]}" -H "Cookie: $value")
		cleared=$(header Set-Cookie | tr '[:upper:]' '[:lower:]')
		if [ "$status" = 204 ] && [[ "$cleared" == __host-bcentral=\;* ]] && [[ "$cleared" == *"; secure"* ]] && [[ "$cleared" == *"; httponly"* ]]; then
			pass "POST /auth/logout is 204 and clears the cookie with the same flags"
		else
			fail "POST /auth/logout answered $status with Set-Cookie '$cleared'"
		fi
		status=$(request GET /sync/summary -H "Cookie: $value")
		if [ "$status" = 401 ]; then
			pass "the cookie is dead after the logout"
		else
			fail "the cookie still works after the logout ($status)"
		fi
		echo "  note the device '$name' ($device) is enrolled now: revoke it in the portal (Settings → Box → Devices)"
	fi
fi

if [ "$failed" -ne 0 ]; then
	echo "check-headers: FAILED"
	exit 1
fi
echo "check-headers: all passed"
