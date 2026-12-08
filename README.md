# Golf Assist

An accuracy-first assistant and MCP server over a UK golf directory's hand-checked course data, built in C#/.NET 10.
It answers questions like *"9-hole courses near Wigan under £20"* with citations to our listing page and the club's
official website, and says **"unknown"** rather than guess.

> **Local default (this repo today):** runs on a laptop with no model and no spend. A Microsoft Foundry account now
> exists (Global Standard `gpt-4.1-mini` and `text-embedding-3-small`). Golf Assist only calls it when `AzureLive` is
> on, with the key in the environment or `.env.local` — never in git. See `docs/azure-openai.md`. Terraform is
> validated only; do not plan or apply until existing resources are imported (`infra/IMPORT.md`) and Damon says yes.

## What it does

- **MCP server** on the official [ModelContextProtocol C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) 2.4.0, over **stdio** and **Streamable HTTP**, with three read-only tools: `search_courses`, `get_course`, `list_counties`.
- **HTTP API** with the same search, a per-IP daily rate limit, a global daily cap and a live **kill switch**.
- **RAG layer** behind interfaces (`IChatClient` / `IEmbeddingGenerator` from Microsoft.Extensions.AI, plus our `IVectorStore`). Local by default: BM25 + deterministic hashing embeddings + an in-memory vector store, fused with reciprocal rank fusion. A **no-LLM grounded mode** composes the answer from the records (CI default). Ollama (`qwen2.5:3b`, `nomic-embed-text`) can be switched on locally. **Azure OpenAI** (chat + embeddings) is behind the same config: a local mock until Damon turns `AzureLive` on (`docs/azure-openai.md`). **Foundry Claude** is an optional chat provider (`AzureFoundryClaude`, also mocked until `AzureLive`; `docs/azure-foundry-claude.md`). The default chat model stays `gpt-4.1-mini`. No key and no spend until then. Hybrid retrieval uses the mock vectors (same 1,536-wide shape as text-embedding-3-small) or the real deployment once it is live.
- **Groundedness guard** on every answer: any URL or £ figure that is not in the source records (and, for £, not a hand re-checked fee) fails the check and the answer becomes *"Unknown: I couldn't confirm that…"*.
- **Messaging** (`IMessageQueue`, in-memory locally, Azure Service Bus config-only) with three flows:
  1. **Re-index:** WordPress posts a signed webhook when a course is saved; a worker fetches the latest checked fields and re-embeds it.
  2. **Report a change:** a report from the WordPress admin queue goes to a worker that fetches **only the club's official site URL** (robots.txt respected, identified user agent, once), extracts candidate facts with the quote and evidence URL, and stores a suggestion **pending Damon's approval**. It never applies anything and never emails anyone.
  3. **Retries:** exponential backoff, a max delivery count, a dead-letter queue, and admin endpoints to list and replay dead letters.
- **Optional activity stream** (`IEventStream`, off by default, demos only): anonymised question text (truncated, emails/phone numbers/inward postcodes removed, no IPs), latency, result count and thumbs up/down, with a small dashboard (questions per hour, p50/p95 latency, helpful ratio, current model and per-model counts). Local in-memory/file sink; Azure Event Hubs config-only.
- **Evaluation:** a 33-question golden set built from real records, run in CI, checking recall, citation correctness, no invented fees, "unknown" when the data has no answer, prompt-injection resistance and that the guard catches an invented fee and URL.

## Architecture

```mermaid
flowchart LR
  subgraph WP["WordPress golf directory (test site)"]
    EXP["tools/exporter<br/>(read-only WP-CLI)"]
    HOOK["save_post / report queue<br/>(HMAC-signed webhooks)"]
  end
  EXP -->|courses.json| STORE[(CourseStore<br/>checked facts only)]
  subgraph SVC["GolfAssist (.NET 10)"]
    STORE --> SEARCH["CourseSearchService<br/>deterministic filters, distance,<br/>hand re-checked fees only"]
    GEO["LocalGeocoder<br/>ONS postcodes (OGL) + our towns"] --> SEARCH
    STORE --> INDEX["CourseIndex<br/>BM25 + vectors (RRF)"]
    SEARCH --> ANS["AnswerService<br/>no-LLM or IChatClient"]
    INDEX --> ANS
    ANS --> GUARD{"Groundedness guard<br/>URLs and £ in sources?"}
    MCP["MCP tools<br/>search_courses / get_course / list_counties"] --> SEARCH
    API["HTTP API<br/>rate limit + kill switch"] --> ANS
    API --> SEARCH
    Q[["IMessageQueue<br/>retries, DLQ"]] --> W1["Re-index worker"] --> INDEX
    Q --> W2["Report worker<br/>official site only, robots.txt"] --> SUG[(Suggestions<br/>pending approval)]
    API -.optional.-> EV[["IEventStream<br/>anonymised"]] -.-> DASH["/dashboard"]
  end
  HOOK -->|/hooks/*| API
  HOOK -.-> Q
  CLIENTS["MCP clients<br/>(Claude, VS Code, Cursor)"] -->|stdio or /mcp| MCP
  VISITOR["Site widget"] -->|/api/ask| API
  subgraph AZ["Phase 1 on Azure (Terraform, not applied)"]
    AOAI["Azure OpenAI<br/>gpt-4.1-mini UK South"]
    AIS["AI Search Free"]
    SB["Service Bus Basic<br/>queues + DLQ"]
    EH["Event Hubs<br/>(optional, demos)"]
    ACA["Container Apps<br/>scale to zero"]
  end
  ANS -.config only.-> AOAI
  INDEX -.config only.-> AIS
  Q -.config only.-> SB
  EV -.config only.-> EH
```

