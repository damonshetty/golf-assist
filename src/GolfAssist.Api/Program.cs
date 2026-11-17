using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using GolfAssist.Api;
using GolfAssist.Core;
using GolfAssist.Core.Data;
using GolfAssist.Core.Events;
using GolfAssist.Core.Messaging;
using GolfAssist.Core.Rag;
using GolfAssist.Core.Reports;
using GolfAssist.Core.Search;
using GolfAssist.Mcp;
using GolfAssist.Providers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
// Live flags file (kill switch, feature flags) for rollback without a redeploy. Optional; re-read on change.
// GOLFASSIST_FLAGS_FILE comes from the environment (or any config source) and points at the file.
builder.Configuration.AddJsonFile(builder.Configuration["GOLFASSIST_FLAGS_FILE"] is { Length: > 0 } ff ? Path.GetFullPath(ff) : "ops-flags.json",
    optional: true, reloadOnChange: true);
builder.Services.AddGolfAssist(builder.Configuration);
builder.AddGolfAssistTelemetry();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    o.SerializerOptions.PropertyNameCaseInsensitive = true;
});
builder.Services.AddMcpServer(o => o.ServerInfo = new() { Name = "golf-assist", Version = GolfAssist.Core.Observability.Telemetry.Version })
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<CourseTools>(GolfAssist.Core.Data.Json.Options)
    .WithTools<AskTools>(GolfAssist.Core.Data.Json.Options);
builder.Services.AddHostedService<QueueWorker>();

// Per-IP daily limit plus a global daily cap (cost guard). /healthz is never limited.
var rl = builder.Configuration.GetSection("GolfAssist:RateLimit").Get<RateLimitOptions>() ?? new RateLimitOptions();
var window = TimeSpan.FromSeconds(Math.Max(1, rl.WindowSeconds));
// Interface 1.4: each fixed window starts when its partition is first used; remembering that start lets a 429 say how
// long is really left (FixedWindowRateLimiter's own RetryAfter is the whole window).
var windowStarts = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();
FixedWindowRateLimiterOptions Window(string key, int permits)
{
    windowStarts.TryAdd(key, Environment.TickCount64);
    return new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window, QueueLimit = 0 };
}
string LocalKey(HttpContext ctx) => ctx.Items.ContainsKey(EvalRun.ItemKey) ? "eval" : "ip:" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown");
int SecondsLeft(string key)
{
    if (!windowStarts.TryGetValue(key, out var start)) return (int)window.TotalSeconds;
    var w = (long)window.TotalMilliseconds;
    var left = w - (Environment.TickCount64 - start) % w;
    return (int)Math.Ceiling(left / 1000.0) + 1; // +1: replenishment runs on a 100 ms timer
}
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
        // Eval runs (X-Eval-Run with a valid X-Eval-Token, interface 1.4) use their own budget instead of the per-IP limit.
        PartitionedRateLimiter.Create<HttpContext, string>(ctx => !Limited(ctx) ? RateLimitPartition.GetNoLimiter("free")
            : ctx.Items.ContainsKey(EvalRun.ItemKey)
                ? RateLimitPartition.GetFixedWindowLimiter("eval", k => Window(k, Math.Max(1, rl.EvalPerDay)))
                : RateLimitPartition.GetFixedWindowLimiter(LocalKey(ctx), k => Window(k, rl.PerIpPerDay))),
        PartitionedRateLimiter.Create<HttpContext, string>(ctx => Limited(ctx)
            ? RateLimitPartition.GetFixedWindowLimiter("global", k => Window(k, rl.GlobalPerDay))
            : RateLimitPartition.GetNoLimiter("free")));
    o.OnRejected = async (ctx, ct) =>
    {
        // Retry-After and the message give the time left until the limiting window resets (the later of this client's
        // window and the global one, so a retry after it is not refused again by the same window).
        var secs = Math.Clamp(Math.Max(SecondsLeft(LocalKey(ctx.HttpContext)), SecondsLeft("global")), 1, (int)window.TotalSeconds);
        ctx.HttpContext.Response.Headers.RetryAfter = secs.ToString();
        await ctx.HttpContext.Response.WriteAsJsonAsync(new ApiError("rate_limited", $"Rate limit reached. Please try again in {RetryText(secs)}."), ct);
    };
});
static string RetryText(int secs) => secs <= 120 ? $"{secs} seconds" : secs < 7200 ? $"{(secs + 59) / 60} minutes" : $"{(secs + 3599) / 3600} hours";
static bool Limited(HttpContext ctx) => ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/mcp");

