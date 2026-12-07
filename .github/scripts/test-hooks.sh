#!/bin/bash
# .github/scripts/test-hooks.sh (P4-20): the hooks are tested, not trusted. In a fresh repository
# with the repository's .githooks and .gitleaks.toml and `git config core.hooksPath .githooks` —
# exactly what README.md tells a fresh clone to run — the script
#
#   1. checks the hooks are POSIX sh (`shellcheck -s sh`) and carry the executable bit in the index;
#   2. stages a file with a token-shaped value and asserts the pre-commit hook refuses the commit
#      without printing the value; stages a value that says `not-real` and asserts the commit passes;
#   3. commits a token-shaped value with --no-verify and asserts the pre-push hook refuses the push
#      and the remote is unchanged; asserts a clean push passes before and after;
#   4. with gitleaks taken off the PATH, asserts the pre-commit hook refuses to commit at all.
#
# The token-shaped value is derived at run time (a hash, base64url), so this file holds no
# secret-shaped literal and passes the very hook it tests. Needs git, gitleaks, shellcheck, openssl.
set -euo pipefail

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT

failed=0
pass() { printf '  ok   %s\n' "$1"; }
fail() {
	printf '  FAIL %s\n' "$1"
	failed=1
}
for tool in git gitleaks shellcheck openssl; do
	if ! command -v "$tool" > /dev/null 2>&1; then
		echo "test-hooks.sh: $tool is required" >&2
		exit 1
	fi
done

echo "the hook files"
if out=$(shellcheck -s sh "$REPO/.githooks/pre-commit" "$REPO/.githooks/pre-push" 2>&1); then
	pass "shellcheck -s sh .githooks/pre-commit .githooks/pre-push"
else
	fail "shellcheck -s sh .githooks/*"
	printf '%s\n' "$out" | sed 's/^/       /'
fi
for hook in pre-commit pre-push; do
	mode=$(git -C "$REPO" ls-files -s ".githooks/$hook" | cut -d' ' -f1)
	if [ "$mode" = 100755 ]; then
		pass ".githooks/$hook is 100755 in the index"
	else
		fail ".githooks/$hook is $mode in the index (git update-index --chmod=+x)"
	fi
	if head -n1 "$REPO/.githooks/$hook" | grep -qx '#!/bin/sh'; then
		pass ".githooks/$hook starts with #!/bin/sh"
	else
		fail ".githooks/$hook does not start with #!/bin/sh"
	fi
done

# A repository with the hooks installed as README.md says, and a bare remote to push to.
WORK="$TMP/work"
REMOTE="$TMP/remote.git"
git init -q -b main "$WORK"
git init -q --bare -b main "$REMOTE"
g() { git -C "$WORK" -c user.name=hook-test -c user.email=hook-test@example.invalid -c commit.gpgsign=false "$@"; }
mkdir "$WORK/.githooks"
cp "$REPO/.githooks/pre-commit" "$REPO/.githooks/pre-push" "$WORK/.githooks/"
chmod 755 "$WORK/.githooks/pre-commit" "$WORK/.githooks/pre-push"
cp "$REPO/.gitleaks.toml" "$WORK/.gitleaks.toml"
g config core.hooksPath .githooks
g remote add origin "$REMOTE"
g add .githooks .gitleaks.toml
g commit -q -m "the hooks and the configuration"

# The token-shaped value: 43 base64url characters of a hash, nothing a stopword list knows.
SECRETISH=$(printf 'bcentral hook test: a token-shaped value' | openssl dgst -sha256 -binary | openssl base64 -A | tr '+/' '-_' | tr -d '=')
NOT_REAL="test-desec-token-not-real-0001"

echo "pre-commit"
printf 'DESEC_TOKEN=%s\n' "$SECRETISH" > "$WORK/hook-test.txt"
g add hook-test.txt
if out=$(g commit -q -m "a token-shaped value" 2>&1); then
	fail "a staged token-shaped value was committed"
else
	pass "a staged token-shaped value is refused (exit $?)"
	if printf '%s\n' "$out" | grep -qF -- "$SECRETISH"; then
		fail "the refusal printed the value (the hook runs gitleaks without --redact?)"
	else
		pass "the refusal does not print the value"
	fi
fi
if [ "$(g rev-list --count HEAD)" = 1 ]; then
	pass "nothing was committed"
else
	fail "a commit was made"
fi
printf 'DESEC_TOKEN=%s\n' "$NOT_REAL" > "$WORK/hook-test.txt"
g add hook-test.txt
if g commit -q -m "a value that says not-real" 2>&1; then
	pass "a staged value that says not-real is committed"
else
	fail "a staged value that says not-real was refused"
fi

echo "pre-push"
if g push -q origin main 2>&1; then
	pass "a clean branch is pushed"
else
	fail "a clean branch was refused"
fi
clean=$(g rev-parse HEAD)
printf 'DESEC_TOKEN=%s\n' "$SECRETISH" > "$WORK/hook-test.txt"
g add hook-test.txt
g commit -q --no-verify -m "a token-shaped value, past the pre-commit hook"
if out=$(g push -q origin main 2>&1); then
	fail "a commit with a token-shaped value was pushed"
else
	pass "a commit with a token-shaped value is refused at the push (exit $?)"
	if printf '%s\n' "$out" | grep -qF -- "$SECRETISH"; then
		fail "the refusal printed the value"
	else
		pass "the refusal does not print the value"
	fi
fi
if [ "$(git -C "$REMOTE" rev-parse main)" = "$clean" ]; then
	pass "the remote still points at the clean commit"
else
	fail "the remote moved"
fi
g reset -q --hard "$clean"
printf 'a line without a secret\n' > "$WORK/hook-test-2.txt"
g add hook-test-2.txt
g commit -q -m "a clean commit on top"
if g push -q origin main 2>&1; then
	pass "a clean commit on top of the pushed branch is pushed"
else
	fail "a clean commit on top of the pushed branch was refused"
fi

echo "without gitleaks"
# A PATH with git and the shell's helpers but no gitleaks: the hook must refuse the commit, not
# skip the scan. Git for Windows runs hooks through its own shell, so this is a Linux check.
if [ "$(uname -s)" = Linux ]; then
	mkdir "$TMP/bin"
	for tool in git sh sed grep head cut tr uname; do
		if command -v "$tool" > /dev/null 2>&1; then
			ln -s "$(command -v "$tool")" "$TMP/bin/$tool"
		fi
	done
	printf 'DESEC_TOKEN=%s\n' "$NOT_REAL" > "$WORK/hook-test-3.txt"
	g add hook-test-3.txt
	if out=$(env PATH="$TMP/bin" "$TMP/bin/git" -C "$WORK" -c user.name=hook-test -c user.email=hook-test@example.invalid -c commit.gpgsign=false commit -q -m "without gitleaks" 2>&1); then
		fail "a commit went through with no gitleaks on the PATH"
	else
		if printf '%s\n' "$out" | grep -q "gitleaks is not installed"; then
			pass "with no gitleaks on the PATH the commit is refused and the hook says why"
		else
			fail "with no gitleaks on the PATH the commit was refused for another reason: $out"
		fi
	fi
	g reset -q hook-test-3.txt
else
	echo "  skip the PATH check runs on Linux only"
fi

if [ "$failed" -ne 0 ]; then
	echo "test-hooks: FAILED"
	exit 1
fi
echo "test-hooks: all passed"
