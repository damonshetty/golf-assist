using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using GolfAssist.Core;
using GolfAssist.Core.Observability;
using GolfAssist.Core.Rag;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.AI;

namespace GolfAssist.Tests;

/// <summary>Contract tests for docs/eval-interface.md (interface v1). Carp Directory's eval suite depends on these fields.</summary>
public class InterfaceTests
{
    private static WebApplicationFactory<Program> App(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Messaging:RunWorkers"] = "false",
        };
        foreach (var kv in extra ?? []) settings[kv.Key] = kv.Value;
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            foreach (var kv in settings) b.UseSetting(kv.Key, kv.Value);
        });
    }

    [Fact]
    public async Task Ask_response_has_the_v1_evaluation_fields()
    {
        using var app = App();
        var r = await app.CreateClient().PostAsJsonAsync("/api/ask", new { question = "How much is Launceston Golf Club?" });
        var j = await r.Content.ReadFromJsonAsync<JsonElement>();
        var trace = j.GetProperty("trace_id").GetString()!;
        Assert.Matches("^[0-9a-f]{32}$", trace);
        Assert.Equal(trace, r.Headers.GetValues("X-Trace-Id").Single());
        Assert.Equal("1", j.GetProperty("interface_version").GetString());
        Assert.False(string.IsNullOrEmpty(j.GetProperty("service_version").GetString()));
        Assert.Matches("^[0-9a-f]{32}$", j.GetProperty("answer_id").GetString()!);
        Assert.Equal("no-llm", j.GetProperty("mode").GetString());
        Assert.Equal(AnswerService.GroundedModelId, j.GetProperty("model_id").GetString());
        Assert.Equal("passed", j.GetProperty("guard_verdict").GetString());
        Assert.False(j.GetProperty("abstained").GetBoolean());
        Assert.True(j.GetProperty("latency_ms").GetDouble() >= 0);
        Assert.Equal(0, j.GetProperty("usage").GetProperty("input_tokens").GetInt64());
        var resp = j.GetProperty("response");
        Assert.Contains("£28", resp.GetProperty("answer").GetString());
        var cite = resp.GetProperty("citations")[0];
        Assert.Equal(18874, cite.GetProperty("course_id").GetInt32());
        Assert.StartsWith("http", cite.GetProperty("listing_url").GetString());
        Assert.StartsWith("https://www.launcestongolfclub.co.uk", cite.GetProperty("official_url").GetString());
        Assert.True(resp.GetProperty("guard").GetProperty("passed").GetBoolean());
    }

    [Fact]
    public async Task Unknown_question_is_flagged_as_abstained()
    {
        using var app = App();
        var j = await (await app.CreateClient().PostAsJsonAsync("/api/ask", new { question = "Is Launceston Golf Club open on Christmas Day?" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(j.GetProperty("abstained").GetBoolean());
        Assert.Contains("Unknown", j.GetProperty("response").GetProperty("answer").GetString());
    }

    [Fact]
    public async Task Grounded_alias_and_bad_mode()
    {
        using var app = App();
        var c = app.CreateClient();
        var ok = await c.PostAsJsonAsync("/api/ask", new { question = "9-hole courses near Wigan under £20", mode = "grounded" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("no-llm", (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mode").GetString());
        var bad = await c.PostAsJsonAsync("/api/ask", new { question = "x", mode = "creative" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("bad_request", (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Kill_switch_and_rate_limit_have_stable_codes()
    {
        using (var app = App(new() { ["GolfAssist:KillSwitch"] = "true" }))
        {
            var c = app.CreateClient();
            var r = await c.PostAsJsonAsync("/api/ask", new { question = "hello" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            Assert.Equal("kill_switch", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.True(r.Headers.Contains("Retry-After"));
            var h = await c.GetFromJsonAsync<JsonElement>("/healthz");
            Assert.Equal("paused", h.GetProperty("status").GetString());
            Assert.True(h.GetProperty("kill_switch").GetBoolean());
        }
        using (var app = App(new() { ["GolfAssist:RateLimit:PerIpPerDay"] = "1" }))
        {
            var c = app.CreateClient();
            await c.GetAsync("/api/counties");
            var r = await c.GetAsync("/api/counties");
            Assert.Equal(HttpStatusCode.TooManyRequests, r.StatusCode);
            Assert.Equal("rate_limited", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Healthz_reports_versions_and_modes()
    {
        using var app = App();
        var h = await app.CreateClient().GetFromJsonAsync<JsonElement>("/healthz");
        Assert.Equal("ok", h.GetProperty("status").GetString());
        Assert.Equal("1", h.GetProperty("interface_version").GetString());
        Assert.Equal(JsonValueKind.Null, h.GetProperty("chat_model").ValueKind);
        Assert.Equal("no-llm", h.GetProperty("modes")[0].GetString());
    }

    [Fact]
    public async Task Llm_answer_reports_model_id_tokens_and_cost()
    {
        var s = SampleData.Instance.Value;
        var store = GolfAssist.Core.Data.CourseStore.Load(s.CoursesPath);
        var geo = new GolfAssist.Core.Geo.LocalGeocoder(store, s.GeoPath);
        var index = new CourseIndex(new GolfAssist.Core.Rag.Local.HashingEmbeddingGenerator(), new GolfAssist.Core.Rag.Local.InMemoryVectorStore());
        await index.BuildAsync(store.Courses);
        var chat = new UsageChat("""{"answer":"Launceston Golf Club: £28 for 18 holes.","citations":[18874]}""");
        var a = new AnswerService(store, new GolfAssist.Core.Search.CourseSearchService(store, geo), index, new QueryParser(store, geo), chat,
            price: new ModelPrice(0.30m, 1.20m));
        var r = await a.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);
        Assert.Equal("llm", r.Mode);
        Assert.Equal("fake:fake-model-1", r.ModelId);
        Assert.Equal(1000, r.Usage.InputTokens);
        Assert.Equal(100, r.Usage.OutputTokens);
        Assert.Equal(0.00042m, r.Usage.EstimatedCostGbp); // (1000*0.30 + 100*1.20)/1e6
        Assert.Equal("passed", r.GuardVerdict);

        var liar = new UsageChat("""{"answer":"Launceston Golf Club: £12 for 18 holes.","citations":[18874]}""");
        var b = new AnswerService(store, new GolfAssist.Core.Search.CourseSearchService(store, geo), index, new QueryParser(store, geo), liar);
        var r2 = await b.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);
        Assert.Equal("fell_back", r2.GuardVerdict);
        Assert.Equal("llm-fallback", r2.Mode);
        Assert.DoesNotContain("£12", r2.Answer);
    }

    [Fact]
    public async Task Mcp_ask_tool_answers_with_citations()
    {
        using var app = App();
        var c = app.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"ask","arguments":{"question":"How much is Launceston Golf Club?"}}}""",
                System.Text.Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        var text = await (await c.SendAsync(req)).Content.ReadAsStringAsync();
        Assert.Contains("guard_verdict", text);
        Assert.Contains("18874", text);
        Assert.True(text.Contains("£28") || text.Contains("\\u00A328"), text);
    }

    [Fact]
    public void Model_price_maths()
    {
        Assert.Equal(0m, ModelPrice.Free.Cost(1_000_000, 1_000_000));
        Assert.Equal(1.5m, new ModelPrice(1m, 0.5m).Cost(1_000_000, 1_000_000));
        Assert.Equal(ModelPrice.AzureGpt41MiniGlobal, ModelPrice.FromConfig(new AiOptions { AzureLive = true, ChatProvider = "AzureOpenAI" }));
        Assert.Equal(ModelPrice.Free, ModelPrice.FromConfig(new AiOptions()));
        Assert.Equal(new ModelPrice(0.3m, 1.2m), ModelPrice.FromConfig(new AiOptions { AzureLive = true, ChatProvider = "AzureOpenAI", PriceGbpPer1MInput = 0.3m, PriceGbpPer1MOutput = 1.2m }));
        Assert.Equal(0.000421m, ModelPrice.AzureGpt41MiniGlobal.Cost(1000, 100)); // (1000*0.3007 + 100*1.2030)/1e6
        Assert.Equal(ModelPrice.AzureClaudeHaiku55Global, ModelPrice.FromConfig(new AiOptions { AzureLive = true, ChatProvider = "AzureFoundryClaude" }));
        Assert.Equal(0.000090m, ModelPrice.AzureClaudeHaiku55Global.Cost(900, 60)); // (900*0.0752 + 60*0.3759)/1e6
    }

    private sealed class UsageChat(string reply) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)) { Usage = new UsageDetails { InputTokenCount = 1000, OutputTokenCount = 100 } });
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("Fake", null, "fake-model-1") : null;
        public void Dispose() { }
    }
}
