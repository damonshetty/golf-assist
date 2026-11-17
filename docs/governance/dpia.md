# Data Protection Impact Assessment (draft): Golf Assist

> **Self-assessment - not reviewed or published by any government body.** Not reviewed by a Data Protection Officer,
> a lawyer or the ICO. It follows the structure of the ICO's DPIA guidance (describe the processing, consult, assess
> necessity and proportionality, identify and assess risks, mitigate, sign off). Legal and controller details are
> **TBC** and must be completed by the owner before any deployment.

| | |
|---|---|
| Version | 0.1 draft, 17 Nov 2026 |
| Controller | **TBC** (owner / legal entity not decided) |
| ICO registration | **TBC** |
| DPO / privacy contact | **TBC** |
| Phase | Pre-deployment (local only; no live users, no Azure resources) |
| Sign-off | **Not signed off** |

## 1. Is a DPIA needed?

Probably not mandatory: the tool's purpose is course information, not processing personal data, and it makes no
decisions about people. It is done anyway because (a) visitors type free text that can contain personal data,
(b) the Phase 1 design sends that text to a cloud AI supplier, and (c) it uses AI, which the ICO lists as a reason to
consider a DPIA.

## 2. The processing

| Data | Personal? | Where it comes from | Where it goes (Phase 0, measured config) | Phase 1 plan (not deployed) |
|---|---|---|---|---|
| Course records (name, location, holes, fees, visitor policy, URLs) | No - business data. The export contains no personal names, phone numbers or emails. | Directory database, read-only export | In memory | Same |
| Visitor question text (max 300 characters) | **Possibly** - a visitor may type their name, email, phone or postcode | Visitor | In memory for the request. Sent to the model only in `llm` mode, and the model runs **on the same machine** (Ollama). Not logged; not added to traces. | Sent to Azure OpenAI (UK South) in `llm` mode |
| Client IP address | **Yes** | HTTP connection | In-memory rate-limit counters for the day window; not persisted; not in activity events | Same, plus whatever the hosting platform logs (TBC) |
| Telemetry (traces, metrics, logs) | Low - no question text, no IPs added by our code | Service | Local Aspire dashboard container (in memory) | Application Insights (daily cap, sampling 50%); retention **TBC** |
| Activity stream (off by default, demos only) | Low - question truncated, emails / phone numbers / inward postcodes removed, no IPs | Service | Local in-memory / file sink | Event Hubs (optional) |
| Report-a-change note (free text) | **Possibly** - written by a site user or editor | Directory admin queue | Local suggestion store | Service Bus |
| Fact-check page snapshots | No - clubs' public pages (a page could name club staff) | Club official websites | Local, git-ignored | TBC |
| Review audit log (reviewer name, decision, time) | **Yes** - the reviewer's name | Reviewer | Local file `data/state/factcheck/audit.jsonl` | TBC (Phase 1 plan: Entra identity) |

**Lawful basis:** **TBC** (likely legitimate interests for rate limiting and service security; to be confirmed by the
owner). **Retention:** **TBC**. **Data subjects:** website visitors, reviewers. **Children:** the service is not aimed
at children; no age checks. **Special category data:** not sought; could only arrive if a visitor typed it.

## 3. Necessity and proportionality

- Rule-based (`no-llm`) mode is the default and sends nothing to any model, so the minimum processing is the default.
- Question text is needed to answer; it is capped at 300 characters and not stored by our code.
- IPs are needed only for abuse and cost control (per-IP daily limit) and are held in memory only.
- No profiling, no accounts, no cookies set by the API.

## 4. Risks

| # | Risk to individuals | Likelihood | Severity | Mitigation in place (verified in code / tests) | Residual |
|---|---|---|---|---|---|
| R1 | Visitor types personal data, which is sent to a cloud model supplier (Phase 1) | Possible | Minimal-significant | Phase 0: model is local. Default mode sends nothing to a model. Phase 1 decision needed: scrub before sending, or keep `llm` mode off. | **Open - owner decision before Phase 1** |
| R2 | Personal data in questions ends up in logs or traces | Possible | Significant | Our code logs no question text and sets no question attribute on spans (see `AnswerService.cs` tags). Framework request logging is at Warning level. **Checked 17 Nov 2026** with the console exporter: one ask containing an email address produced traces, metrics and logs with no question text, no email and no client address (only `server.address`). Not checked: what Application Insights adds at ingestion (Phase 1). | Low - re-check in a Phase 1 test subscription |
| R3 | IP addresses retained longer than needed | Unlikely | Minimal | In-memory only, reset on restart and by window | Low |
| R4 | Free-text change reports contain personal data | Possible | Minimal | Reviewed by a person; not published; retention TBC | Medium until retention is set |
| R5 | Wrong fee information leads a visitor to pay more than expected | Possible | Minimal | Not personal data, but a harm: only hand re-checked fees; guard; link to club site | Low |
| R6 | Security breach of stored data | Unlikely | Minimal | Little is stored; secrets via user-secrets / env / Key Vault; gitleaks in CI and before each push; repo private | Low |

## 5. Actions before any deployment

1. Owner fills in controller, ICO registration, lawful basis and retention (**TBC**).
2. Decide R1: scrub questions before any cloud model, or ship with `llm` mode off.
3. Re-check R2 against Application Insights data in a test subscription (needs Azure; not done). The local exporter check passed.
4. Publish a privacy notice on the website covering the assistant (not written).
5. Re-run this DPIA when Phase 1 design is final.
