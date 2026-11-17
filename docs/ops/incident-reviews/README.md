# Incident reviews (failure drills)

Blameless reviews of staged local drills. All five broke only our path to the model (chaos proxy); the shared Ollama
service was never touched. Every request in every drill returned HTTP 200.

| Drill | What it tested | Detection | Key finding | Review |
|---|---|---|---|---|
| 1 | Model hang, 60 s timeout | false (pre-existing noisy alert) | Lever works in 0.42 s; detection not measured; script edited while running | [drill-1](drill-1-model-hang.md) |
| 2 | Re-run with clean start | **not detected** in 4 min | Per-request p95 over all asks hid llm p95 ~18 s; proxy only cut new connections | [drill-2](drill-2-model-hang.md) |
| 3 | Fixed proxy + per-mode alert, 60 s timeout, no breaker | 71.8 s | Per-mode alert works; detection bounded by the timeout | [drills 3-4](drill-3-4-before-after-fixes.md) |
| 4 | Same, 20 s timeout + breaker | 20.8 s | 3.5x faster detection; fewer visitors waited | [drills 3-4](drill-3-4-before-after-fixes.md) |
| 5 | Same as 4, no operator action | 20.5 s | Breaker alone made 12 of 18 affected llm asks fail fast | [drill-5](drill-5-breaker-only.md) |
