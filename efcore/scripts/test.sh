#!/usr/bin/env bash
# Runs the test suite and fails loudly: prints the summary and every failing test, exits non-zero on failure.
set -uo pipefail
cd "$(dirname "$0")/.."
OUT=$(mktemp)
dotnet test tests/Toolshed.Tests "$@" >"$OUT" 2>&1
STATUS=$?
grep -E "\[FAIL\]|error [A-Z]+[0-9]+|Passed!|Failed!" "$OUT" | sort -u
[[ $STATUS -eq 0 ]] || echo "TESTS FAILED (full output: $OUT)"
exit $STATUS