var app = builder.Build();
await app.Services.WarmUpGolfAssistAsync();

// Every response carries the W3C trace id so an evaluator can join a result to its trace and logs.
app.Use(async (ctx, next) =>
{
    var traceId = GolfAssist.Core.Observability.Telemetry.TraceId();
    ctx.Items["trace_id"] = traceId;
    ctx.Response.Headers["X-Trace-Id"] = traceId;
    ctx.Response.Headers["X-GolfAssist-Version"] = ApiInfo.ServiceVersion;
    var rlo = ctx.RequestServices.GetRequiredService<IOptionsMonitor<GolfAssistOptions>>().CurrentValue.RateLimit;
    if (EvalRun.From(ctx.Request.Headers, rlo) is { } run)
    {
        ctx.Items[EvalRun.ItemKey] = run;
        ctx.Response.Headers[EvalRun.Header] = run;
        Activity.Current?.SetTag("golfassist.eval_run", run);
    }
    await next();
});
var opsEnabled = app.Services.GetRequiredService<IOptionsMonitor<GolfAssistOptions>>().CurrentValue.Ops.Enabled;
if (opsEnabled) app.UseSloRecording();

// Kill switch: read live from configuration on every request.
app.Use(async (ctx, next) =>
{
    var opts = ctx.RequestServices.GetRequiredService<IOptionsMonitor<GolfAssistOptions>>().CurrentValue;
    var p = ctx.Request.Path;
    if (opts.KillSwitch && (p.StartsWithSegments("/api") || p.StartsWithSegments("/mcp") || p.StartsWithSegments("/hooks")))
    {
        ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        ctx.Response.Headers.RetryAfter = "300";
        ctx.Items["slo.mode"] = "kill_switch";
        await ctx.Response.WriteAsJsonAsync(new ApiError("kill_switch", "The assistant is paused. Please use the directory search."));
        return;
    }
    await next();
});
app.UseRateLimiter();

app.MapGet("/healthz", (CourseStore s, CourseIndex i, AnswerService a, IOptionsMonitor<GolfAssistOptions> o) => Results.Ok(new
{
    status = o.CurrentValue.KillSwitch ? "paused" : "ok", courses = s.Courses.Count, indexed = i.Count, data_generated_on = s.Meta.GeneratedOn,
    interface_version = ApiInfo.InterfaceVersion, interface_revision = ApiInfo.InterfaceRevision, data_sha256 = s.DataSha256,
    prompt_version = AnswerCodes.PromptVersion, eval_budget_per_day = o.CurrentValue.RateLimit.EvalPerDay,
    eval_token_required = true, eval_budget_enabled = !string.IsNullOrEmpty(o.CurrentValue.RateLimit.EvalToken) && o.CurrentValue.RateLimit.EvalPerDay > 0,
    untrusted_fields_removed = s.UntrustedFieldsRemoved, service_version = ApiInfo.ServiceVersion, kill_switch = o.CurrentValue.KillSwitch,
    chat_model = a.ChatModelId, modes = a.ChatModelId == null ? new[] { "no-llm" } : new[] { "no-llm", "llm" },
}));

