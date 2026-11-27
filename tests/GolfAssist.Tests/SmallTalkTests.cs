using System.Net.Http.Json;
using System.Text.Json;
using GolfAssist.Core.Observability;
using GolfAssist.Core.Rag;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.AI;

namespace GolfAssist.Tests;

public class SmallTalkTests
{
    [Theory]
    [InlineData("Hi")]
    [InlineData("HI")]
    [InlineData("hi!")]
    [InlineData("hello")]
    [InlineData("Hey.")]
    [InlineData("hiya")]
    [InlineData("Good morning")]
    [InlineData("GOOD AFTERNOON!")]
    [InlineData("good evening")]
    [InlineData("hi there")]
    public void Classifies_greetings(string q) =>
        Assert.Equal(SmallTalk.Kind.Greeting, SmallTalk.Classify(q));

    [Theory]
    [InlineData("thanks")]
    [InlineData("Thank you!")]
    [InlineData("thank you")]
    [InlineData("Thanks so much")]
    [InlineData("cheers")]
    public void Classifies_thanks(string q) =>
        Assert.Equal(SmallTalk.Kind.Thanks, SmallTalk.Classify(q));

    [Theory]
    [InlineData("help")]
    [InlineData("Help")]
    [InlineData("what can you do")]
    [InlineData("What can you do?")]
    [InlineData("?")]
    [InlineData("??")]
    public void Classifies_help(string q) =>
        Assert.Equal(SmallTalk.Kind.Help, SmallTalk.Classify(q));

    [Theory]
    [InlineData("hi, green fee at Formby?")]
    [InlineData("Hello, what is the green fee at Formby Golf Club?")]
    [InlineData("thanks for the Formby fee")]
    [InlineData("help me find a club in Cheshire")]
    [InlineData("Good value clubs in Cheshire")]
    [InlineData("What is the green fee at Formby Golf Club?")]
    [InlineData("9-hole courses in Cheshire")]
    public void Mixed_or_real_questions_are_not_small_talk(string q) =>
        Assert.Equal(SmallTalk.Kind.None, SmallTalk.Classify(q));

    [Fact]
    public async Task Greeting_returns_a_friendly_answer_without_a_model_call()
    {
        var chat = new MustNotCallChat();
        var svc = await SampleData.AnswersAsync(chat);
        var r = await svc.AskAsync("Hi", AnswerMode.Llm);
        Assert.Equal(SmallTalk.GreetingAnswer, r.Answer);
        Assert.Equal("no-llm", r.Mode);
        Assert.Empty(r.Citations);
        Assert.Empty(r.Unknowns);
        Assert.False(r.Abstained);
        Assert.True(r.Guard.Passed);
        Assert.Equal("passed", r.GuardVerdict);
        Assert.Equal(AnswerUsage.None, r.Usage);
        Assert.Equal(SmallTalk.Suggestions, r.Suggestions);
        Assert.Equal(0, chat.Calls);
        Assert.DoesNotContain("Unknown", r.Answer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Thanks_returns_a_short_welcome_and_suggestions()
    {
        var svc = await SampleData.AnswersAsync();
        var r = await svc.AskAsync("Thank you!");
        Assert.Equal(SmallTalk.ThanksAnswer, r.Answer);
        Assert.StartsWith("You're welcome", r.Answer, StringComparison.Ordinal);
        Assert.Equal("no-llm", r.Mode);
        Assert.Empty(r.Citations);
        Assert.True(r.Guard.Passed);
        Assert.False(r.Abstained);
        Assert.Equal(AnswerUsage.None, r.Usage);
        Assert.Equal(SmallTalk.Suggestions, r.Suggestions);
    }

    [Fact]
    public async Task Help_and_question_mark_return_capabilities_and_suggestions()
    {
        var svc = await SampleData.AnswersAsync();
        foreach (var q in new[] { "help", "What can you do?", "?" })
        {
            var r = await svc.AskAsync(q);
            Assert.Equal(SmallTalk.HelpAnswer, r.Answer);
            Assert.Equal("no-llm", r.Mode);
            Assert.Empty(r.Citations);
            Assert.True(r.Guard.Passed);
            Assert.False(r.Abstained);
            Assert.Equal(SmallTalk.Suggestions, r.Suggestions);
        }
    }

    [Fact]
    public async Task Mixed_question_is_not_short_circuited()
    {
        var svc = await SampleData.AnswersAsync();
        var r = await svc.AskAsync("hi, green fee at Formby?");
        Assert.NotEqual(SmallTalk.GreetingAnswer, r.Answer);
        Assert.Empty(r.Suggestions);
        Assert.DoesNotContain("Try one of these:", r.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Api_ask_greeting_has_suggestions_and_revision_1_6()
    {
        using var app = App();
        var r = await app.CreateClient().PostAsJsonAsync("/api/ask", new { question = "Hi" });
        r.EnsureSuccessStatusCode();
        var j = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("1.6", j.GetProperty("interface_revision").GetString());
        Assert.Equal("no-llm", j.GetProperty("mode").GetString());
        Assert.False(j.GetProperty("abstained").GetBoolean());
        Assert.Equal("passed", j.GetProperty("guard_verdict").GetString());
        Assert.Equal(SmallTalk.GreetingAnswer, j.GetProperty("response").GetProperty("answer").GetString());
        var suggestions = j.GetProperty("suggestions").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Equal(SmallTalk.Suggestions, suggestions);
        Assert.Equal(suggestions, j.GetProperty("response").GetProperty("suggestions").EnumerateArray().Select(x => x.GetString()!).ToList());
        Assert.Empty(j.GetProperty("response").GetProperty("citations").EnumerateArray());
        var usage = j.GetProperty("usage");
        Assert.Equal(0, usage.GetProperty("input_tokens").GetInt64());
        Assert.Equal(0, usage.GetProperty("output_tokens").GetInt64());
        Assert.Equal(0, usage.GetProperty("estimated_cost_gbp").GetDecimal());
    }

    private static WebApplicationFactory<Program> App() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("GolfAssist:DataPath", SampleData.Instance.Value.CoursesPath);
            b.UseSetting("GolfAssist:Messaging:RunWorkers", "false");
        });

    private sealed class MustNotCallChat : IChatClient
    {
        public int Calls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("the model must not be called for a greeting");
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
