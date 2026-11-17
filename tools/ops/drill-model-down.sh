#!/usr/bin/env bash
# Staged failure drill (local only): the model backend hangs ("blackhole") while traffic runs.
# Injects the fault through tools/ops/chaos_proxy.py, so the shared Ollama service is never touched.
#   tools/ops/drill-model-down.sh <drill-id> [inject_after_s=60] [fault_minutes=4]
# NO_MITIGATE=1 records detection but leaves the flag alone, to measure what the automatic defences (timeout, circuit
# breaker) do on their own.
# The operator response is the scripted runbook step (flip Features:LlmAnswers=false in the flags file) applied as
# soon as the alert fires, so "time to mitigate" here excludes human reaction time. Everything is timestamped (UTC).
set -euo pipefail
ROOT="${GA_ROOT:-$(cd "$(dirname "$0")/../.." && pwd)}"
ID="${1:?drill id}"; INJECT="${2:-60}"; FAULT_MIN="${3:-4}"
OUT="$ROOT/ops/drills/$ID"; mkdir -p "$OUT"
BASE=http://127.0.0.1:5177; FLAGS="$ROOT/ops-flags.json"; MODE=/tmp/chaos-mode
ts() { date -u +%Y-%m-%dT%H:%M:%S.%3NZ; }
log() { echo "$(ts) $*" | tee -a "$OUT/timeline.log"; }
: > "$OUT/timeline.log"
echo pass > "$MODE"
echo '{"GolfAssist":{"KillSwitch":false,"Features":{"LlmAnswers":true}}}' > "$FLAGS"
curl -fs "$BASE/ops/flags" > "$OUT/flags-start.json"
TOTAL=$(( INJECT + FAULT_MIN*60 + 150 ))
log "drill start; k6 for ${TOTAL}s; inject at +${INJECT}s; fault lasts ${FAULT_MIN} min"
( cd "$ROOT" && k6 run -q -e BASE=$BASE -e DURATION=${TOTAL}s --out csv="$OUT/k6.csv" --summary-export "$OUT/k6-summary.json" ops/load/k6-drill.js > "$OUT/k6-stdout.txt" 2>&1 ) &
K6=$!
sleep "$INJECT"
# Start from green: alerts already firing before the fault are recorded and ignored for detection (drill 1 lesson).
BASELINE=$(curl -fs "$BASE/ops/alerts" | python3 -c 'import json,sys;print(",".join(a["name"] for a in json.load(sys.stdin) if a["firing"]))')
log "pre-fault alerts firing: ${BASELINE:-none}"
echo "${FAULT_MODE:-blackhole}" > "$MODE"; log "FAULT INJECTED: model backend ${FAULT_MODE:-blackhole}"
FIRED=""; MITIGATED=""
END=$(( $(date +%s) + FAULT_MIN*60 ))
while [ "$(date +%s)" -lt "$END" ]; do
  A=$(curl -fs "$BASE/ops/alerts" || echo '[]')
  NEW=$(echo "$A" | BASELINE="$BASELINE" python3 -c 'import json,sys,os;b=set(filter(None,os.environ["BASELINE"].split(",")));print("; ".join(f"{a["name"]} ({a["severity"]}) value={a["value"]}" for a in json.load(sys.stdin) if a["firing"] and a["name"] not in b))')
  if [ -z "$FIRED" ] && [ -n "$NEW" ]; then
    FIRED=1; log "DETECTED (new alert): $NEW"
    if [ -n "${NO_MITIGATE:-}" ]; then log "NO_MITIGATE set: runbook step not applied"; continue; fi
    echo '{"GolfAssist":{"KillSwitch":false,"Features":{"LlmAnswers":false}}}' > "$FLAGS"
    for i in $(seq 1 50); do curl -fs "$BASE/ops/flags" | grep -q '"llm_answers":false' && break; sleep 0.1; done
    MITIGATED=1; log "MITIGATED: runbook step applied, Features:LlmAnswers=false (flags file, no restart): $(curl -fs $BASE/ops/flags)"
  fi
  sleep 2
done
echo pass > "$MODE"; log "FAULT REMOVED: model backend reachable again"
curl -fs "$BASE/ops/slo?minutes=15" > "$OUT/slo-during.json"
sleep 20
echo '{"GolfAssist":{"KillSwitch":false,"Features":{"LlmAnswers":true}}}' > "$FLAGS"; log "RESTORED: Features:LlmAnswers=true"
wait $K6 || true
log "traffic stopped"
curl -fs "$BASE/ops/alerts" > "$OUT/alerts-end.json"
curl -fs "$BASE/ops/slo?minutes=20" > "$OUT/slo-end.json"
log "drill end"
