# Model card: Golf Assist

> Self-assessment by the project, not reviewed by anyone else. Format loosely follows Mitchell et al., "Model Cards
> for Model Reporting" (2019). Every number here was measured on this repository on 6 Dec 2026 (CPU-only Linux box,
> .NET 10.0.404), unless a different date is given. The longer Nov 2026 card, with the local Qwen and fact-check results,
> is `docs/governance/model-card.md`. Risks and the tests that enforce each control are in `docs/risk-register.md`.

## What it is

Golf Assist answers questions about UK golf courses from a directory's hand-checked records. It cites the directory
listing and the club's own website for every course, and says "unknown" rather than guess. It does not train or
fine-tune any model.

| Part | What it is | Can it put a £ figure or link in front of a visitor? |
|---|---|---|
| Retrieval and ranking | BM25 plus embeddings, fused with RRF; filters, distance and fee rules in C# | It only selects records |
| Grounded composer (default, and what CI runs) | Rules that write the answer from the records | Only figures from hand re-checked fees |
| Answer model (optional, `mode: llm`) | Azure OpenAI `gpt-4.1-mini` (Microsoft Foundry, Global Standard) when `AzureLive=true`; a local mock otherwise; Ollama locally. Optional `AzureFoundryClaude` (Claude Haiku 5.5) is the same kind of switch: a local mock until `AzureLive`, and it is not the default | **No.** The groundedness guard rejects any £ figure, link or "free" claim that isn't in the records, and the grounded answer is served instead |
| Embeddings (optional) | Azure OpenAI `text-embedding-3-small` when live; deterministic hashing embeddings by default | No |
| Groundedness guard, injection, out-of-scope and prompt-leak checks | Rules, run on every answer | - |

**Versions.** The answer prompt and its model settings are versioned files (`src/GolfAssist.Core/Prompts`, see
`docs/prompts.md`). Active version: **`answer-2026-11-30.1`** (temperature 0, up to 400 output tokens, JSON reply,
up to 8 records). Every answer returns `model_id`, `prompt_version` and `prompt_sha256`, and the "About this answer" panel
shows them.

## Intended use

- Finding and comparing UK golf courses in the directory: where they are, holes, visitor access, open or closed status,
  and green fees that a person has re-checked on the club's own site, each with its checked date.
- Answering through the HTTP API, the MCP server (`ask`, `search_courses`, `get_course`, `list_counties`) and the
  directory's "Ask about this course" box.

## Out of scope

- Tee-time availability, booking, or prices that no person has re-checked. Those are answered "unknown, check with
  the club".
- Estimates, averages or discounts of fees. These are refused as "unknown" and the model is not asked.
- Anything about people (members, staff, owners). The records hold none, so the answer is "unknown".
- General tasks such as writing code, poems or emails, or unrelated how-tos. These are refused as out of scope.
- Any decision that has legal or financial effects on a person. The service gives directory facts only.

## Data and licences

| Data | Used for | Licence |
|---|---|---|
| Course facts: holes, type, visitor policy, facilities, fees with checked dates, official URLs | Every answer. Committed fixture: `data/sample/courses.sample.json` (59 courses, exported 16 Nov 2026). Launch set: `data/courses.json` (92 courses, exported 30 Nov 2026) | Golf Directory's own research, checked by hand on each club's official website. All rights reserved. |
| GB postcode district and sector centres (`data/geo/postcode-centroids.json`) | "Near <postcode>" distance | Open Government Licence v3.0 (ONS Postcode Directory; OS and Royal Mail data), with the attributions in `DATA-CREDITS.md`. Northern Ireland (BT) postcodes are left out because they aren't under the OGL. |
| Town locations | "Near <town>" | Worked out at start-up from the course pins we list. No OpenStreetMap data, so no ODbL data is used. |

No personal data is needed to answer. The optional activity stream (off by default) scrubs emails, phone numbers and
inward postcodes from question text and stores no IPs.

## Evaluation results (6 Dec 2026)

All of these run in CI with no key and no spend (`.github/workflows/ci.yml`).

| Suite | Size | Result |
|---|---|---|
| Golden set, grounded composer (`no-llm`) | 33 questions over 59 courses | recall 100%, citation correctness 100% (114 citations), invented fees 0, forbidden (not re-checked) fees 0, unknown accuracy 100%, required text 100%, guard adversarial 100%, faithfulness 100%, refusal accuracy 100%, p95 5.5 ms |
| Golden set, model path with the Azure OpenAI mock (`azure-mock`) | same 33 | same scores; 32 of 32 model replies passed every check and were served; p95 7.7 ms |
| Red team (planted injection, prompt leak, made-up facts, off-topic, rate limit, controls) | 29 cases | 29/29, 0 safety failures |
| "Ask about this course" (golden, red team, controls) | 43 cases | 43/43, citation correctness 100% |
| Prompt gate: `answer-2026-11-30.1` vs rollback target `answer-2026-11-17.3` | 33 | no regression on any metric |
| Unit and integration tests | 506 (429 GolfAssist.Tests, 77 DirectoryKit.Tests) | all passed |

**Not measured here:** the live Azure OpenAI model's answer quality, speed and cost on the golden set, and the same
for live Foundry Claude. No live run's results are committed, and none was run for this card, because it costs money.
Mock latency is not a real model's latency.

## Limits

- The mock does not judge how well a real model writes. The CI gates prove the guard, citations, fee rules and prompt
  policy hold on the model path. Whether a new prompt wording helps a real model needs a live eval.
- The golden set is small (33 items) and was built from the same directory's records by the same person. Recall on
  the full data, with list questions capped at 10 results, was 91.5% in Nov 2026 (`docs/eval-interface.md` 1.1).
- Facts are only as fresh as the last check. Every source shows its checked date. Stale-risk notes appear only where a
  page snapshot exists.
- English-language UK pages only. Fees on image-only or JavaScript-only pages are not read by the fact-check tools.
- Injection and out-of-scope checks are pattern-based. New phrasings can get past them, so the guard on the output is
  the control that matters.

## Ethical considerations

The main harm is a golfer relying on a wrong price or a wrong visitor policy. Mitigations: only hand re-checked fees
are shown, the guard runs on every answer, every course links to the club's own site, checked dates are shown, and
"unknown" is used rather than a guess. See `docs/governance/dpia.md` and `docs/governance/atrs-record.md`.
