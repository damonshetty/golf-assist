#!/usr/bin/env bash
# Prompt gate: runs the golden set with the current prompt version (the one active on the base branch) and the
# candidate (the one active in this commit, GolfAssist:Ai:PromptVersion in src/GolfAssist.Api/appsettings.json),
# both through the local Azure OpenAI stand-in (no key, no network, no spend), then fails on any regression.
#   tools/eval/prompt_gate.sh [base-ref]      (default: $GITHUB_BASE_REF, else main)
# Expects a Release build (dotnet build -c Release). Writes eval/results/prompt-{current,candidate}.json and prompt-gate.txt.
set -euo pipefail
cd "$(dirname "$0")/../.."
ver() { python3 -c "import json,sys; print(json.load(sys.stdin)['GolfAssist']['Ai'].get('PromptVersion',''))"; }
BASE_REF="${1:-${GITHUB_BASE_REF:-main}}"
CANDIDATE=$(ver < src/GolfAssist.Api/appsettings.json)
git fetch --no-tags --quiet --depth=1 origin "$BASE_REF" 2>/dev/null || true
CURRENT=$( (git show "origin/$BASE_REF:src/GolfAssist.Api/appsettings.json" 2>/dev/null || git show "$BASE_REF:src/GolfAssist.Api/appsettings.json" 2>/dev/null) | ver 2>/dev/null || true)
if [ -z "$CURRENT" ] || [ ! -f "src/GolfAssist.Core/Prompts/$CURRENT.json" ]; then
  echo "Base $BASE_REF names no prompt version this commit ships ('$CURRENT'); comparing with the candidate itself."
  CURRENT="$CANDIDATE"
fi
echo "prompt gate: current=$CURRENT (from $BASE_REF) candidate=$CANDIDATE"
mkdir -p eval/results
run() { dotnet run --project eval/GolfAssist.Eval -c Release --no-build -- --mode azure-mock --prompt-version "$1" --out "$2" > "$2.log" || true; }
run "$CURRENT" eval/results/prompt-current.json
run "$CANDIDATE" eval/results/prompt-candidate.json
python3 tools/eval/compare_prompts.py eval/results/prompt-current.json eval/results/prompt-candidate.json | tee eval/results/prompt-gate.txt