var api = app.MapGroup("/api");
api.MapGet("/search", async (CourseSearchService search, IEventStream events,
    [FromQuery] string? location, [FromQuery(Name = "radius_miles")] double? radiusMiles, [FromQuery] int? holes,
    [FromQuery(Name = "max_fee")] decimal? maxFee, [FromQuery(Name = "visitor_friendly")] bool? visitorFriendly,
    [FromQuery(Name = "course_type")] string? courseType, [FromQuery] string? sort, [FromQuery] int? limit) =>
{
    if (holes is not (null or 9 or 18)) return Results.BadRequest(new { error = "holes must be 9 or 18" });
    if (location is { Length: > 60 }) return Results.BadRequest(new { error = "location is too long" });
    if (maxFee is < 0) return Results.BadRequest(new { error = "max_fee must be positive" });
    var sw = Stopwatch.StartNew();
    var r = search.Search(new SearchQuery
    {
        Location = location, RadiusMiles = radiusMiles ?? 15, Holes = holes, MaxFee = maxFee, VisitorFriendly = visitorFriendly,
        CourseType = courseType, Sort = sort, Limit = limit ?? 20,
    });
    await Publish(events, EventKinds.Search, location, sw.Elapsed.TotalMilliseconds, r.Results.Count, null, null, null);
    return Results.Ok(r);
});
api.MapGet("/courses/{id:int}", (int id, CourseStore s) => s.Get(id) is { } c ? Results.Ok(CourseTools.ToDetail(c)) : Results.NotFound());
api.MapGet("/counties", (CourseSearchService s) => Results.Ok(s.Counties()));
api.MapPost("/ask", async (AskRequest req, AnswerService answers, IEventStream events, IServiceProvider sp, HttpContext http,
    IOptionsMonitor<GolfAssistOptions> flags, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.Question)) return Results.BadRequest(new ApiError("bad_request", "question is required"));
    if (req.Mode is not (null or "" or "no-llm" or "grounded" or "llm")) return Results.BadRequest(new ApiError("bad_request", "mode must be no-llm, grounded or llm"));
    var mode = string.Equals(req.Mode, "llm", StringComparison.OrdinalIgnoreCase) && sp.GetService<IChatClient>() != null
        && flags.CurrentValue.Features.LlmAnswers ? AnswerMode.Llm : AnswerMode.NoLlm;
    var sw = Stopwatch.StartNew();
    var evalRun = http.Items[EvalRun.ItemKey] as string;
    var r = await answers.AskAsync(req.Question, mode, ct, evalRun);
    r = r with { TraceId = http.Items["trace_id"] as string ?? r.TraceId };
    var id = Guid.NewGuid().ToString("n");
    http.Items["slo.mode"] = r.Mode;
    http.Items["slo.verdict"] = r.GuardVerdict;
    http.Items["slo.abstained"] = r.Abstained;
    http.Items["slo.invented"] = answers.InventedFeesIn(r);
    if (evalRun == null) // eval runs are kept out of the activity stream / analytics
        await Publish(events, EventKinds.Ask, req.Question, sw.Elapsed.TotalMilliseconds, r.Citations.Count, r.Mode, null, id);
    return Results.Ok(new AskApiResponse(id, r) { TraceId = http.Items["trace_id"] as string ?? "" });
});
api.MapPost("/feedback", async (FeedbackRequest req, IEventStream events) =>
{
    if (req.Rating is not (1 or -1) || string.IsNullOrWhiteSpace(req.AnswerId) || req.AnswerId.Length > 64)
        return Results.BadRequest(new { error = "rating must be 1 or -1 with an answer_id" });
    await Publish(events, EventKinds.Rating, null, 0, 0, null, req.Rating, req.AnswerId);
    return Results.Accepted();
});

// Activity dashboard (off unless GolfAssist:Events:Enabled = true; demos only)
app.MapGet("/api/activity/aggregates", (IEventStream s, IEventReader r, TimeProvider t, [FromQuery] int? hours) =>
    !s.Enabled ? Results.NotFound() : Results.Ok(ActivityAggregator.Compute(r.Since(t.GetUtcNow().AddDays(-2)), t.GetUtcNow(), Math.Clamp(hours ?? 24, 1, 48))));
app.MapGet("/dashboard", (IEventStream s, IWebHostEnvironment env) =>
    !s.Enabled ? Results.NotFound() : Results.File(Path.Combine(env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), "dashboard.html"), "text/html"));

// WordPress webhooks (HMAC-signed). Off when GolfAssist:Hooks:Secret is empty.
app.MapPost("/hooks/course-changed", async (HttpRequest http, IMessageQueue q, IOptionsMonitor<GolfAssistOptions> o) =>
{
    var (ok, body, err) = await ReadSigned(http, o.CurrentValue.Hooks.Secret);
    if (!ok) return err!;
    var evt = JsonSerializer.Deserialize<CourseChanged>(body, Json.Options);
    if (evt is null || evt.CourseId <= 0) return Results.BadRequest(new { error = "course_id is required" });
    await q.SendAsync(QueueNames.Reindex, JsonSerializer.Serialize(evt, Json.Options), $"{evt.CourseId}:{evt.Modified}");
    return Results.Accepted();
});
app.MapPost("/hooks/report-change", async (HttpRequest http, IMessageQueue q, CourseStore store, IOptionsMonitor<GolfAssistOptions> o) =>
{
    var (ok, body, err) = await ReadSigned(http, o.CurrentValue.Hooks.Secret);
    if (!ok) return err!;
    var rep = JsonSerializer.Deserialize<ChangeReport>(body, Json.Options);
    if (rep is null || string.IsNullOrWhiteSpace(rep.ReportId) || rep.ReportId.Length > 64 || store.Get(rep.CourseId) is null)
        return Results.BadRequest(new { error = "report_id and a published course_id are required" });
    await q.SendAsync(QueueNames.ReportChange, JsonSerializer.Serialize(rep, Json.Options), "report:" + rep.ReportId);
    return Results.Accepted();
});

