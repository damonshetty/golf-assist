using Microsoft.Extensions.AI;
using System.Net.Http.Json;
using System.Text.Json;
using GolfAssist.Api;
using GolfAssist.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace GolfAssist.Tests;

public class OpsTests
{
    private sealed class Monitor(GolfAssistOptions o) : IOptionsMonitor<GolfAssistOptions>
    {
        public GolfAssistOptions CurrentValue => o;
        public GolfAssistOptions Get(string? name) => o;
        public IDisposable? OnChange(Action<GolfAssistOptions, string?> listener) => null;
    }

    private static (SloMonitor, AlertEvaluator, FakeTimeProvider) Make()
    {
        var t = new FakeTimeProvider(DateTimeOffset.Parse("2026-11-16T12:00:00Z"));
        var o = new Monitor(new GolfAssistOptions());
        var m = new SloMonitor(o, t);
        return (m, new AlertEvaluator(m, o, t, NullLogger<AlertEvaluator>.Instance), t);
    }

    private static RequestSample Ask(double ms, string mode = "no-llm", int status = 200, int invented = 0, string verdict = "passed") =>
        new(default, "ask", status, ms, mode, verdict, false, invented);

    [Fact]
    public void Slo_report_computes_availability_latency_and_budget()
    {
        var (m, _, _) = Make();
        for (var i = 1; i <= 100; i++) m.Record(Ask(i));          // p95 = 95 ms
        m.Record(Ask(5, status: 500));                           // 1 error in 101 counted
        m.Record(new RequestSample(default, "ask", 429, 1, null, null, false, 0)); // refusals do not count
        m.Record(new RequestSample(default, "ask", 503, 1, "kill_switch", null, false, 0));
        var r = m.Report(TimeSpan.FromMinutes(60));
        Assert.Equal(103, r.Requests);
        Assert.Equal(101, r.CountedForAvailability);
        Assert.Equal(1, r.RateLimited);
        Assert.Equal(1, r.KillSwitched);
        Assert.Equal(Math.Round(100.0 / 101, 5), r.Availability.Value);
        Assert.False(r.Availability.Met);                         // 99.01% < 99.5%
        Assert.True(r.Availability.ErrorBudgetRemaining < 0);    // budget blown
        Assert.Equal(95, r.AskP95Grounded.Value);
        Assert.True(r.InventedFeesServed.Met);
    }

    [Fact]
    public void Window_excludes_old_samples()
    {
        var (m, _, t) = Make();
        m.Record(Ask(10, status: 500));
        t.Advance(TimeSpan.FromMinutes(10));
        m.Record(Ask(10));
        Assert.Equal(1, m.Report(TimeSpan.FromMinutes(5)).Requests);
        Assert.Equal(1.0, m.Report(TimeSpan.FromMinutes(5)).Availability.Value);
    }

    [Fact]
    public void Alerts_fire_and_resolve()
    {
        var (m, a, t) = Make();
        a.EvaluateNow();
        Assert.All(a.Current, x => Assert.False(x.Firing));
        for (var i = 0; i < 4; i++) m.Record(Ask(60_000, "llm-unavailable"));
        m.Record(Ask(40, invented: 1));
        a.EvaluateNow();
        Assert.True(a.Current.Single(x => x.Name == "model_unavailable").Firing);
        Assert.True(a.Current.Single(x => x.Name == "invented_fee_served").Firing);
        Assert.True(a.Current.Single(x => x.Name == "ask_latency_p95").Firing);
        t.Advance(TimeSpan.FromMinutes(6));
        a.EvaluateNow();
        Assert.All(a.Current, x => Assert.False(x.Firing));
    }

    [Fact]
    public void Slow_llm_asks_are_not_diluted_by_fast_grounded_asks()
    {
        // Regression for drill 2: 3 slow llm asks among 600 fast grounded asks went unnoticed
        // when p95 was computed over all asks together.
        var (m, a, _) = Make();
        for (var i = 0; i < 600; i++) m.Record(Ask(3, "grounded"));
        for (var i = 0; i < 3; i++) m.Record(Ask(18_000, "llm"));
        a.EvaluateNow();
        Assert.True(a.Current.Single(x => x.Name == "ask_latency_p95").Firing);
    }

