#!/usr/bin/env bash
# Summarizes the newest Cobertura report under a directory (from `dotnet test --collect:"XPlat Code Coverage"`):
# overall line and branch coverage of the API, and the 10 least-covered files. Fails under MIN_LINE_RATE (default 0.90).
set -euo pipefail
DIR=${1:-/tmp/toolshed-coverage}
REPORT=$(ls -t "$DIR"/*/coverage.cobertura.xml | head -1)
MIN=${MIN_LINE_RATE:-0.90}
RATES=$(grep -oE '<coverage line-rate="[0-9.]+" branch-rate="[0-9.]+"' "$REPORT" | grep -oE '[0-9.]+' | tr '\n' ' ')
awk -v r="$RATES" 'BEGIN { split(r, a, " "); printf "line coverage %.1f%%, branch coverage %.1f%%\n", a[1] * 100, a[2] * 100 }'
echo "least covered files (covered/total lines):"
awk '
  match($0, /filename="[^"]+"/) { file = substr($0, RSTART + 10, RLENGTH - 11) }
  match($0, /<line number="[0-9]+" hits="[0-9]+"/) {
    split(substr($0, RSTART, RLENGTH), p, "\"")
    key = file ":" p[2]
    if (!(key in seen)) { seen[key] = 1; total[file]++ }
    if (p[4] > 0 && !(key in hit)) { hit[key] = 1; covered[file]++ }
  }
  END { for (f in total) if (f !~ /Migrations/) printf "%5.1f%% %4d/%-4d %s\n", 100 * covered[f] / total[f], covered[f], total[f], f }
' "$REPORT" | sort -n | head -10 | sed 's/^/  /'
awk -v r="$RATES" -v min="$MIN" 'BEGIN { split(r, a, " "); if (a[1] < min) { print "Line coverage is below " min; exit 1 } }'