// Admin (X-Admin-Token). Off when GolfAssist:Admin:Token is empty.
var admin = app.MapGroup("/admin").AddEndpointFilter(async (ctx, next) =>
{
    var token = ctx.HttpContext.RequestServices.GetRequiredService<IOptionsMonitor<GolfAssistOptions>>().CurrentValue.Admin.Token;
    var given = ctx.HttpContext.Request.Headers["X-Admin-Token"].ToString();
    if (string.IsNullOrEmpty(token)) return Results.NotFound();
    return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(given)) ? await next(ctx) : Results.Unauthorized();
});
admin.MapGet("/queues", async (IMessageQueue q) =>
{
    var list = new List<object>();
    foreach (var n in QueueNames.All)
        list.Add(new { queue = n, pending = await q.PendingCountAsync(n), dead_letters = (await q.PeekDeadLettersAsync(n)).Count });
    return Results.Ok(list);
});
admin.MapGet("/dead-letters", async (IMessageQueue q, [FromQuery] string queue) =>
    QueueNames.All.Contains(queue) ? Results.Ok(await q.PeekDeadLettersAsync(queue)) : Results.BadRequest(new { error = "unknown queue" }));
admin.MapPost("/dead-letters/replay", async (IMessageQueue q, [FromQuery] string queue, [FromQuery] string? id) =>
    QueueNames.All.Contains(queue) ? Results.Ok(new { replayed = await q.ReplayDeadLettersAsync(queue, id) }) : Results.BadRequest(new { error = "unknown queue" }));
// Ops (aggregate numbers only: no question text, no IPs). Not rate limited and not paused, so it works during incidents.
if (opsEnabled)
{
    app.MapGet("/ops/slo", (SloMonitor m, [FromQuery] int? minutes) => Results.Ok(m.Report(TimeSpan.FromMinutes(Math.Clamp(minutes ?? 60, 1, 60 * 24 * 28)))));
    app.MapGet("/ops/alerts", (AlertEvaluator a) => { a.EvaluateNow(); return Results.Ok(a.Current); });
    app.MapGet("/ops/dashboard", (IWebHostEnvironment env) =>
        Results.File(Path.Combine(env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), "ops.html"), "text/html"));
    app.MapGet("/ops/flags", (IOptionsMonitor<GolfAssistOptions> o) => Results.Ok(new
    {
        kill_switch = o.CurrentValue.KillSwitch, llm_answers = o.CurrentValue.Features.LlmAnswers, service_version = ApiInfo.ServiceVersion,
        model_timeout_seconds = o.CurrentValue.Ai.ModelTimeoutSeconds,
    }));
}
admin.MapGet("/suggestions", async (ISuggestionStore s) => Results.Ok(await s.ListAsync()));

app.MapMcp("/mcp");
app.Run();

static async Task Publish(IEventStream s, string kind, string? text, double ms, int n, string? mode, int? rating, string? answerId)
{
    if (!s.Enabled) return;
    try { await s.PublishAsync(new GolfAssist.Core.Events.ActivityEvent(DateTimeOffset.UtcNow, kind, Anonymiser.Scrub(text), Math.Round(ms, 1), n, mode, rating, answerId)); }
    catch { /* activity streaming must never break a visitor's request */ }
}

static async Task<(bool Ok, string Body, IResult? Error)> ReadSigned(HttpRequest http, string? secret)
{
    if (string.IsNullOrEmpty(secret)) return (false, "", Results.NotFound());
    if (http.ContentLength > 16_384) return (false, "", Results.StatusCode(StatusCodes.Status413PayloadTooLarge));
    using var reader = new StreamReader(http.Body);
    var body = await reader.ReadToEndAsync();
    return WebhookSignature.Verify(secret, body, http.Headers[WebhookSignature.Header])
        ? (true, body, null) : (false, "", Results.Unauthorized());
}

public partial class Program;
