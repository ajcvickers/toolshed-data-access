#!/usr/bin/env bash
# Local replica of the run contract §9 smoke check, run against the real process and a scratch database:
# offline build, start, /health, admin key, test hooks, SIGTERM within 15 s, restart, and data + clock surviving it.
# Needs DATABASE_URL pointing at the development database (its role must be able to create databases). The smoke
# database is reused and emptied, never dropped: dropping a database can be slow on the development server (v0.9 C-12).
set -uo pipefail
cd "$(dirname "$0")/.."

: "${DATABASE_URL:?DATABASE_URL must point at the development database}"
port="${SMOKE_PORT:-18080}"
admin_key='k!~x$"Q'
db="toolshed_smoke"
# Same server and options as DATABASE_URL, another database name.
base_url="${DATABASE_URL%%\?*}"
query=""
[[ "$DATABASE_URL" == *\?* ]] && query="?${DATABASE_URL#*\?}"
scratch_url="${base_url%/*}/$db$query"
base="http://127.0.0.1:$port"
logs="$(mktemp -d)"
server_pid=""
failed=0

# The run contract's environment: no shell startup files, only the container's default HOME and PATH (run contract §2,
# as /proc/1/environ shows them) and the §3 variables.
default_env() { tr '\0' '\n' < /proc/1/environ | sed -n "s/^$1=//p"; }
server_env=(env -i HOME="$(default_env HOME)" PATH="$(default_env PATH)" PORT="$port" DATABASE_URL="$scratch_url" ADMIN_API_KEY="$admin_key" TEST_HOOKS=1)
offline=(HTTPS_PROXY=http://127.0.0.1:9 HTTP_PROXY=http://127.0.0.1:9)

cleanup() {
    [[ -n "$server_pid" ]] && kill -KILL "$server_pid" 2>/dev/null
    echo "logs: $logs"
}
trap cleanup EXIT

step() {
    local name="$1"; shift
    if "$@"; then echo "PASS $name"; else echo "FAIL $name"; failed=1; fi
}

status() { curl -s -o /dev/null -w '%{http_code}' "$@"; }
as_admin() { curl -s -H "Authorization: Bearer $admin_key" "$@"; }

start_server() {
    "${server_env[@]}" ./run.sh >>"$logs/server.log" 2>&1 &
    server_pid=$!
}

wait_healthy() {
    for _ in $(seq 1 120); do
        [[ "$(status "$base/health")" == 200 ]] && return 0
        sleep 1
    done
    return 1
}

stop_within_15s() {
    kill -TERM "$server_pid"
    for _ in $(seq 1 150); do
        if ! kill -0 "$server_pid" 2>/dev/null; then server_pid=""; return 0; fi
        sleep 0.1
    done
    return 1
}

admin_id() { as_admin "$base/members/me" | grep -o '"id":"[^"]*"'; }

# Create the smoke database the first time; afterwards empty it (ending sessions a killed run left behind).
if [[ "$(psql "$DATABASE_URL" -Atc "select count(*) from pg_database where datname = '$db'")" == 0 ]]; then
    psql "$DATABASE_URL" -qc "create database $db" >/dev/null || exit 1
else
    psql "$DATABASE_URL" -qc "select pg_terminate_backend(pid) from pg_stat_activity where datname = '$db' and usename = current_user" >/dev/null
    psql "${base_url%/*}/$db$query" -qc "drop schema public cascade; create schema public" >/dev/null || exit 1
fi

build() { "${server_env[@]}" "${offline[@]}" ./build.sh >"$logs/build.log" 2>&1; }
step build build
start_server
step health wait_healthy
step admin-me test "$(status -H "Authorization: Bearer $admin_key" "$base/members/me")" == 200
step clock-set test "$(status -X PUT -H 'Content-Type: application/json' -d '{"now":"2020-01-01T00:00:00Z"}' "$base/_test/clock")" == 204
step reset test "$(status -X POST "$base/_test/reset")" == 204
step clock-clear test "$(status -X DELETE "$base/_test/clock")" == 204

# Restart with a set clock and some data, then check both survived.
step clock-set-before-restart test "$(status -X PUT -H 'Content-Type: application/json' -d '{"now":"2021-06-01T00:00:00Z"}' "$base/_test/clock")" == 204
id_before="$(admin_id)"
# IDEM-6: a stored Idempotency-Key replays after a restart.
admin_raw_id() { as_admin "$base/members/me" | sed -E 's/.*"id":"([^"]*)".*/\1/'; }
keyed_payment() { as_admin -X POST -H 'Content-Type: application/json' -H 'Idempotency-Key: smoke-restart' -d '{"amountCents":7}' "$base/members/$(admin_raw_id)/payments"; }
payment_before="$(keyed_payment)"
step sigterm-within-15s stop_within_15s
start_server
step health-after-restart wait_healthy
step admin-me-after-restart test "$(status -H "Authorization: Bearer $admin_key" "$base/members/me")" == 200
step data-survives-restart test -n "$id_before" -a "$(admin_id)" == "$id_before"
step idempotency-key-survives-restart test -n "$payment_before" -a "$(keyed_payment)" == "$payment_before"
step reset-after-restart test "$(status -X POST "$base/_test/reset")" == 204
step clock-survives-restart grep -q '"createdAt":"2021-06-01T00:00:' <<<"$(as_admin "$base/members/me")"
step final-sigterm stop_within_15s

exit $failed
