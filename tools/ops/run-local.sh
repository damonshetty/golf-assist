#!/usr/bin/env bash
# Run Golf Assist locally for ops work (load test, drills). Local only: no Azure.
#   tools/ops/run-local.sh [build-dir] [port]
# Env overrides: GA_DATA (default data/courses.json, else the sample), GA_CHAT (None|Ollama), GA_OLLAMA (default http://127.0.0.1:11500 = chaos proxy),
# GA_MODEL (default qwen2.5:1.5b), GA_SNAPSHOTS (cached official pages for evidence quotes, default eval/factcheck/snapshots), GA_EXPORTER (none|console|otlp), GA_FLAGS (flags file), GA_LIMIT (per-IP and global limit),
# GA_EVAL_TOKEN (interface 1.4: X-Eval-Run only gets the eval budget with this token in X-Eval-Token; unset = no eval budget).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
DIR="${1:-$ROOT/.release/current}"
PORT="${2:-5177}"
DATA="${GA_DATA:-$ROOT/data/courses.json}"; [ -f "$DATA" ] || DATA="$ROOT/data/sample/courses.sample.json"
export ASPNETCORE_ENVIRONMENT=Production
export GolfAssist__DataPath="$DATA"
export GolfAssist__GeoPath="$ROOT/data/geo/postcode-centroids.json"
export GolfAssist__Ai__ChatProvider="${GA_CHAT:-Ollama}"
export GolfAssist__Ai__EmbeddingProvider=Local
export GolfAssist__Ai__OllamaEndpoint="${GA_OLLAMA:-http://127.0.0.1:11500}"
export GolfAssist__Ai__OllamaChatModel="${GA_MODEL:-qwen2.5:1.5b}"
export GolfAssist__Ai__ModelTimeoutSeconds="${GA_MODEL_TIMEOUT:-20}"
export GolfAssist__Telemetry__Exporter="${GA_EXPORTER:-otlp}"
export GolfAssist__RateLimit__PerIpPerDay="${GA_LIMIT:-100000}"
export GolfAssist__RateLimit__GlobalPerDay="${GA_LIMIT:-100000}"
SNAP="${GA_SNAPSHOTS:-$ROOT/eval/factcheck/snapshots}"; [ -f "$SNAP/manifest.json" ] && export GolfAssist__EvidenceSnapshotsPath="$SNAP"
[ -n "${GA_EVAL_TOKEN:-}" ] && export GolfAssist__RateLimit__EvalToken="$GA_EVAL_TOKEN"
export GOLFASSIST_FLAGS_FILE="${GA_FLAGS:-$ROOT/ops-flags.json}"
cd "$DIR"
exec dotnet GolfAssist.Api.dll --urls "http://127.0.0.1:$PORT"
