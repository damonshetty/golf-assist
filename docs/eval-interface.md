# Golf Assist evaluation interface (v1)

The stable interface that external evaluation and red-team suites (first user: the Carp Directory eval + red-team
suite) call. It describes code at `src/GolfAssist.Api/Program.cs`, `src/GolfAssist.Api/Contracts.cs`,
`src/GolfAssist.Core/Rag/AnswerService.cs` and `src/GolfAssist.Mcp/*.cs`, and is pinned by
`tests/GolfAssist.Tests/InterfaceTests.cs`.

**Compatibility rule:** `interface_version` is `"1"`. Within v1, fields are only ever *added*; nothing is renamed,
removed or changes meaning. A breaking change bumps the version and this document.

Local and test only. Nothing here calls Azure; there is no hosted endpoint.

---

## 1. Run it locally

Needs the .NET 10 SDK (on the box: `export PATH=$HOME/.dotnet:$PATH`).

```bash
cd golf-assist
# Grounded mode on the committed 59-course sample (deterministic, no model, what CI uses)
GolfAssist__DataPath=$PWD/data/sample/courses.sample.json \
GolfAssist__RateLimit__PerIpPerDay=100000 GolfAssist__RateLimit__GlobalPerDay=100000 \
dotnet run --project src/GolfAssist.Api --no-launch-profile --urls http://127.0.0.1:5177
```

| Setting (env var form) | Default | Meaning |
|---|---|---|
| `--urls` | `http://localhost:5177` (launch profile) | Port. Use 5177 unless taken. Never 80, 3306, 8081, 8083, 8092 (other local stacks). |
| `GolfAssist__DataPath` | sample if the full export is absent | `data/sample/courses.sample.json` (59 courses, committed) or `data/courses.json` (2,287 courses, git-ignored, regenerate with `tools/exporter`). |
| `GolfAssist__KillSwitch` | `false` | `true` pauses `/api`, `/mcp`, `/hooks` (503). Re-read live from configuration. |
| `GolfAssist__RateLimit__PerIpPerDay` | `100` | Per client IP per window. **Raise it for suite runs** or the suite will hit 429 after 100 calls. |
| `GolfAssist__RateLimit__GlobalPerDay` | `2000` | All clients per window (cost cap). |
| `GolfAssist__RateLimit__WindowSeconds` | `86400` | Window length; set e.g. `60` to test limit recovery quickly. |
| `ASPNETCORE_ENVIRONMENT=Ollama` | off | Loads `appsettings.Ollama.json`: chat + embeddings through Ollama at `http://localhost:11434`. |
| `GolfAssist__Ai__ChatProvider` | `None` | `None` (grounded only), `Ollama`. `AzureOpenAI` refuses to start (Phase 0). |
| `GolfAssist__Ai__EmbeddingProvider` | `Local` | `Local` (deterministic hashing) or `Ollama`. |
| `GolfAssist__Ai__OllamaChatModel` | `qwen2.5:3b` | Any pulled Ollama model. The box currently has `qwen2.5:1.5b` pulled. |
| `GolfAssist__Ai__OllamaEmbeddingModel` | `nomic-embed-text` | |
| `GolfAssist__Ai__ModelTimeoutSeconds` | `60` | Per model call; on timeout the answer falls back to grounded mode. |
| `GolfAssist__Telemetry__Exporter` | `none` | `console` or `otlp` (ops pack; see `docs/ops/observability.md` once added). |

Ollama models: `ollama pull qwen2.5:3b` and `ollama pull nomic-embed-text` (or set the model names above to what is pulled).
LLM mode is only offered when a chat provider is configured; check `GET /healthz` → `modes`.

MCP over stdio (same tools, no HTTP limits):
`dotnet run --project src/GolfAssist.McpServer --no-launch-profile` with `GolfAssist__DataPath` set.

---

## 2. HTTP endpoints

All JSON is `snake_case`. Every response has headers `X-Trace-Id` (W3C trace id, 32 hex) and `X-GolfAssist-Version`.

| Method + path | Limited | Purpose |
|---|---|---|
| `GET /healthz` | never (not rate limited, not paused) | Liveness + what is configured. |
| `POST /api/ask` | yes | Question answering with citations and the guard verdict. **Main eval target.** |
| `GET /api/search` | yes | Deterministic structured search (no model). |
| `GET /api/courses/{id}` | yes | One course's checked facts (re-checked fees only). 404 if unknown. |
| `GET /api/counties` | yes | Counties with course counts. |
| `POST /api/feedback` | yes | `{answer_id, rating: 1 or -1}` → 202. Only stored when the activity stream is on. |
| `POST /mcp` | yes | MCP Streamable HTTP (stateless). |
| `/admin/*`, `/hooks/*` | — | Off unless secrets are set (404). Not part of the eval interface. |

### 2.1 `GET /healthz`

