# Drills 3 and 4 - model hang, before and after the fixes (17 Nov 2026) - blameless review

Same fault both times: full blackhole of the model path (fixed proxy, so pooled connections are cut too) for 3 minutes,
injected 30 s into 6 minutes of k6 traffic. Same release `4663916`, which has the per-mode latency alert. Only the
model-call settings differ, set by environment at start-up:

| | Drill 3 "before" | Drill 4 "after" (defaults) |
|---|---|---|
| Model timeout | 60 s | 20 s |
| Circuit breaker | off (`ModelBreakerFailures=0`) | on (3 failures, open 30 s) |
| Raw data | `ops/drills/drill-3-before-breaker/` | `ops/drills/drill-4-after-breaker/` |

The scripted runbook step (flip `Features:LlmAnswers=false`) is applied as soon as a new alert fires, so
time-to-mitigate excludes human reaction time.

## Timeline (UTC)

| | Drill 3 | Drill 4 |
|---|---|---|
| Fault injected | 00:16:03.516 | 00:23:30.491 |
| Pre-fault alerts | none | none |
| Detected | 00:17:15.325 - `ask_latency_p95` (llm-mode p95 60,016 ms, n=4; grounded 11.2 ms; **all-asks 15.3 ms**) and `model_unavailable` (1/4) | 00:23:51.241 - same two alerts (llm-mode p95 20,022 ms, n=4; grounded 12.8 ms; all-asks 26.5 ms) |
| Mitigated (flag effective) | 00:17:15.666 | 00:23:51.735 |
| Fault removed | 00:19:04.290 | 00:26:31.476 |
| Flag restored | 00:19:24.317 | 00:26:51.498 |

## Results

| Measure | Drill 3 (60 s, no breaker) | Drill 4 (20 s + breaker) |
|---|---|---|
| **Time to detect** | **71.8 s** | **20.8 s** |
| Time to mitigate | 72.2 s | 21.2 s |
| llm asks hit by the fault before mitigation | 6, p50 60.0 s, max 60.0 s | 2, both 20.0 s (plus 1 started just before injection, 20.0 s) |
| llm asks after mitigation, during the fault | 11, p95 6.8 ms (answered grounded) | 16, p95 6.2 ms (answered grounded) |
| Grounded asks during the fault | p95 5.3-5.9 ms | p95 5.5-10.7 ms |
| Requests / non-200 | 757 / 0 | 758 / 0 |

Both drills: every request returned 200 and grounded answers were never affected. The per-mode alert caught the
fault both times; with the drill-2 rule (all-asks p95) the values above (15.3 ms and 26.5 ms) would **not** have fired.

**Why detection got faster:** the alert needs 3 llm-mode asks over the threshold in the 5-minute window, and each
hung ask only counts when it completes - at the timeout. A 20 s timeout makes the evidence arrive 3× sooner.

**What the breaker did here:** little. The flag flip came after the first failures, before 3 consecutive failures
could open the breaker. Drill 5 runs the same fault with **no** operator step to measure the breaker on its own.

## After recovery

llm asks after the fault: drill 3, 15 asks, p95 23.0 s (3 over 15 s); drill 4, 15 asks, p95 7.9 s. The drill-3 tail
was not investigated further; the model and the box were shared with other workloads, so it is noted, not explained.

## Actions

| Action | Status |
|---|---|
| Keep 20 s timeout + breaker as defaults | done (`appsettings.json`) |
| Measure the breaker without operator action | done: drill 5 (`drill-5-breaker-only.md`) - 12 of 18 affected llm asks failed fast with no human step |
| Phase 1: the same alert as a scheduled query (per mode) | done in `infra/monitoring.tf` (validate only) |
| Consider a faster signal than completed requests (e.g. in-flight llm asks older than N s) | open |
