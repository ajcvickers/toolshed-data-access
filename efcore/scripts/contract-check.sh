#!/usr/bin/env bash
# Mirrors the smoke check (run-contract.md §9) locally: clean offline build, start, health, admin key,
# clock/reset hooks, SIGTERM within 15 s, restart, health and admin key again.
# Needs DATABASE_URL pointing at a role with CREATEDB; reuses and empties the scratch database toolshed_contract.
set -euo pipefail
cd "$(dirname "$0")/.."

PORT=${PORT:-8090}
KEY='k!~x'
source scripts/scratch-db.sh
scratch_db toolshed_contract
export PORT TEST_HOOKS=1 ADMIN_API_KEY="$KEY" DATABASE_URL="$SCRATCH_DATABASE_URL"
LOG=$(mktemp)

cleanup() {
  [[ -n "${PID:-}" ]] && kill "$PID" 2>/dev/null || true
}
trap cleanup EXIT

fail() { echo "CONTRACT CHECK FAILED: $*"; echo "--- server log ---"; tail -40 "$LOG"; exit 1; }
status() { curl -s -o /dev/null -w '%{http_code}' "$@"; }

start() {
  ./run.sh >>"$LOG" 2>&1 {SCRATCH_LOCK_FD}>&- &
  PID=$!
  for _ in $(seq 1 120); do
    [[ "$(status "localhost:$PORT/health")" == 200 ]] && return 0
    sleep 1
  done
  fail "health did not return 200 within 120 s"
}

stop() {
  kill -TERM "$PID"
  for _ in $(seq 1 15); do
    kill -0 "$PID" 2>/dev/null || { PID=; return 0; }
    sleep 1
  done
  fail "server did not exit within 15 s of SIGTERM"
}

echo "== build (clean, offline sources only)"
rm -rf out src/*/bin src/*/obj
./build.sh >>"$LOG" 2>&1 || fail "build.sh failed"
./build.sh >>"$LOG" 2>&1 || fail "build.sh is not re-runnable"

echo "== start"
start
[[ "$(status -H "Authorization: Bearer $KEY" "localhost:$PORT/members/me")" == 200 ]] || fail "admin key rejected"
[[ "$(status -X PUT -H 'Content-Type: application/json' -d '{"now":"2020-01-01T00:00:00Z"}' "localhost:$PORT/_test/clock")" == 204 ]] || fail "PUT /_test/clock"
[[ "$(status -X POST "localhost:$PORT/_test/reset")" == 204 ]] || fail "POST /_test/reset"
[[ "$(status -X DELETE "localhost:$PORT/_test/clock")" == 204 ]] || fail "DELETE /_test/clock"
! grep -q 'Executed DbCommand' "$LOG" || fail "SQL is logged at Information level: appsettings.json was not loaded"

echo "== restart"
stop
start
[[ "$(status -H "Authorization: Bearer $KEY" "localhost:$PORT/members/me")" == 200 ]] || fail "admin key rejected after restart"
stop

echo "CONTRACT CHECK PASSED"
