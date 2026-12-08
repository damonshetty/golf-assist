using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GolfAssist.Core.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace GolfAssist.Tests;

/// <summary>GolfAssist:Ops:PublicReadOnly: the showcase view opens, nothing else does, and nothing sensitive leaks.</summary>
public class PublicReadOnlyTests
{
    private const string AdminToken = "admin-test-token-5a1c";
    private const string PrivateToken = "private-test-token-9d2e";
    private const string McpToken = "mcp-test-token-3b7f";
    private const string HookSecret = "hook-test-secret-6c4d";

    private static readonly string[] PublicPaths =
        ["/dashboard", "/ops/dashboard", "/api/activity/aggregates", "/ops/slo", "/ops/alerts", "/ops/flags"];

    private static WebApplicationFactory<Program> App(bool publicView = true, Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Messaging:RunWorkers"] = "false",
            ["GolfAssist:Events:Enabled"] = "true",
            ["GolfAssist:Admin:Token"] = AdminToken,
            ["GolfAssist:Private:Token"] = PrivateToken,
            ["GolfAssist:Mcp:Token"] = McpToken,
            ["GolfAssist:Hooks:Secret"] = HookSecret,
            ["GolfAssist:Ops:RequireLogin"] = "true",
            ["GolfAssist:Ops:PublicReadOnly"] = publicView ? "true" : "false",
        };
        foreach (var kv in extra ?? []) settings[kv.Key] = kv.Value;
        foreach (var kv in settings) Environment.SetEnvironmentVariable(kv.Key.Replace(":", "__"), null);
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            foreach (var kv in settings) b.UseSetting(kv.Key, kv.Value);
        });
    }

    [Fact]
    public async Task Public_view_is_off_by_default()
    {
        using var app = App(publicView: false);
        var c = app.CreateClient();
        foreach (var p in PublicPaths)
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(p)).StatusCode);
        var health = await c.GetFromJsonAsync<JsonElement>("/healthz");
        Assert.False(health.GetProperty("ops_public_read_only").GetBoolean());
    }

    [Fact]
    public async Task Public_gets_are_200_without_a_token_with_noindex_and_cache_headers()
    {
        using var app = App();
        var c = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        foreach (var p in PublicPaths)
        {
            var r = await c.GetAsync(p);
            Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p} -> {(int)r.StatusCode}");
            Assert.Contains("noindex", r.Headers.GetValues("X-Robots-Tag").Single());
            Assert.Equal("public, max-age=15", r.Headers.CacheControl?.ToString());
            Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Contains("frame-ancestors 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
            Assert.False(r.Headers.Contains("Set-Cookie"));
        }
        var health = await c.GetFromJsonAsync<JsonElement>("/healthz");
        Assert.True(health.GetProperty("ops_public_read_only").GetBoolean());
        Assert.Equal("1.8", health.GetProperty("interface_revision").GetString());
    }

    [Fact]
    public async Task Admin_posts_and_the_visitor_api_stay_locked()
    {
        using var app = App();
        var c = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        async Task Locked(HttpRequestMessage req)
        {
            var r = await c.SendAsync(req);
            Assert.True(r.StatusCode == HttpStatusCode.Unauthorized, $"{req.Method} {req.RequestUri} -> {(int)r.StatusCode}");
            Assert.NotEqual("public, max-age=15", r.Headers.CacheControl?.ToString());
        }
        HttpRequestMessage Get(string u) => new(HttpMethod.Get, u);
        HttpRequestMessage Post(string u, string body = "{}") => new(HttpMethod.Post, u) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        await Locked(Get("/admin/queues"));
        await Locked(Get("/admin/dead-letters?queue=course-reindex"));
        await Locked(Get("/admin/suggestions"));
        await Locked(Post("/admin/dead-letters/replay?queue=course-reindex"));
        await Locked(Post("/admin/rate-limit/reset"));
        await Locked(Post("/api/ask", """{"question":"9-hole courses near Wigan"}"""));
        await Locked(Post("/api/feedback", """{"answer_id":"x","rating":1}"""));
        await Locked(Get("/api/search?location=Wigan"));
        await Locked(Get("/api/courses/1"));
        await Locked(Post("/mcp", """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}"""));
        await Locked(Post("/hooks/course-changed", """{"course_id":1}"""));
        await Locked(Post("/hooks/report-change", """{"report_id":"r","course_id":1}"""));
        // Only the exact GET paths open: other methods, prefixes and neighbours stay behind the login.
        foreach (var p in PublicPaths) await Locked(Post(p));
        await Locked(new HttpRequestMessage(HttpMethod.Head, "/dashboard"));
        await Locked(new HttpRequestMessage(HttpMethod.Delete, "/ops/flags"));
        await Locked(Get("/dashboard/"));
        await Locked(Get("/dashboard/x"));
        await Locked(Get("/ops/slo/x"));
        await Locked(Get("/ops"));
        await Locked(Get("/ops/anything"));
        await Locked(Get("/api/activity"));
        await Locked(Get("/api/activity/events"));
        await Locked(Get("/api/activity/aggregates/raw"));
    }

    [Fact]
    public async Task Nothing_in_the_public_view_is_accepted_as_a_credential()
    {
        using var app = App();
        var c = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        // Wrong token, the private token, the login cookie name with a guess: all still 401 on /admin.
        foreach (var (h, v) in new[] { ("X-Admin-Token", "wrong"), ("X-Admin-Token", PrivateToken), ("Authorization", "Bearer " + PrivateToken), ("Cookie", "ga_ops=wrong") })
        {
            var req = new HttpRequestMessage(HttpMethod.Get, "/admin/queues");
            req.Headers.TryAddWithoutValidation(h, v);
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(req)).StatusCode);
        }
        // Reading the public view sets no cookie and so cannot unlock anything afterwards.
        var jar = app.CreateClient();
        foreach (var p in PublicPaths) await jar.GetAsync(p);
        Assert.Equal(HttpStatusCode.Unauthorized, (await jar.GetAsync("/admin/queues")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await jar.PostAsync("/admin/rate-limit/reset", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await jar.GetAsync("/ops/anything")).StatusCode);
        // The admin token still works where it always did.
        var admin = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        admin.DefaultRequestHeaders.Add("X-Admin-Token", AdminToken);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/admin/queues")).StatusCode);
    }

    [Fact]
    public async Task Public_bodies_and_headers_carry_no_question_text_ips_user_agents_or_secrets()
    {
        const string qCanary = "CANARYQ7f3a zebra-pelican";
        const string uaCanary = "CanaryAgent/91.4";
        const string ipCanary = "203.0.113.77";
        const string answerCanary = "CANARYANS1d9e";
        using var app = App();
        // Seed the event ring directly with canary text and answer id, as a visitor's search/ask/rating would.
        var events = app.Services.GetRequiredService<IEventStream>();
        var now = DateTimeOffset.UtcNow;
        await events.PublishAsync(new ActivityEvent(now, EventKinds.Ask, qCanary, 12.5, 2, "no-llm", null, answerCanary));
        await events.PublishAsync(new ActivityEvent(now, EventKinds.Search, qCanary + " search", 3.1, 4, null, null, null));
        await events.PublishAsync(new ActivityEvent(now, EventKinds.Rating, null, 0, 0, null, 1, answerCanary));
        // And through the real visitor path, with a forwarded IP and a user agent.
        var visitor = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        visitor.DefaultRequestHeaders.Add("X-GolfAssist-Token", PrivateToken);
        visitor.DefaultRequestHeaders.Add("X-Forwarded-For", ipCanary);
        visitor.DefaultRequestHeaders.UserAgent.ParseAdd(uaCanary);
        var ask = await visitor.PostAsJsonAsync("/api/ask", new { question = "links courses in Fife " + qCanary });
        Assert.Equal(HttpStatusCode.OK, ask.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/search?location=Wigan&holes=9")).StatusCode);

        var forbidden = new[]
        {
            "CANARYQ", "zebra", "pelican", "Fife", "Wigan", answerCanary, uaCanary, "CanaryAgent", ipCanary, "127.0.0.1", "::1",
            AdminToken, PrivateToken, McpToken, HookSecret, "token", "secret", "password", "api_key", "apikey", "connection",
            "InstrumentationKey", "Bearer", "azurecontainerapps", "openai.azure", "localhost", "endpoint", "user_agent", "\"ip\"", "\"text\"",
            "question\":", "answer_id",
        };
        var c = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        c.DefaultRequestHeaders.UserAgent.ParseAdd(uaCanary);
        c.DefaultRequestHeaders.Add("X-Forwarded-For", ipCanary);
        foreach (var p in new[] { "/api/activity/aggregates", "/api/activity/aggregates?hours=48", "/ops/slo", "/ops/slo?minutes=40320", "/ops/alerts", "/ops/flags" })
        {
            var r = await c.GetAsync(p);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var body = await r.Content.ReadAsStringAsync();
            var headers = string.Join("\n", r.Headers.Concat(r.Content.Headers).Select(h => h.Key + ": " + string.Join(",", h.Value)));
            foreach (var f in forbidden)
            {
                Assert.False(body.Contains(f, StringComparison.OrdinalIgnoreCase), $"{p} body contains '{f}'");
                Assert.False(headers.Contains(f, StringComparison.OrdinalIgnoreCase) && f is not ("token" or "connection"), $"{p} headers contain '{f}'");
            }
        }
        // The aggregates still count the seeded and the real traffic.
        var agg = await c.GetFromJsonAsync<JsonElement>("/api/activity/aggregates");
        Assert.True(agg.GetProperty("questions_per_hour").EnumerateArray().Sum(h => h.GetProperty("questions").GetInt32()) >= 4);
        Assert.Equal(1, agg.GetProperty("ratings_up").GetInt32());
        // Field allow-lists: a new field on a public endpoint must be audited before it ships.
        Assert.Equal(["current_model", "events", "fallbacks", "from", "latency_p50_ms", "latency_p95_ms", "questions_by_model", "questions_per_hour", "rating_ratio", "ratings_down", "ratings_up", "to"],
            agg.EnumerateObject().Select(x => x.Name).Order().ToArray());
        foreach (var row in agg.GetProperty("questions_by_model").EnumerateArray())
            Assert.Equal(["model_id", "questions"], row.EnumerateObject().Select(x => x.Name).Order().ToArray());
        var flags = await c.GetFromJsonAsync<JsonElement>("/ops/flags");
        Assert.Equal(["kill_switch", "llm_answers", "model_timeout_seconds", "service_version"], flags.EnumerateObject().Select(x => x.Name).Order().ToArray());
        var slo = await c.GetFromJsonAsync<JsonElement>("/ops/slo");
        Assert.Equal(["abstention_rate", "ask_p95_grounded", "ask_p95_llm", "at", "availability", "counted_for_availability", "groundedness", "invented_fees_served",
            "kill_switched", "llm_fallback_rate", "rate_limited", "requests", "search_p95_ms", "window_minutes"], slo.EnumerateObject().Select(x => x.Name).Order().ToArray());
        foreach (var a in (await c.GetFromJsonAsync<JsonElement>("/ops/alerts")).EnumerateArray())
            Assert.Equal(["condition", "firing", "name", "runbook", "severity", "since", "value"], a.EnumerateObject().Select(x => x.Name).Order().ToArray());
        // The HTML pages are static files: no canary either.
        foreach (var p in new[] { "/dashboard", "/ops/dashboard" })
        {
            var html = await c.GetStringAsync(p);
            Assert.DoesNotContain("CANARY", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(ipCanary, html);
            Assert.Contains("noindex", html);
        }
    }

    [Fact]
    public async Task Public_view_has_its_own_rate_limit_and_never_spends_the_visitor_budget()
    {
        using var app = App(extra: new()
        {
            ["GolfAssist:Ops:PublicPerIpPerMinute"] = "3", ["GolfAssist:Ops:PublicGlobalPerMinute"] = "5",
            ["GolfAssist:RateLimit:PerIpPerDay"] = "2",
        });
        var c = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/activity/aggregates")).StatusCode);
        var limited = await c.GetAsync("/ops/flags");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(int.Parse(limited.Headers.GetValues("Retry-After").Single()) is > 0 and <= 60);
        Assert.Equal("no-store", limited.Headers.CacheControl?.ToString());
        // Another client address gets its own bucket, up to the global cap.
        var other = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        other.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.9");
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/ops/flags")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/ops/flags")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await other.GetAsync("/ops/flags")).StatusCode); // global 5 reached
        // The visitor /api budget (2 per IP per day) is untouched by the five public reads.
        var visitor = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        visitor.DefaultRequestHeaders.Add("X-GolfAssist-Token", PrivateToken);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/search?location=Wigan&holes=9")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/search?location=Wigan&holes=9")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await visitor.GetAsync("/api/search?location=Wigan&holes=9")).StatusCode);
    }

    [Fact]
    public async Task Public_reads_stay_out_of_the_slo_window()
    {
        using var app = App();
        var c = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        for (var i = 0; i < 5; i++) await c.GetAsync("/api/activity/aggregates");
        var slo = await c.GetFromJsonAsync<JsonElement>("/ops/slo");
        Assert.Equal(0, slo.GetProperty("requests").GetInt32());
    }
}

public class EventTextRetentionTests
{
    [Fact]
    public async Task Local_events_can_drop_question_text_and_keep_the_counts()
    {
        var s = new LocalEventStream(100, null, storeText: false);
        await s.PublishAsync(new ActivityEvent(DateTimeOffset.UtcNow, EventKinds.Ask, "links courses in Fife", 10, 1, "no-llm", null, "a1"));
        var e = Assert.Single(s.Since(DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.Null(e.Text);
        Assert.Equal(EventKinds.Ask, e.Kind);
        var kept = new LocalEventStream(100);
        await kept.PublishAsync(new ActivityEvent(DateTimeOffset.UtcNow, EventKinds.Ask, "links courses in Fife", 10, 1, "no-llm", null, "a1"));
        Assert.Equal("links courses in Fife", Assert.Single(kept.Since(DateTimeOffset.UtcNow.AddMinutes(-1))).Text);
    }
}
