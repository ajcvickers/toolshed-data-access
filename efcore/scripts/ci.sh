#!/usr/bin/env bash
# Everything a change must pass, in order; stops at the first failure. Needs DATABASE_URL (a role with CREATEDB).
#   1. build: analyzers on, warnings are errors (Directory.Build.props, .editorconfig)
#   2. tests: the whole suite, on Kestrel against scratch databases, with line coverage
#   3. spec index: every requirement ID has a test named for it
#   4. contract check: clean offline build, start, hooks, SIGTERM, restart (mirrors the smoke check)
set -euo pipefail
cd "$(dirname "$0")/.."

echo "== build"
dotnet build Toolshed.slnx -c Release --nologo -v quiet

echo "== tests"
scripts/test.sh --settings tests/Toolshed.Tests/coverage.runsettings --collect:"XPlat Code Coverage" --results-directory "${COVERAGE_DIR:-/tmp/toolshed-coverage}"
scripts/coverage.sh "${COVERAGE_DIR:-/tmp/toolshed-coverage}"

echo "== spec index"
scripts/spec-coverage.sh | tail -1

echo "== contract check"
scripts/contract-check.sh

echo "CI PASSED"