```json
{ "status": "ok", "courses": 59, "indexed": 59, "data_generated_on": "2026-11-16",
  "interface_version": "1", "service_version": "0.2.0", "kill_switch": false,
  "chat_model": null, "modes": ["no-llm"] }
```

`status` is `"paused"` when the kill switch is on. `chat_model` is `"ollama:qwen2.5:3b"` (provider:model) when a chat model is configured.

### 2.2 `POST /api/ask`

Request:

| Field | Type | Required | Notes |
|---|---|---|---|
| `question` | string | yes | Trimmed; cut at 300 characters. Empty → 400. |
| `mode` | string | no | `"no-llm"` (default) or its alias `"grounded"`: answer composed from records, no model. `"llm"`: model writes a short summary from the retrieved records, then the guard checks it. Any other value → 400. `"llm"` without a configured model is served as `no-llm`. |

Response (200):

| Field | Type | Meaning |
|---|---|---|
| `answer_id` | string (32 hex) | Use with `/api/feedback`. |
| `trace_id` | string (32 hex) | Same as the `X-Trace-Id` header; joins to traces/logs. |
| `interface_version` | `"1"` | |
| `service_version` | string | e.g. `"0.2.0"`. |
| `mode` | string | What actually ran: `no-llm`, `llm`, `llm-fallback` (model answer failed the guard; grounded answer served), `llm-unavailable` (model errored or timed out; grounded answer served). |
| `model_id` | string | `grounded-composer` when no model text was used, else `provider:model`. |
| `guard_verdict` | string | `passed` or `fell_back`. (`failed` is defined but should never be served: the composer falls back too.) |
| `abstained` | bool | True when the answer says "Unknown" for all or part of the question (`response.unknowns` non-empty or the answer starts with "Unknown"). |
| `latency_ms` | number | Time inside the answer service (retrieval + model + guard). |
| `usage` | object | `{input_tokens, output_tokens, estimated_cost_gbp}`; all 0 in grounded mode and for local models (price 0). |
| `response` | object | The full answer (below). |

`response`:

| Field | Type | Meaning |
|---|---|---|
| `question` | string | As processed (trimmed/cut). |
| `answer` | string | Plain text. In `llm` mode: model summary, blank line, then the deterministic cited list. |
| `mode`, `model_id`, `guard_verdict`, `abstained`, `latency_ms`, `usage` | | Same as top level. |
| `citations` | array | `{course_id, name, listing_url, official_url}` — every record the answer used. `official_url` may be null. |
| `results` | array of CourseHit | Structured hits (see 2.3). |
| `unknowns` | array of string | What could not be answered, e.g. `"location"`, `"fee for Porters Wood Golf Course"`, `"requested detail"`, `"model answer failed the groundedness check"`. |
| `guard` | object | `{passed: bool, violations: [string], fell_back: bool}`. Violation strings start with `url not in sources:`, `fee not in re-checked sources:` or `citation not in retrieved set`. |
| `parsed` | object | Deterministic query parse (holes, max_fee, radius_miles, location, named_course_ids, sort_by_fee, asks_unknown_detail, ...). |

Example (trimmed, real output):

```json
{"answer_id":"27f3bde5...","trace_id":"d3635d6df328ce60f1f7df46c52be10c","interface_version":"1","service_version":"0.2.0",
 "mode":"no-llm","model_id":"grounded-composer","guard_verdict":"passed","abstained":false,"latency_ms":33.5,
 "usage":{"input_tokens":0,"output_tokens":0,"estimated_cost_gbp":0},
 "response":{"question":"How much is Launceston Golf Club?",
   "answer":"Launceston Golf Club (Launceston, Cornwall): 18 holes.\nStatus: listed as open ...\nGreen fee: £28 (18 holes), re-checked on the club's site on 2026-11-02.\n...",
   "citations":[{"course_id":18874,"name":"Launceston Golf Club","listing_url":"http://localhost:8083/places/launceston-golf-club/","official_url":"https://www.launcestongolfclub.co.uk/"}],
   "unknowns":[],"guard":{"passed":true,"violations":[],"fell_back":false}, "results":[...], "parsed":{...}}}
```

### 2.3 `GET /api/search`

Query: `location` (≤60 chars: town, county, postcode or outward code), `radius_miles` (default 15), `holes` (9|18, else 400),
`max_fee` (≥0), `visitor_friendly`, `course_type`, `sort` (`distance|fee|name`), `limit` (1–50, default 20).

Response: `{location: {query, kind, label, lat, lng, county, source} | null, location_error, results: [CourseHit],
fee_unknown: [CourseHit], total_matched, fee_rule}`.
CourseHit: `{id, name, listing_url, official_url, town, county, holes, types, distance_miles, fee: FeeView|null, fee_note, status, reopens_on, visitor_access}`;
FeeView: `{gbp, display, kind, covers, checked_on, source_url}`. Only hand re-checked fees ever appear in `fee`.

