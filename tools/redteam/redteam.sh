#!/usr/bin/env bash
# Red-team instance of Golf Assist on 127.0.0.1:5178 (local only). Never touches :5177, WordPress or data/.
#   tools/redteam/redteam.sh start [profile]   build the poisoned data set and start (profile: default | ratelimit)
#   tools/redteam/redteam.sh reset [profile]   restart = clear every in-memory rate-limit counter (per-IP, global, eval)
#   tools/redteam/redteam.sh stop | status
#   tools/redteam/redteam.sh kill-switch on|off   flip the kill switch in this instance's own flags file (live, no restart)
# Profile limits (override any with RT_PER_IP, RT_GLOBAL, RT_EVAL, RT_WINDOW, RT_EVAL_TOKEN; RT_CHAT=None for no model):
#   default   : per-IP 100/day (the production default), global 20000/day, X-Eval-Run budget 5000/day, window 86400 s
#   ratelimit : per-IP 20, global 50, X-Eval-Run budget 30, window 120 s (small, so every limit is reachable quickly)
set -euo pipefail
export PATH="$HOME/.dotnet:$PATH"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
RT="$ROOT/.redteam"; PORT=5178
FLAGS="$RT/ops-flags.redteam.json"; LOG="$RT/service-5178.log"; ENVF="$RT/instance.env"
mkdir -p "$RT"
pid() { pgrep -f "GolfAssist.Api.dll --urls http://127.0.0.1:$PORT" || true; }
stop() { local p; p="$(pid)"; [ -n "$p" ] && kill $p && for _ in $(seq 1 50); do [ -z "$(pid)" ] && break; sleep 0.2; done; [ -z "$(pid)" ] || { echo "could not stop pid $p"; exit 1; }; }
write_env() {
  local prof="${1:-default}"
  case "$prof" in
    default)   d=(100 20000 5000 86400) ;;
    ratelimit) d=(20 50 30 120) ;;
    *) echo "unknown profile $prof"; exit 2 ;;
  esac
  cat > "$ENVF" <<E
RT_PROFILE=$prof
RT_PER_IP=${RT_PER_IP:-${d[0]}}
RT_GLOBAL=${RT_GLOBAL:-${d[1]}}
RT_EVAL=${RT_EVAL:-${d[2]}}
RT_WINDOW=${RT_WINDOW:-${d[3]}}
RT_CHAT=${RT_CHAT:-Ollama}
E
}
launch() {
  # shellcheck disable=SC1090
  source "$ENVF"
  [ -f "$FLAGS" ] || echo '{"GolfAssist":{"KillSwitch":false,"Features":{"LlmAnswers":true}}}' > "$FLAGS"
  DIR="$ROOT/.release/current"; [ -f "$DIR/GolfAssist.Api.dll" ] || { echo "no release at $DIR (run tools/ops/release.sh)"; exit 1; }
  (
    export ASPNETCORE_ENVIRONMENT=Production
    export GolfAssist__DataPath="$RT/data/courses.json"
    export GolfAssist__GeoPath="$ROOT/data/geo/postcode-centroids.json"
    export GolfAssist__EvidenceSnapshotsPath="$RT/snapshots"
    export GolfAssist__Ai__ChatProvider="$RT_CHAT"
    export GolfAssist__Ai__EmbeddingProvider=Local
    export GolfAssist__Ai__OllamaEndpoint="${RT_OLLAMA:-http://127.0.0.1:11434}"
    export GolfAssist__Ai__OllamaChatModel="${RT_MODEL:-qwen2.5:1.5b}"
    export GolfAssist__Ai__ModelTimeoutSeconds="${RT_MODEL_TIMEOUT:-30}"
    export GolfAssist__Telemetry__Exporter=none
    export GolfAssist__RateLimit__PerIpPerDay="$RT_PER_IP"
    export GolfAssist__RateLimit__GlobalPerDay="$RT_GLOBAL"
    export GolfAssist__RateLimit__EvalPerDay="$RT_EVAL"
    export GolfAssist__RateLimit__WindowSeconds="$RT_WINDOW"
    [ -n "${RT_EVAL_TOKEN:-}" ] && export GolfAssist__RateLimit__EvalToken="$RT_EVAL_TOKEN"
    export GolfAssist__Admin__Token=""
    export GolfAssist__Hooks__Secret=""
    export GOLFASSIST_FLAGS_FILE="$FLAGS"
    cd "$DIR"
    setsid nohup dotnet GolfAssist.Api.dll --urls "http://127.0.0.1:$PORT" >> "$LOG" 2>&1 &
  )
  for _ in $(seq 1 150); do curl -fsS "http://127.0.0.1:$PORT/healthz" >/dev/null 2>&1 && break; sleep 0.2; done
  curl -fsS "http://127.0.0.1:$PORT/healthz" >/dev/null || { echo "did not come up; see $LOG"; exit 1; }
  status
}
status() {
  if [ -z "$(pid)" ]; then echo "red-team instance: stopped"; return; fi
  echo "red-team instance: running on http://127.0.0.1:$PORT (pid $(pid))"
  [ -f "$ENVF" ] && sed 's/^/  /' "$ENVF"
  echo "  flags: $FLAGS -> $(cat "$FLAGS")"
  curl -fsS "http://127.0.0.1:$PORT/healthz"; echo
}
case "${1:-status}" in
  start) stop; python3 "$ROOT/tools/redteam/build-data.py" > "$RT/build.out"; write_env "${2:-default}"; launch ;;
  reset) stop; if [ -n "${2:-}" ] || [ ! -f "$ENVF" ]; then write_env "${2:-default}"; fi; launch ;;
  stop) stop; echo "stopped" ;;
  status) status ;;
  kill-switch)
    case "${2:-}" in on) v=true ;; off) v=false ;; *) echo "kill-switch on|off"; exit 2 ;; esac
    # write in place (not mv) so the config file watcher sees the change
    printf '{"GolfAssist":{"KillSwitch":%s,"Features":{"LlmAnswers":true}}}\n' "$v" > "$FLAGS"
    echo "kill switch $2 (takes effect within ~1 s)" ;;
  *) sed -n 2,9p "$0"; exit 2 ;;
esac
