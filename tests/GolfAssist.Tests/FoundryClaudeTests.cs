using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GolfAssist.Core;
using GolfAssist.Core.Events;
using GolfAssist.Core.Observability;
using GolfAssist.Core.Rag;
using GolfAssist.Providers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GolfAssist.Tests;

public class FoundryClaudeTests
{
    private const string Endpoint = "https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic";
    private const string Deployment = "claude-haiku-5-5";
    private const string Secret = "sk-ant-secret-SHOULD-NOT-LEAK";

    [Theory]
    [InlineData("https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic", "https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic/v1/messages")]
    [InlineData("https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic/", "https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic/v1/messages")]
    [InlineData("https://aif-shared-swedencentral-damon.services.ai.azure.com", "https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic/v1/messages")]
    [InlineData("https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic/v1/messages", "https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic/v1/messages")]
    public void Messages_url_normalises_the_Foundry_base(string input, string expected) =>
        Assert.Equal(expected, FoundryClaudeEndpoints.MessagesUrl(input));

    [Fact]
    public async Task Live_client_sends_messages_api_shape_and_maps_response_citations()
    {
        var handler = new FakeHandler
        {
            Status = HttpStatusCode.OK,
            Body = ClaudeMessage("""{"answer":"Launceston Golf Club: £28 for 18 holes.","citations":[18874]}""", 1200, 80),
        };
        using var client = new FoundryClaudeChatClient(Endpoint, Deployment, _ => Task.FromResult("api-key:" + Secret), handler);
        var messages = new[]
        {
            new ChatMessage(ChatRole.System, "Reply with JSON only."),
            new ChatMessage(ChatRole.User, "How much is Launceston Golf Club? Records: []"),
        };
        var resp = await client.GetResponseAsync(messages, new ChatOptions { MaxOutputTokens = 400 });

        Assert.Equal("https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic/v1/messages", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal(FoundryClaudeEndpoints.AnthropicVersion, handler.LastRequest.Headers.GetValues("anthropic-version").Single());
        Assert.Equal(Secret, handler.LastRequest.Headers.GetValues("x-api-key").Single());
        Assert.Null(handler.LastRequest.Headers.Authorization);

        using var req = JsonDocument.Parse(handler.LastBody!);
        var root = req.RootElement;
        Assert.Equal(Deployment, root.GetProperty("model").GetString());
        Assert.Equal(400, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal("Reply with JSON only.", root.GetProperty("system").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.Equal("user", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Contains("Launceston", root.GetProperty("messages")[0].GetProperty("content").GetString());

        Assert.Equal(1200, resp.Usage?.InputTokenCount);
        Assert.Equal(80, resp.Usage?.OutputTokenCount);
        Assert.Equal(Deployment, resp.ModelId);
        Assert.Equal(new[] { 18874 }, FoundryClaudeResponse.CitationIds(resp.Text).ToArray());
        Assert.Contains("£28", resp.Text);
    }

    [Fact]
    public async Task Entra_auth_sends_a_bearer_token_not_an_api_key_header()
    {
        var handler = new FakeHandler { Body = ClaudeMessage("""{"answer":"ok","citations":[]}""", 1, 1) };
        using var client = new FoundryClaudeChatClient(Endpoint, Deployment, _ => Task.FromResult("entra-token-value"), handler);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);
        Assert.Equal("Bearer", handler.LastRequest!.Headers.Authorization!.Scheme);
        Assert.Equal("entra-token-value", handler.LastRequest.Headers.Authorization.Parameter);
        Assert.False(handler.LastRequest.Headers.Contains("x-api-key"));
    }

    [Fact]
    public async Task Http_error_mentions_the_type_and_never_the_body_secret()
    {
        var handler = new FakeHandler
        {
            Status = HttpStatusCode.BadRequest,
            Body = """{"type":"error","error":{"type":"invalid_request_error","message":"bad key sk-ant-secret-SHOULD-NOT-LEAK"}}""",
        };
        using var client = new FoundryClaudeChatClient(Endpoint, Deployment, _ => Task.FromResult("api-key:abc"), handler);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "q")]));
        Assert.Contains("400", ex.Message);
        Assert.Contains("invalid_request_error", ex.Message);
        Assert.DoesNotContain(Secret, ex.Message);
        Assert.DoesNotContain("sk-ant", ex.Message);
    }

    [Fact]
    public async Task Cancelled_request_does_not_hang()
    {
        var handler = new FakeHandler { Delay = TimeSpan.FromSeconds(30), Body = ClaudeMessage("{}", 1, 1) };
        using var client = new FoundryClaudeChatClient(Endpoint, Deployment, _ => Task.FromResult("api-key:abc"), handler, TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "q")], cancellationToken: cts.Token));
    }

    [Fact]
    public async Task Http_timeout_surfaces_as_a_cancellation()
    {
        var handler = new FakeHandler { Delay = TimeSpan.FromSeconds(30), Body = ClaudeMessage("{}", 1, 1) };
        using var client = new FoundryClaudeChatClient(Endpoint, Deployment, _ => Task.FromResult("api-key:abc"), handler, TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "q")]));
    }

    [Fact]
    public async Task Answer_service_maps_citations_and_model_id_from_the_fake_handler()
    {
        var handler = new FakeHandler
        {
            Body = ClaudeMessage("""{"answer":"Launceston Golf Club: £28 for 18 holes.","citations":[18874]}""", 900, 60),
        };
        using var chat = new FoundryClaudeChatClient(Endpoint, Deployment, _ => Task.FromResult("api-key:abc"), handler);
        var answers = await SampleData.AnswersAsync(chat);
        var r = await answers.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);
        Assert.Equal("llm", r.Mode);
        Assert.Equal("azure-foundry-claude:claude-haiku-5-5", r.ModelId);
        Assert.Contains(r.Citations, c => c.CourseId == 18874);
        Assert.Equal(900, r.Usage.InputTokens);
        Assert.Equal(60, r.Usage.OutputTokens);
        Assert.Contains("£28", r.Answer);
        Assert.Equal("passed", r.GuardVerdict);
    }

    [Fact]
    public void Mock_starts_without_a_key_and_live_mode_refuses_until_allowed()
    {
        var mock = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Ai:ChatProvider"] = "AzureFoundryClaude",
        }).Build();
        var sp = new ServiceCollection().AddGolfAssist(mock).BuildServiceProvider();
        var chat = sp.GetRequiredService<IChatClient>();
        Assert.Equal(FoundryClaudeEndpoints.MockProviderName, chat.GetService<ChatClientMetadata>()!.ProviderName);
        Assert.Equal(Deployment, chat.GetService<ChatClientMetadata>()!.DefaultModelId);

        var live = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Ai:ChatProvider"] = "AzureFoundryClaude",
            ["GolfAssist:Ai:AzureLive"] = "true",
        }).Build();
        Assert.Throws<AzureNotEnabledException>(() => new ServiceCollection().AddGolfAssist(live));
    }

    [Fact]
    public void Live_factory_requires_the_claude_endpoint()
    {
        var o = new AiOptions { AzureLive = true, AzureClaudeEndpoint = null, AzureClaudeDeployment = Deployment };
        var ex = Assert.Throws<InvalidOperationException>(() => FoundryClaudeFactory.Chat(o));
        Assert.Contains("AzureClaudeEndpoint", ex.Message);
    }

    [Fact]
    public void Model_price_uses_haiku_rates_for_the_claude_provider()
    {
        Assert.Equal(ModelPrice.AzureClaudeHaiku55Global, ModelPrice.FromConfig(new AiOptions { AzureLive = true, ChatProvider = "AzureFoundryClaude" }));
        Assert.Equal(ModelPrice.Free, ModelPrice.FromConfig(new AiOptions { ChatProvider = "AzureFoundryClaude" }));
        Assert.Equal(0.000090m, ModelPrice.AzureClaudeHaiku55Global.Cost(900, 60)); // (900*0.0752 + 60*0.3759)/1e6
        Assert.Equal(ModelPrice.AzureGpt41MiniGlobal, ModelPrice.FromConfig(new AiOptions { AzureLive = true, ChatProvider = "AzureOpenAI" }));
    }

    [Fact]
    public void Aggregates_include_current_model_and_per_model_counts()
    {
        var now = new DateTimeOffset(2026, 11, 30, 17, 0, 0, TimeSpan.Zero);
        var events = new List<ActivityEvent>
        {
            new(now.AddMinutes(-10), EventKinds.Ask, "q1", 20, 1, "llm", null, "a", "azure-foundry-claude-mock:claude-haiku-5-5"),
            new(now.AddMinutes(-8), EventKinds.Ask, "q2", 15, 1, "llm", null, "b", "azure-foundry-claude-mock:claude-haiku-5-5"),
            new(now.AddMinutes(-5), EventKinds.Ask, "q3", 12, 1, "llm", null, "c", "azure-openai-mock:gpt-4.1-mini"),
            new(now.AddMinutes(-2), EventKinds.Search, "q4", 5, 2, null, null, null, null),
        };
        var a = ActivityAggregator.Compute(events, now, currentModel: "azure-foundry-claude-mock:claude-haiku-5-5");
        Assert.Equal("azure-foundry-claude-mock:claude-haiku-5-5", a.CurrentModel);
        Assert.Equal(3, a.QuestionsByModel!.Count);
        Assert.Equal("azure-foundry-claude-mock:claude-haiku-5-5", a.QuestionsByModel[0].ModelId);
        Assert.Equal(2, a.QuestionsByModel[0].Questions);
        Assert.Contains(a.QuestionsByModel, r => r.ModelId == "azure-openai-mock:gpt-4.1-mini" && r.Questions == 1);
        Assert.Contains(a.QuestionsByModel, r => r.ModelId == "(none)" && r.Questions == 1);
    }

    [Fact]
    public async Task Dashboard_aggregates_show_the_mock_claude_model_id_on_events()
    {
        using var app = App(new()
        {
            ["GolfAssist:Events:Enabled"] = "true",
            ["GolfAssist:Admin:Token"] = "admin-test",
            ["GolfAssist:Ai:ChatProvider"] = "AzureFoundryClaude",
            ["GolfAssist:Features:LlmAnswers"] = "true",
        });
        var d = app.CreateClient();
        d.DefaultRequestHeaders.Add("X-Admin-Token", "admin-test");
        var health = await d.GetFromJsonAsync<JsonElement>("/healthz");
        Assert.Equal("azure-foundry-claude-mock:claude-haiku-5-5", health.GetProperty("chat_model").GetString());
        Assert.Equal("AzureFoundryClaude", health.GetProperty("azure_chat").GetString());

        var ask = await (await d.PostAsJsonAsync("/api/ask", new { question = "How much is Launceston Golf Club?", mode = "llm" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("azure-foundry-claude-mock:claude-haiku-5-5", ask.GetProperty("model_id").GetString());
        var about = ask.GetProperty("about");
        Assert.Equal("azure-foundry-claude-mock:claude-haiku-5-5", about.GetProperty("model_id").GetString());
        Assert.Equal(Repo.ActivePrompt().Version, about.GetProperty("prompt_version").GetString());
        Assert.Equal(Repo.ActivePrompt().Sha256, about.GetProperty("prompt_sha256").GetString());
        Assert.Equal(AboutAnswer.ModelWritten, about.GetProperty("how_made").GetString());

        var html = await (await d.GetAsync("/dashboard")).Content.ReadAsStringAsync();
        Assert.Contains("Current model", html);
        Assert.Contains("Questions by model", html);

        var agg = await d.GetFromJsonAsync<JsonElement>("/api/activity/aggregates");
        Assert.Equal("azure-foundry-claude-mock:claude-haiku-5-5", agg.GetProperty("current_model").GetString());
        var by = agg.GetProperty("questions_by_model");
        Assert.True(by.GetArrayLength() >= 1);
        Assert.Equal("azure-foundry-claude-mock:claude-haiku-5-5", by[0].GetProperty("model_id").GetString());
        Assert.True(by[0].GetProperty("questions").GetInt32() >= 1);
    }

    private static string ClaudeMessage(string text, long input, long output) =>
        JsonSerializer.Serialize(new
        {
            id = "msg_test",
            type = "message",
            role = "assistant",
            model = Deployment,
            content = new[] { new { type = "text", text } },
            stop_reason = "end_turn",
            usage = new { input_tokens = input, output_tokens = output },
        });

    private static WebApplicationFactory<Program> App(Dictionary<string, string?> extra)
    {
        var settings = new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Messaging:RunWorkers"] = "false",
        };
        foreach (var kv in extra) settings[kv.Key] = kv.Value;
        foreach (var kv in settings) Environment.SetEnvironmentVariable(kv.Key.Replace(":", "__"), null);
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            foreach (var kv in settings) b.UseSetting(kv.Key, kv.Value);
        });
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = "{}";
        public TimeSpan Delay { get; set; }
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json"),
                RequestMessage = request,
            };
        }
    }
}
