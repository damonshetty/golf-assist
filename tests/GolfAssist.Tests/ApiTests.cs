using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GolfAssist.Core.Messaging;
using GolfAssist.Providers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.AI;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GolfAssist.Tests;

public class ApiTests
{
    private static WebApplicationFactory<Program> App(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Messaging:RunWorkers"] = "false",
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
    public async Task Health_and_search()
    {
        using var app = App();
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/healthz")).StatusCode);
        var json = await c.GetFromJsonAsync<JsonElement>("/api/search?location=Wigan&holes=9&max_fee=20");
        Assert.Equal("Poulton Park Golf Club", json.GetProperty("results")[0].GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/search?holes=7")).StatusCode);
    }

    [Fact]
    public async Task Ask_returns_grounded_answer_with_citations()
    {
        using var app = App();
        var r = await app.CreateClient().PostAsJsonAsync("/api/ask", new { question = "How much is Launceston Golf Club?" });
        var json = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("£28", json.GetProperty("response").GetProperty("answer").GetString());
        Assert.True(json.GetProperty("response").GetProperty("guard").GetProperty("passed").GetBoolean());
    }

    [Fact]
    public async Task Per_ip_daily_limit_returns_429()
    {
        using var app = App(new() { ["GolfAssist:RateLimit:PerIpPerDay"] = "3" });
        var c = app.CreateClient();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/counties")).StatusCode);
        var r = await c.GetAsync("/api/counties");
        Assert.Equal(HttpStatusCode.TooManyRequests, r.StatusCode);
        Assert.True(r.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/healthz")).StatusCode); // health is never limited
    }

    [Fact]
    public async Task Kill_switch_returns_503()
    {
        using var app = App(new() { ["GolfAssist:KillSwitch"] = "true" });
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await c.GetAsync("/api/counties")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await c.PostAsync("/mcp", new StringContent("{}"))).StatusCode);
    }

    [Fact]
    public async Task Hooks_need_a_valid_signature_and_queue_the_reindex()
    {
        using var app = App(new() { ["GolfAssist:Hooks:Secret"] = "test-secret" });
        var c = app.CreateClient();
        var body = """{"course_id":19356,"modified":"2026-11-16T10:00:00"}""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/hooks/course-changed", new StringContent(body, Encoding.UTF8, "application/json"))).StatusCode);
        var req = new HttpRequestMessage(HttpMethod.Post, "/hooks/course-changed") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add(WebhookSignature.Header, WebhookSignature.Compute("test-secret", body));
        Assert.Equal(HttpStatusCode.Accepted, (await c.SendAsync(req)).StatusCode);
        Assert.Equal(1, await app.Services.GetRequiredService<IMessageQueue>().PendingCountAsync(QueueNames.Reindex));
    }

    [Fact]
    public async Task Hooks_and_admin_are_off_without_secrets()
    {
        using var app = App();
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync("/hooks/course-changed", new StringContent("{}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/admin/suggestions")).StatusCode);
    }

    [Fact]
    public async Task Admin_lists_and_replays_dead_letters()
    {
        using var app = App(new() { ["GolfAssist:Admin:Token"] = "admin-test", ["GolfAssist:Messaging:MaxDeliveryCount"] = "1" });
        var q = app.Services.GetRequiredService<IMessageQueue>();
        await q.SendAsync(QueueNames.Reindex, "not json", "bad-1");
        await app.Services.GetRequiredService<QueueProcessor>().DrainOnceAsync(QueueNames.Reindex);
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/admin/dead-letters?queue=course-reindex")).StatusCode);
        c.DefaultRequestHeaders.Add("X-Admin-Token", "admin-test");
        var dead = await c.GetFromJsonAsync<JsonElement>("/admin/dead-letters?queue=course-reindex");
        Assert.Equal("bad-1", dead[0].GetProperty("id").GetString());
        var replay = await (await c.PostAsync("/admin/dead-letters/replay?queue=course-reindex&id=bad-1", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, replay.GetProperty("replayed").GetInt32());
    }

    [Fact]
    public async Task Activity_dashboard_is_off_by_default_and_on_for_demos()
    {
        using (var off = App())
        {
            var c = off.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/activity/aggregates")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/dashboard")).StatusCode);
        }
        using var on = App(new() { ["GolfAssist:Events:Enabled"] = "true", ["GolfAssist:Admin:Token"] = "admin-test" });
        var d = on.CreateClient();
        d.DefaultRequestHeaders.Add("X-Admin-Token", "admin-test");
        var ask = await (await d.PostAsJsonAsync("/api/ask", new { question = "links courses in Fife" })).Content.ReadFromJsonAsync<JsonElement>();
        await d.PostAsJsonAsync("/api/feedback", new { answer_id = ask.GetProperty("answer_id").GetString(), rating = 1 });
        var agg = await d.GetFromJsonAsync<JsonElement>("/api/activity/aggregates");
        Assert.Equal(1, agg.GetProperty("ratings_up").GetInt32());
        Assert.True(agg.GetProperty("latency_p50_ms").GetDouble() >= 0);
        Assert.Equal(HttpStatusCode.OK, (await d.GetAsync("/dashboard")).StatusCode);
    }

    [Fact]
    public async Task Mcp_over_http_lists_the_three_tools()
    {
        using var app = App();
        var c = app.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        var text = await (await c.SendAsync(req)).Content.ReadAsStringAsync();
        foreach (var t in new[] { "search_courses", "get_course", "list_counties" }) Assert.Contains(t, text);
    }

    [Fact]
    public void Azure_openai_mock_starts_without_a_key_and_live_mode_refuses_until_allowed()
    {
        var mock = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Ai:ChatProvider"] = "AzureOpenAI",
            ["GolfAssist:Ai:EmbeddingProvider"] = "AzureOpenAI",
        }).Build();
        var sp = new ServiceCollection().AddGolfAssist(mock).BuildServiceProvider();
        var chat = sp.GetRequiredService<IChatClient>();
        Assert.Contains("azure-openai-mock", chat.GetService<ChatClientMetadata>()!.ProviderName, StringComparison.OrdinalIgnoreCase);
        var live = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Ai:ChatProvider"] = "AzureOpenAI",
            ["GolfAssist:Ai:AzureLive"] = "true",
        }).Build();
        Assert.Throws<AzureNotEnabledException>(() => new ServiceCollection().AddGolfAssist(live));
    }

    [Theory]
    [InlineData("GolfAssist:Messaging:Provider", "AzureServiceBus")]
    [InlineData("GolfAssist:Ai:VectorStore", "AzureAISearch")]
    public void Azure_providers_refuse_to_start_in_phase_0(string key, string value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath, [key] = value,
        }).Build();
        Assert.Throws<AzureNotEnabledException>(() => new ServiceCollection().AddGolfAssist(config));
    }

    [Fact]
    public void Event_hubs_refuses_to_start_in_phase_0()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath, ["GolfAssist:Events:Enabled"] = "true", ["GolfAssist:Events:Provider"] = "AzureEventHubs",
        }).Build();
        Assert.Throws<AzureNotEnabledException>(() => new ServiceCollection().AddGolfAssist(config));
    }
}
