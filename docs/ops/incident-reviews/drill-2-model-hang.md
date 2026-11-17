# Drill 2 - model backend hang, re-run (17 Nov 2026) - blameless review

**Fault:** blackhole, 4 minutes. **Config:** release `a265c5b` (model timeout 60 s, no circuit breaker), with drill 1's
fixes. Raw data: `ops/drills/drill-2-model-hang/`. Times UTC.

## Timeline

| Time | Event |
|---|---|
| 00:06:14.764 | Drill start |
| 00:07:14.804 | Pre-fault alerts firing: none |
| 00:07:14.806 | Fault injected |
| - | **No alert fired in the 4 minutes of fault** |
| 00:11:14.934 | Fault removed (script) |
| 00:11:34.953 | Flag restored (no-op: it was never changed) |
| 00:13:45.382 | Drill end |

## Impact

946 requests, 0 non-200 (every visitor got an answer). But llm asks were slow while the fault lasted: 24 llm asks, p50
1.77 s, **p95 18.1 s, max 60.0 s** (one ask waited the full 60 s timeout), 2 over 15 s. Grounded asks were unaffected
(after-phase p95 6.7 ms).

## Why it was not detected (two causes)

1. **The fault did not reach most requests.** The chaos proxy only blackholed *new* connections; the HTTP client
   reused pooled keep-alive connections that were still forwarding, so most llm asks still reached the model. Only some
   asks hit the hang. The drill was weaker than designed.
2. **The latency alert averaged the problem away.** It took one p95 over all asks. Grounded asks outnumber llm asks
   about 20:1, so the all-asks p95 was 44.6 ms while llm p95 was about 18 s. A real llm-only incident would have
   been missed the same way - this was the most useful finding of the drills.

## Actions (all done)

| Action | Where |
|---|---|
| Chaos proxy applies the mode to existing connections too | `tools/ops/chaos_proxy.py` |
| Latency SLO and alert per mode: llm-mode p95 > 15 s (min 3) or grounded p95 > 2,000 ms (min 5) | `Ops.cs`, `infra/monitoring.tf`, test `Slow_llm_asks_are_not_diluted_by_fast_grounded_asks` |
| Shorter model timeout (60 s -> 20 s) and a circuit breaker (3 failures -> open 30 s -> one trial) | `CircuitBreakerChatClient.cs`, `appsettings.json`; measured in drills 3-5 |
