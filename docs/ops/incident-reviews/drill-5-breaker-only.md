# Drill 5 - model hang with no operator action (17 Nov 2026) - blameless review

**Purpose:** measure what the automatic defences do on their own. Same fault as drills 3-4 (full blackhole, 3 minutes,
injected 30 s into 6 minutes of traffic), release `4663916` with defaults (20 s timeout, circuit breaker 3 failures /
30 s open), and `NO_MITIGATE=1`: the alert is recorded but the model flag is **not** flipped.
Raw data: `ops/drills/drill-5-breaker-only/`. Times UTC.

## Timeline

| Time | Event |
|---|---|
| 00:30:25.543 | Fault injected (pre-fault alerts: none) |
| 00:30:46.043 | Detected: `ask_latency_p95` (llm-mode p95 20,004.7 ms) - **20.5 s** after injection. No action taken (by design). |
| 00:33:25.728 | Fault removed |
| 00:33:45.739 | Flag "restored" (it was never changed) |

## Results

| | During the fault (3 min, no mitigation) |
|---|---|
| llm asks | 18 |
| Waited the full 20 s timeout | 6 (the 3 that open the breaker, then the half-open trial calls about every 30 s) |
| Failed fast to the grounded answer | 12 (p50 6.5 ms) |
| Non-200 | 0 (all 758 requests in the drill returned 200) |
| Grounded asks | 360, p95 5.3 ms |

For comparison, drill 3 (60 s timeout, no breaker) had every llm ask hit by the fault wait 60 s. Without any human
step, the breaker turned two-thirds of the affected llm asks into fast grounded answers. After the fault, llm asks
recovered (15 asks, p95 4.1 s): the half-open trial closed the breaker without a restart.

## Takeaways

- The breaker bounds the damage of a model hang even if nobody responds; the flag flip (drill 4) still removes the
  remaining 20 s waits and is the runbook step.
- Each half-open trial costs one visitor a 20 s wait. A shorter trial timeout for half-open calls would cut that;
  logged as an open action, not done.
- The window this drill started with still held drill 4's traffic (no restart in between); baseline alerts were
  none, so detection timing is unaffected, but the SLO numbers in `slo-end.json` mix both drills.
