using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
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
using Microsoft.Extensions.Logging;

namespace GolfAssist.Tests;

public class FallbackChatTests
{
    private const string AzureEndpoint = "https://aif-shared-uksouth-damon.services.ai.azure.com/";
    private const string ClaudeEndpoint = "https://aif-shared-swedencentral-damon.services.ai.azure.com/anthropic";
    private const string Secret = "sk-test-secret-SHOULD-NOT-LEAK";
    private const string Faithful = """{"answer":"Launceston Golf Club: £28 for 18 holes.","citations":[18874]}""";
    private const string Invented = """{"answer":"Launceston Golf Club costs £9 today.","citations":[18874]}""";

    [Theory]
    [InlineData(typeof(TimeoutException), true, "timeout")]
    [InlineData(typeof(HttpRequestException), true, "network")]
    [InlineData(typeof(SocketException), true, "network")]
    [InlineData(typeof(IOException), true, "network")]
    [InlineData(typeof(ModelCircuitOpenException), true, "circuit_open")]
    public void Classifier_marks_typical_transient_failures(Type type, bool transient, string reason)
    {
        Exception ex = type == typeof(TimeoutException) ? new TimeoutException("late")
            : type == typeof(HttpRequestException) ? new HttpRequestException("connection reset")
            : type == typeof(SocketException) ? new SocketException()
            : type == typeof(IOException) ? new IOException("broken pipe")
            : new ModelCircuitOpenException(TimeSpan.FromSeconds(30));
        var got = ChatFailure.Classify(ex);
        Assert.Equal(transient, got.Transient);
        Assert.Equal(reason, got.Reason);
    }

    [Theory]
    [InlineData("Azure OpenAI chat returned 503.", true, "server_error")]
    [InlineData("Foundry Claude chat returned 429.", true, "rate_limit")]
    [InlineData("Azure OpenAI chat returned 408.", true, "timeout")]
    [InlineData("Azure OpenAI chat returned 400.", false, "validation")]
    [InlineData("Azure OpenAI chat returned 400 (content_filter).", false, "content_filter")]
    [InlineData("Azure OpenAI chat returned 422.", false, "validation")]
    [InlineData("Azure OpenAI chat returned 401.", false, "client_error")]
    [InlineData("boom", false, "error")]
    public void Classifier_reads_status_codes_from_our_client_messages(string message, bool transient, string reason)
    {
        var got = ChatFailure.Classify(new InvalidOperationException(message));
        Assert.Equal(transient, got.Transient);
        Assert.Equal(reason, got.Reason);
        Assert.DoesNotContain(Secret, got.Reason);
    }

