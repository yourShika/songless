#!/usr/bin/env bash
# Fails when a tracked file contains something private: any extended regex (one per line) from the gitignored
# scripts/private-patterns.txt. Lines starting with # and blank lines are skipped. Prints file:line:text for each match.
#   scripts/check-public.sh            without the patterns file: a clear warning, and it passes (any clone can run it)
#   scripts/check-public.sh --strict   without the patterns file: fails (before a push or a release)
# It reads text only: look at new screenshots yourself (docs/maintainers.md says how to take them).
set -euo pipefail
cd "$(dirname "$0")/.."
strict=0
case "${1:-}" in
  "") ;;
  --strict) strict=1 ;;
  *) echo "usage: scripts/check-public.sh [--strict]" >&2; exit 2 ;;
esac
patterns=scripts/private-patterns.txt

unchecked() {
  {
    echo "check-public: WARNING: NOTHING WAS CHECKED. $1"
    echo "  Private names, machine names and home addresses would not be found in this working copy."
    echo "  Put your own patterns into $patterns (gitignored, one extended regex per line)."
    echo "  A new clone or worktree doesn't have the file: copy it from your main one."
  } >&2
  [[ "$strict" == 1 ]] && exit 3
  exit 0
}

[[ -f "$patterns" ]] || unchecked "There is no $patterns here."
list="$(mktemp)"
trap 'rm -f -- "${list:?}"' EXIT
# A file saved on Windows ends its lines with CR, which would make every pattern miss.
tr -d '\r' < "$patterns" | grep -vE '^[[:space:]]*(#|$)' > "$list" || true
[[ -s "$list" ]] || unchecked "$patterns has no patterns in it."
status=0
# -I skips binary files; the patterns file itself is untracked, so git grep never sees it.
git grep -n -I -E -f "$list" -- . || status=$?
case "$status" in
  0) echo "check-public: FAIL, private text in tracked files (above)" >&2; exit 1 ;;
  1) echo "check-public: PASS ($(wc -l < "$list" | tr -d ' ') patterns, $(git ls-files | wc -l | tr -d ' ') tracked files; images are not read)" ;;
  *) echo "check-public: git grep failed ($status)" >&2; exit 2 ;;
esac
