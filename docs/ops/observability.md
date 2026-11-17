# Observability

OpenTelemetry traces, metrics and logs from one `ActivitySource` and one `Meter`, both named `GolfAssist`
(`src/GolfAssist.Core/Observability/Telemetry.cs`), wired in `src/GolfAssist.Api/Ops.cs` (`AddGolfAssistTelemetry`).

## Exporters (configuration only)

| `GolfAssist:Telemetry:Exporter` | Where it goes | Used |
|---|---|---|
| `none` (default) | nowhere | tests, CI |
| `console` | stdout | debugging |
| `otlp` | `GolfAssist:Telemetry:OtlpEndpoint` (default `http://127.0.0.1:4317`, gRPC) | **local, all drills and load tests** (Aspire dashboard) |
| `azuremonitor` | Application Insights | **Phase 1, not used.** Refuses to start unless `GolfAssist:AllowAzure=true` and `APPLICATIONINSIGHTS_CONNECTION_STRING` is in the environment (Key Vault reference in Azure, never a file). `infra/app.tf` sets the exporter and `SampleRatio=0.5`. |

`GolfAssist:Telemetry:SampleRatio` (default 1.0) is a parent-based ratio sampler.

## Local dashboard (Aspire)

```bash
docker run -d --name golf-assist-aspire --network host \
  -e DASHBOARD__FRONTEND__AUTHMODE=Unsecured -e DASHBOARD__OTLP__AUTHMODE=Unsecured \
  -e ASPIRE_DASHBOARD_OTLP_ENDPOINT_URL=http://127.0.0.1:4317 \
  -e ASPIRE_DASHBOARD_OTLP_HTTP_ENDPOINT_URL=http://127.0.0.1:4318 \
  mcr.microsoft.com/dotnet/aspire-dashboard:9.5
# UI http://127.0.0.1:18888, OTLP gRPC 127.0.0.1:4317, OTLP HTTP 127.0.0.1:4318
GA_EXPORTER=otlp tools/ops/run-local.sh
```

`--network host` because published ports from the bridge network did not reach the container on the box.
Unsecured mode is for a local machine only.

## Signals

**Spans:** `answer.ask` (tags `golfassist.mode`, `golfassist.model_id`, `golfassist.guard.verdict`,
`golfassist.citations`, `golfassist.abstained`, `gen_ai.usage.input_tokens/output_tokens`) → `answer.retrieve`
(`golfassist.sources`) → `answer.guard` (`golfassist.guard.passed`) → `model.chat` (`gen_ai.operation.name`,
`gen_ai.request.model`, token counts); `factcheck.check` (`golfassist.course_id`, `golfassist.factcheck.verdict`).
Plus ASP.NET Core server spans and HttpClient spans. **No question text is put on spans or in logs.**

**Metrics** (all prefixed `golfassist.`): `answers` (by mode / guard verdict), `answer.duration`, `retrieval.duration`,
`model.duration`, `guard.violations`, `invented_fees.served`, `answers.unknown`, `model.tokens.input`,
`model.tokens.output`, `answer.cost` (GBP), `model.errors`, `factcheck.proposals`.

**Correlation:** every response carries `X-Trace-Id` (also `trace_id` in `/api/ask` JSON), so a visitor's report or
an eval failure can be found in the dashboard by trace id.

## In-process SLOs and alerts

`/ops/slo`, `/ops/alerts` and the page `/ops/dashboard` come from an in-memory window, so they work with no telemetry
backend at all. They are the same rules as `infra/monitoring.tf`; see `docs/ops/slo.md` and `docs/ops/runbook.md`.
`/ops/*` is on by default (`GolfAssist:Ops:Enabled`, default true) and **unauthenticated**: it shows aggregate numbers
and flag values only (no question text, no IPs). Before Phase 1 it must be restricted (admin token or internal ingress) -
not done yet.

## Checks done

- **17 Nov 2026, console exporter:** one `/api/ask` whose question contained an email address. Exported spans, metrics
  and logs contained no question text, no email and no client address (`server.address` only). See
  `docs/governance/dpia.md` R2.
- `/ops/dashboard` screenshot (17 Nov 2026 00:44 UTC, 61 grounded asks while the LLM fact-check eval was loading the
  CPU, hence grounded p95 42.5 ms): `docs/ops/img/ops-dashboard.png`.
- Aspire dashboard: traces received during all drills and load tests (it reported its 10,000-trace limit). A headless
  screenshot of its trace list came out blank, so none is committed; open `http://127.0.0.1:18888` to see it.
