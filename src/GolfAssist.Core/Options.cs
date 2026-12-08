namespace GolfAssist.Core;

/// <summary>All settings live under "GolfAssist". No secrets here: secrets come from user-secrets, env vars or Key Vault.</summary>
public sealed class GolfAssistOptions
{
    public const string Section = "GolfAssist";

    public string? DataPath { get; set; }
    /// <summary>When set (e.g. https://ukgolfmap.co.uk), every course listing_url is rewritten to this origin, keeping the /places/... path. Empty leaves URLs as exported (often http://localhost:8083).</summary>
    public string? ListingBaseUrl { get; set; }
    public string? GeoPath { get; set; }
    /// <summary>Optional folder of cached official fee pages (eval/factcheck/snapshots) used only to quote evidence lines. Never fetched live.</summary>
    public string? EvidenceSnapshotsPath { get; set; }
    /// <summary>Kill switch: when true, every /api, /mcp and /hooks request gets 503. Re-read live from config.</summary>
    public bool KillSwitch { get; set; }
    /// <summary>Phase 0 safety catch: Azure providers refuse to start unless this is true.</summary>
    public bool AllowAzure { get; set; }
    public RateLimitOptions RateLimit { get; set; } = new();
    public AiOptions Ai { get; set; } = new();
    public MessagingOptions Messaging { get; set; } = new();
    public EventsOptions Events { get; set; } = new();
    public HooksOptions Hooks { get; set; } = new();
    public AdminOptions Admin { get; set; } = new();
    public TelemetryOptions Telemetry { get; set; } = new();
    public FeatureOptions Features { get; set; } = new();
    public OpsOptions Ops { get; set; } = new();
    public McpOptions Mcp { get; set; } = new();
    public PrivateOptions Private { get; set; } = new();
    public UiOptions Ui { get; set; } = new();
}

/// <summary>Demo pages served by the API itself (the live site's widget is in the WordPress theme).</summary>
public sealed class UiOptions
{
    /// <summary>GET /ask: a small ask page with the "About this answer" panel. Off unless a demo turns it on.</summary>
    public bool AskPage { get; set; }
}

/// <summary>When Token is set, /api, /mcp and /hooks need it (header X-GolfAssist-Token). /healthz stays open for probes. Off when empty, so local and CI stay unchanged.</summary>
public sealed class PrivateOptions
{
    public string? Token { get; set; }
}

public sealed class TelemetryOptions
{
    /// <summary>none (default, tests/CI) | console | otlp (local collector / Aspire dashboard) | azuremonitor (Phase 1, needs AllowAzure
    /// and the APPLICATIONINSIGHTS_CONNECTION_STRING environment variable; never stored in files).</summary>
    public string Exporter { get; set; } = "none";
    public string OtlpEndpoint { get; set; } = "http://localhost:4317";
    public string ServiceName { get; set; } = "golf-assist";
    /// <summary>Trace sampling ratio (parent-based). 1.0 locally; lower in Azure to cap ingestion cost.</summary>
    public double SampleRatio { get; set; } = 1.0;
}

/// <summary>Feature flags, re-read live (reloadable flags file). Used for rollback without a redeploy.</summary>
public sealed class FeatureOptions
{
    /// <summary>When false, "llm" requests are answered in grounded mode (the model is never called).</summary>
    public bool LlmAnswers { get; set; } = true;
}

