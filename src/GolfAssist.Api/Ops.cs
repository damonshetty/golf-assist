using System.Collections.Concurrent;
using Azure.Monitor.OpenTelemetry.Exporter;
using System.Diagnostics;
using GolfAssist.Core;
using GolfAssist.Core.Observability;
using GolfAssist.Providers;
using Microsoft.Extensions.Options;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace GolfAssist.Api;

/// <summary>One served request, as the SLO monitor sees it. No question text, no IPs.</summary>
public sealed record RequestSample(DateTimeOffset At, string Route, int Status, double Ms, string? Mode, string? Verdict, bool Abstained, int InventedFees);

/// <summary>
/// In-process SLO monitor: a bounded ring of recent requests, from which /ops/slo computes the SLIs and the alert
/// evaluator decides what is firing. The same SLIs are computed in Azure from App Insights (infra/monitoring.tf);
/// this lets the failure drill measure detection locally with no cloud.
/// </summary>
public sealed class SloMonitor(IOptionsMonitor<GolfAssistOptions> options, TimeProvider time)
{
    private readonly ConcurrentQueue<RequestSample> _ring = new();

    public void Record(RequestSample s)
    {
        _ring.Enqueue(s with { At = time.GetUtcNow() });
        while (_ring.Count > Math.Max(100, options.CurrentValue.Ops.WindowRequests)) _ring.TryDequeue(out _);
    }

    public IReadOnlyList<RequestSample> Since(TimeSpan window)
    {
        var from = time.GetUtcNow() - window;
        return _ring.Where(r => r.At >= from).ToList();
    }

    public SloReport Report(TimeSpan window)
    {
        var o = options.CurrentValue.Ops;
        var all = Since(window);
        // Kill-switch 503s and 429s are deliberate refusals, reported separately, not counted as unavailability.
        var counted = all.Where(r => r.Status is not 429 && !(r.Status == 503 && r.Mode == "kill_switch")).ToList();
        var good = counted.Count(r => r.Status < 500);
        var asks = all.Where(r => r.Route == "ask" && r.Status == 200).ToList();
        // Grounded = asked for no-llm. LLM-mode = asked for llm, whatever was served (a hung model shows up here, not in grounded).
        var grounded = asks.Where(r => r.Mode is not ("llm" or "llm-unavailable" or "llm-fallback")).Select(r => r.Ms).ToList();
        var llm = asks.Where(r => r.Mode is "llm" or "llm-unavailable" or "llm-fallback").Select(r => r.Ms).ToList();
        var availability = counted.Count == 0 ? 1.0 : (double)good / counted.Count;
        var invented = asks.Sum(r => r.InventedFees);
        var groundedness = asks.Count == 0 ? 1.0 : (double)asks.Count(r => r.Verdict is "passed" or "fell_back" && r.InventedFees == 0) / asks.Count;
        var llmAsked = asks.Count(r => r.Mode is "llm" or "llm-fallback" or "llm-unavailable");
        var budget = 1 - o.AvailabilityTarget;
        return new SloReport(
            time.GetUtcNow(), (int)window.TotalMinutes, all.Count, counted.Count,
            all.Count(r => r.Status == 429), all.Count(r => r.Status == 503 && r.Mode == "kill_switch"),
            new Sli("availability", Math.Round(availability, 5), o.AvailabilityTarget, availability >= o.AvailabilityTarget,
                ErrorBudgetRemaining: budget <= 0 ? 0 : Math.Round(1 - (1 - availability) / budget, 4)),
            new Sli("ask_p95_ms_grounded", P(grounded, 0.95), o.AskP95TargetMs, grounded.Count == 0 || P(grounded, 0.95) <= o.AskP95TargetMs),
            new Sli("ask_p95_ms_llm", P(llm, 0.95), o.LlmAskP95TargetMs, llm.Count == 0 || P(llm, 0.95) <= o.LlmAskP95TargetMs),
            new Sli("groundedness", Math.Round(groundedness, 5), 1.0, groundedness >= 1.0),
            new Sli("invented_fees_served", invented, 0, invented == 0),
            new Sli("llm_fallback_rate", llmAsked == 0 ? 0 : Math.Round((double)asks.Count(r => r.Mode is "llm-fallback" or "llm-unavailable") / llmAsked, 4), 0.10,
                llmAsked == 0 || (double)asks.Count(r => r.Mode is "llm-fallback" or "llm-unavailable") / llmAsked <= 0.10),
            new Sli("abstention_rate", asks.Count == 0 ? 0 : Math.Round((double)asks.Count(r => r.Abstained) / asks.Count, 4), null, true),
            P(all.Where(r => r.Route == "search").Select(r => r.Ms).ToList(), 0.95));
    }

