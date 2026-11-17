# Algorithmic Transparency Recording Standard (ATRS) record: Golf Assist

> **Self-assessment - not reviewed or published by any government body.**
> Golf Assist is not a public-sector tool and nobody has asked for this record. It was written as practice, following
> the field structure of the GOV.UK **ATRS template v4.0** (`ATRS_V4.0__FINAL.xlsx`, from
> <https://www.gov.uk/government/publications/algorithmic-transparency-template>, page last updated 8 May 2025, downloaded
> 16 Nov 2026). Field numbers below match the template. Every figure here was measured on this repo (sources linked);
> where a fact is not known or not decided it says **TBC**.

| Field | Entry |
|---|---|
| Record version | 0.1 (draft), 17 Nov 2026, describes commit range `a243e2b`..HEAD on `main` |
| Completed by | TBC (owner / legal entity not decided) |

## Tier 1

### 0. Metadata

| # | Field | Entry |
|---|---|---|
| 0.1 | Title | Golf Assist: grounded question answering over a UK golf course directory |
| 0.2 | Organisation name | **TBC** (owner / legal entity not yet decided) |
| 0.3 | Phase | **Pre-deployment** (runs locally only; nothing is deployed, no Azure resources exist) |
| 0.4 | Region | UK (the data covers 1,641 courses in England, 431 in Scotland, 136 in Wales and 79 in Northern Ireland) |
| 0.5 | One sentence description | Answers visitors' questions about golf courses (location, holes, visitor policy, green fees) only from the directory's checked records, with citations, and says "unknown" rather than guess. |

### 1. Summary

| # | Field | Entry |
|---|---|---|
| 1.1 | Name | Golf Assist |
| 1.2 | Description | **What it is:** a .NET 10 service with an HTTP API and an MCP server that searches a golf directory's course records and writes a short answer with links to the directory listing and the club's official website. A rule-based composer writes the answer by default; a language model can optionally write the sentence instead, but a rule-based groundedness guard rejects any £ figure or URL that is not in the source records and falls back to the rule-based answer. A separate fact-check agent proposes fee corrections from clubs' official pages for a person to approve. **Why:** golf fee and visitor information is scattered and often wrong; the directory wants answers that are fast, cited and never invented. |
| 1.3 | Website URL | None public. The code repository is private. |
| 1.4 | Contact email | **TBC** |

## Tier 2

### 2.1 Owner and responsibility

| # | Field | Entry |
|---|---|---|
| 2.1.1 | Organisation or department | **TBC** |
| 2.1.2 | Team | **TBC** (currently one developer) |
| 2.1.3 | Senior responsible owner | **TBC** (role title not assigned) |
| 2.1.4 | Third party involvement | Yes, as suppliers of software and models only; no third party develops or operates the tool. |
| 2.1.4.1 | Third party | Microsoft (.NET, Microsoft.Extensions.AI, OpenTelemetry exporter for Azure Monitor - Azure itself is **not used** in Phase 0); Alibaba Cloud Qwen team (open-weight model `qwen2.5:1.5b`, run locally through Ollama); Ollama (local model runtime); Office for National Statistics (postcode centroids, OGL). Phase 1 plan, **not in use:** Microsoft Azure OpenAI (gpt-4.1-mini, UK South). |
| 2.1.4.2 | Companies House Number | **TBC** (not looked up; no contracts exist) |
| 2.1.4.3 | Third party role | Libraries and pre-trained model weights used as-is. No supplier receives data in Phase 0: the model runs on the local machine. |
| 2.1.4.4 | Procurement procedure type | Not applicable: open-source / free components, nothing procured. |
| 2.1.4.5 | Third party data access terms | No third party has access to any data in Phase 0. If Phase 1 (Azure OpenAI) goes ahead, prompts would be processed under Microsoft's Azure OpenAI terms in UK South; to be reviewed before any deployment. |

### 2.2 Description and rationale

