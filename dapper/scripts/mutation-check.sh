#!/usr/bin/env bash
# Re-applies each deliberate bug in scripts/mutations.txt, runs the tests that should catch it, and reverts it.
# Fails if any bug survives (its tests still pass), no longer applies (the code it targets moved), or is "caught" only by
# something other than a named failing test (a build break, a crashed test host).
#
# Each catalog entry is three lines, then a blank line:
#   file: <path to a source file>
#   perl: <a perl -0 substitution that introduces the bug>
#   tests: <a dotnet test --filter expression>
# Lines starting with # are comments.
#
# Usage: scripts/mutation-check.sh [name-filter]   (only entries whose file or tests contain name-filter)
# It edits source files while it runs (and restores them), so don't run tests or edit code alongside it.
set -uo pipefail
cd "$(dirname "$0")/.."
catalog=scripts/mutations.txt
only=${1:-}

# Mutations must apply to the committed source, and a backup left by a killed run must not be overwritten.
if ! git diff --quiet HEAD -- src; then
  echo "src/ has uncommitted changes; commit or stash them first." >&2; exit 2
fi
if leftovers=$(find src -name '*.mutant-orig' | head -1) && [[ -n "$leftovers" ]]; then
  echo "Found $leftovers from an interrupted run; restore it (git checkout -- src) and delete the .mutant-orig files." >&2
  exit 2
fi

log=$(mktemp)
killed=0 survived=0 stale=0 errors=0
file='' perl='' tests=''

restore() { [[ -n "$file" && -f "$file.mutant-orig" ]] && mv "$file.mutant-orig" "$file" && touch "$file"; }
trap 'restore; rm -f "$log"' EXIT

run_entry() {
  [[ -z "$file$perl$tests" ]] && return
  if [[ -z "$file" || -z "$perl" || -z "$tests" ]]; then
    echo "ERROR     incomplete entry (file: '$file', tests: '$tests')"; errors=$((errors + 1))
  elif [[ -z "$only" || "$file$tests" == *"$only"* ]]; then
    cp "$file" "$file.mutant-orig"
    perl -0pi -e "$perl" "$file"
    if cmp -s "$file" "$file.mutant-orig"; then
      echo "STALE     $file :: $perl"; stale=$((stale + 1))
    else
      dotnet test tests/Toolshed.Tests --filter "$tests" >"$log" 2>&1
      local failing
      failing=$(grep -E '^\s+Failed [A-Za-z]' "$log" | sed -E 's/^\s+Failed ([^ (]+).*/\1/' | sed -E 's/.*\.([^.]+\.[^.]+)$/\1/' | sort -u)
      if grep -q "error CS" "$log"; then
        echo "STALE     $file :: $perl (does not compile)"; stale=$((stale + 1))
      elif [[ -n "$failing" ]]; then
        echo "killed    $file :: $perl"
        echo "$failing" | head -3 | sed 's/^/            by /'
        killed=$((killed + 1))
      elif grep -q "Failed!" "$log"; then
        echo "ERROR     $file :: $perl (the run failed, but no named test did)"; errors=$((errors + 1))
      else
        echo "SURVIVED  $file :: $perl"; survived=$((survived + 1))
      fi
    fi
    restore
  fi
  file='' perl='' tests=''
}

while IFS= read -r line || [[ -n "$line" ]]; do
  case "$line" in
    '#'*) ;;
    'file: '*) file=${line#file: } ;;
    'perl: '*) perl=${line#perl: } ;;
    'tests: '*) tests=${line#tests: } ;;
    '') run_entry ;;
  esac
done < "$catalog"
run_entry

echo "killed: $killed, survived: $survived, stale: $stale, errors: $errors"
[[ $survived -eq 0 && $stale -eq 0 && $errors -eq 0 ]]
