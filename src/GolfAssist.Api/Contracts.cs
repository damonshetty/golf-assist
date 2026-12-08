using GolfAssist.Core.Messaging;
using GolfAssist.Core.Rag;
using GolfAssist.Core;
using Microsoft.Extensions.Options;

namespace GolfAssist.Api;

public sealed record AskRequest(string? Question, string? Mode);
/// <summary>
/// /api/ask response. Interface v1 (docs/eval-interface.md): fields are only ever added, never renamed or removed.
/// The top-level fields are what evaluators need without digging into <see cref="Response"/>.
/// </summary>
public sealed record AskApiResponse(string AnswerId, AskResponse Response)
{
    public string InterfaceVersion => ApiInfo.InterfaceVersion;
    public string InterfaceRevision => ApiInfo.InterfaceRevision;
    public string ServiceVersion => ApiInfo.ServiceVersion;
    public string TraceId { get; init; } = "";
    public string Mode => Response.Mode;
    public string ModelId => Response.ModelId;
    // v1.8 (additive): true when the served model text came from FallbackChatProvider.
    public bool UsedFallback => Response.UsedFallback;
    public string GuardVerdict => Response.GuardVerdict;
    public bool Abstained => Response.Abstained;
    public double LatencyMs => Response.LatencyMs;
    public GolfAssist.Core.Observability.AnswerUsage Usage => Response.Usage;
    // v1.1 (additive): mirrored from Response for convenience.
    public IReadOnlyList<int> RetrievedIds => Response.RetrievedIds;
    public IReadOnlyList<AmountEvidence> Evidence => Response.Evidence;
    public IReadOnlyList<string> UnknownCodes => Response.UnknownCodes;
    // v1.2 (additive)
    public IReadOnlyList<UnknownDetail> UnknownDetails => Response.UnknownDetails;
    // v1.3 (additive)
    public bool StaleRisk => Response.StaleRisk;
    public string? RefusalReason => Response.RefusalReason;
    public string? DataSha256 => Response.DataSha256;
    public string? DataGeneratedOn => Response.DataGeneratedOn;
    public string PromptVersion => Response.PromptVersion;
    public string? EvalRun => Response.EvalRun;
    // v1.6 (additive)
    public IReadOnlyList<string> Suggestions => Response.Suggestions;
    // v1.8 (additive): versions and the "About this answer" panel
    public string PromptSha256 => Response.PromptSha256;
    public ModelSettings? ModelSettings => Response.ModelSettings;
    public AboutAnswer? About => Response.About;
}

/// <summary>X-Eval-Run (interface v1.1): marks evaluation traffic. Echoed back, tagged on traces, kept out of the activity
/// stream and the in-process SLO window, and limited by its own daily budget (RateLimit:EvalPerDay).</summary>
public static partial class EvalRun
{
    public const string Header = "X-Eval-Run";
    public const string TokenHeader = "X-Eval-Token";
    public const string ItemKey = "eval_run";

    public static string? From(IHeaderDictionary h, GolfAssist.Core.RateLimitOptions o)
    {
        var v = h[Header].ToString();
        if (o.EvalPerDay <= 0 || v.Length == 0 || !Valid().IsMatch(v)) return null;
        // Interface 1.4: X-Eval-Run only counts (own budget instead of the per-IP limit, echoed back) with a valid
        // X-Eval-Token. With no token configured, nobody gets the eval budget: every request has the normal limits.
        if (string.IsNullOrEmpty(o.EvalToken)) return null;
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(o.EvalToken), System.Text.Encoding.UTF8.GetBytes(h[TokenHeader].ToString())))
            return null;
        return v;
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9._:-]{1,64}$")] private static partial System.Text.RegularExpressions.Regex Valid();
}

public static class ApiInfo
{
    public const string InterfaceVersion = "1";
    /// <summary>Additive revision within v1 (docs/eval-interface.md). interface_version stays "1" so v1 clients keep matching.</summary>
    public const string InterfaceRevision = "1.8";
    public static readonly string ServiceVersion = GolfAssist.Core.Observability.Telemetry.Version;
}

/// <summary>Every error body: a stable machine code plus a human message.</summary>
public sealed record ApiError(string Code, string Error);
public sealed record FeedbackRequest(string? AnswerId, int Rating);

/// <summary>Background worker for the re-index and report-change queues (in-process in Phase 0).</summary>
public sealed class QueueWorker(QueueProcessor processor, IOptionsMonitor<GolfAssistOptions> options, ILogger<QueueWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (options.CurrentValue.Messaging.RunWorkers && !options.CurrentValue.KillSwitch)
                foreach (var q in QueueNames.All)
                {
                    try
                    {
                        var r = await processor.DrainOnceAsync(q, 20, stoppingToken);
                        if (r.Completed + r.Failed > 0) log.LogInformation("{Queue}: {Ok} done, {Failed} failed", q, r.Completed, r.Failed);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested) { log.LogError(ex, "Queue worker error on {Queue}", q); }
                }
            try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); } catch (OperationCanceledException) { }
        }
    }
}
