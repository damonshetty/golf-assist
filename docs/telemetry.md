# AI telemetry

Added 14 December 2026. Golf Assist already emitted OpenTelemetry traces and metrics from one `ActivitySource` and one
`Meter`, both named `GolfAssist` (see [ops/observability.md](ops/observability.md)). This adds the AI-specific signals for
the RAG pipeline, a zero-cost local file sink, and a small summary page. Nothing here calls Azure unless the existing
`azuremonitor` exporter is configured, and nothing records question or answer text.

## What is measured

| Signal | Where | Notes |
|---|---|---|
| Retrieval latency | `golfassist.retrieval.duration` (existing), `golfassist.retrieval.duration.by_strategy` | Strategy: `named_course`, `structured`, `hybrid`, `none` (greeting, out of scope, unresolved location). Also on the `answer.retrieve` span. |
| BM25 hit count | `golfassist.retrieval.bm25_hits` | Keyword candidates per hybrid (free-text) query, before fusion. 0 means no keyword hit, so the question is refused. |
| Vector hit count | `golfassist.retrieval.vector_hits` | Vector candidates per hybrid query, before fusion. |
| Evidence guard pass/fail with reason | `golfassist.guard.results` (tags `result`, `reason`, `mode`) | `result`: `passed`, `fell_back`, `failed`. `reason`: `model_answer_grounded`, `grounded_answer_checked`, `refused_before_model`, `unsupported_fee`, `unsupported_url`, `citation_not_retrieved`, `prompt_leak`, `unverified_amount`, `unsupported_claim`, `model_unavailable`, `other_violation`. Also `golfassist.guard.reason` on `answer.ask`. |
| Model call latency | `golfassist.model.duration` (existing, tag `outcome`), `model.chat` span | |
| Token counts | `golfassist.model.tokens.input` / `.output` (existing), `gen_ai.usage.*` span attributes | |
| Estimated cost per answer | `golfassist.answer.cost` (existing), `golfassist.answer.cost.by_provider` (tags `provider`, `model`, `prompt_version`) | Price table below. |
| Active prompt version | `golfassist.answers.by_version` (tags `prompt_version`, `provider`, `mode`), `golfassist.prompt_version` on `answer.ask` | Lets a prompt change be compared before and after. |
| Provider | `provider` tag | From the chat client metadata, e.g. `azure-openai-mock`, `ollama`; `none` when no model wrote the text. On main the providers are None, Ollama and Azure OpenAI (mock unless `AzureLive=true`). |
| Refusal rate | `golfassist.answers.refused` (tag `reason`: `prompt_injection`, `system_prompt_leak`, `out_of_scope`) | Refusals divided by all answers in `/ops/metrics`. |
| Fallback rate | `golfassist.answers.fallback` (tag `reason`: `guard`, `model_unavailable`) | Divided by LLM asks. |

## Price table

Estimated cost = (input tokens x input price + output tokens x output price) / 1,000,000, in GBP.

```json
"GolfAssist": {
  "Ai": {
    "PriceTable": {
      "gpt-4.1-mini": { "InputPer1M": 0.3007, "OutputPer1M": 1.2030 }
    }
  }
}
```

The key is the chat model: `AzureChatDeployment` for Azure OpenAI, `OllamaChatModel` for Ollama. The existing single
`PriceGbpPer1MInput` / `PriceGbpPer1MOutput` settings still win when set. With neither set, live Azure OpenAI uses the
gpt-4.1-mini Global Standard GBP rates checked on 26 Nov 2026, and local or mock models cost 0 unless priced in the table.
Estimates only: the Azure bill is the source of truth. Prices are not secrets, so they can live in config.

## Where it goes

| `GolfAssist:Telemetry:Exporter` | Sink | Cost |
|---|---|---|
| `none` (default) | nowhere; `/ops/metrics` still works | none |
| `file` (new) | JSON Lines file `GolfAssist:Telemetry:FilePath` (default `telemetry/golf-assist-otel.jsonl`, git-ignored): one line per GolfAssist span and per metric export | none, offline |
| `console` | stdout | none |
| `otlp` | local collector, Aspire dashboard or Jaeger | none |
| `azuremonitor` | Application Insights. Off unless configured: needs `GolfAssist:AllowAzure=true` and `APPLICATIONINSIGHTS_CONNECTION_STRING` from the environment (Key Vault in Azure). Not enabled by this change. | Azure ingestion |

### Offline demo (mock mode, file sink)

```bash
dotnet build -c Release
cd src/GolfAssist.Api
GolfAssist__Ai__ChatProvider=AzureOpenAI GolfAssist__Ai__AzureLive=false \
GolfAssist__Telemetry__Exporter=file GolfAssist__Ops__RequireLogin=false \
dotnet bin/Release/net10.0/GolfAssist.Api.dll --urls http://127.0.0.1:5199 \
  --GolfAssist:Ai:PriceTable:gpt-4.1-mini:InputPer1M=0.3007 \
  --GolfAssist:Ai:PriceTable:gpt-4.1-mini:OutputPer1M=1.2030
# ask a few questions, then:
curl -s localhost:5199/ops/metrics
open http://localhost:5199/ops/metrics/view
tail -f telemetry/golf-assist-otel.jsonl
```