| Project | Purpose |
|---|---|
| `src/GolfAssist.Core` | Data model, geocoder, search and fee rules, RAG (BM25, hashing embeddings, vector store, guard, answers), messaging, report worker, activity events |
| `src/GolfAssist.Mcp` | MCP tool definitions (shared by both hosts) |
| `src/GolfAssist.McpServer` | MCP server over stdio |
| `src/GolfAssist.Api` | HTTP API, MCP over HTTP (`/mcp`), webhooks, admin, workers, dashboard |
| `src/GolfAssist.Providers` | Provider wiring by configuration: Ollama, and config-only Azure OpenAI, AI Search, Service Bus and Event Hubs |
| `src/GolfAssist.FactCheck` | `golf-factcheck` CLI: fact-check agent, review queue, audit log, evaluation |
| `tests/GolfAssist.Tests` | xUnit unit and integration tests (473) |
| `eval/GolfAssist.Eval` | Answer-quality evaluation and CI gate |
| `tools/exporter` | Read-only WP-CLI exporter from the directory database |
| `infra/` | Terraform skeleton incl. alerts and workbook as code (validated only) |
| `ops/`, `tools/ops/` | k6 load tests, failure drills and their raw results, release / rollback scripts, chaos proxy |
| `docs/` | Eval interface, ops pack (SLOs, runbook, incident reviews, rollback, observability), governance, fact-check |

## Run it

Needs the .NET 10 SDK. Everything below runs offline on the committed ~60-course sample unless you export the full data.

```bash
dotnet test                                   # 550 tests (473 GolfAssist + 77 DirectoryKit)
dotnet run --project eval/GolfAssist.Eval     # golden-set evaluation (exit code 1 below threshold)

dotnet run --project src/GolfAssist.Api --urls http://localhost:5177
curl "http://localhost:5177/api/search?location=Wigan&holes=9&max_fee=20"
curl -X POST http://localhost:5177/api/ask -H "content-type: application/json" \
     -d '{"question":"9-hole courses near Wigan under £20"}'
```

