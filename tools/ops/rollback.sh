#!/usr/bin/env bash
# Roll back (or forward) the local service to an already-built release and restart it, then smoke-test.
#   tools/ops/rollback.sh v0.1.0 [port]
# Prints UTC timestamps for each step so the rollback time can be measured.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
REF="${1:?usage: rollback.sh <tag> [port]}"; PORT="${2:-5177}"
ts() { date -u +%H:%M:%S.%3N; }
echo "$(ts) rollback to $REF requested"
[ -f "$ROOT/.release/$REF/GolfAssist.Api.dll" ] || "$ROOT/tools/ops/release.sh" "$REF"
ln -sfn "$ROOT/.release/$REF" "$ROOT/.release/current"
PID="$(pgrep -f "GolfAssist.Api.dll --urls http://127.0.0.1:$PORT" || true)"
if [ -n "$PID" ]; then kill "$PID"; while kill -0 "$PID" 2>/dev/null; do sleep 0.1; done; echo "$(ts) old process $PID stopped"; fi
nohup "$ROOT/tools/ops/run-local.sh" "$ROOT/.release/current" "$PORT" >> "$ROOT/.release/service-$PORT.log" 2>&1 &
for i in $(seq 1 300); do
  if curl -fs "http://127.0.0.1:$PORT/healthz" -o /tmp/ga-health.json 2>/dev/null; then break; fi; sleep 0.2
done
echo "$(ts) healthy: $(cat /tmp/ga-health.json)"
CODE=$(curl -s -o /tmp/ga-smoke.json -w '%{http_code}' -X POST "http://127.0.0.1:$PORT/api/ask" -H 'content-type: application/json' -d '{"question":"How much is Launceston Golf Club?"}')
echo "$(ts) smoke /api/ask -> HTTP $CODE, contains £28: $(grep -c '£28' /tmp/ga-smoke.json || true)"
