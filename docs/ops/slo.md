# Service level objectives

Phase 0 numbers are measured on the box (local CPU, no GPU, `qwen2.5:1.5b` via Ollama). They are evidence the SLOs
can be measured and met locally, **not** a claim about a production service. Phase 1 targets are noted where they differ.

Live view: `GET /ops/slo?minutes=N` (JSON) and `/ops/dashboard` (page). Code: `src/GolfAssist.Api/Ops.cs` (`SloMonitor`).
Azure equivalents: `infra/monitoring.tf` alerts and the workbook `ops/dashboards/azure-workbook.json` (validate only).

## SLIs and targets

| SLI | Definition | Target (window) | Error budget | Why this target |
|---|---|---|---|---|
| Availability | good / counted requests; good = status < 500. **Not counted:** 429 (rate limited) and 503 `kill_switch` (deliberate refusals, reported separately) | 99.5% (30 days) | 0.5% = about 3 h 36 min of total failure per 30 days, or 1 failed request in 200 | Portfolio service on scale-to-zero hosting; a higher target would not be honest for one replica |
| Grounded ask latency | p95 of `/api/ask` duration for asks in `no-llm` / `grounded` mode | p95 <= 500 ms | 5% of asks may exceed it | Rule-based path; measured p95 is about 100× lower, so 500 ms leaves room for cold starts in Phase 1 |
| LLM ask latency | p95 of `/api/ask` duration for asks that requested `llm` (whatever was served, so a hung model shows here) | p95 <= 15 s locally (Phase 1 target 4 s) | 5% | Local CPU model measured p95 12.85 s |
| Groundedness | share of answers whose guard verdict is `passed` or `fell_back` and that served 0 invented fees | 100% | **none** | An invented fee is the one failure that breaks trust |
| Invented fees served | count of £ figures served that are not hand re-checked fees of a cited record | 0 | **none** (sev1 alert) | as above |
| LLM fallback rate | share of `llm` asks served as `llm-fallback` (guard) or `llm-unavailable` (model error / timeout / breaker open) | <= 10% | - | Quality signal, not an availability signal: visitors still get a correct grounded answer |
| Abstention rate | share of asks answered "unknown" | reported, no target | - | Abstaining is correct behaviour when the data has no answer; a sudden change means data or retrieval changed |

### Burn-rate alerting

The local evaluator uses one 5-minute window (small traffic). The Azure alerts use the standard multi-window burn
rates for a 99.5% / 30-day objective: **fast burn** 14.4× over 1 h (2% of the monthly budget gone in an hour, page) and
**slow burn** 6× over 6 h (ticket). See `infra/monitoring.tf`. Alert-to-runbook mapping: `docs/ops/runbook.md#alerts`.

## Measured (16-17 Nov 2026, local)

| Measurement | Result | Source |
|---|---|---|
| Golden-set eval, no-LLM, 33 items | recall 1.0, citation correctness 1.0 (114 citations), invented fees 0, unknown accuracy 1.0, p95 5.8 ms | `eval/results/latest.json` (git-ignored; baseline copy in `eval/baseline.json`) |
| k6 grounded ramp to 200 req/s, 160 s | 13,974 requests, 0 failed; ask p95 3.19 ms, search p95 1.26 ms; 0 ungrounded; abstained 44.83%. `/ops/slo` agreed: availability 1.0, ask p95 2.7 ms. Service RSS about 164 MB | `ops/load/results/` |
| k6 llm, 6 asks/min, 180 s | 18 requests, 0 failed; p50 3.34 s, p95 12.85 s, max 16.58 s; 14 served as llm, 4 fell back on the guard (model wrote £10, £30/£0, £18, £20, none in the records); 0 invented fees served; 11,947 input + 1,674 output tokens; cost £0 (local) | `ops/load/results/` |
| Restart to healthy (2,287 courses) | about 1.0 s | `docs/ops/rollback.md` |
| Flag flip to effect (no restart) | 0.42 s (drill 1) | `ops/drills/drill-1-model-hang/timeline.log` |
| Drills | see `docs/ops/incident-reviews/` | `ops/drills/` |

Error budget used in these runs: 0 (no 5xx in any load test or drill; every drill request returned 200).

## Cost per answer

Each answer records `usage.input_tokens`, `usage.output_tokens` and `usage.estimated_cost_gbp` (API field and the
`golfassist.model.tokens.*` and `golfassist.answer.cost` metrics). Price per million tokens is configuration
(`GolfAssist:Ai:PriceGbpPer1MInput` / `Output`); it is 0 for the local model, so every measured cost is £0.
Phase 1 cost per answer = tokens × the Azure price at the time, which is **not** filled in here because it has not been
checked against a live price list. Measured token use to multiply by: 258 in / 34 out for a single answer, and on
average 664 in / 93 out per llm ask in the 18-ask load test (11,947 / 18 and 1,674 / 18).

## Known gaps

- The Azure availability queries exclude **every** 503, not only kill-switch 503s, because the `requests` table does
  not carry our `kill_switch` code. A real 503 from the platform would be missed by those two alerts (the local
  evaluator does not have this gap). Fix before Phase 1: tag the kill-switch response span and filter on that.
- The local SLO window is an in-memory ring buffer (50,000 requests); it resets on restart, so 30-day budgets can only
  be tracked in Phase 1 (App Insights).
