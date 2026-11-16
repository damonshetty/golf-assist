namespace GolfAssist.Core;

/// <summary>All settings live under "GolfAssist". No secrets here: secrets come from user-secrets, env vars or Key Vault.</summary>
public sealed class GolfAssistOptions
{
    public const string Section = "GolfAssist";

    public string? DataPath { get; set; }
    public string? GeoPath { get; set; }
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
}

public sealed class RateLimitOptions
{
    public int PerIpPerDay { get; set; } = 100;
    public int GlobalPerDay { get; set; } = 2000;
    public int WindowSeconds { get; set; } = 86400;
}

public sealed class AiOptions
{
    /// <summary>None (grounded no-LLM, default and CI) | Ollama | AzureOpenAI (config-only in Phase 0).</summary>
    public string ChatProvider { get; set; } = "None";
    /// <summary>Local (hashing, default and CI) | Ollama | AzureOpenAI (config-only in Phase 0).</summary>
    public string EmbeddingProvider { get; set; } = "Local";
    /// <summary>InMemory (default) | AzureAISearch (config-only in Phase 0).</summary>
    public string VectorStore { get; set; } = "InMemory";
    public string OllamaEndpoint { get; set; } = "http://localhost:11434";
    public string OllamaChatModel { get; set; } = "qwen2.5:3b";
    public string OllamaEmbeddingModel { get; set; } = "nomic-embed-text";
    public string? AzureOpenAIEndpoint { get; set; }
    public string AzureChatDeployment { get; set; } = "gpt-4.1-mini";
    public string AzureEmbeddingDeployment { get; set; } = "text-embedding-3-small";
    public string? AzureSearchEndpoint { get; set; }
    public string AzureSearchIndex { get; set; } = "courses";
    /// <summary>Per-call chat model timeout in seconds.</summary>
    public int ModelTimeoutSeconds { get; set; } = 60;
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
    /// <summary>Token for /admin endpoints (X-Admin-Token header). Set via user-secrets/env; admin is off when empty.</summary>
    public string? Token { get; set; }
}
