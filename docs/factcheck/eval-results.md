# Fact-check agent: evaluation results (17 Nov 2026)

**Task:** for each of the **167 courses / 168 fees** hand-checked on the clubs' own sites on 2-3 Nov 2026
(`eval/factcheck/ground-truth.json`), read the cached official page and propose the visitor green fee.
**Pages:** 163 of 167 snapshotted on 16 Nov 2026 (`tools/factcheck/snapshot.py`; 4 not available: 1 timeout,
1 HTTP 404, 1 robots.txt disallow, 1 with no official URL). **Split:** course id parity - dev (even, 85 courses) for
tuning the rules, test (odd, 82) held out and run after tuning. Command:
`golf-factcheck eval [--llm] --split dev|test|all`. Per-course results without page text:
`eval/factcheck/results-2026-11-17.json`.

> **Answer key change, 17 Nov 2026:** The Halifax Golf Club (20796) was re-checked on its official page (£30 checked
> 2 Nov → "From £25.00" winter Mon-Fri; the page was updated on 3 Nov). Re-run of the rules method with the new key:
> recall, precision, wrong-fee rate and abstention unchanged on every split (the rules still miss Halifax); page
> ceiling all 96.4 % → 97.0 %, dev 94.1 % → 95.3 %. The model run was not repeated.
> The same day the 9 courses flagged `stale_risk` were re-checked: all fees unchanged (checked dates and two season
> descriptions updated). Rules re-run: identical scores on every split. The page reader's tag-stripping fix (1.3.1,
> quoted attributes read whole) was re-run too: identical scores on every split.

## Definitions

- **correct**: proposed £ equals one of the course's hand-checked fees.
- **exact match (recall)**: correct / all courses. **precision**: correct / answered (non-abstained).
- **wrong-fee rate**: wrong / answered (= 1 - precision). **abstention**: abstained / all courses.
- **page ceiling**: share of courses whose hand-checked fee appears on the cached page at all (the best any reader of
  these pages could do).

## Results

| Method | Split | n | Answered | Correct | Recall | Precision | Wrong-fee rate | Abstention | F1 | Page ceiling |
|---|---|---|---|---|---|---|---|---|---|---|
| Rules (first untuned run) | dev | 85 | - | - | 22.4% | 45.2% | 54.8% | - | - | 94.1% |
| Rules (tuned on dev) | dev | 85 | 65 | 40 | 47.1% | 61.5% | 38.5% | 23.5% | 0.533 | 94.1% |
| **Rules (tuned on dev)** | **test (held out)** | 82 | 65 | 42 | **51.2%** | **64.6%** | **35.4%** | 20.7% | 0.571 | 98.8% |
| Rules | all | 167 | 130 | 82 | 49.1% | 63.1% | 36.9% | 22.2% | 0.552 | 96.4% |
| Rules + `qwen2.5:1.5b` picker | dev | 85 | 70 | 27 | 31.8% | 38.6% | 61.4% | 17.6% | 0.348 | 94.1% |
| Rules + `qwen2.5:1.5b` picker | test | 82 | 76 | 28 | 34.2% | 36.8% | 63.2% | 7.3% | 0.354 | 98.8% |
| Rules + `qwen2.5:1.5b` picker | all | 167 | 146 | 55 | 32.9% | 37.7% | 62.3% | 12.6% | 0.351 | 96.4% |

The model run took 14 min 25 s for 167 courses on the shared CPU box (about 5 s per course).

### Precision against confidence threshold (rules, test split)

| Min confidence | Answered | Precision | Coverage |
|---|---|---|---|
| 0.5 | 65 | 64.6% | 79.3% |
| 0.6 | 49 | 73.5% | 59.8% |
| 0.7 | 31 | 74.2% | 37.8% |
| 0.8 | 17 | 76.5% | 20.7% |

## What this means (honestly)

1. **The rules get about half the fees right and are wrong on about a third of what they propose.** That is far from
   good enough to apply automatically - which it never does: every proposal goes to the review queue with its quote.
   The value is in pre-reading the page and showing the reviewer the exact line, not in the decision.
2. **The small model made it worse.** Letting `qwen2.5:1.5b` choose among the extracted candidates cut precision from
   63.1% to 37.7% (all courses). It changed the rules' answer on 103 courses and was right on 20 of them; the rules
   were right and the model wrong on 47 courses, the reverse on 20.
3. **Agreement is a strong signal, but this was found after the fact.** Where the model agreed with the rules
   (41 courses), 35 were correct (85.4%); on the test split 18 of 22 (81.8%, 26.8% coverage). Compare rules alone at
   confidence >= 0.8 on test: 76.5% at 20.7% coverage. Because this rule was spotted on the same data, it needs a fresh
   set of hand-checked fees before it can be claimed.
4. **The pages are not the bottleneck.** The hand-checked fee is on the cached page for 96.4% of courses; the
   problem is choosing the right figure among junior, twilight, society, member-guest and winter rates.

## Recommendation (needs Damon's decision)

- Keep **rules-only** as the default (it is). Do not enable `--llm` for real reviews with this model.
- Optionally use the model only as a **second opinion** (flag "rules and model agree") once validated on new data.
- Try a larger model (e.g. `qwen2.5:7b` locally, or the Phase 1 hosted model) on the same split before any decision;
  not done here (only `qwen2.5:1.5b` is pulled, and pulling more is a shared-box decision).