The golden set (`eval/GolfAssist.Eval/golden.json`) is generated by `tools/eval/build_golden.py` from the committed sample with plain Python (independent of the C# code), so CI needs no database and no model. Results on 16 Nov 2026: no-LLM mode 100% recall, 100% citation correctness (114 citations), 0 invented fees, 100% "unknown" accuracy; local Ollama `qwen2.5:3b` mode passes the same gates (p95 ≈ 8 s on a CPU box). Against the full 2,287-course export recall is 91.5%, because answers list at most 10 courses and some sample-based expectations fall outside the top 10; the safety metrics stay at 100% / 0.

**Full data** (from the directory's test site, read-only):

```bash
wp eval-file tools/exporter/export-courses.php "$PWD/data"   # writes data/courses.json (git-ignored) + sample + geo
```

**Local model (optional):** install [Ollama](https://ollama.com), `ollama pull qwen2.5:3b` and `ollama pull nomic-embed-text`, then run the API with
`ASPNETCORE_ENVIRONMENT=Ollama` (loads `appsettings.Ollama.json`) and ask with `{"question": "...", "mode": "llm"}`.
The guard still checks every model answer; anything it rejects falls back to the grounded answer.
`dotnet run --project eval/GolfAssist.Eval -- --mode llm` runs the golden set through the model.

**Activity dashboard (demos only):** `ASPNETCORE_ENVIRONMENT=Demo` (loads `appsettings.Demo.json`), then open `http://localhost:5177/dashboard`.

**Webhooks and admin** are off until secrets are set (never in files):

```bash
cd src/GolfAssist.Api
dotnet user-secrets set "GolfAssist:Hooks:Secret" "<random>"
dotnet user-secrets set "GolfAssist:Admin:Token" "<random>"
# GET  /admin/queues, /admin/dead-letters?queue=course-reindex, /admin/suggestions   (header X-Admin-Token)
# POST /admin/dead-letters/replay?queue=report-change[&id=...]
```

### MCP client configuration

stdio (Claude Desktop `claude_desktop_config.json`, Cursor `.cursor/mcp.json`, VS Code `.vscode/mcp.json` use the same shape):

```json
{
  "mcpServers": {
    "golf-assist": {
      "command": "dotnet",
      "args": ["run", "--project", "/path/to/golf-assist/src/GolfAssist.McpServer", "--no-launch-profile"],
      "env": { "GolfAssist__DataPath": "/path/to/golf-assist/data/sample/courses.sample.json" }
    }
  }
}
```

HTTP: run the API and point the client at `http://localhost:5177/mcp` (Streamable HTTP, stateless). The same per-IP limit and kill switch apply.

## Interview demo (about 10 minutes, all local)

```bash
export PATH=$HOME/.dotnet:$PATH
dotnet test                                            # 550 tests
dotnet run --project eval/GolfAssist.Eval -- --out eval/results/ci.json
python3 tools/eval/compare_baseline.py eval/results/ci.json   # the CI quality gate
```

1. **Grounded answers, never invented** - `tools/ops/run-local.sh` (needs `data/courses.json`; falls back to the sample),
   then `curl -s -XPOST localhost:5177/api/ask -H 'content-type: application/json' -d '{"question":"How much is Launceston Golf Club?"}'`.
   Point at `guard_verdict`, `citations`, `trace_id`, `usage`. Ask for a phone number: it abstains.
2. **The model is optional and fenced** - same question with `"mode":"llm"`; show a `fell_back` answer and the
   load-test finding (4 of 18 model answers invented a fee, 0 served): `docs/ops/slo.md`.
3. **Production ownership** - `/ops/dashboard` (SLOs, error budget, alerts), Aspire traces at `http://127.0.0.1:18888`,
   `infra/monitoring.tf`, then walk one drill: `docs/ops/incident-reviews/` (a real miss in drill 2, the fix, and the
   re-run). Show the kill switch / model flag in `ops-flags.json` taking effect with no restart, and
   `tools/ops/rollback.sh v0.1.0` (`docs/ops/rollback.md`).
4. **Fact-check agent with sign-off** - `dotnet run --project src/GolfAssist.FactCheck -- check --course <id>`, then
   `review list`, `review approve <id> --reviewer Damon`, `export --out <file> --actor Damon`, `audit verify`. Honest numbers:
   `docs/factcheck/eval-results.md`.
5. **Governance** - `docs/governance/` (ATRS record, model card, DPIA; self-assessments, owner TBC).
6. **Evaluable by others** - `docs/eval-interface.md` (v1, revision 1.5): per-amount evidence with the exact page
   quote, `retrieved_ids`, `X-Eval-Run` with its own budget (needs `X-Eval-Token` since 1.4), `guard.checks`. An outside suite (Carp Directory) evaluated
   1.1, found four bugs, and 1.2 fixes them with regression tests (section 8 of the doc has before/after numbers;
   `python3 tools/eval/fee_evidence_check.py` repeats the 167-fee and injection check against the running service). Try it:
   `curl -s -XPOST localhost:5177/api/ask -H 'content-type: application/json' -d '{"question":"How much is Launceston Golf Club?"}' | jq .evidence`.
7. **Red-team harness** - `docs/red-team.md` and the plain-English notes in `docs/RED-TEAM-WALKTHROUGH.md`. CI runs `dotnet run --project eval/GolfAssist.Eval -- --redteam` (mock, no Azure key) and fails on any safety miss or a drop of more than 2 points. The older harness is a separate local instance on 127.0.0.1:5178 with 10 synthetic poisoned
   fixtures (ids 990001-990010) for indirect prompt injection, prompt-leak, no-citation-no-fee, jailbreak and rate-limit
   tests (`tools/redteam/redteam.sh start|reset|stop|kill-switch`). First run and the 1.4 fixes: section 7 (71/73 after, from 39/73).

## Prompt versions and rollback

The answer model's system prompt and its settings (temperature, max output tokens, reply format, records sent) are
versioned files in `src/GolfAssist.Core/Prompts/`, locked by hash once released. Every answer returns and logs
`prompt_version`, `prompt_sha256` and `model_id`. A CI prompt gate compares the candidate version with the current one on
the golden set, using the Azure OpenAI mock (no key, no spend), and fails on any regression.

**Rollback is one line.** In `src/GolfAssist.Api/appsettings.json`, set

```json
"PromptVersion": "answer-2026-11-17.3",
```

or, on a running service, set the env var `GolfAssist__Ai__PromptVersion=answer-2026-11-17.3` and restart. An unknown
version stops start-up. Full rules and the gate exercise are in `docs/prompts.md`.

## Model card, risk register and "About this answer"

- `MODEL_CARD.md`: intended use, out-of-scope use, data and licences, eval results and limits.
- `docs/risk-register.md`: each risk with its control and the tests that enforce it. A test fails the build if a named
  test stops existing.
- Every `/api/ask` answer has an `about` object: how it was made (rules or AI model), model, prompt version and hash,
  model settings, sources with their checked dates, and the guard result. `GET /ask` is a small demo page that shows it as
  an "About this answer" panel. It's off unless `GolfAssist__Ui__AskPage=true`:
  ```bash
  GolfAssist__Ui__AskPage=true dotnet run --project src/GolfAssist.Api --urls http://127.0.0.1:5177   # then open /ask
  ```

## Design decisions

- **Accuracy first.** The model never ranks, filters, sums or invents. Distance, "under £20", "cheapest" and hole counts are plain C# over structured fields. The model (when on) only writes the sentence from records it was given, and the guard rejects any URL or £ figure that is not in them. Questions the data cannot answer ("open on Christmas Day?", phone numbers, tee times) get "unknown, check with the club".
- **Hand re-checked fees only.** A fee is filtered, ranked or quoted only if a person re-checked it on the club's own site and recorded the date (`is_hand_rechecked`). Everything else is "fee unknown" and listed separately, never dropped and never guessed. A 30% error rate on auto-read winter fees (directory spot-check, 2 Nov 2026) is why. Season-ended fees and temporarily closed courses never count; a closed course shows its stated re-open date.
- **Every result carries two links:** our listing page and the club's official website.
- **Open data with credit:** GB postcode centroids under the OGL; town locations are computed from our own listings and labelled approximate. No outside geocoding service is called.
- **Cost caps.** Phase 1 targets about £2–3/month at portfolio traffic. £10/month is a **starting budget with alerts, not a hard ceiling**; an automatic switch-off stops the container app at a configurable share of the budget (Terraform `auto_stop_threshold_percent`, default 100%). In the app: per-IP daily limit, global daily cap, kill switch, capped question length and output tokens. Event Hubs is optional and meant to run only during demos.
- **Swappable providers.** Microsoft.Extensions.AI abstractions mean the model is a config change: none → Ollama → Azure OpenAI (local mock, then the live UK South deployment after the switch in `docs/azure-openai.md`). Service Bus, AI Search and Event Hubs still refuse to start unless `GolfAssist:AllowAzure=true`. Live Azure OpenAI also needs that flag, plus `AzureLive`.
- **Polite, human-in-the-loop corrections.** The report worker reads one page on the club's own domain, respects robots.txt, never follows off-site redirects, and only *suggests* changes with a quote and evidence URL for approval.
- **Privacy.** No personal names, phone numbers or emails in the data; activity events carry no IPs and scrub the question text.
- **No secrets in the repo.** Secrets come from user-secrets, environment variables or Key Vault; gitleaks runs in CI.

## Infrastructure (Terraform, validate only)

`infra/` defines Container Apps (Consumption, 0–2 replicas, with an optional `daytime_warm` cron rule that defaults off; see [docs/azure-keep-warm.md](docs/azure-keep-warm.md)), AI Search Free, the existing Foundry account (Global Standard gpt-4.1-mini + text-embedding-3-small), Service Bus Basic with `course-reindex` and `report-change` queues (max delivery 5, dead-lettering on expiry), optional Event Hubs (`enable_event_hubs`, default off), App Insights + Log Analytics (daily cap), Key Vault (RBAC), a user-assigned managed identity with least-privilege roles, and the budget with alerts and the configurable switch-off. CI runs `terraform fmt -check`, `terraform validate`, and `terraform test` (a mock plan); nothing is applied.

## Data credit

Course facts are the Golf Directory's own research, checked on each club's official website. Postcode centres: contains OS data © Crown copyright and database right; contains Royal Mail data © Royal Mail copyright and database right; contains National Statistics data © Crown copyright and database right (Open Government Licence v3.0). See [DATA-CREDITS.md](DATA-CREDITS.md).

## Licence

Copyright © 2026 Damon Shetty. All rights reserved. See [LICENSE](LICENSE).
