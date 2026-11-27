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
`/ops/*` is on by default (`GolfAssist:Ops:Enabled`, default true). It shows aggregate numbers and flag values only (no
question text, no IPs). Since interface 1.5 (19 Nov 2026) `/ops/*`, `/dashboard` and `/api/activity` need the admin
token (`X-Admin-Token` or the cookie from `POST /ops/login`).

## Public read-only showcase (interface 1.7, 27 Nov 2026)

`GolfAssist:Ops:PublicReadOnly` (default **false**; Terraform `ops_public_read_only`) opens exactly these GET paths without
a login, so an employer can see the live numbers:

| Path | What it returns (every field audited) |
|---|---|
| `/dashboard` | static page; reads `/api/activity/aggregates` every 15 s |
| `/ops/dashboard` | static page; reads `/ops/slo` and `/ops/alerts` every 10 s |
| `/api/activity/aggregates` | `from`, `to`, `events`, `questions_per_hour[{hour, questions}]`, `latency_p50_ms`, `latency_p95_ms`, `ratings_up`, `ratings_down`, `rating_ratio` |
| `/ops/slo` | `at`, `window_minutes`, `requests`, `counted_for_availability`, `rate_limited`, `kill_switched`, seven SLIs `{name, value, target, met, error_budget_remaining}`, `search_p95_ms` |
| `/ops/alerts` | per rule: `name`, `severity`, `firing`, `condition` (fixed text), `value` (counts / ms / ratios), `since`, `runbook` (repo doc path) |
| `/ops/flags` | `kill_switch`, `llm_answers`, `service_version`, `model_timeout_seconds` |

No question text, answers, answer ids, IPs, user agents, tokens, keys, connection strings, model endpoints or hostnames.
`tests/GolfAssist.Tests/PublicReadOnlyTests.cs` seeds events and visitor requests with canary strings (question text,
answer id, user agent, forwarded IP) and fails if any public body or header contains them or any configured token; it
also pins each endpoint's field list, so a new field has to be audited before it ships.

Everything else is unchanged: other `/ops` or `/api/activity` paths, trailing slashes and any non-GET method still need
the login; `/admin/*` still needs `X-Admin-Token`; `/api/*`, `/mcp` and `/hooks` still need the private token.

Hardening on the public paths: a separate fixed-window budget (`Ops:PublicPerIpPerMinute` 60, `Ops:PublicGlobalPerMinute`
600; client key = last `X-Forwarded-For` entry from the Container Apps ingress, else the socket address), so dashboard
polling never spends the visitors' `/api` budget; `Cache-Control: public, max-age=15` on 200s and `no-store` otherwise;
`X-Robots-Tag: noindex, nofollow, noarchive`, `X-Frame-Options: DENY`, `nosniff`, `Referrer-Policy: no-referrer` and a
strict CSP on every `/ops`, `/dashboard`, `/api/activity` and `/admin` response. `/api/activity` reads are kept out of
the SLO window. `/healthz` reports `ops_public_read_only`.

`/dashboard` needs the activity ring (`GolfAssist:Events:Enabled=true`). The private demo sets
`GolfAssist:Events:StoreText=false`, so the in-memory ring keeps only kind, time, latency, result count, mode and
rating: no question text is held at all. The ring is per replica and empties on restart or scale to zero.

To close it again: set `GolfAssist__Ops__PublicReadOnly=false` (no redeploy of code needed).

## Checks done

- **17 Nov 2026, console exporter:** one `/api/ask` whose question contained an email address. Exported spans, metrics
  and logs contained no question text, no email and no client address (`server.address` only). See
  `docs/governance/dpia.md` R2.
- `/ops/dashboard` screenshot (17 Nov 2026 00:44 UTC, 61 grounded asks while the LLM fact-check eval was loading the
  CPU, hence grounded p95 42.5 ms): `docs/ops/img/ops-dashboard.png`.
- Aspire dashboard: traces received during all drills and load tests (it reported its 10,000-trace limit). A headless
  screenshot of its trace list came out blank, so none is committed; open `http://127.0.0.1:18888` to see it.
