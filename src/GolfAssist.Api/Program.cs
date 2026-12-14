using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GolfAssist.Api;
using GolfAssist.Core;
using GolfAssist.Core.Data;
using GolfAssist.Core.Events;
using GolfAssist.Core.Messaging;
using GolfAssist.Core.Rag;
using GolfAssist.Core.Observability;
using GolfAssist.Core.Reports;
using GolfAssist.Core.Search;
using GolfAssist.Mcp;
using GolfAssist.Providers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

GolfAssist.Core.EnvFile.LoadLocal();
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
builder.Services.AddSingleton<RequestGate>();
builder.Services.AddSingleton<GolfAssist.Api.ListingAskService>();
builder.Services.AddSingleton<GolfAssist.Api.TripPlanService>();
builder.Services.AddSingleton<PublicRequestGate>();
static string RetryText(int secs) => secs <= 120 ? $"{secs} seconds" : secs < 7200 ? $"{(secs + 59) / 60} minutes" : $"{(secs + 3599) / 3600} hours";
static bool Limited(HttpContext ctx) => !PublicView.IsPublic(ctx) && (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/mcp"));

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
// Ops views: noindex and hardening headers always. With GolfAssist:Ops:PublicReadOnly on, the six exact read-only GET paths in
// PublicView are marked public here (own per-IP and global per-minute budget, short public cache) and skip the login below.
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path;
    if (!(p.StartsWithSegments("/ops") || p.StartsWithSegments("/dashboard") || p.StartsWithSegments("/api/activity") || p.StartsWithSegments("/admin")))
    {
        await next();
        return;
    }
    PublicView.AddViewHeaders(ctx.Response);
    var ops = ctx.RequestServices.GetRequiredService<IOptionsMonitor<GolfAssistOptions>>().CurrentValue.Ops;
    if (!ops.PublicReadOnly || !PublicView.Matches(ctx.Request))
    {
        ctx.Response.Headers.CacheControl = "no-store";
        await next();
        return;
    }
    var gate = ctx.RequestServices.GetRequiredService<PublicRequestGate>().Gate;
    if (!gate.TryAcquire(PublicView.ClientKey(ctx), Math.Max(1, ops.PublicPerIpPerMinute), Math.Max(1, ops.PublicGlobalPerMinute), 60, out var secs))
    {
        ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        ctx.Response.Headers.RetryAfter = secs.ToString();
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsJsonAsync(new ApiError("rate_limited", $"Rate limit reached. Please try again in {RetryText(secs)}."));
        return;
    }
    ctx.Items[PublicView.ItemKey] = true;
    ctx.Response.OnStarting(() =>
    {
        ctx.Response.Headers.CacheControl = ctx.Response.StatusCode == StatusCodes.Status200OK ? "public, max-age=15" : "no-store";
        return Task.CompletedTask;
    });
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

// HTTP MCP auth. Empty token: open, so local stdio-style clients keep working. A set token is required on every /mcp call.
app.Use(async (ctx, next) =>
{
    if (!ctx.Request.Path.StartsWithSegments("/mcp")) { await next(); return; }
    var token = ctx.RequestServices.GetRequiredService<IOptionsMonitor<GolfAssistOptions>>().CurrentValue.Mcp.Token;
    if (string.IsNullOrEmpty(token)) { await next(); return; }
    var given = ctx.Request.Headers["X-Mcp-Token"].ToString();
    if (given.Length == 0 && ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        given = ctx.Request.Headers.Authorization.ToString()["Bearer ".Length..].Trim();
    if (given.Length == token.Length && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(given)))
    {
        await next();
        return;
    }
    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
    await ctx.Response.WriteAsJsonAsync(new ApiError("mcp_auth", "HTTP MCP needs the configured token."));
});

// Per-IP limit, one shared eval-run budget (a new X-Eval-Run id does not get a fresh budget), and a global cap.
// /healthz, /ops and /dashboard are not limited. 429 Retry-After is the seconds still left in the window.
app.Use(async (ctx, next) =>
{
    if (!Limited(ctx)) { await next(); return; }
    var o = ctx.RequestServices.GetRequiredService<IOptionsMonitor<GolfAssistOptions>>().CurrentValue.RateLimit;
    var eval = ctx.Items.ContainsKey(EvalRun.ItemKey);
    var local = eval ? "eval" : "ip:" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown");
    var localLimit = eval ? Math.Max(1, o.EvalPerDay) : o.PerIpPerDay;
    var gate = ctx.RequestServices.GetRequiredService<RequestGate>();
    if (!gate.TryAcquire(local, localLimit, o.GlobalPerDay, o.WindowSeconds, out var secs))
    {
        ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        ctx.Response.Headers.RetryAfter = secs.ToString();
        await ctx.Response.WriteAsJsonAsync(new ApiError("rate_limited", $"Rate limit reached. Please try again in {RetryText(secs)}."));
        return;
    }
    await next();
});

// When GolfAssist:Private:Token is set, /api, /mcp and /hooks need X-GolfAssist-Token (or the same value as a bearer token). /healthz stays public for probes.
app.Use(async (ctx, next) =>
{
    var opts = ctx.RequestServices.GetRequiredService<IOptionsMonitor<GolfAssistOptions>>().CurrentValue;
    var token = opts.Private.Token;
    var p = ctx.Request.Path;
    var guarded = p.StartsWithSegments("/api") || p.StartsWithSegments("/mcp") || p.StartsWithSegments("/hooks");
    if (!guarded || string.IsNullOrEmpty(token) || PublicView.IsPublic(ctx)) { await next(); return; }
    if (TokenMatches(ctx, token, "X-GolfAssist-Token")) { await next(); return; }
    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
    await ctx.Response.WriteAsJsonAsync(new ApiError("private_access_required", "This API is private. Send X-GolfAssist-Token."));
});

// /ops, /dashboard and the activity API need a login before they are reachable. The admin token is the login.
app.Use(async (ctx, next) =>
{
    var opts = ctx.RequestServices.GetRequiredService<IOptionsMonitor<GolfAssistOptions>>().CurrentValue;
    var p = ctx.Request.Path;
    var guarded = p.StartsWithSegments("/ops") || p.StartsWithSegments("/dashboard") || p.StartsWithSegments("/api/activity");
    if (!guarded || !opts.Ops.RequireLogin || p.StartsWithSegments("/ops/login") || PublicView.IsPublic(ctx)) { await next(); return; }
    if (AdminTokenMatches(ctx, opts.Admin.Token)) { await next(); return; }
    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
    if (WantsHtml(ctx)) await ctx.Response.WriteAsync(OpsLoginPage());
    else await ctx.Response.WriteAsJsonAsync(new ApiError("login_required", "This page needs an admin login. POST the token to /ops/login or send X-Admin-Token."));
});

app.MapGet("/healthz", (CourseStore s, CourseIndex i, AnswerService a, IOptionsMonitor<GolfAssistOptions> o) => Results.Ok(new
{
    status = o.CurrentValue.KillSwitch ? "paused" : "ok", courses = s.Courses.Count, indexed = i.Count, data_generated_on = s.Meta.GeneratedOn,
    interface_version = ApiInfo.InterfaceVersion, interface_revision = ApiInfo.InterfaceRevision, data_sha256 = s.DataSha256,
    prompt_version = a.Prompt.Version, prompt_sha256 = a.Prompt.Sha256, prompt_versions_available = PromptRegistry.Versions.Select(v => v.Version), eval_budget_per_day = o.CurrentValue.RateLimit.EvalPerDay,
    eval_token_required = true, eval_budget_enabled = !string.IsNullOrEmpty(o.CurrentValue.RateLimit.EvalToken) && o.CurrentValue.RateLimit.EvalPerDay > 0,
    untrusted_fields_removed = s.UntrustedFieldsRemoved, service_version = ApiInfo.ServiceVersion, kill_switch = o.CurrentValue.KillSwitch,
    chat_model = a.ChatModelId, modes = a.ChatModelId == null ? new[] { "no-llm" } : new[] { "no-llm", "llm" },
    azure_live = o.CurrentValue.Ai.AzureLive, azure_chat = o.CurrentValue.Ai.ChatProvider, azure_embeddings = o.CurrentValue.Ai.EmbeddingProvider,
    mcp_auth_required = !string.IsNullOrEmpty(o.CurrentValue.Mcp.Token), ops_login_required = o.CurrentValue.Ops.RequireLogin,
    ops_public_read_only = o.CurrentValue.Ops.PublicReadOnly,
    private_access_required = !string.IsNullOrEmpty(o.CurrentValue.Private.Token),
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
async Task<IResult> ListingAsk(string id, GolfAssist.Api.ListingAskRequest req, GolfAssist.Api.ListingAskService svc, CancellationToken ct)
{
    if (svc.Error is not null) return Results.Json(new ApiError("not_configured", svc.Error), statusCode: StatusCodes.Status503ServiceUnavailable);
    if (id.Length > 12 || !svc.Has(id)) return Results.NotFound(new ApiError("not_found", "No such listing."));
    if (string.IsNullOrWhiteSpace(req.Question)) return Results.BadRequest(new ApiError("bad_request", "question is required"));
    return Results.Ok(await svc.AskAsync(id, req.Question, ct));
}
// "Ask about this course": one listing's checked facts only, every answer with its sources; no model call.
api.MapPost("/listings/{id}/ask", ListingAsk);
// Carp Directory.Engine alias (GOLF-REUSE.md): same handler, same contract.
api.MapPost("/venues/{id}/ask", ListingAsk);
// Trip planner behind /trip-planner/: why each course is listed; ranks only on hand-checked fees; no model call.
api.MapGet("/trips/plan", (GolfAssist.Api.TripPlanService svc, [FromQuery] double? lat, [FromQuery] double? lon, [FromQuery] double? r,
    [FromQuery] int? days, [FromQuery] decimal? budget, [FromQuery(Name = "base")] string? baseName) =>
{
    if (svc.Error is not null) return Results.Json(new ApiError("not_configured", svc.Error), statusCode: StatusCodes.Status503ServiceUnavailable);
    if (GolfAssist.Api.TripPlanService.Validate(lat, lon, r, days, budget, baseName) is { } err) return Results.BadRequest(new ApiError("bad_request", err));
    return Results.Ok(svc.Plan(new DirectoryKit.Trips.TripRequest(lat!.Value, lon!.Value, r ?? 20, days ?? 2, budget, baseName)));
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

// Demo ask page with the "About this answer" panel (off unless GolfAssist:Ui:AskPage = true). It only calls /api/ask.
app.MapGet("/ask", (HttpContext ctx, IOptionsMonitor<GolfAssistOptions> o, IWebHostEnvironment env) =>
{
    if (!o.CurrentValue.Ui.AskPage) return Results.NotFound();
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    return Results.File(Path.Combine(env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), "ask.html"), "text/html");
});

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
    // AI telemetry summary (14 Dec 2026): aggregates only. Behind the same /ops login; not in the public read-only list.
    app.MapGet("/ops/metrics", (AnswerService a, IOptionsMonitor<GolfAssistOptions> o) => Results.Ok(
        AiMetricsWindow.Shared.Summary(a.Prompt.Version, o.CurrentValue.Ai.ChatProvider, o.CurrentValue.Ai.AzureLive)));
    app.MapGet("/ops/metrics/view", (IWebHostEnvironment env) =>
        Results.File(Path.Combine(env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), "metrics.html"), "text/html"));
    app.MapGet("/ops/flags", (IOptionsMonitor<GolfAssistOptions> o) => Results.Ok(new
    {
        kill_switch = o.CurrentValue.KillSwitch, llm_answers = o.CurrentValue.Features.LlmAnswers, service_version = ApiInfo.ServiceVersion,
        model_timeout_seconds = o.CurrentValue.Ai.ModelTimeoutSeconds,
    }));
}
admin.MapGet("/suggestions", async (ISuggestionStore s) => Results.Ok(await s.ListAsync()));
admin.MapPost("/rate-limit/reset", (RequestGate gate) =>
{
    gate.Reset();
    return Results.Ok(new { reset = true });
});

app.MapGet("/ops/login", () => Results.Content(OpsLoginPage(), "text/html"));
app.MapPost("/ops/login", (HttpContext ctx, IOptionsMonitor<GolfAssistOptions> o) =>
{
    var token = o.CurrentValue.Admin.Token;
    var given = ctx.Request.HasFormContentType ? ctx.Request.Form["token"].ToString() : "";
    if (string.IsNullOrEmpty(token) || given.Length != token.Length
        || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(given)))
        return Results.Content(OpsLoginPage("That token was not accepted."), "text/html", statusCode: StatusCodes.Status401Unauthorized);
    ctx.Response.Cookies.Append("ga_ops", given, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/" });
    return Results.Redirect("/ops/dashboard");
});

app.MapMcp("/mcp");
app.Run();

static bool AdminTokenMatches(HttpContext ctx, string? token) =>
    TokenMatches(ctx, token, "X-Admin-Token", cookie: "ga_ops");

static bool TokenMatches(HttpContext ctx, string? token, string header, string? cookie = null)
{
    if (string.IsNullOrEmpty(token)) return false;
    var given = ctx.Request.Headers[header].ToString();
    if (given.Length == 0 && ctx.Request.Headers.Authorization.ToString() is { Length: > 7 } auth && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        given = auth["Bearer ".Length..].Trim();
    if (given.Length == 0 && cookie is not null) given = ctx.Request.Cookies[cookie] ?? "";
    return given.Length == token.Length && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(given));
}

static bool WantsHtml(HttpContext ctx) =>
    ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase)
    || ctx.Request.Path.StartsWithSegments("/ops/dashboard") || ctx.Request.Path.StartsWithSegments("/dashboard");

static string OpsLoginPage(string? error = null) =>
    "<!doctype html><meta charset=utf-8><title>Golf Assist login</title><h1>Golf Assist</h1><p>This page is not public. Enter the admin token.</p>"
    + (error == null ? "" : "<p>" + System.Net.WebUtility.HtmlEncode(error) + "</p>")
    + "<form method=post action=/ops/login><label>Token <input name=token type=password autocomplete=current-password></label> <button>Sign in</button></form>";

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