    [Fact]
    public void Classifier_treats_user_cancellation_as_not_transient()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var got = ChatFailure.Classify(new TaskCanceledException(), cts.Token);
        Assert.False(got.Transient);
        Assert.Equal("cancelled", got.Reason);
    }

    [Fact]
    public async Task Primary_success_does_not_call_the_fallback()
    {
        var azure = new FakeHandler { Body = AzureChat(Faithful) };
        var claude = new FakeHandler { Body = ClaudeMessage(Faithful) };
        var (answers, _) = Answers(azure, claude);
        var r = await answers.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);

        Assert.Equal("llm", r.Mode);
        Assert.False(r.UsedFallback);
        Assert.Equal("azure-openai:gpt-4.1-mini", r.ModelId);
        Assert.Equal("passed", r.GuardVerdict);
        Assert.Contains("£28", r.Answer);
        Assert.Equal(1, azure.Calls);
        Assert.Equal(0, claude.Calls);
    }

    [Fact]
    public async Task Primary_503_falls_back_to_Claude_once()
    {
        var log = new ListLogger();
        var azure = new FakeHandler { Status = HttpStatusCode.ServiceUnavailable, Body = ErrorBody("server_error") };
        var claude = new FakeHandler { Body = ClaudeMessage(Faithful, 900, 60) };
        var (answers, _) = Answers(azure, claude, log);
        var r = await answers.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);

        Assert.Equal("llm", r.Mode);
        Assert.True(r.UsedFallback);
        Assert.Equal("azure-foundry-claude:claude-haiku-5-5", r.ModelId);
        Assert.Equal("passed", r.GuardVerdict);
        Assert.Contains("£28", r.Answer);
        Assert.Equal(1, azure.Calls);
        Assert.Equal(1, claude.Calls);
        Assert.Contains(log.Lines, l => l.Contains("server_error", StringComparison.Ordinal) && l.Contains("trying the fallback", StringComparison.Ordinal));
        Assert.All(log.Lines, l => Assert.DoesNotContain(Secret, l));
    }

    [Fact]
    public async Task Primary_timeout_falls_back_to_Claude()
    {
        var log = new ListLogger();
        var azure = new FakeHandler { Delay = TimeSpan.FromSeconds(30), Body = AzureChat(Faithful) };
        var claude = new FakeHandler { Body = ClaudeMessage(Faithful) };
        var (answers, _) = Answers(azure, claude, log, primaryTimeout: TimeSpan.FromMilliseconds(40));
        var r = await answers.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);

        Assert.Equal("llm", r.Mode);
        Assert.True(r.UsedFallback);
        Assert.Equal("azure-foundry-claude:claude-haiku-5-5", r.ModelId);
        Assert.Contains("£28", r.Answer);
        Assert.Equal(1, claude.Calls);
        Assert.Contains(log.Lines, l => l.Contains("timeout", StringComparison.Ordinal));
        Assert.All(log.Lines, l => Assert.DoesNotContain(Secret, l));
    }

    [Fact]
    public async Task Primary_400_does_not_fall_back()
    {
        var log = new ListLogger();
        var azure = new FakeHandler { Status = HttpStatusCode.BadRequest, Body = ErrorBody("invalid_request") };
        var claude = new FakeHandler { Body = ClaudeMessage(Faithful) };
        var (answers, _) = Answers(azure, claude, log);
        var r = await answers.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);

        Assert.Equal("llm-unavailable", r.Mode);
        Assert.False(r.UsedFallback);
        Assert.Equal(AnswerService.GroundedModelId, r.ModelId);
        Assert.Contains("£28", r.Answer);
        Assert.Equal(1, azure.Calls);
        Assert.Equal(0, claude.Calls);
        Assert.Contains(log.Lines, l => l.Contains("validation", StringComparison.Ordinal) && l.Contains("not falling back", StringComparison.Ordinal));
        Assert.All(log.Lines, l => Assert.DoesNotContain(Secret, l));
    }

    [Fact]
    public async Task Content_filter_does_not_fall_back()
    {
        var azure = new FakeHandler { Status = HttpStatusCode.BadRequest, Body = """{"error":{"code":"content_filter","message":"blocked"}}""" };
        var claude = new FakeHandler { Body = ClaudeMessage(Faithful) };
        var (answers, _) = Answers(azure, claude);
        var r = await answers.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);

        Assert.Equal("llm-unavailable", r.Mode);
        Assert.False(r.UsedFallback);
        Assert.Equal(0, claude.Calls);
    }

    [Fact]
    public async Task Both_failing_serves_the_existing_friendly_error()
    {
        var azure = new FakeHandler { Status = HttpStatusCode.ServiceUnavailable, Body = """{"error":{"code":"server_error"}}""" };
        var claude = new FakeHandler { Status = HttpStatusCode.ServiceUnavailable, Body = """{"type":"error","error":{"type":"api_error"}}""" };
        var (answers, _) = Answers(azure, claude);
        var r = await answers.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);

        Assert.Equal("llm-unavailable", r.Mode);
        Assert.False(r.UsedFallback);
        Assert.Equal(AnswerService.GroundedModelId, r.ModelId);
        Assert.Contains("£28", r.Answer);
        Assert.Equal("passed", r.GuardVerdict);
        Assert.Equal(1, azure.Calls);
        Assert.Equal(1, claude.Calls);
    }

    [Fact]
    public async Task Fallback_answer_still_goes_through_the_grounding_guard()
    {
        var azure = new FakeHandler { Status = HttpStatusCode.ServiceUnavailable, Body = """{"error":{"code":"server_error"}}""" };
        var claude = new FakeHandler { Body = ClaudeMessage(Invented) };
        var (answers, _) = Answers(azure, claude);
        var r = await answers.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);

        Assert.Equal("llm-fallback", r.Mode);
        Assert.True(r.UsedFallback);
        Assert.Equal("azure-foundry-claude:claude-haiku-5-5", r.ModelId);
        Assert.DoesNotContain("£9", r.Answer);
        Assert.True(r.Guard.FellBack);
    }

    [Fact]
    public async Task User_cancellation_does_not_fall_back()
    {
        var azure = new FakeHandler { Delay = TimeSpan.FromSeconds(30), Body = AzureChat(Faithful) };
        var claude = new FakeHandler { Body = ClaudeMessage(Faithful) };
        using var chat = Client(azure, claude, primaryTimeout: TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            chat.GetResponseAsync([new ChatMessage(ChatRole.User, "q")], cancellationToken: cts.Token));
        Assert.Equal(0, claude.Calls);
    }

    [Fact]
    public void Aggregates_count_ask_events_that_used_the_fallback()
    {
        var now = new DateTimeOffset(2026, 11, 30, 17, 0, 0, TimeSpan.Zero);
        var events = new List<ActivityEvent>
        {
            new(now.AddMinutes(-10), EventKinds.Ask, "q1", 20, 1, "llm", null, "a", "azure-openai:gpt-4.1-mini"),
            new(now.AddMinutes(-8), EventKinds.Ask, "q2", 40, 1, "llm", null, "b", "azure-foundry-claude:claude-haiku-5-5", true),
            new(now.AddMinutes(-2), EventKinds.Search, "q3", 5, 2, null, null, null, null, true), // search flag is ignored
        };
        var a = ActivityAggregator.Compute(events, now, currentModel: "azure-openai:gpt-4.1-mini");
        Assert.Equal(1, a.Fallbacks);
        Assert.Equal("azure-openai:gpt-4.1-mini", a.CurrentModel);
    }

    [Fact]
    public async Task Ask_event_records_the_model_and_the_fallback_flag()
    {
        var azure = new FakeHandler { Status = HttpStatusCode.ServiceUnavailable, Body = """{"error":{"code":"server_error"}}""" };
        var claude = new FakeHandler { Body = ClaudeMessage(Faithful) };
        var chat = Client(azure, claude);
        using var app = App(new()
        {
            ["GolfAssist:Events:Enabled"] = "true",
            ["GolfAssist:Admin:Token"] = "admin-test",
            ["GolfAssist:Features:LlmAnswers"] = "true",
        }, chat);
        var d = app.CreateClient();
        d.DefaultRequestHeaders.Add("X-Admin-Token", "admin-test");

        var health = await d.GetFromJsonAsync<JsonElement>("/healthz");
        Assert.Equal("None", health.GetProperty("fallback_chat").GetString());

        var ask = await (await d.PostAsJsonAsync("/api/ask", new { question = "How much is Launceston Golf Club?", mode = "llm" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("azure-foundry-claude:claude-haiku-5-5", ask.GetProperty("model_id").GetString());
        Assert.True(ask.GetProperty("used_fallback").GetBoolean());
        Assert.Equal("llm", ask.GetProperty("mode").GetString());

        var html = await (await d.GetAsync("/dashboard")).Content.ReadAsStringAsync();
        Assert.Contains("Fallbacks (24 h)", html);

        var agg = await d.GetFromJsonAsync<JsonElement>("/api/activity/aggregates");
        Assert.Equal(1, agg.GetProperty("fallbacks").GetInt32());
        Assert.Contains(agg.GetProperty("questions_by_model").EnumerateArray(),
            row => row.GetProperty("model_id").GetString() == "azure-foundry-claude:claude-haiku-5-5");
    }

    [Fact]
    public void Default_config_does_not_wrap_a_fallback_client()
    {
        var sp = new ServiceCollection().AddGolfAssist(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Ai:ChatProvider"] = "AzureOpenAI",
        }).Build()).BuildServiceProvider();
        Assert.IsNotType<FallbackChatClient>(sp.GetRequiredService<IChatClient>());
    }

    [Fact]
    public void Configured_fallback_wraps_primary_and_fallback_clients()
    {
        var sp = new ServiceCollection().AddGolfAssist(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Ai:ChatProvider"] = "AzureOpenAI",
            ["GolfAssist:Ai:FallbackChatProvider"] = "AzureFoundryClaude",
        }).Build()).BuildServiceProvider();
        var chat = Assert.IsType<FallbackChatClient>(sp.GetRequiredService<IChatClient>());
        Assert.Equal("azure-openai-mock", chat.Primary.GetService<ChatClientMetadata>()!.ProviderName);
        Assert.Equal("azure-foundry-claude-mock", chat.Fallback.GetService<ChatClientMetadata>()!.ProviderName);
    }

    [Fact]
    public void Live_fallback_provider_refuses_until_allowed()
    {
        var live = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Ai:ChatProvider"] = "AzureOpenAI",
            ["GolfAssist:Ai:FallbackChatProvider"] = "AzureFoundryClaude",
            ["GolfAssist:Ai:AzureLive"] = "true",
        }).Build();
        Assert.Throws<AzureNotEnabledException>(() => new ServiceCollection().AddGolfAssist(live));
    }

    [Fact]
    public void Model_price_follows_the_model_that_answered()
    {
        Assert.Equal(ModelPrice.Free, ModelPrice.ForChatModel("azure-foundry-claude:claude-haiku-5-5", ModelPrice.Free));
        Assert.Equal(ModelPrice.AzureClaudeHaiku55Global, ModelPrice.ForChatModel("azure-foundry-claude:claude-haiku-5-5", ModelPrice.AzureGpt41MiniGlobal));
        Assert.Equal(ModelPrice.AzureGpt41MiniGlobal, ModelPrice.ForChatModel("azure-openai:gpt-4.1-mini", ModelPrice.AzureClaudeHaiku55Global));
        var custom = new ModelPrice(1m, 2m);
        Assert.Equal(custom, ModelPrice.ForChatModel("azure-foundry-claude:claude-haiku-5-5", custom));
    }

    private static (AnswerService Answers, IChatClient Chat) Answers(FakeHandler azure, FakeHandler claude, ILogger? log = null, TimeSpan? primaryTimeout = null)
    {
        var chat = Client(azure, claude, log, primaryTimeout);
        return (SampleData.AnswersAsync(chat).GetAwaiter().GetResult(), chat);
    }

    private static FallbackChatClient Client(FakeHandler azure, FakeHandler claude, ILogger? log = null, TimeSpan? primaryTimeout = null)
    {
        var primary = new AzureOpenAIChatClient(AzureEndpoint, "gpt-4.1-mini", "2024-10-21", "OpenAIV1", _ => Task.FromResult("api-key:abc"), azure, primaryTimeout ?? TimeSpan.FromSeconds(30));
        var fallback = new FoundryClaudeChatClient(ClaudeEndpoint, "claude-haiku-5-5", _ => Task.FromResult("api-key:abc"), claude);
        return new FallbackChatClient(primary, fallback, log);
    }

    private static WebApplicationFactory<Program> App(Dictionary<string, string?> extra, IChatClient chat)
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
            b.ConfigureServices(s => s.AddSingleton(chat));
        });
    }

    private static string ErrorBody(string code) =>
        JsonSerializer.Serialize(new { error = new { code, message = Secret } });

    private static string AzureChat(string text, long input = 10, long output = 5) =>
        JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = text } } },
            usage = new { prompt_tokens = input, completion_tokens = output },
        });

    private static string ClaudeMessage(string text, long input = 10, long output = 5) =>
        JsonSerializer.Serialize(new
        {
            id = "msg_test",
            type = "message",
            role = "assistant",
            model = "claude-haiku-5-5",
            content = new[] { new { type = "text", text } },
            stop_reason = "end_turn",
            usage = new { input_tokens = input, output_tokens = output },
        });

    private sealed class FakeHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = "{}";
        public TimeSpan Delay { get; set; }
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json"),
                RequestMessage = request,
            };
        }
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullDisposable.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    private sealed class NullDisposable : IDisposable
    {
        public static readonly NullDisposable Instance = new();
        public void Dispose() { }
    }
}