    public static double P(IReadOnlyList<double> xs, double q)
    {
        if (xs.Count == 0) return 0;
        var s = xs.OrderBy(x => x).ToList();
        return Math.Round(s[Math.Clamp((int)Math.Ceiling(q * s.Count) - 1, 0, s.Count - 1)], 1);
    }
}

public sealed record Sli(string Name, double Value, double? Target, bool Met, double? ErrorBudgetRemaining = null);
public sealed record SloReport(DateTimeOffset At, int WindowMinutes, int Requests, int CountedForAvailability, int RateLimited, int KillSwitched,
    Sli Availability, Sli AskP95Grounded, Sli AskP95Llm, Sli Groundedness, Sli InventedFeesServed, Sli LlmFallbackRate, Sli AbstentionRate, double SearchP95Ms);

public sealed record AlertState(string Name, string Severity, bool Firing, string Condition, string? Value, DateTimeOffset? Since, string Runbook);

/// <summary>
/// Local alert evaluator. Mirrors the rules in infra/monitoring.tf (Azure Monitor scheduled queries),
/// evaluated every few seconds over the in-process window. Firing/resolved transitions are logged
/// at Warning with "ALERT" so the drill can time detection.
/// </summary>
public sealed class AlertEvaluator(SloMonitor slo, IOptionsMonitor<GolfAssistOptions> options, TimeProvider time, ILogger<AlertEvaluator> log) : BackgroundService
{
    private readonly ConcurrentDictionary<string, AlertState> _state = new();
    public IReadOnlyList<AlertState> Current => _state.Values.OrderBy(a => a.Name).ToList();

