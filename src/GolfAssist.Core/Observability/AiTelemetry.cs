using System.Diagnostics;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using GolfAssist.Core.Rag;

namespace GolfAssist.Core.Observability;

/// <summary>
/// AI telemetry added on 14 Dec 2026, on top of the existing <see cref="Telemetry"/> instruments (same Meter, name "GolfAssist").
/// One record per served answer, turned into metrics with low-cardinality tags, and kept in a bounded in-process window
/// that backs GET /ops/metrics. No question or answer text is recorded anywhere.
/// </summary>
public static class AiTelemetry
{
    /// <summary>Retrieval latency by strategy: named_course | structured | hybrid | none (greetings, out of scope, unresolved location).</summary>
    public static readonly Histogram<double> RetrievalDuration = Telemetry.Meter.CreateHistogram<double>("golfassist.retrieval.duration.by_strategy", "ms", "Retrieval latency by strategy");
    /// <summary>BM25 candidates returned for a hybrid (free-text) query, before fusion. 0 = no keyword hit, so the question was refused.</summary>
    public static readonly Histogram<long> Bm25Hits = Telemetry.Meter.CreateHistogram<long>("golfassist.retrieval.bm25_hits", "{hit}", "BM25 keyword candidates per hybrid retrieval");
    /// <summary>Vector candidates returned for a hybrid query, before fusion.</summary>
    public static readonly Histogram<long> VectorHits = Telemetry.Meter.CreateHistogram<long>("golfassist.retrieval.vector_hits", "{hit}", "Vector candidates per hybrid retrieval");
    /// <summary>Evidence (groundedness) guard outcome per answer: tags result (passed|fell_back|failed) and reason.</summary>
    public static readonly Counter<long> GuardResults = Telemetry.Meter.CreateCounter<long>("golfassist.guard.results", "{answer}", "Evidence guard pass/fail per answer, with the reason");
    /// <summary>Answers whose text an AI model wrote (a model was called and its reply was served).</summary>
    public static readonly Counter<long> ModelAnswers = Telemetry.Meter.CreateCounter<long>("golfassist.model.answers", "{answer}", "Model-written answers served");
    /// <summary>Refusals by reason: prompt_injection | prompt_leak | out_of_scope.</summary>
    public static readonly Counter<long> Refusals = Telemetry.Meter.CreateCounter<long>("golfassist.answers.refused", "{answer}", "Answers that refused (injection, prompt leak, out of scope)");
    /// <summary>Fallbacks by reason: guard (model reply failed the evidence guard) | model_unavailable (error, timeout or breaker open).</summary>
    public static readonly Counter<long> Fallbacks = Telemetry.Meter.CreateCounter<long>("golfassist.answers.fallback", "{answer}", "LLM asks served by the grounded fallback");
    /// <summary>Estimated model cost per answer in GBP, tagged provider, model and prompt_version.</summary>
    public static readonly Histogram<double> CostByProvider = Telemetry.Meter.CreateHistogram<double>("golfassist.answer.cost.by_provider", "GBP", "Estimated model cost per answer by provider and prompt version");
    /// <summary>Answers served per active prompt version and provider.</summary>
    public static readonly Counter<long> AnswersByVersion = Telemetry.Meter.CreateCounter<long>("golfassist.answers.by_version", "{answer}", "Answers by active prompt version, provider and mode");

    /// <summary>Per-request retrieval facts, filled in by AnswerService while it retrieves (AsyncLocal so concurrent asks stay separate).</summary>
    public sealed class RetrievalScope
    {
        private static readonly AsyncLocal<RetrievalScope?> _current = new();
        public static RetrievalScope? Current => _current.Value;
        public string Strategy { get; set; } = "none";
        public int? Bm25Hits { get; set; }
        public int? VectorHits { get; set; }
        public double DurationMs { get; set; }
        public double? ModelMs { get; set; }

        public static RetrievalScope Begin() { var s = new RetrievalScope(); _current.Value = s; return s; }
        public static void End() => _current.Value = null;
    }

    /// <summary>One served answer as the AI telemetry sees it.</summary>
    public sealed record AnswerSample(
        DateTimeOffset At, string Mode, string Provider, string Model, string PromptVersion, double LatencyMs, double RetrievalMs, string Strategy,
        int? Bm25Hits, int? VectorHits, double? ModelMs, long InputTokens, long OutputTokens, decimal CostGbp, string GuardResult, string GuardReason,
        bool Refused, string? RefusalReason, bool Fallback, string? FallbackReason, bool Abstained);

    /// <summary>Provider label from the model id ("azure-openai-mock:gpt-4.1-mini" -> "azure-openai-mock"); "grounded-composer" when no model wrote text.</summary>
    public static string ProviderOf(string modelId)
    {
        var i = modelId.IndexOf(':');
        return i > 0 ? modelId[..i] : modelId;
    }

