#!/bin/bash
# .github/scripts/install-gitleaks.sh [dir] (P4-20): the gitleaks binary for a CI job, pinned and
# verified. The release tarball is downloaded under its own name next to the release's
# gitleaks_<version>_checksums.txt and checked with `sha256sum -c --ignore-missing`; on top of that
# the tarball's digest must equal the one written here, so a release whose assets changed under
# the same version fails too. The binary lands in <dir> (default ~/.local/bin), which is appended
# to GITHUB_PATH when the script runs in a workflow.
#
# To move to a new version: change the two values below (the digest is the linux_x64 line of the
# new release's checksums file) and make sure the workstation's gitleaks follows, since the hooks
# run with whatever is installed there (tasks/CONVENTIONS.md, "Secrets").
set -euo pipefail

GITLEAKS_VERSION=${GITLEAKS_VERSION:-8.30.1}
GITLEAKS_SHA256=${GITLEAKS_SHA256:-551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb}

dir=${1:-"$HOME/.local/bin"}
asset="gitleaks_${GITLEAKS_VERSION}_linux_x64.tar.gz"
checksums="gitleaks_${GITLEAKS_VERSION}_checksums.txt"
base="https://github.com/gitleaks/gitleaks/releases/download/v${GITLEAKS_VERSION}"

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT

curl -sSfL "$base/$asset" -o "$tmp/$asset"
curl -sSfL "$base/$checksums" -o "$tmp/$checksums"
# The release's own checksums file: the one line naming our asset must match (and there must be
# such a line — with nothing verified, sha256sum exits 1).
(cd "$tmp" && sha256sum -c --ignore-missing "$checksums")
# The digest this repository expects.
printf '%s  %s\n' "$GITLEAKS_SHA256" "$tmp/$asset" | sha256sum -c -

mkdir -p "$dir"
tar -xzf "$tmp/$asset" -C "$tmp" gitleaks
install -m 755 "$tmp/gitleaks" "$dir/gitleaks"
if [ -n "${GITHUB_PATH:-}" ]; then
	echo "$dir" >> "$GITHUB_PATH"
fi
echo "gitleaks $("$dir/gitleaks" version) installed in $dir"
