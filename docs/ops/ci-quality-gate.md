# CI quality gate

`.github/workflows/ci.yml` (job `build-test-eval`):

1. Build with warnings as errors, then all unit and integration tests.
2. Golden-set eval in no-LLM mode on the committed sample (`eval/GolfAssist.Eval`); exits 1 if a built-in threshold fails.
3. **Baseline comparison** - `tools/eval/compare_baseline.py eval/results/ci.json eval/baseline.json`: fails on any
   drop in recall, citation correctness, unknown accuracy, required text, guard adversarial check or citation count;
   any rise in invented or forbidden (not re-checked) fees; p95 above an absolute 250 ms (CI runners vary, so latency is
   a ceiling, not a delta); or a changed item count (re-baseline on purpose, in its own commit).
4. Terraform `fmt -check` + `validate`, and gitleaks over the full history (separate jobs).

## Exercised: a real regression is caught (17 Nov 2026)

In a throwaway worktree I removed the "hand re-checked only" condition from `FeeRules.Rankable` (a plausible
"show more fees" change) and ran steps 2-3. Both failed:

```text
eval exit=1
metric                    baseline       run  rule
recall                           1         1  >= 1  ok
citation_correctness             1         1  >= 1  ok
unknown_accuracy                 1       0.8  >= 1  REGRESSION
required_text                    1         1  >= 1  ok
guard_adversarial                1         1  >= 1  ok
invented_fees                    0         0  <= 0  ok
forbidden_fees                   0         2  <= 0  REGRESSION
citations                      114       119  >= 114  ok
p95_latency_ms                 5.8       4.8  <= 250 (absolute)  ok

QUALITY GATE FAILED:
 - unknown_accuracy: 0.8 not >= 1 (baseline 1)
 - forbidden_fees: 2 not <= 0 (baseline 0)
 - built-in gate failed: forbidden (not re-checked) fees = 0
 - built-in gate failed: unknown when no data >= 0.95
gate exit=1
```

Note that `invented_fees` stayed 0: the guard checks against the same rule, so the guard alone would not have caught
this. The `forbidden_fees` and `unknown_accuracy` metrics did. The unchanged code passes (`quality gate passed`).
GitHub Actions has not run this new step yet in this session (pushed; check the Actions tab).