    /// <summary>Why the evidence guard ended as it did. Stable, low-cardinality values for metric tags and alerts.</summary>
    public static string GuardReason(AskResponse r)
    {
        var v = r.Guard.Violations;
        bool Has(string s) => v.Any(x => x.Contains(s, StringComparison.OrdinalIgnoreCase));
        if (r.GuardVerdict == "passed")
        {
            if (r.RefusalReason != null) return "refused_before_model";
            return r.Mode == "llm" ? "model_answer_grounded" : "grounded_answer_checked";
        }
        if (Has("system prompt overlap")) return "prompt_leak";
        if (Has("amount without a verified quote")) return "unverified_amount";
        if (Has("fee") || Has("amount") || Has("£") || Has("pound")) return "unsupported_fee";
        if (Has("url")) return "unsupported_url";
        if (Has("citation")) return "citation_not_retrieved";
        if (Has("free")) return "unsupported_claim";
        if (r.Mode == "llm-unavailable") return "model_unavailable";
        return v.Count > 0 ? "other_violation" : "unknown";
    }

    public static AnswerSample Sample(AskResponse r, RetrievalScope? scope, string? configuredProvider)
    {
        var refused = r.RefusalReason != null;
        var fallback = r.Mode is "llm-fallback" or "llm-unavailable";
        var provider = r.ModelId == AnswerService.GroundedModelId && r.Mode != "llm-unavailable"
            ? "none"
            : r.Mode == "llm-unavailable" ? (configuredProvider ?? "unknown").ToLowerInvariant() : ProviderOf(r.ModelId);
        return new AnswerSample(
            DateTimeOffset.UtcNow, r.Mode, provider, r.ModelId, r.PromptVersion, r.LatencyMs,
            Math.Round(scope?.DurationMs ?? 0, 3), scope?.Strategy ?? "none", scope?.Bm25Hits, scope?.VectorHits, scope?.ModelMs,
            r.Usage.InputTokens, r.Usage.OutputTokens, r.Usage.EstimatedCostGbp, r.GuardVerdict, GuardReason(r),
            refused, r.RefusalReason, fallback, fallback ? (r.Mode == "llm-fallback" ? "guard" : "model_unavailable") : null, r.Abstained);
    }

    /// <summary>Emit the metrics for one served answer and add it to the in-process window.</summary>
    public static void Record(AnswerSample s)
    {
        var baseTags = new TagList { { "provider", s.Provider }, { "prompt_version", s.PromptVersion }, { "mode", s.Mode } };
        AnswersByVersion.Add(1, baseTags);
        RetrievalDuration.Record(s.RetrievalMs, new TagList { { "strategy", s.Strategy } });
        if (s.Bm25Hits is { } b) Bm25Hits.Record(b);
        if (s.VectorHits is { } v) VectorHits.Record(v);
        GuardResults.Add(1, new TagList { { "result", s.GuardResult }, { "reason", s.GuardReason }, { "mode", s.Mode } });
        if (s.Mode == "llm") ModelAnswers.Add(1, new TagList { { "provider", s.Provider } });
        if (s.Refused) Refusals.Add(1, new TagList { { "reason", s.RefusalReason ?? "other" } });
        if (s.Fallback) Fallbacks.Add(1, new TagList { { "reason", s.FallbackReason ?? "other" }, { "provider", s.Provider } });
        CostByProvider.Record((double)s.CostGbp, new TagList { { "provider", s.Provider }, { "model", s.Model }, { "prompt_version", s.PromptVersion } });
        AiMetricsWindow.Shared.Add(s);
    }
}

/// <summary>Bounded ring of recent answers (default 5,000) behind GET /ops/metrics. Aggregates only leave the process.</summary>
public sealed class AiMetricsWindow
{
    public static readonly AiMetricsWindow Shared = new();
    private readonly ConcurrentQueue<AiTelemetry.AnswerSample> _q = new();
    public int Capacity { get; init; } = 5000;

    public void Add(AiTelemetry.AnswerSample s)
    {
        _q.Enqueue(s);
        while (_q.Count > Capacity) _q.TryDequeue(out _);
    }

    public void Clear() { while (_q.TryDequeue(out _)) { } }

    public IReadOnlyList<AiTelemetry.AnswerSample> All() => _q.ToArray();

    public static double Percentile(IEnumerable<double> xs, double q)
    {
        var s = xs.OrderBy(x => x).ToList();
        return s.Count == 0 ? 0 : Math.Round(s[Math.Clamp((int)Math.Ceiling(q * s.Count) - 1, 0, s.Count - 1)], 2);
    }