Run from `src/GolfAssist.Api` (or publish) so the page file is found, as for `/ops/dashboard`.

Optional Jaeger with Docker: `docker compose -f ops/telemetry/docker-compose.yml up -d`, then run with
`GolfAssist__Telemetry__Exporter=otlp`. The Aspire dashboard command is in [ops/observability.md](ops/observability.md).

## Summary page

- `GET /ops/metrics`: JSON summary over the last 5,000 answers in memory: answer, retrieval and model latency p50/p95,
  average BM25 and vector hits, guard pass rate and breakdown by reason, tokens, estimated cost, refusal and fallback
  rates by reason, and breakdowns by provider and prompt version.
- `GET /ops/metrics/view`: the same as a page, refreshed every 10 s.
- Both sit behind the `/ops` admin login and are **not** added to the public read-only list. Aggregates only.

![AI telemetry summary page, local run with the Azure OpenAI mock](img/ai-metrics.png)

![Local file sink rendered as tables: answer.ask spans and the latest metric export](img/ai-telemetry-file-sink.png)

Both screenshots are from a local run on 14 Dec 2026 with the Azure OpenAI mock (`AzureLive=false`), 70 asks, no Azure.

## CI

The PR eval gate now writes `eval/results/telemetry-summary.md` and `.json` (latency p95 and grounding figures from the
answer-quality, prompt-gate and red-team runs) and adds the table to the job summary. It is uploaded with the existing
`test-and-eval-results` artifact and never fails the build itself.

## SLO ideas

These extend [ops/slo.md](ops/slo.md). They are proposals to measure first, not agreed targets.

| SLI | Proposed target | Why |
|---|---|---|
| Retrieval latency p95 (hybrid) | <= 100 ms | Retrieval should stay a small part of an LLM answer. |
| Model call latency p95 | <= 4 s (Phase 1 target in ops/slo.md) | Dominates LLM answer time. |
| Evidence guard: served answers that failed the guard | 0 | The guard must never let a failed answer through. |
| Guard fallback rate (`reason=guard`) | <= 10% of LLM asks over 60 min | A jump means the prompt, model or data changed. |
| Model unavailable fallback rate | <= 5% of LLM asks over 15 min | Provider health. |
| Estimated cost per answer | budget line, e.g. <= £0.001 per LLM answer | Catches prompt growth or a wrong model. |
| No-keyword-hit rate on hybrid queries | watch only | A sudden rise suggests data or vocabulary drift. |

## Alert rules (KQL for Application Insights, examples only)

The OpenTelemetry exporter writes metrics to `customMetrics` and spans to `dependencies`. These are not deployed.

Guard fallback spike:

```kusto
customMetrics
| where timestamp > ago(60m)
| where name == "golfassist.answers.fallback" and tostring(customDimensions.reason) == "guard"
| summarize fallbacks = sum(value)
```

Model p95 latency:

```kusto
dependencies
| where timestamp > ago(15m)
| where name == "model.chat"
| summarize p95_ms = percentile(duration, 95), calls = count()
| where calls >= 5 and p95_ms > 4000
```

Estimated cost per hour by provider and prompt version:

```kusto
customMetrics
| where timestamp > ago(24h)
| where name == "golfassist.answer.cost.by_provider"
| summarize cost_gbp = sum(valueSum), answers = sum(valueCount)
    by bin(timestamp, 1h), provider = tostring(customDimensions.provider), prompt_version = tostring(customDimensions.prompt_version)
| extend cost_per_answer = cost_gbp / answers
```

Guard failures by reason:

```kusto
customMetrics
| where timestamp > ago(1h)
| where name == "golfassist.guard.results" and tostring(customDimensions.result) != "passed"
| summarize answers = sum(value) by reason = tostring(customDimensions.reason)
| order by answers desc
```

Refusal rate jump compared with the previous day:

```kusto
let refusals = customMetrics | where name == "golfassist.answers.refused" | summarize r = sum(value) by bin(timestamp, 1d);
let answers = customMetrics | where name == "golfassist.answers.by_version" | summarize a = sum(value) by bin(timestamp, 1d);
answers
| join kind=leftouter refusals on timestamp
| project timestamp, refusal_rate = coalesce(r, 0.0) / a
```

Retrieval returning no keyword hits:

```kusto
customMetrics
| where timestamp > ago(1h)
| where name == "golfassist.retrieval.bm25_hits"
| summarize zero_hits = countif(value == 0), queries = count()
| extend zero_rate = todouble(zero_hits) / queries
```

## Overlap with draft PR #4

Draft PR #4 (Foundry Claude chat provider) also edits `AnswerService.cs`, `Telemetry.cs`, `Options.cs` and
`ServiceCollectionExtensions.cs`, and adds a fallback between providers. This branch is from `main`, so whichever merges
second will need a small rebase. After that, the provider tag will also show Claude, and the price table can price it.

## Tests

`tests/GolfAssist.Tests/AiTelemetryTests.cs`: hybrid hit counts and strategy tags, named and structured strategies,
provider, prompt version, tokens and cost, guard fallback reason for an invented fee, model-unavailable fallback,
refusals by reason, price table precedence, summary rates, login on `/ops/metrics`, and the file sink (valid JSON Lines,
no question text).