public sealed class OpsOptions
{
    /// <summary>In-process SLO monitor, /ops/slo and /ops/alerts (aggregate numbers only, no question text, no IPs).</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Requests kept in the rolling SLO window.</summary>
    public int WindowRequests { get; set; } = 50_000;
    public int AlertEvaluationSeconds { get; set; } = 10;
    /// <summary>p95 latency objective for /api/ask in grounded mode (ms).</summary>
    public double AskP95TargetMs { get; set; } = 500;
    /// <summary>p95 latency objective for /api/ask in llm mode (ms). CPU-only local models are slow; Azure target is lower.</summary>
    public double LlmAskP95TargetMs { get; set; } = 15_000;
    /// <summary>When true, /ops, /dashboard and /api/activity need the admin token (header or login cookie). On unless a local demo turns it off.</summary>
    public bool RequireLogin { get; set; } = true;
    /// <summary>
    /// When true, the read-only showcase view is open without a login: GET /dashboard, /ops/dashboard,
    /// /api/activity/aggregates, /ops/slo, /ops/alerts and /ops/flags only (aggregate numbers, no question text, no IPs).
    /// Everything else (/admin, POSTs, /api/ask, /mcp, /hooks) keeps its token. Off by default.
    /// </summary>
    public bool PublicReadOnly { get; set; }
    /// <summary>Per-IP request budget per minute for the public read-only endpoints (separate from the /api visitor budget).</summary>
    public int PublicPerIpPerMinute { get; set; } = 60;
    /// <summary>Global request budget per minute for the public read-only endpoints, across all IPs.</summary>
    public int PublicGlobalPerMinute { get; set; } = 600;
    public double AvailabilityTarget { get; set; } = 0.995;
}

public sealed class RateLimitOptions
{
    public int PerIpPerDay { get; set; } = 100;
    public int GlobalPerDay { get; set; } = 2000;
    public int WindowSeconds { get; set; } = 86400;
    /// <summary>
    /// Separate daily budget for requests carrying X-Eval-Run (interface v1.1): they skip the per-IP limit but still count
    /// against GlobalPerDay (the cost cap). 0 disables the eval budget (eval requests are then limited like any other).
    /// </summary>
    public int EvalPerDay { get; set; } = 500;
    /// <summary>Optional shared secret: when set, X-Eval-Run is honoured only with a matching X-Eval-Token header. Never in files.</summary>
    public string? EvalToken { get; set; }
}

public sealed class AiOptions
{
    /// <summary>None (grounded no-LLM, default and CI) | Ollama | AzureOpenAI (mock until AzureLive) | AzureFoundryClaude (Foundry Messages API; mock until AzureLive).</summary>
    public string ChatProvider { get; set; } = "None";
    /// <summary>Optional failover chat provider (typically AzureFoundryClaude). Default None: no fallback. Tried once, only after a transient failure of ChatProvider (timeout, 429, 5xx, network). Not a per-question router.</summary>
    public string FallbackChatProvider { get; set; } = "None";
    /// <summary>Local (hashing, default and CI) | Ollama | AzureOpenAI (mock vectors until AzureLive).</summary>
    public string EmbeddingProvider { get; set; } = "Local";
    /// <summary>InMemory (default) | AzureAISearch (config-only in Phase 0).</summary>
    public string VectorStore { get; set; } = "InMemory";
    public string OllamaEndpoint { get; set; } = "http://localhost:11434";
    public string OllamaChatModel { get; set; } = "qwen2.5:3b";
    public string OllamaEmbeddingModel { get; set; } = "nomic-embed-text";
    public string? AzureOpenAIEndpoint { get; set; }
    public string AzureChatDeployment { get; set; } = "gpt-4.1-mini";
    /// <summary>
    /// Active answer prompt version (a file in src/GolfAssist.Core/Prompts). Rollback is this one line, or the env var
    /// GolfAssist__Ai__PromptVersion. An unknown version stops start-up instead of serving with no prompt.
    /// </summary>
    public string PromptVersion { get; set; } = GolfAssist.Core.Rag.AnswerCodes.PromptVersion;
    public string AzureEmbeddingDeployment { get; set; } = "text-embedding-3-small";
    /// <summary>False (default): Azure OpenAI chat and embeddings are the local mock. No network, no key, no spend.</summary>
    public bool AzureLive { get; set; }
    /// <summary>With AzureLive, use managed identity instead of AZURE_OPENAI_API_KEY. Off unless Damon turns it on.</summary>
    public bool AzureUseManagedIdentity { get; set; }
    public string AzureApiVersion { get; set; } = "2024-10-21";
    /// <summary>
    /// Auto (default): use the OpenAI-compatible v1 API when the endpoint host is services.ai.azure.com
    /// (Microsoft Foundry / AI Services), otherwise the classic /openai/deployments/{name} path.
    /// OpenAIV1 and Deployments force one style.
    /// </summary>
    public string AzureApiStyle { get; set; } = "Auto";
    /// <summary>Foundry Claude Messages API base, e.g. https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic. Unused until ChatProvider is AzureFoundryClaude and AzureLive is on.</summary>
    public string? AzureClaudeEndpoint { get; set; }
    /// <summary>Claude deployment name in Foundry. Default claude-haiku-5-5. Embeddings stay on AzureEmbeddingDeployment.</summary>
    public string AzureClaudeDeployment { get; set; } = "claude-haiku-5-5";
    public string? AzureSearchEndpoint { get; set; }
    public string AzureSearchIndex { get; set; } = "courses";
    /// <summary>Per-call chat model timeout in seconds. 20 s (drill 2 action item; was 60): local CPU p95 was 12.9 s in the load test.</summary>
    public int ModelTimeoutSeconds { get; set; } = 20;
    /// <summary>Circuit breaker on the chat model: open after this many consecutive failures (0 = off).</summary>
    public int ModelBreakerFailures { get; set; } = 3;
    public int ModelBreakerOpenSeconds { get; set; } = 30;
    /// <summary>Price used for the per-answer cost metric, GBP per 1M tokens. 0 for local models; set from the Azure price sheet in Phase 1.</summary>
    public decimal PriceGbpPer1MInput { get; set; }
    public decimal PriceGbpPer1MOutput { get; set; }
}