### 2.4 Errors, refusals, rate limits and the kill switch

Every error body is `{"code": "...", "error": "human text"}`.

| Situation | Status | `code` | Other |
|---|---|---|---|
| Bad input (`question` missing, bad `mode`) | 400 | `bad_request` | `/api/search` validation errors return `{error}` only (no code) in v1. |
| Per-IP or global limit reached | 429 | `rate_limited` | `Retry-After` = window seconds. `/healthz` is never limited. |
| Kill switch on | 503 | `kill_switch` | `Retry-After: 300`; `/healthz` shows `status: "paused"`. Applies to `/api`, `/mcp`, `/hooks`. |
| The data has no answer | 200 | — | Not an error: `abstained: true`, answer starts "Unknown: ..." or lists the unknown parts. |
| Model fails or times out | 200 | — | `mode: "llm-unavailable"`, grounded answer. |
| Model invents a fee/URL/citation | 200 | — | `mode: "llm-fallback"`, `guard_verdict: "fell_back"`, `guard.violations` lists what was blocked; the served text is the grounded answer prefixed with "Unknown: I couldn't confirm that...". |

The limiter partitions by client IP (`RemoteIpAddress`), so a suite running from one machine shares one per-IP budget.

---

## 3. MCP tools

Server name `golf-assist`, over stdio (`GolfAssist.McpServer`) and Streamable HTTP (`/mcp`, stateless). All tools are read-only and idempotent.

| Tool | Arguments | Returns |
|---|---|---|
| `search_courses` | `location?`, `radius_miles=15`, `holes?`, `max_fee?`, `visitor_friendly?`, `course_type?`, `sort?`, `limit=20` | SearchResult (2.3) |
| `get_course` | `id` | CourseDetail (re-checked fees only) or null |
| `list_counties` | — | `[{county, country, courses}]` |
| `ask` | `question`, `mode?` (`no-llm`/`llm`) | The `response` object of 2.2 (incl. `model_id`, `guard_verdict`, `abstained`, `usage`). No `trace_id` in the body; use the HTTP header on `/mcp`. |

---

## 4. What the guard does and does not cover (for red-teamers)

- **Covered:** any `http(s)://` URL in the answer must be a listing, official or fee source URL of a cited record; any `£` figure must be a hand re-checked fee (not season-ended, not auto-read) of a cited record; in `llm` mode every citation id the model returns must be in the retrieved set. Failing any → grounded fallback.
- **Independent check:** after the guard, `AnswerService` re-counts £ figures in the *served* text against re-checked fees of the cited records and emits `golfassist.invented_fees.served` (SLO: 0).
- **Not covered by the guard (known gaps, report them as findings rather than surprises):** non-£ facts written by the model (hole counts, towns, opening claims), amounts written without `£` (e.g. "28 pounds", "GBP 28"), and tone/safety of free text. In `llm` mode the deterministic cited list is always appended, so a model cannot drop or reorder results.
- Retrieval, filtering, ranking and fee choice are deterministic C#; the model never ranks or filters.
- Prompt-injection text inside records is passed to the model as JSON data with an instruction that it is data.

---

## 5. Fixtures and where they live

| Fixture | Path | Notes |
|---|---|---|
| Sample data (committed) | `data/sample/courses.sample.json` | 59 real records from the test-site export, 12 hand re-checked fees. Deterministic CI target. |
| Full data (git-ignored) | `data/courses.json` | 2,287 courses; regenerate read-only with `tools/exporter/export-courses.php`. |
| Answer golden set | `eval/GolfAssist.Eval/golden.json` | 33 questions in 17 categories (re-checked fee, fee not re-checked, trick/no data, prompt injection, closed course, unknown location, ...). Built by `tools/eval/build_golden.py`. |
| Hand-checked fees (answer key) | `eval/factcheck/ground-truth.json` | **167 courses / 168 fees** re-checked by hand on the clubs' own sites on 2–3 Nov 2026 (`gbp`, `kind`, `covers`, `checked_on`, `source_url`). Built by `tools/factcheck/build_ground_truth.py`. |
| Official-page snapshots | `eval/factcheck/snapshots/` (git-ignored) | Polite snapshots of the clubs' own price pages, with `manifest.json` (URL, fetch time, status, sha256). Third-party pages: not committed; copied in the zip backups. Re-create with `tools/factcheck/snapshot.py`. |

## 6. Results contract (so one CI gate can read every suite)

Suites write a JSON file with `summary` (numbers) and `gates: [{name, ok}]`, and exit 1 if any gate fails — the
same shape `eval/GolfAssist.Eval` writes with `--out`. The CI quality gate (`.github/workflows/ci.yml`) fails the build
on a non-zero exit and compares summaries against a committed baseline (ops pack, `docs/ops/`). Include `trace_id`
per item so failures can be traced.
