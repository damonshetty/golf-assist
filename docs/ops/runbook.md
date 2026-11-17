# Golf Assist runbook

Local / Phase 0. Every command below runs on the box against `http://127.0.0.1:5177`. Phase 1 (Azure) equivalents are
noted but **not set up**: no Azure subscription exists yet.

Quick links: `GET /healthz` (status, version, model), `GET /ops/slo?minutes=60`, `GET /ops/alerts`, `GET /ops/flags`,
Aspire dashboard `http://127.0.0.1:18888` (traces, metrics, logs, when running with `GolfAssist__Telemetry__Exporter=otlp`).

## Levers (fastest first)

| Lever | How | Effect | Time to take effect (measured locally) |
|---|---|---|---|
| Model off (feature flag) | set `"Features": {"LlmAnswers": false}` in the flags file (`ops-flags.json`, or `$GOLFASSIST_FLAGS_FILE`) | `llm` requests are answered in grounded mode; the model is never called | under 0.5 s, no restart (drill 1: 0.42 s from write to `/ops/flags` showing it) |
| Kill switch | set `"KillSwitch": true` in the flags file | `/api`, `/mcp`, `/hooks` return 503 `kill_switch`; `/healthz` says `paused` | under 0.5 s, no restart (test `Flags_file_flips_the_kill_switch_live`) |
| Model circuit breaker (automatic) | on by default: `GolfAssist__Ai__ModelBreakerFailures` (3) consecutive failures open it for `ModelBreakerOpenSeconds` (30), then one trial call | While open, `llm` asks fail fast to the grounded answer instead of waiting for the timeout | immediate (see drill 4) |
| Lower the model timeout | `GolfAssist__Ai__ModelTimeoutSeconds` (restart) | Caps how long a hung model call holds a request | restart ≈ 1 s |
| Roll back the release | `tools/ops/rollback.sh <tag>` | Previous build, same data and flags | see `docs/ops/rollback.md` (measured) |
| Re-export data | `wp eval-file tools/exporter/export-courses.php …` then restart | Fresh course data | depends on export |

Phase 1: the flags file becomes Azure App Configuration (feature flags + sentinel refresh); rollback becomes Container
Apps revision traffic shift (`az containerapp ingress traffic set --revision-weight <old>=100`).

## Alerts

Alert rules live in two places that must stay in step: `src/GolfAssist.Api/Ops.cs` (local evaluator, shown at
`/ops/alerts` and `/ops/dashboard`) and `infra/monitoring.tf` (Azure Monitor scheduled queries, validate only).

### invented-fee-served
**Sev 1 (page).** An answer reached a client with a £ figure that is not a hand re-checked fee of a cited record.
This should be impossible (the guard blocks it); if it fires, trust is at stake.
1. Kill switch on immediately.
2. Find the answer: `/ops/slo` shows the count; find the trace by `trace_id` in the dashboard (span `answer.ask`, tag `golfassist.guard.verdict`).
3. Reproduce with `POST /api/ask` and the same question; add it to `eval/GolfAssist.Eval/golden.json` as a regression item.
4. Fix the guard, run `dotnet test` and the eval, release, then kill switch off.

### availability-burn
**Sev 2.** More than 2% of counted requests returned 5xx over 5 minutes (min 20). Kill-switch 503s and 429s do not count.
1. `curl /healthz` — `status`, `indexed` (0 means the index did not build: bad data file), `service_version`.
2. Logs: `.release/service-5177.log` or the dashboard's structured logs, filter `Level >= Error`.
3. If it started with a release: roll back (`tools/ops/rollback.sh <previous tag>`).
4. If the data file is bad: restore the previous export and restart.

### model-unavailable
**Sev 3.** More than 20% of `llm` asks were served as `llm-unavailable` over 5 minutes (min 3). Visitors still get the
grounded answer, but each one waits for the model timeout first.
1. Turn the model off with the feature flag (`LlmAnswers=false`). Grounded answers are as accurate; only the summary sentence is lost.
2. Check the backend: `curl $OLLAMA/api/tags` (Phase 1: Azure OpenAI resource health and 429s).
3. When healthy, flag back on and watch `/ops/slo` → `llm_fallback_rate`.

### ask-latency
**Sev 3.** Per-mode `/api/ask` p95 above the objective over 5 minutes: llm-mode asks (including `llm-unavailable`) above 15 s locally (min 3), or grounded asks above 2,000 ms (4× the 500 ms target, min 5). Computed per mode because in drill 2 fast grounded asks hid slow llm asks (all-asks p95 44.6 ms while llm p95 was about 18 s).
1. If llm asks are slow: model off (flag), as above.
2. If grounded asks are slow: CPU or memory pressure on the host (`top`), or a much larger data file. Roll back if a release caused it.

### guard-fallback-spike
**Sev 4 (ticket).** More than 40% of llm asks fell back on the guard over 60 minutes (min 20). The model is writing
figures or links that are not in the records. Visitors are protected (the guard falls back), but answers lose their summary.
1. Read the violations (`Groundedness guard rejected the model answer: …` in the logs).
2. Compare with the model's normal rate (load test 16 Nov: 4 of 18 = 22% with `qwen2.5:1.5b`).
3. Consider a larger model or prompt change; re-run `dotnet run --project eval/GolfAssist.Eval -- --mode llm`.

## Failure drills

`tools/ops/drill-model-down.sh <id> [inject_after_s] [fault_minutes]` with `FAULT_MODE=blackhole|refuse`. It runs
background traffic (`ops/load/k6-drill.js`), breaks only *our* path to the model through `tools/ops/chaos_proxy.py`
(the shared Ollama service is never touched), applies the runbook step when a *new* alert fires, then restores.
Reviews are in `docs/ops/incident-reviews/`.
