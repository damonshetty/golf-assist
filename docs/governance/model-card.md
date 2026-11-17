# Model card: Golf Assist answer and fact-check models

> **Self-assessment - not reviewed or published by any government body.** Format loosely follows Mitchell et al.,
> "Model Cards for Model Reporting" (2019). Owner: **TBC**. All numbers were measured on this repository on a CPU-only
> Linux box on 16-17 Nov 2026; nothing is quoted from a vendor except where marked.

## Overview

Golf Assist does not train models. It combines rule-based components with one optional pre-trained LLM:

| Component | Type | Role | Can it put a figure or link in front of a visitor? |
|---|---|---|---|
| Structured search | Rules (C#) | Filters, distance, "under £X", ranking | Only figures from hand re-checked fee records |
| Hybrid retrieval | BM25 + deterministic hashing embeddings, RRF | Finds candidate courses for free text | No (it only selects records) |
| Grounded composer | Rules | Writes the default answer from records | Only from records |
| Answer writer (optional, `mode: llm`) | `qwen2.5:1.5b` via Ollama, temperature 0, JSON output, max 400 output tokens | Writes the answer sentence from up to 10 records | **No** - the groundedness guard rejects any £ figure or URL not in the records and falls back to the composer |
| Groundedness guard | Rules | Checks every answer | - |
| Fee extractor (fact-check) | Weighted regex signals over page text | Proposes a fee with its quote | Proposal only; a person approves |
| Candidate picker (fact-check, optional `--llm`) | Same local model, max 150 output tokens | Picks one extracted candidate by index, or none | No - it cannot type a figure; the quote check runs after it |

Model details: Qwen2.5 1.5B Instruct (Qwen team, Alibaba Cloud; open weights). Per the publisher's model page
(<https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct>, read 17 Nov 2026): causal decoder transformer, 1.54B parameters,
28 layers, 32,768-token context. Run here as Ollama tag `qwen2.5:1.5b` (GGUF, Q4_K_M quantisation, as reported by
Ollama). Licence: not verified in this review (TBC before any use beyond local testing). Phase 1 option, **not used or evaluated**: Azure OpenAI gpt-4.1-mini (UK South).

## Intended use

- Answering factual questions about UK golf courses from the directory's checked records, always with links to the
  club's own site. Not for advice, bookings, or anything about people.
- Fact-check: helping one editor re-check fees. Every proposal is reviewed by a named person.

Out of scope: tee-time availability, prices not re-checked by a person, opening hours on a given day, anything the
records do not hold (the service answers "unknown").

## Evaluation data

| Set | Size | Built how | Used for |
|---|---|---|---|
| Golden set | 33 questions over 59 sample courses | `tools/eval/build_golden.py`, plain Python, independent of the C# code | Answer quality gates in CI |
| Fact-check ground truth | 167 courses / 168 fees, hand-checked on clubs' official sites 2-3 Nov 2026 | `tools/factcheck/build_ground_truth.py` from the directory's re-checked fees | Fact-check precision / recall |
| Official page snapshots | 163 of 167 pages (162 HTML, 1 PDF); 4 not fetched (1 timeout, 1 HTTP 404, 1 robots.txt disallow, 1 with no official URL) | `tools/factcheck/snapshot.py`, 16 Nov 2026, robots.txt respected, 3 s between requests | Repeatable offline fact-check eval (git-ignored) |

Fact-check dev/test split: course id parity (even = dev, 85 courses; odd = test, 82). Extractor rules were tuned on dev
only; test was run after tuning.

## Results

### Answers (golden set, 33 items)

LLM_GOLDEN_SECTION

### Answers under load (local k6, `qwen2.5:1.5b`, 6 llm asks/min for 180 s)

18 requests, 0 errors; p50 3.34 s, p95 12.85 s, max 16.58 s. 14 served as llm; **4 of 18 (22%) model answers
contained a £ figure not in the records** (£10, £30/£0, £18, £20) - all 4 were blocked by the guard and served as the
grounded answer; **0 invented fees served**. Tokens: 11,947 input, 1,674 output; cost £0 (local).

### Fact-check (official page snapshots vs 167 hand-checked fees)

FACTCHECK_SECTION

## Limitations and risks

- The 1.5B model often writes figures that are not in its context (22% of answers in the load test). It is usable
  here only because the guard removes them; without the guard it would not be safe to show.
- The fact-check extractor is wrong on about a third of the fees it proposes. It must not be used without review.
- Ground truth was built from the same directory's re-checks; it is one person's reading of each page and was not
  double-checked by a second person.
- Only English-language UK pages were tested. Fee pages that are images or behind JavaScript are not read.
- Latency numbers are from one CPU box with other workloads; they are not a capacity plan.

## Ethical considerations

No personal data is needed or used to answer. The main harm is a visitor relying on a wrong price; mitigations are the
re-checked-only fee rule, the guard, links to the club's own site and the check date. See `dpia.md` and
`atrs-record.md`.