    public void EvaluateNow()
    {
        var o = options.CurrentValue.Ops;
        var w5 = slo.Since(TimeSpan.FromMinutes(5));
        var asks = w5.Where(r => r.Route == "ask" && r.Status == 200).ToList();
        var counted = w5.Where(r => r.Status is not 429 && !(r.Status == 503 && r.Mode == "kill_switch")).ToList();
        var err = counted.Count == 0 ? 0 : (double)counted.Count(r => r.Status >= 500) / counted.Count;
        var llmAsked = asks.Where(r => r.Mode is "llm" or "llm-fallback" or "llm-unavailable").ToList();
        var unavailable = llmAsked.Count(r => r.Mode == "llm-unavailable");
        var p95g = SloMonitor.P(asks.Where(r => r.Mode is not ("llm" or "llm-unavailable" or "llm-fallback")).Select(r => r.Ms).ToList(), 0.95);
        var p95all = SloMonitor.P(asks.Select(r => r.Ms).ToList(), 0.95);
        var invented = asks.Sum(r => r.InventedFees);
        // Quality alert on a longer window: the small local model's normal guard-fallback rate is ~20% (load test, 16 Nov),
        // so a 5-minute window with a handful of asks is noise (drill 1 finding).
        var llm60 = slo.Since(TimeSpan.FromMinutes(60)).Where(r => r.Route == "ask" && r.Status == 200 && r.Mode is "llm" or "llm-fallback" or "llm-unavailable").ToList();
        var fellBack = llm60.Count(r => r.Verdict == "fell_back");

        Set("invented_fee_served", "sev1", invented > 0, "any answer served with a £ figure not in re-checked sources (5 min)", invented.ToString(), "docs/ops/runbook.md#invented-fee-served");
        Set("availability_burn", "sev2", counted.Count >= 20 && err > 0.02, "5xx > 2% of counted requests over 5 min (min 20 requests)", $"{err:P1} of {counted.Count}", "docs/ops/runbook.md#availability-burn");
        Set("model_unavailable", "sev3", llmAsked.Count >= 3 && (double)unavailable / llmAsked.Count > 0.2, "> 20% of llm asks served as llm-unavailable over 5 min (min 3)", $"{unavailable}/{llmAsked.Count}", "docs/ops/runbook.md#model-unavailable");
        // Per mode (drill 2 lesson): fast grounded asks outnumber llm asks ~20:1, so one p95 over all asks hid an llm-only hang.
        var nG = asks.Count(r => r.Mode != "llm" && r.Mode != "llm-unavailable" && r.Mode != "llm-fallback");
        var llmMs = asks.Where(r => r.Mode is "llm" or "llm-unavailable" or "llm-fallback").Select(r => r.Ms).ToList();
        var p95llmAll = SloMonitor.P(llmMs, 0.95);
        Set("ask_latency_p95", "sev3", (llmMs.Count >= 3 && p95llmAll > o.LlmAskP95TargetMs) || (nG >= 5 && p95g > o.AskP95TargetMs * 4),
            $"llm-mode ask p95 > {o.LlmAskP95TargetMs} ms (min 3) or grounded p95 > {o.AskP95TargetMs * 4} ms (min 5), 5 min",
            $"llm-mode {p95llmAll} ms (n={llmMs.Count}) / grounded {p95g} ms (n={nG}) / all {p95all} ms", "docs/ops/runbook.md#ask-latency");
        Set("guard_fallback_spike", "sev4", llm60.Count >= 20 && (double)fellBack / llm60.Count > 0.4, "> 40% of llm asks fell back on the guard over 60 min (min 20); ticket, not page", $"{fellBack}/{llm60.Count}", "docs/ops/runbook.md#guard-fallback-spike");
    }

    private void Set(string name, string sev, bool firing, string cond, string value, string runbook)
    {
        var now = time.GetUtcNow();
        var prev = _state.GetValueOrDefault(name);
        var since = firing ? (prev is { Firing: true } ? prev.Since : now) : null;
        _state[name] = new AlertState(name, sev, firing, cond, value, since, runbook);
        if (firing && prev is not { Firing: true }) log.LogWarning("ALERT FIRING {Alert} ({Severity}): {Value}. Runbook: {Runbook}", name, sev, value, runbook);
        if (!firing && prev is { Firing: true }) log.LogWarning("ALERT RESOLVED {Alert}: {Value}", name, value);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { EvaluateNow(); } catch (Exception ex) { log.LogError(ex, "Alert evaluation failed"); }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, options.CurrentValue.Ops.AlertEvaluationSeconds)), ct); } catch (OperationCanceledException) { }
        }
    }
}

