using GolfAssist.Core.Messaging;
using GolfAssist.Core.Rag;
using GolfAssist.Core;
using Microsoft.Extensions.Options;

namespace GolfAssist.Api;

public sealed record AskRequest(string? Question, string? Mode);
public sealed record AskApiResponse(string AnswerId, AskResponse Response);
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
