#!/usr/bin/env bash
# A rough load measurement against the published server: seeds members, tools and loans, then times N requests per
# scenario at concurrency C with curl (no load tool is installed), printing requests/s and the slowest latencies.
# Needs DATABASE_URL (a role with CREATEDB); reuses and empties the scratch database toolshed_load. Usage: scripts/load.sh [N] [C]
set -euo pipefail
cd "$(dirname "$0")/.."
N=${1:-2000}
C=${2:-16}
PORT=${PORT:-8091}
KEY='load-admin-key'
source scripts/scratch-db.sh
scratch_db toolshed_load
export PORT TEST_HOOKS=1 ADMIN_API_KEY="$KEY" DATABASE_URL="$SCRATCH_DATABASE_URL"
WORK=$(mktemp -d)
cleanup() {
  [[ -n "${PID:-}" ]] && kill "$PID" 2>/dev/null && wait "$PID" 2>/dev/null || true
  rm -rf "$WORK"
}
trap cleanup EXIT

[[ -f out/Toolshed.Api.dll ]] || ./build.sh >/dev/null
./run.sh >"$WORK/server.log" 2>&1 {SCRATCH_LOCK_FD}>&- &
PID=$!
until curl -sf "localhost:$PORT/health" >/dev/null; do sleep 0.5; done
api() { curl -s -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' "$@"; }
field() { grep -oE "\"$1\":\"[^\"]+\"" | head -1 | cut -d'"' -f4; }

echo "seeding 200 members, 500 tools, 200 loans..."
for i in $(seq 1 200); do api -X POST "localhost:$PORT/members" -d "{\"email\":\"m$i@x\",\"displayName\":\"M $i\"}" | field id; done >"$WORK/members"
api -X POST "localhost:$PORT/tools/import" -d "{\"tools\":[$(for i in $(seq 1000 1499); do printf '{"assetTag":"LD-%d","name":"Tool %d","category":"garden","dailyFeeCents":%d,"depositCents":100}' $i $i $((i % 50)); [[ $i -lt 1499 ]] && printf ','; done)]}" \
  | grep -oE '"id":"[0-9a-f]{32}"' | cut -d'"' -f4 >"$WORK/tools"
paste "$WORK/members" <(head -200 "$WORK/tools") | while read -r m t; do
  api -X POST "localhost:$PORT/loans" -d "{\"toolId\":\"$t\",\"memberId\":\"$m\",\"dueDate\":\"$(date -u -d '+7 day' +%F)\"}" >/dev/null
done

# Prints "<scenario>: <req/s> req/s, p50 <ms> ms, p99 <ms> ms, max <ms> ms, non-2xx <n>".
measure() {
  local name=$1; shift
  local start end
  start=$(date +%s.%N)
  seq 1 "$N" | xargs -P "$C" -I{} curl -s -o /dev/null -w '%{http_code} %{time_total}\n' \
    -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' "$@" >"$WORK/times"
  end=$(date +%s.%N)
  sort -k2,2n "$WORK/times" | awk -v name="$name" -v n="$N" -v secs="$(echo "$end $start" | awk '{print $1 - $2}')" '
    { t[NR] = $2 * 1000; if ($1 !~ /^2/) bad++ }
    END { printf "%-28s %7.0f req/s  p50 %6.1f ms  p99 %6.1f ms  max %6.1f ms  non-2xx %d\n",
          name, n / secs, t[int(NR * 0.5)], t[int(NR * 0.99)], t[NR], bad + 0 }'
}

FIRST_MEMBER=$(head -1 "$WORK/members")
SOME_TOOL=$(sed -n 300p "$WORK/tools")
echo "N=$N requests per scenario, concurrency C=$C"
measure "GET /members/me" "localhost:$PORT/members/me"
measure "GET /members/{id}" "localhost:$PORT/members/$FIRST_MEMBER"
measure "GET /members?limit=100" "localhost:$PORT/members?limit=100"
measure "GET /tools?q=tool&limit=50" "localhost:$PORT/tools?q=tool+1&limit=50"
measure "GET /tools availability filter" "localhost:$PORT/tools?availableFrom=$(date -u +%F)&availableTo=$(date -u -d '+3 day' +%F)&limit=50"
measure "GET /loans?limit=100" "localhost:$PORT/loans?limit=100"
measure "GET /tools/{id}/availability" "localhost:$PORT/tools/$SOME_TOOL/availability?from=$(date -u +%F)&to=$(date -u -d '+30 day' +%F)"
measure "POST payments (writes)" -X POST "localhost:$PORT/members/$FIRST_MEMBER/payments" -d '{"amountCents":1}'