public static class OpsExtensions
{
    /// <summary>
    /// OpenTelemetry: traces (ASP.NET Core -> GolfAssist spans -> outbound HTTP to the model), metrics (GolfAssist meter +
    /// ASP.NET Core + runtime-free defaults) and logs. Exporter by config; Azure Monitor only with AllowAzure and the
    /// APPLICATIONINSIGHTS_CONNECTION_STRING environment variable (never in a file).
    /// </summary>
    public static WebApplicationBuilder AddGolfAssistTelemetry(this WebApplicationBuilder builder)
    {
        var o = builder.Configuration.GetSection(GolfAssistOptions.Section).Get<GolfAssistOptions>() ?? new GolfAssistOptions();
        var t = o.Telemetry;
        var exporter = (t.Exporter ?? "none").ToLowerInvariant();
        if (exporter == "azuremonitor" && !o.AllowAzure) throw new AzureNotEnabledException("Azure Monitor (Application Insights) export");
        var conn = Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING");
        if (exporter == "azuremonitor" && string.IsNullOrWhiteSpace(conn))
            throw new InvalidOperationException("Telemetry:Exporter=azuremonitor needs APPLICATIONINSIGHTS_CONNECTION_STRING in the environment (Key Vault reference in Azure).");

        var resource = ResourceBuilder.CreateDefault().AddService(t.ServiceName, serviceVersion: Telemetry.Version)
            .AddAttributes([new("deployment.environment", builder.Environment.EnvironmentName)]);
        var otel = builder.Services.AddOpenTelemetry();
        otel.WithTracing(tr =>
        {
            tr.SetResourceBuilder(resource)
              .SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(Math.Clamp(t.SampleRatio, 0, 1))))
              .AddSource(Telemetry.Name)
              .AddAspNetCoreInstrumentation(a => a.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/ops"))
              .AddHttpClientInstrumentation();
            if (exporter == "console") tr.AddConsoleExporter();
            if (exporter == "file") tr.AddProcessor(new OpenTelemetry.SimpleActivityExportProcessor(new JsonFileActivityExporter(FileSink(t))));
            if (exporter == "otlp") tr.AddOtlpExporter(x => x.Endpoint = new Uri(t.OtlpEndpoint));
            if (exporter == "azuremonitor") tr.AddAzureMonitorTraceExporter(x => x.ConnectionString = conn);
        });
        otel.WithMetrics(m =>
        {
            m.SetResourceBuilder(resource).AddMeter(Telemetry.Name).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation();
            if (exporter == "file") m.AddReader(new PeriodicExportingMetricReader(new JsonFileMetricExporter(FileSink(t)), 5_000));
            if (exporter == "console") m.AddConsoleExporter((_, r) => r.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 30_000);
            if (exporter == "otlp") m.AddOtlpExporter((x, r) => { x.Endpoint = new Uri(t.OtlpEndpoint); r.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 5_000; });
            if (exporter == "azuremonitor") m.AddAzureMonitorMetricExporter(x => x.ConnectionString = conn);
        });
        if (exporter != "none")
            builder.Logging.AddOpenTelemetry(l =>
            {
                l.SetResourceBuilder(resource);
                l.IncludeFormattedMessage = true;
                l.IncludeScopes = true;
                if (exporter == "console") l.AddConsoleExporter();
                if (exporter == "otlp") l.AddOtlpExporter(x => x.Endpoint = new Uri(t.OtlpEndpoint));
                if (exporter == "azuremonitor") l.AddAzureMonitorLogExporter(x => x.ConnectionString = conn);
            });
        builder.Services.AddSingleton<SloMonitor>();
        builder.Services.AddSingleton<AlertEvaluator>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AlertEvaluator>());
        return builder;
    }

    private static JsonLinesFile? _fileSink;
    private static JsonLinesFile FileSink(TelemetryOptions t) => _fileSink ??= new JsonLinesFile(t.FilePath);

    /// <summary>Records every /api and /mcp request into the SLO monitor (status, latency, answer mode/verdict).</summary>
    public static IApplicationBuilder UseSloRecording(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var p = ctx.Request.Path;
        // The activity read-out is a view, not visitor traffic: dashboard polling stays out of the SLO window.
        var route = p.StartsWithSegments("/api/activity") ? null : p.StartsWithSegments("/api/ask") ? "ask" : p.StartsWithSegments("/api/search") ? "search" : p.StartsWithSegments("/mcp") ? "mcp"
            : p.StartsWithSegments("/api") ? "api" : null;
        if (route == null || ctx.Items.ContainsKey("eval_run")) { await next(); return; } // eval runs stay out of the SLO window
        var sw = Stopwatch.StartNew();
        var status = 500;
        try { await next(); status = ctx.Response.StatusCode; }
        finally
        {
            var mon = ctx.RequestServices.GetRequiredService<SloMonitor>();
            mon.Record(new RequestSample(DateTimeOffset.UtcNow, route, status, Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                ctx.Items["slo.mode"] as string, ctx.Items["slo.verdict"] as string, ctx.Items["slo.abstained"] is true,
                ctx.Items["slo.invented"] as int? ?? 0));
        }
    });
}
