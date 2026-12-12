#!/usr/bin/env bash
# Runs the run contract's smoke procedure (§9) locally: an emptied scratch database, build.sh, run.sh, the hook
# sequence, a SIGTERM stop, a restart, and the checks again. Needs the development DATABASE_URL (role with CREATEDB).
# Prints PASS/FAIL per step and exits non-zero on any failure.
set -uo pipefail
cd "$(dirname "$0")/.."

: "${DATABASE_URL:?DATABASE_URL must point at the development database}"

# Runs share a port, a database and .out/, so only one at a time.
exec 9>"${TMPDIR:-/tmp}/toolshed-local-smoke.lock"
flock -n 9 || { echo "FAIL another local smoke run is in progress"; exit 1; }

# One reusable database, emptied at the start. Dropping a database forces a checkpoint that stalls the development
# server for minutes (PROCESS-FEEDBACK P-2), so neither the tests nor this script drop theirs.
DB="toolshed_smoke"
SMOKE_URL="${DATABASE_URL%/*}/$DB"
PORT=18081
KEY='Sm0ke!key'
BASE="http://localhost:$PORT"
LOG_DIR="$(mktemp -d)"
PID=""
FAILED=0

check() { # name expected actual
    if [[ "$2" == "$3" ]]; then echo "PASS $1"; else echo "FAIL $1 (expected $2, got $3)"; FAILED=1; fi
}

status() { curl -s -o /dev/null -w '%{http_code}' --max-time 10 "$@"; }

# Only the run contract's variables plus the container's default HOME and PATH, which /proc/1/environ holds (run
# contract §2, §3). Only those two lines are read from it, so nothing else from that environment is ever printed.
CONTAINER_PATH=$(tr '\0' '\n' </proc/1/environ | sed -n 's/^PATH=//p')
CONTAINER_HOME=$(tr '\0' '\n' </proc/1/environ | sed -n 's/^HOME=//p')
contract_env() {
    env -i HOME="$CONTAINER_HOME" PATH="$CONTAINER_PATH" PORT="$PORT" DATABASE_URL="$SMOKE_URL" ADMIN_API_KEY="$KEY" TEST_HOOKS=1 "$@"
}

start_server() {
    # exec, so that $! is the server itself (run.sh execs dotnet) and not a subshell that a SIGTERM would kill alone.
    (exec env -i HOME="$CONTAINER_HOME" PATH="$CONTAINER_PATH" PORT="$PORT" DATABASE_URL="$SMOKE_URL" ADMIN_API_KEY="$KEY" TEST_HOOKS=1 \
        ./run.sh) >>"$LOG_DIR/server.log" 2>&1 &
    PID=$!
    local deadline=$((SECONDS + 120)) code=000
    while ((SECONDS < deadline)) && kill -0 "$PID" 2>/dev/null; do # stop waiting if the server died
        code=$(status "$BASE/health")
        [[ "$code" == 200 ]] && break
        sleep 0.5
    done
    check "$1: GET /health within 120 s" 200 "$code"
}

stop_server() {
    kill -TERM "$PID" 2>/dev/null
    local deadline=$((SECONDS + 15))
    while kill -0 "$PID" 2>/dev/null && ((SECONDS < deadline)); do sleep 0.2; done
    if kill -0 "$PID" 2>/dev/null; then check "$1: exits within 15 s of SIGTERM" exited running; kill -KILL "$PID"
    else check "$1: exits within 15 s of SIGTERM" exited exited; fi
    PID=""
    # Nothing may still answer, or the next start's checks would be talking to a leftover server.
    check "$1: port $PORT is closed" 000 "$(status "$BASE/health")"
}

cleanup() {
    [[ -n "$PID" ]] && kill -KILL "$PID" 2>/dev/null
    echo "logs: $LOG_DIR"
}
trap cleanup EXIT
trap 'exit 143' TERM INT # so that a killed run still stops its server

if [[ "$(status "$BASE/health")" != 000 ]]; then
    echo "FAIL port $PORT is already in use (a server left from an earlier run?)"
    exit 1
fi

if [[ -z "$(psql "$DATABASE_URL" -tAc "SELECT 1 FROM pg_database WHERE datname = '$DB'")" ]]; then
    psql "$DATABASE_URL" -qc "CREATE DATABASE \"$DB\"" || { echo "FAIL create scratch database"; exit 1; }
fi
psql -v ON_ERROR_STOP=1 "$SMOKE_URL" -qc "SET client_min_messages = warning; SET lock_timeout = '10s'; DROP SCHEMA public CASCADE; CREATE SCHEMA public;" \
    || { echo "FAIL empty scratch database"; exit 1; }

if contract_env ./build.sh >"$LOG_DIR/build.log" 2>&1; then check "build.sh" ok ok; else check "build.sh" ok failed; exit 1; fi

start_server "first start"
check "GET /members/me with admin key" 200 "$(status -H "Authorization: Bearer $KEY" "$BASE/members/me")"
check "PUT /_test/clock (past)" 204 "$(status -X PUT -H 'Content-Type: application/json' -d '{"now":"2020-01-01T00:00:00Z"}' "$BASE/_test/clock")"
check "POST /_test/reset" 204 "$(status -X POST "$BASE/_test/reset")"
check "DELETE /_test/clock" 204 "$(status -X DELETE "$BASE/_test/clock")"
# GEN-1: request bodies of at least 5 MiB are accepted (only real Kestrel enforces a body-size limit).
{ printf '{"email":"big@example.com","displayName":"Big","ignored":"'; head -c 5242880 /dev/zero | tr '\0' a; printf '"}'; } >"$LOG_DIR/big.json"
check "POST /members with a 5 MiB body" 201 "$(status -X POST -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' --data-binary @"$LOG_DIR/big.json" "$BASE/members")"

# Bodies over the 8 MiB limit are refused with 413 rather than a 500. curl sends "Expect: 100-continue", so it gets
# the 413 before sending the body; a client that keeps sending may see the connection closed instead.
{ printf '{"email":"huge@example.com","displayName":"Huge","ignored":"'; head -c 9437184 /dev/zero | tr '\0' a; printf '"}'; } >"$LOG_DIR/huge.json"
check "POST /members with a 9 MiB body" 413 "$(status -X POST -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' --data-binary @"$LOG_DIR/huge.json" "$BASE/members")"
stop_server "first stop"

start_server "restart"
check "GET /members/me after restart" 200 "$(status -H "Authorization: Bearer $KEY" "$BASE/members/me")"
stop_server "final stop"
# Error and critical lines start with "fail:" or "crit:"; a crash prints "Unhandled exception." without a prefix.
check "no errors in the server log" 0 "$(grep -cE '^(fail|crit):|Unhandled exception' "$LOG_DIR/server.log")"

exit $FAILED
