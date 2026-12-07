#!/bin/bash
# .github/scripts/install-actionlint.sh [dir] (P5-07): the actionlint binary for a CI job, pinned and
# verified the way install-gitleaks.sh does it: the release tarball is checked against the release's
# own checksums file and against the digest written here. The binary lands in <dir> (default
# ~/.local/bin), which is appended to GITHUB_PATH when the script runs in a workflow.
#
# To move to a new version: change the two values below (the digest is the linux_amd64 line of the
# new release's checksums file).
set -euo pipefail

ACTIONLINT_VERSION=${ACTIONLINT_VERSION:-1.7.12}
ACTIONLINT_SHA256=${ACTIONLINT_SHA256:-8aca8db96f1b94770f1b0d72b6dddcb1ebb8123cb3712530b08cc387b349a3d8}

dir=${1:-"$HOME/.local/bin"}
asset="actionlint_${ACTIONLINT_VERSION}_linux_amd64.tar.gz"
checksums="actionlint_${ACTIONLINT_VERSION}_checksums.txt"
base="https://github.com/rhysd/actionlint/releases/download/v${ACTIONLINT_VERSION}"

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT

curl -sSfL "$base/$asset" -o "$tmp/$asset"
curl -sSfL "$base/$checksums" -o "$tmp/$checksums"
(cd "$tmp" && sha256sum -c --ignore-missing "$checksums")
printf '%s  %s\n' "$ACTIONLINT_SHA256" "$tmp/$asset" | sha256sum -c -

mkdir -p "$dir"
tar -xzf "$tmp/$asset" -C "$tmp" actionlint
install -m 755 "$tmp/actionlint" "$dir/actionlint"
if [ -n "${GITHUB_PATH:-}" ]; then
	echo "$dir" >> "$GITHUB_PATH"
fi
echo "actionlint $("$dir/actionlint" -version | head -n 1) installed in $dir"