public sealed class MessagingOptions
{
    /// <summary>InMemory (default) | AzureServiceBus (config-only in Phase 0).</summary>
    public string Provider { get; set; } = "InMemory";
    public string? ServiceBusNamespace { get; set; }
    public int MaxDeliveryCount { get; set; } = 5;
    public int BaseBackoffSeconds { get; set; } = 2;
    public int MaxBackoffSeconds { get; set; } = 300;
    public bool RunWorkers { get; set; } = true;
}

public sealed class EventsOptions
{
    /// <summary>Off by default. Turn on for demos only.</summary>
    public bool Enabled { get; set; }
    /// <summary>Local (in-memory ring + optional file) | AzureEventHubs (config-only in Phase 0).</summary>
    public string Provider { get; set; } = "Local";
    public string? FilePath { get; set; }
    /// <summary>
    /// Keep the (already scrubbed, truncated) question text on Local events. The dashboard only needs counts, latencies and
    /// ratings, so a public showcase can set this false and no question text is held at all.
    /// </summary>
    public bool StoreText { get; set; } = true;
    public string? EventHubsNamespace { get; set; }
    public string EventHubName { get; set; } = "assistant-activity";
}

public sealed class HooksOptions
{
    /// <summary>Shared HMAC secret for WordPress webhooks. Set via user-secrets/env; hooks are off when empty.</summary>
    public string? Secret { get; set; }
}

public sealed class AdminOptions
{
    /// <summary>Token for /admin, and for /ops and /dashboard when Ops:RequireLogin is on. Set via user-secrets/env; never in files.</summary>
    public string? Token { get; set; }
}

public sealed class McpOptions
{
    /// <summary>When set, HTTP /mcp requires this token (X-Mcp-Token or Authorization: Bearer). Empty means open, for local stdio-style use. Env only.</summary>
    public string? Token { get; set; }
    /// <summary>Tool calls per minute for both stdio and HTTP, on top of the HTTP rate limit. A small number is enough for a person; evals raise it.</summary>
    public int PerMinute { get; set; } = 120;
}