    /// <summary>Aggregate summary. Every field is a count, ratio, percentile, version or provider name.</summary>
    public AiMetricsSummary Summary(string activePromptVersion, string configuredProvider, bool azureLive)
    {
        var all = All();
        var n = all.Count;
        double Rate(int k, int d) => d == 0 ? 0 : Math.Round((double)k / d, 4);
        var hybrid = all.Where(s => s.Bm25Hits != null).ToList();
        var llmAsked = all.Count(s => s.Mode.StartsWith("llm", StringComparison.Ordinal));
        var modelMs = all.Where(s => s.ModelMs != null).Select(s => s.ModelMs!.Value).ToList();
        var guard = all.GroupBy(s => (s.GuardResult, s.GuardReason)).OrderByDescending(g => g.Count())
            .Select(g => new GuardBreakdown(g.Key.GuardResult, g.Key.GuardReason, g.Count())).ToList();
        var refusals = all.Where(s => s.Refused).GroupBy(s => s.RefusalReason ?? "other").ToDictionary(g => g.Key, g => g.Count());
        var fallbacks = all.Where(s => s.Fallback).GroupBy(s => s.FallbackReason ?? "other").ToDictionary(g => g.Key, g => g.Count());
        var byProvider = all.GroupBy(s => s.Provider).OrderBy(g => g.Key).Select(g => new ProviderBreakdown(
            g.Key, g.Count(), Percentile(g.Select(s => s.LatencyMs), 0.95), g.Sum(s => s.InputTokens), g.Sum(s => s.OutputTokens),
            Math.Round(g.Sum(s => s.CostGbp), 6))).ToList();
        var byVersion = all.GroupBy(s => s.PromptVersion).OrderBy(g => g.Key).Select(g => new VersionBreakdown(
            g.Key, g.Count(), Rate(g.Count(s => s.GuardResult != "passed"), g.Count()), Rate(g.Count(s => s.Refused), g.Count()))).ToList();
        return new AiMetricsSummary(
            DateTimeOffset.UtcNow, n, all.Count == 0 ? null : all.Min(s => s.At), activePromptVersion, configuredProvider, azureLive,
            new LatencySummary(Percentile(all.Select(s => s.LatencyMs), 0.5), Percentile(all.Select(s => s.LatencyMs), 0.95),
                Percentile(all.Select(s => s.RetrievalMs), 0.5), Percentile(all.Select(s => s.RetrievalMs), 0.95),
                Percentile(modelMs, 0.5), Percentile(modelMs, 0.95), modelMs.Count),
            new RetrievalSummary(hybrid.Count,
                hybrid.Count == 0 ? 0 : Math.Round(hybrid.Average(s => s.Bm25Hits!.Value), 2),
                hybrid.Count == 0 ? 0 : Math.Round(hybrid.Average(s => s.VectorHits ?? 0), 2),
                Rate(hybrid.Count(s => s.Bm25Hits == 0), hybrid.Count),
                all.GroupBy(s => s.Strategy).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count())),
            new GuardSummary(Rate(all.Count(s => s.GuardResult == "passed"), n), Rate(all.Count(s => s.GuardResult != "passed"), n), guard),
            new TokenSummary(all.Sum(s => s.InputTokens), all.Sum(s => s.OutputTokens),
                n == 0 ? 0 : Math.Round((double)all.Sum(s => s.InputTokens + s.OutputTokens) / n, 1),
                Math.Round(all.Sum(s => s.CostGbp), 6), n == 0 ? 0 : Math.Round(all.Sum(s => s.CostGbp) / n, 6)),
            new RateSummary(Rate(all.Count(s => s.Refused), n), refusals, Rate(all.Count(s => s.Fallback), llmAsked), llmAsked, fallbacks,
                Rate(all.Count(s => s.Abstained), n)),
            byProvider, byVersion);
    }
}

public sealed record LatencySummary(double AnswerP50Ms, double AnswerP95Ms, double RetrievalP50Ms, double RetrievalP95Ms, double ModelP50Ms, double ModelP95Ms, int ModelCalls);
public sealed record RetrievalSummary(int HybridQueries, double AvgBm25Hits, double AvgVectorHits, double NoKeywordHitRate, IReadOnlyDictionary<string, int> ByStrategy);
public sealed record GuardBreakdown(string Result, string Reason, int Count);
public sealed record GuardSummary(double PassRate, double FailRate, IReadOnlyList<GuardBreakdown> ByReason);
public sealed record TokenSummary(long InputTokens, long OutputTokens, double AvgTokensPerAnswer, decimal EstimatedCostGbp, decimal EstimatedCostPerAnswerGbp);
public sealed record RateSummary(double RefusalRate, IReadOnlyDictionary<string, int> RefusalsByReason, double FallbackRateOfLlmAsks, int LlmAsks,
    IReadOnlyDictionary<string, int> FallbacksByReason, double AbstentionRate);
public sealed record ProviderBreakdown(string Provider, int Answers, double AnswerP95Ms, long InputTokens, long OutputTokens, decimal EstimatedCostGbp);
public sealed record VersionBreakdown(string PromptVersion, int Answers, double GuardFailRate, double RefusalRate);
public sealed record AiMetricsSummary(DateTimeOffset At, int Answers, DateTimeOffset? Since, string ActivePromptVersion, string ConfiguredChatProvider, bool AzureLive,
    LatencySummary Latency, RetrievalSummary Retrieval, GuardSummary Guard, TokenSummary Tokens, RateSummary Rates,
    IReadOnlyList<ProviderBreakdown> ByProvider, IReadOnlyList<VersionBreakdown> ByPromptVersion);