    private static WebApplicationFactory<Program> App(Dictionary<string, string?> extra)
    {
        var settings = new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Messaging:RunWorkers"] = "false",
        };
        foreach (var kv in extra) settings[kv.Key] = kv.Value;
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            foreach (var kv in settings) b.UseSetting(kv.Key, kv.Value);
        });
    }

    [Fact]
    public async Task Feature_flag_turns_the_model_off_and_dead_model_degrades_to_grounded()
    {
        var dead = new Dictionary<string, string?> { ["GolfAssist:Ai:ChatProvider"] = "Ollama", ["GolfAssist:Ai:OllamaEndpoint"] = "http://127.0.0.1:9" };
        using (var app = App(dead))
        {
            var j = await (await app.CreateClient().PostAsJsonAsync("/api/ask", new { question = "How much is Launceston Golf Club?", mode = "llm" })).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("llm-unavailable", j.GetProperty("mode").GetString());   // model down: still answers, grounded
            Assert.Contains("£28", j.GetProperty("response").GetProperty("answer").GetString());
        }
        using (var app = App(new(dead) { ["GolfAssist:Features:LlmAnswers"] = "false", ["GolfAssist:Admin:Token"] = "admin-test" }))
        {
            var c = app.CreateClient();
            c.DefaultRequestHeaders.Add("X-Admin-Token", "admin-test");
            var j = await (await c.PostAsJsonAsync("/api/ask", new { question = "How much is Launceston Golf Club?", mode = "llm" })).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("no-llm", j.GetProperty("mode").GetString());           // flag off: the model is never called
            var slo = await c.GetFromJsonAsync<JsonElement>("/ops/slo?minutes=5");
            Assert.Equal(1, slo.GetProperty("requests").GetInt32());
            Assert.Equal(1.0, slo.GetProperty("groundedness").GetProperty("value").GetDouble());
            var flags = await c.GetFromJsonAsync<JsonElement>("/ops/flags");
            Assert.False(flags.GetProperty("llm_answers").GetBoolean());
            var alerts = await c.GetFromJsonAsync<JsonElement>("/ops/alerts");
            Assert.Equal(5, alerts.GetArrayLength());
        }
    }

    [Fact]
    public async Task Flags_file_flips_the_kill_switch_live()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ga-flags-{Guid.NewGuid():n}.json");
        File.WriteAllText(file, """{"GolfAssist":{"KillSwitch":false}}""");
        try
        {
            using var app = App(new() { ["GOLFASSIST_FLAGS_FILE"] = file });
            var c = app.CreateClient();
            Assert.Equal(System.Net.HttpStatusCode.OK, (await c.GetAsync("/api/counties")).StatusCode);
            File.WriteAllText(file, """{"GolfAssist":{"KillSwitch":true}}""");
            var paused = false;
            for (var i = 0; i < 50 && !paused; i++) { await Task.Delay(100); paused = (await c.GetAsync("/api/counties")).StatusCode == System.Net.HttpStatusCode.ServiceUnavailable; }
            Assert.True(paused);
        }
        finally { File.Delete(file); }
    }
}

public class CircuitBreakerTests
{
    private sealed class Flaky : Microsoft.Extensions.AI.IChatClient
    {
        public bool Down = true;
        public int Calls;
        public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Down ? throw new HttpRequestException("down") : Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.Assistant, "ok")));
        }
        public IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task Opens_after_three_failures_fails_fast_then_recovers()
    {
        var t = new FakeTimeProvider(DateTimeOffset.Parse("2026-11-17T00:00:00Z"));
        var inner = new Flaky();
        var b = new GolfAssist.Providers.CircuitBreakerChatClient(inner, 3, TimeSpan.FromSeconds(30), t);
        for (var i = 0; i < 3; i++) await Assert.ThrowsAsync<HttpRequestException>(() => b.GetResponseAsync("hi"));
        Assert.Equal("open", b.State);
        await Assert.ThrowsAsync<GolfAssist.Providers.ModelCircuitOpenException>(() => b.GetResponseAsync("hi"));
        Assert.Equal(3, inner.Calls); // fail fast: the backend was not called
        t.Advance(TimeSpan.FromSeconds(31));
        inner.Down = false;
        Assert.Equal("ok", (await b.GetResponseAsync("hi")).Text); // half-open trial succeeds
        Assert.Equal("closed", b.State);
    }
}
