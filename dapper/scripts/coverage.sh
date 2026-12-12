#!/usr/bin/env bash
# Runs the test suite with coverage of the server assembly and prints line and branch coverage.
# Needs DATABASE_URL (see SUBMISSION.md). The Cobertura report is left in ./coverage/.
set -euo pipefail
cd "$(dirname "$0")/.."
rm -rf coverage
dotnet test tests/Toolshed.Tests --collect:"XPlat Code Coverage" --settings tests/coverage.runsettings \
  --results-directory coverage > coverage.log 2>&1 \
  || { tail -20 coverage.log; rm -f coverage.log; exit 1; }
report=$(find coverage -name coverage.cobertura.xml -print -quit)
line=$(grep -m1 -o 'line-rate="[0-9.]*"' "$report" | cut -d'"' -f2)
branch=$(grep -m1 -o 'branch-rate="[0-9.]*"' "$report" | cut -d'"' -f2)
grep -E "Passed!|Failed!" coverage.log
awk -v l="$line" -v b="$branch" -v r="$report" 'BEGIN { printf "Line coverage:   %.1f%%\nBranch coverage: %.1f%%\nReport: %s\n", l * 100, b * 100, r }'
rm -f coverage.log