| # | Field | Entry |
|---|---|---|
| 2.2.1 | Detailed description | **Users:** visitors to the golf directory website (via a future site widget, not yet built), MCP clients (e.g. desktop assistants), and the directory editor (fact-check review). **How it works:** (1) structured filters in plain C# (distance from a postcode or town, holes, maximum fee, visitor policy) - the model never filters, ranks, sums or computes distances; (2) hybrid retrieval (BM25 + deterministic hashing embeddings, reciprocal rank fusion); (3) an answer composed from the top records, by rules (default) or by an LLM; (4) a groundedness guard that fails any answer containing a £ figure or URL not present in the source records - a £ figure must also be a fee a person re-checked on the club's own site; failed answers fall back to the rule-based answer; (5) "unknown, check with the club" when the data has no answer (tee times, phone numbers, opening on a given day). **Fact-check agent:** reads only a club's official website (robots.txt respected), extracts candidate fees with rules, optionally lets the model choose among the extracted candidates (it cannot type a new figure), and puts each proposal - with exact quote, URL, fetch date and confidence - in a review queue. Nothing changes until the named reviewer approves; approved changes are exported to a file, never written to the website database. **Scope and limits:** course facts only; at most 10 courses per answer; only 168 fees (on 167 of 2,287 courses) are hand re-checked, so most fee questions return "fee unknown". |
| 2.2.2 | Benefits | Cited answers in milliseconds (grounded mode p95 3.19 ms at 200 req/s locally); no invented fees served in any measured run; editor time saved by pre-reading official pages (but see 2.4.2.7: only about 64% of the agent's fee proposals are right, so every proposal needs review). |
| 2.2.3 | Previous process | Visitors search the directory by filters and read listings; the editor re-checks fees by hand on each club's website (167 courses / 168 fees re-checked 2-3 Nov 2026). |
| 2.2.4 | Alternatives considered | (a) **Filters only, no assistant** - safest, but cannot handle free-text questions. (b) **LLM answers without a guard** - rejected: in a local load test `qwen2.5:1.5b` wrote a £ figure not in the records in 4 of 18 answers (all 4 blocked by the guard). (c) **Larger hosted model** (gpt-4.1-mini) - Phase 1 option, not yet evaluated; costs money and sends prompts to a supplier. (d) **Rule-based answers only** - this is the default mode and passes every evaluation gate; the LLM is optional polish. |

### 2.3 Deployment context

| # | Field | Entry |
|---|---|---|
| 2.3.1 | Integration into broader operational process | Informational only. The tool makes **no decisions about people**. Its answers help a golfer choose a course; the club's own website remains authoritative and every answer links to it. Fact-check proposals inform the editor's update of the directory. |
| 2.3.2 | Human review | Visitor answers: no per-answer human review; assurance comes from the automated guard on every answer, a 33-question golden-set evaluation in CI (gates: recall >= 0.95, citation correctness = 1.0, invented fees = 0), and alerting (an invented fee served is a sev1 alert). Fact-check: **every** proposal is reviewed by a named reviewer (allow-list, default "Damon"); approvals and rejections go to a hash-chained audit log that can be verified (`golf-factcheck audit verify`); abstentions cannot be approved. |
| 2.3.3 | Frequency and scale of usage | None yet (pre-deployment). Tested locally up to 200 requests/second for 160 s (13,974 requests, 0 failures). |
| 2.3.4 | Required training | Reviewer: the fact-check rules in `docs/factcheck/` and the directory's listing fact-check procedure (official sources only; aggregators are leads, never evidence). Operator: `docs/ops/runbook.md`. |
| 2.3.5 | Appeals and review | No decisions are made about individuals, so there is nothing to appeal. Clubs or visitors can report a wrong fact through the directory's existing "report a change" route, which goes to the same human review. Contact route: **TBC**. |

### 2.4 Tool specification

#### 2.4.1 Tool

| # | Field | Entry |
|---|---|---|
| 2.4.1.1 | System architecture | See the diagram in the repository README. ASP.NET Core API and MCP server (stdio and Streamable HTTP) over an in-memory course store; local hybrid retrieval; answer service with optional `IChatClient` (Ollama locally; Azure OpenAI config-only); groundedness guard; circuit breaker and timeout around the model; per-IP and global rate limits and a kill switch; message queue (`IMessageQueue`, in-memory) for re-index, report and fact-check flows; OpenTelemetry traces/metrics/logs (local OTLP to the Aspire dashboard, Azure Monitor by configuration only). |
| 2.4.1.2 | System-level input | A free-text question (max length capped) and an optional mode (`no-llm`, `grounded`, `llm`); or structured search parameters. Fact-check: a course id; the tool fetches that club's official page. |
| 2.4.1.3 | System-level output | JSON: answer text, citations (listing URL and official URL per course), mode, model id, guard verdict (`passed` / `fell_back` / `failed`), whether it abstained, latency and token usage. Fact-check: a proposal (confirm / change / new / abstain) with quote, URL, fetch date and confidence. |
| 2.4.1.4 | Maintenance | Course data re-exported from the directory when listings change (signed webhook triggers re-index of one course). No model training or fine-tuning. Evaluation runs on every CI build; the model choice is reviewed if the evaluation or the measured invented-figure rate changes. Review schedule: **TBC**. |
| 2.4.1.5 | Models | (1) Retrieval: BM25 + hashing embeddings (deterministic, no learned weights). (2) Groundedness guard (rules). (3) Answer composer (rules). (4) Optional answer writer: `qwen2.5:1.5b` via Ollama (local). (5) Fact-check fee extractor (rules) with optional candidate picker (same local model). Phase 1 option, not used: Azure OpenAI gpt-4.1-mini. |

#### 2.4.2 Model (the optional LLM; the other models are rules and are described in 2.4.1.5)

| # | Field | Entry |
|---|---|---|
| 2.4.2.1 | Model name | Qwen2.5 1.5B Instruct |
| 2.4.2.2 | Model version | Ollama tag `qwen2.5:1.5b` (pulled 16 Nov 2026) |
| 2.4.2.3 | Model task | Write one short answer sentence from the course records given in the prompt; in fact-check, pick one of the extracted fee candidates by index or none. |
| 2.4.2.4 | Model input | System instructions plus up to 10 course records as text, and the visitor's question. Measured: a single answer used 258 input tokens; an 18-request load test used 11,947 input tokens in total. |
| 2.4.2.5 | Model output | Plain text (answer) or a candidate index (fact-check). Output tokens are capped. Measured: 34 output tokens for a single answer; 1,674 for the 18-request load test. |
| 2.4.2.6 | Model architecture | Pre-trained causal decoder-only transformer (publisher: 1.54B parameters, 28 layers, 32,768-token context), used as-is with no fine-tuning, Q4_K_M quantised GGUF via Ollama, on CPU. |
| 2.4.2.7 | Model performance | See `docs/governance/model-card.md`. Headlines (all measured locally): golden set (33 questions) in rule-based and in `llm` mode: recall 100%, citation correctness 100%, 0 invented fees served; in `llm` mode 8 of 32 model answers fell back on the guard; local load test with the LLM: p50 3.34 s, p95 12.85 s, 4 of 18 model answers contained an invented £ figure, all 4 blocked by the guard, 0 served. Fact-check rules on held-out snapshots (82 courses): precision 64.6%, recall 51.2%, wrong-fee rate 35.4% of answered, abstention 20.7%; with the model as candidate picker precision fell to 36.8%, so the model is not used for fact-check by default. |
| 2.4.2.8 | Datasets and their purposes | No training. Evaluation: golden set (33 questions from 59 sample courses) and fact-check ground truth (167 courses / 168 hand-checked fees, split by course id parity into dev 85 / test 82). |

#### 2.4.3 Development data

| # | Field | Entry |
|---|---|---|
| 2.4.3.1 | Development data description | Course records exported read-only from the directory's test WordPress site; GB postcode centroids (ONS, OGL v3.0); saved text snapshots of clubs' official fee pages (for fact-check evaluation; not committed). Not publicly linked. |
| 2.4.3.2 | Data modality | Tabular / structured text (JSON), geospatial points, web page text. |
| 2.4.3.3 | Data quantities | 2,287 course records (22 fields each; 3.48 MB JSON); committed sample of 59 courses; 168 hand re-checked fee rows; 163 page snapshots (162 HTML, 1 PDF) of 167 targeted. |
| 2.4.3.4 | Sensitive attributes | None. Records describe golf courses (name, location, holes, fees, visitor policy, URLs); no personal names, phone numbers or emails are exported. |
| 2.4.3.5 | Data completeness and representativeness | Fees are the main gap: only 167 of 2,287 courses have a hand re-checked fee, so fee questions usually return "fee unknown". Coverage across nations follows the directory (see 0.4). |
| 2.4.3.6 | Data cleaning | Only hand re-checked fees are used for filtering or quoting; season-ended fees and temporarily closed courses never count; HTML converted to text lines for fact-check. |
| 2.4.3.7 | Data collection | Directory editors checked each fact on the club's own official website. Snapshots were fetched politely (robots.txt, identified user agent, 3 s between requests, same-host redirects only) on 16 Nov 2026. |
| 2.4.3.8 | Data access and storage | On the developer's machine and the private repository; the full export and the snapshots are git-ignored. Retention: **TBC**. |
| 2.4.3.9 | Data sharing agreements | None. |

#### 2.4.4 Operational data

| # | Field | Entry |
|---|---|---|
| 2.4.4.1 | Data sources | Visitor questions (API / MCP), course records, clubs' official pages (fact-check). |
| 2.4.4.2 | Sensitive attributes | Visitors could type personal data into a question. Report-a-change notes are free text and could contain personal data. |
| 2.4.4.3 | Data processing methods | Question length capped. Question text is **not** logged or added to traces (trace attributes are mode, model id, guard verdict, citation count, token counts). The optional activity stream (off by default, demos only) truncates question text and removes emails, phone numbers and inward postcodes, and stores no IPs. |
| 2.4.4.4 | Data access and storage | Phase 0: in memory; rate-limit counters keyed by IP are held in memory for the day window and not persisted; local telemetry goes to a local dashboard container. Phase 1 plan: Application Insights with a daily cap; retention **TBC**. |
| 2.4.4.5 | Data sharing agreements | None in Phase 0. Phase 1 would send prompts (course records + question) to Azure OpenAI in UK South: **to be decided before deployment**. |

### 2.5 Risks, mitigations and impact assessments

| # | Field | Entry |
|---|---|---|
| 2.5.1 | Impact assessments | `docs/governance/dpia.md` (self-assessment DPIA draft, 17 Nov 2026, not reviewed by a DPO or the ICO). No equality impact assessment done (TBC). **Accessibility: WCAG 2.2 AA conformance has not been assessed - no audit, no manual testing, no assistive-technology testing.** There is no public visitor interface yet (the site widget is not built). The only pages are two internal dashboards; an automated axe-core 4.14.1 scan (rules tagged WCAG 2.0/2.1/2.2 A and AA) on 17 Nov 2026 reported 0 violations on `/ops/dashboard` (16 rules passed) and on the activity dashboard page without data (6 passed) - `docs/governance/axe-scan-2026-11-17.json`. Automated scans find only some issues, so this is **not** a conformance claim. |
| 2.5.2 | Risks and mitigations | (1) **Wrong or invented fee shown to a visitor** - only hand re-checked fees are used; the guard blocks any £ figure not in the records; sev1 alert if one is served; measured 0 served. (2) **Out-of-date fact** - every answer links the club's site and states the check date; report-a-change route. (3) **Wrong fee accepted from the fact-check agent** - measured wrong-fee rate ~35% of answered proposals, so every proposal needs a human approval with the quote shown; audit log. (4) **Prompt injection** in questions or fetched pages - golden-set adversarial items; the model cannot add URLs or figures past the guard; fact-check model can only pick an index. (5) **Model outage / slowness** - timeout, circuit breaker, fallback to rule-based answers, flag to switch the LLM off without restart, exercised in drills (`docs/ops/incident-reviews/`). (6) **Cost** - Phase 0 £0; Phase 1 budget alerts and auto-stop (Terraform, not applied). (7) **Privacy** - see DPIA. (8) **Accessibility** - not assessed against WCAG 2.2 AA; the future visitor widget must be audited before launch (see 2.5.1). |
