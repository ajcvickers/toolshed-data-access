#!/usr/bin/env bash
# Every check a change must pass, in order: build.sh, a dependency vulnerability scan, the test suite with coverage
# thresholds, and the local run-contract smoke check. Needs the development DATABASE_URL (role with CREATEDB) and
# network access to NuGet (build.sh itself works offline, which is why it does not audit).
set -euo pipefail
cd "$(dirname "$0")/.."
: "${DATABASE_URL:?DATABASE_URL must point at the development database}"

# Coverage floors (per cent). Raise them as coverage rises; never lower them to let a change through.
MIN_LINE=97
MIN_BRANCH=92

step() { printf '\n== %s\n' "$1"; }

step "build.sh"
./build.sh

step "Vulnerable dependencies"
for project in src/Toolshed.Api/Toolshed.Api.csproj tests/Toolshed.Tests/Toolshed.Tests.csproj; do
    report=$(dotnet package list --project "$project" --vulnerable --include-transitive)
    echo "$report" | tail -1
    if grep -q "has the following vulnerable packages" <<<"$report"; then echo "$report"; exit 1; fi
done

step "Tests with coverage"
results=$(mktemp -d)
trap 'rm -rf "$results"' EXIT
dotnet test tests/Toolshed.Tests --collect "XPlat Code Coverage" --results-directory "$results" \
    -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.ExcludeByFile="**/obj/**"
coverage=$(find "$results" -name coverage.cobertura.xml | head -1)
[[ -n "$coverage" ]] || { echo "No coverage report was produced."; exit 1; }
# The root element's rates, as fractions (0.9893). Compared unrounded, so 96.96% does not pass a 97% floor.
rate() { grep -o -m1 "$1=\"[0-9.]*\"" "$coverage" | head -1 | grep -o '[0-9.]*'; }
line=$(rate line-rate)
branch=$(rate branch-rate)
awk -v l="$line" -v b="$branch" -v ml="$MIN_LINE" -v mb="$MIN_BRANCH" \
    'BEGIN { printf "Coverage: lines %.2f%%, branches %.2f%% (floors %d%%, %d%%)\n", l * 100, b * 100, ml, mb }'
awk -v l="$line" -v b="$branch" -v ml="$MIN_LINE" -v mb="$MIN_BRANCH" \
    'BEGIN { exit !(l != "" && b != "" && l * 100 >= ml && b * 100 >= mb) }' \
    || { echo "Coverage is below the floor."; exit 1; }

step "Local smoke check"
./scripts/local-smoke.sh
