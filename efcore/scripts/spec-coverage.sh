#!/usr/bin/env bash
# Spec traceability: for every requirement ID in the spec, the tests whose names start with it
# (RES_3_... pins RES-3). Prints the count per ID and fails if any ID has no test.
# Usage: scripts/spec-coverage.sh [requirements.md]   (-v lists the test names too)
set -euo pipefail
cd "$(dirname "$0")/.."
VERBOSE=0
[[ "${1:-}" == "-v" ]] && { VERBOSE=1; shift; }
SPEC=${1:-$(ls -d /packets/stage-*/requirements.md | sort -V | tail -1)}

TESTS=$(grep -rhoE "public (async Task|void) [A-Z]+_[0-9]+_[A-Za-z0-9_]+" tests/Toolshed.Tests --include=*.cs \
  | awk '{print $NF}' | sort -u)
MISSING=0
echo "Spec: $SPEC"
for id in $(grep -oE "\*\*[A-Z]+-[0-9]+\*\*" "$SPEC" | tr -d '*' | sort -u -t- -k1,1 -k2,2n); do
  prefix="${id/-/_}_"
  names=$(grep -E "^${prefix}" <<<"$TESTS" || true)
  count=$(grep -c . <<<"$names" || true)
  printf '%-8s %3d\n' "$id" "$count"
  [[ $VERBOSE -eq 1 && $count -gt 0 ]] && sed 's/^/           /' <<<"$names"
  [[ $count -eq 0 ]] && MISSING=$((MISSING + 1))
done
if [[ $MISSING -gt 0 ]]; then
  echo "$MISSING requirement(s) have no test named for them."
  exit 1
fi
echo "Every requirement has at least one test named for it."
