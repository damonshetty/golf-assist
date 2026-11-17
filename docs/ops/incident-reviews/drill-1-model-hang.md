# Drill 1 - model backend hang (16-17 Nov 2026) - blameless review

**Type:** staged failure drill, local. **Fault:** the path to the model (via `tools/ops/chaos_proxy.py`) accepts
connections and never answers ("blackhole"). The shared Ollama service was not touched.
**Config:** release `d38366f`, model timeout 60 s, no circuit breaker. Raw data: `ops/drills/drill-1-model-hang/`.
All times UTC (= Europe/London in November).

## Timeline

| Time | Event |
|---|---|
| 23:54:57.505 | Drill start; k6 background traffic (2 grounded asks/s + 6 llm asks/min) |
| 23:55:57.508 | Fault injected |
| 23:55:57.560 | "Detected": `guard_fallback_spike` fired, value 2/5 (**false detection** - see below) |
| 23:55:57.928 | Mitigated: `Features:LlmAnswers=false` written to the flags file; effective 0.42 s after injection, no restart |
| 00:01:27.803 | Fault removed **by hand** (the script had lost its place) |
| 00:01:47.828 | Flag restored by hand |

## Impact

946 requests, **0 non-200**. Because mitigation happened 0.42 s after injection, no llm ask hit the hang:
llm asks during the fault were answered in grounded mode with p95 5.4 ms (33 requests). Grounded p95 before / during /
after: 10.0 / 5.1 / 5.0 ms.

## What went wrong (process, not people)

1. **The detection was not real.** `guard_fallback_spike` was already near its threshold from the small model's normal
   behaviour (2 of 5 llm answers fell back) and fired 0.05 s after injection - far too fast to be caused by the fault.
   So this drill measured the lever (0.42 s), not detection.
2. **The drill script was edited while it was running.** Bash reads scripts incrementally, so it lost its place and
   never ran its own fault-removal and restore steps.

## Actions (all done)

| Action | Where |
|---|---|
| Record alerts already firing before injection and ignore them for detection | `tools/ops/drill-model-down.sh` (`pre-fault alerts firing`) |
| Guard-fallback alert to a 60-minute window, min 20 asks, sev4 ticket (normal rate is ~22% for this model) | `Ops.cs`, `infra/monitoring.tf` |
| Always run drills from a copy (`cp tools/ops/drill-model-down.sh /tmp/drill-run.sh`) | `docs/ops/runbook.md` |
| Re-run the drill with a clean start | drill 2 |
