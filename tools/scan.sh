#!/usr/bin/env bash
# Usage: scan.sh <repo> [base]
# Scans base..HEAD for secrets, or every ref when base is missing or unknown.
set -euo pipefail

repo=$1
base=${2:-}
range=--all
if [ -n "$base" ] && git -C "$repo" cat-file -e "$base^{commit}" 2>/dev/null; then
  range=$base..HEAD
fi

errors=$(mktemp "${TMPDIR:-/tmp}/scan.XXXXXX")
trap 'rm -f -- "$errors"' EXIT

# By default gitleaks skips what a merge commit itself changed, hence --remerge-diff.
status=0
gitleaks git --no-banner --no-color --log-level error --verbose --redact \
  --log-opts="$range --full-history --remerge-diff --diff-filter=tuxdb" "$repo" 2>"$errors" || status=$?

# gitleaks reports "no leaks found" and exits 0 when git log fails.
if [ -s "$errors" ]; then
  cat "$errors" >&2
  echo "scan: gitleaks could not read the history" >&2
  exit 1
fi
exit "$status"
