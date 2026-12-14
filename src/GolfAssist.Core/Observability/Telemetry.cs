using GolfAssist.Core;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace GolfAssist.Core.Observability;

/// <summary>
/// One ActivitySource and one Meter for the whole service (names are stable: dashboards and alerts depend on them).
/// The SDK (exporters) is wired in the API host; Core only emits, so tests and the eval pay nothing when no listener is attached.
/// </summary>
public static class Telemetry
{
    public const string Name = "GolfAssist";
    public static readonly string Version = typeof(Telemetry).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public static readonly ActivitySource Source = new(Name, Version);
    public static readonly Meter Meter = new(Name, Version);

    /// <summary>Answers served, tagged mode (no-llm|llm|llm-fallback|llm-unavailable) and verdict (passed|fell_back).</summary>
    public static readonly Counter<long> Answers = Meter.CreateCounter<long>("golfassist.answers", "{answer}", "Answers served");
    /// <summary>End-to-end answer time inside AnswerService (retrieval + model + guard).</summary>
    public static readonly Histogram<double> AnswerDuration = Meter.CreateHistogram<double>("golfassist.answer.duration", "ms", "Answer latency");
    public static readonly Histogram<double> RetrievalDuration = Meter.CreateHistogram<double>("golfassist.retrieval.duration", "ms", "Retrieval latency");
    public static readonly Histogram<double> ModelDuration = Meter.CreateHistogram<double>("golfassist.model.duration", "ms", "Chat model call latency");
    /// <summary>Guard violations by kind (fee|url|citation). A fee violation here is an invented fee that was BLOCKED.</summary>
    public static readonly Counter<long> GuardViolations = Meter.CreateCounter<long>("golfassist.guard.violations", "{violation}", "Groundedness guard violations (blocked)");
    /// <summary>Answers that reached the client containing a £ figure not in re-checked sources. SLO target: 0. Should be impossible.</summary>
    public static readonly Counter<long> InventedFeesServed = Meter.CreateCounter<long>("golfassist.invented_fees.served", "{fee}", "Invented fees that reached a client");
    public static readonly Counter<long> Unknowns = Meter.CreateCounter<long>("golfassist.answers.unknown", "{answer}", "Answers that said unknown (abstained)");
    public static readonly Counter<long> InputTokens = Meter.CreateCounter<long>("golfassist.model.tokens.input", "{token}", "Model input tokens");
    public static readonly Counter<long> OutputTokens = Meter.CreateCounter<long>("golfassist.model.tokens.output", "{token}", "Model output tokens");
    /// <summary>Estimated model cost in GBP per answer (price per 1M tokens from config; 0 for local models).</summary>
    public static readonly Histogram<double> AnswerCostGbp = Meter.CreateHistogram<double>("golfassist.answer.cost", "GBP", "Estimated model cost per answer");
    public static readonly Counter<long> ModelErrors = Meter.CreateCounter<long>("golfassist.model.errors", "{error}", "Chat model failures (answer fell back to grounded mode)");
    public static readonly Counter<long> FactCheckProposals = Meter.CreateCounter<long>("golfassist.factcheck.proposals", "{proposal}", "Fact-check proposals created");

    /// <summary>Current W3C trace id, or a fresh random one when no tracer is listening (so every answer still has an id).</summary>
    public static string TraceId() => Activity.Current?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString();
}

/// <summary>Token usage and the estimated cost for one answer. All zero in no-LLM mode.</summary>
public sealed record AnswerUsage(long InputTokens, long OutputTokens, decimal EstimatedCostGbp)
{
    public static readonly AnswerUsage None = new(0, 0, 0m);
}

/// <summary>GBP per 1M tokens, from config (GolfAssist:Ai:PriceGbpPer1MInput/Output). Local models default to 0.</summary>
public sealed record ModelPrice(decimal InputPer1M, decimal OutputPer1M)
{
    public static readonly ModelPrice Free = new(0m, 0m);
    /// <summary>Global Standard gpt-4.1-mini, UK South Retail API GBP, checked 26 Nov 2026 (£0.300741 / £1.2030 per 1M in/out).</summary>
    public static readonly ModelPrice AzureGpt41MiniGlobal = new(0.3007m, 1.2030m);

    public decimal Cost(long input, long output) => Math.Round((input * InputPer1M + output * OutputPer1M) / 1_000_000m, 6);

    /// <summary>
    /// Price table (GolfAssist:Ai:PriceTable), keyed by chat model id, e.g. "gpt-4.1-mini". Used when the single
    /// PriceGbpPer1MInput/Output values are not set, so switching provider or model picks the right price.
    /// </summary>
    public static ModelPrice FromConfig(AiOptions ai, string? model = null)
    {
        if (!(ai.PriceGbpPer1MInput > 0 || ai.PriceGbpPer1MOutput > 0) && model != null)
        {
            var hit = ai.PriceTable.FirstOrDefault(kv => string.Equals(kv.Key, model, StringComparison.OrdinalIgnoreCase));
            if (hit.Value != null) return new ModelPrice(hit.Value.InputPer1M, hit.Value.OutputPer1M);
        }
        if (ai.PriceGbpPer1MInput > 0 || ai.PriceGbpPer1MOutput > 0)
            return new ModelPrice(ai.PriceGbpPer1MInput, ai.PriceGbpPer1MOutput);
        if (ai.AzureLive && string.Equals(ai.ChatProvider, "AzureOpenAI", StringComparison.OrdinalIgnoreCase))
            return AzureGpt41MiniGlobal;
        return Free;
    }
}
