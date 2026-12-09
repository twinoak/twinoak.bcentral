#!/bin/bash
# deploy/check-repo-settings.sh [owner/repo] (P4-20): the third layer of SECURITY.md is a GitHub
# setting, not a file in the tree, so it is checked from the outside with `gh api` under the
# reviewer's own login (the repository's admin): secret scanning, push protection, Dependabot
# alerts, private vulnerability reporting and the dependency graph must all be on for
# twinoak/twinoak.bcentral. One line per setting, exit 1 when any is off, 2 when gh is missing or
# not logged in. The output goes into the task's report.
#
# The dependency graph (P5-22): Dependabot alerts can be switched on while the graph is off, and
# then nothing is ever alerted (2026-12-09). The REST API has no field for the setting; the graph's
# own export, GET /repos/{owner}/{repo}/dependency-graph/sbom (read access to the contents),
# answers only when the graph is on, so any refusal is reported as off with GitHub's message.
set -euo pipefail

repo=${1:-twinoak/twinoak.bcentral}
if ! [[ "$repo" =~ ^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$ ]]; then
	echo "usage: check-repo-settings.sh [owner/repo]" >&2
	exit 2
fi
if ! command -v gh > /dev/null 2>&1; then
	echo "check-repo-settings.sh: gh (the GitHub CLI) is required" >&2
	exit 2
fi
if ! gh auth status > /dev/null 2>&1; then
	echo "check-repo-settings.sh: gh is not logged in (gh auth login)" >&2
	exit 2
fi

failed=0
report() {
	# report <setting> <on|off|unknown>
	if [ "$2" = on ]; then
		printf '  on   %s\n' "$1"
	else
		printf '  OFF  %s (%s)\n' "$1" "$2"
		failed=1
	fi
}
state_of() {
	# state_of <enabled|disabled|…>: GitHub's words for the two scanning settings.
	case "$1" in
	enabled) echo on ;;
	disabled) echo off ;;
	*) echo "unknown: $1" ;;
	esac
}

echo "repository settings of $repo"
scanning=$(gh api "repos/$repo" --jq '.security_and_analysis.secret_scanning.status // "absent"')
report "secret scanning" "$(state_of "$scanning")"
protection=$(gh api "repos/$repo" --jq '.security_and_analysis.secret_scanning_push_protection.status // "absent"')
report "push protection" "$(state_of "$protection")"
# Dependabot alerts: 204 when enabled, 404 when not (GET /repos/{owner}/{repo}/vulnerability-alerts).
if gh api --silent "repos/$repo/vulnerability-alerts" > /dev/null 2>&1; then
	report "Dependabot alerts" on
else
	report "Dependabot alerts" off
fi
reporting=$(gh api "repos/$repo/private-vulnerability-reporting" --jq '.enabled')
case "$reporting" in
true) report "private vulnerability reporting" on ;;
false) report "private vulnerability reporting" off ;;
*) report "private vulnerability reporting" "unknown: $reporting" ;;
esac
if sbom=$(gh api "repos/$repo/dependency-graph/sbom" --jq '.sbom.SPDXID' 2>&1); then
	report "dependency graph" on
else
	report "dependency graph" "off: $(printf '%s\n' "$sbom" | head -n 1)"
fi

if [ "$failed" -ne 0 ]; then
	echo "check-repo-settings: a setting is off"
	exit 1
fi
echo "check-repo-settings: all five on"
