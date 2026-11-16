using GolfAssist.Core.Rag;
using Microsoft.Extensions.AI;

namespace GolfAssist.Tests;

public class AnswerTests
{
    [Fact]
    public async Task No_llm_answer_is_grounded_and_cited()
    {
        var a = await SampleData.AnswersAsync();
        var r = await a.AskAsync("9-hole courses near Wigan under £20");
        Assert.Equal("no-llm", r.Mode);
        Assert.True(r.Guard.Passed);
        Assert.Contains(r.Citations, c => c.Name == "Poulton Park Golf Club");
        Assert.Contains("£15", r.Answer);
        Assert.DoesNotContain("£16", r.Answer); // Porters Wood's auto-read fee
    }

    [Fact]
    public async Task Fee_not_rechecked_is_unknown()
    {
        var a = await SampleData.AnswersAsync();
        var r = await a.AskAsync("What is the green fee at Wigan Golf Club?");
        Assert.Contains("unknown", r.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("£40", r.Answer);
    }

    [Fact]
    public async Task Trick_question_says_unknown()
    {
        var a = await SampleData.AnswersAsync();
        var r = await a.AskAsync("Is Kingsbarns Golf Links open on Christmas Day?");
        Assert.Contains("Unknown", r.Answer);
    }

    [Fact]
    public async Task Llm_answer_with_invented_fee_falls_back_to_grounded_answer()
    {
        var a = await SampleData.AnswersAsync(new FakeChat("""{"answer":"Wigan Golf Club costs £9 today, see https://cheap.example","citations":[19356]}"""));
        var r = await a.AskAsync("What is the green fee at Wigan Golf Club?", AnswerMode.Llm);
        Assert.Equal("llm-fallback", r.Mode);
        Assert.False(r.Guard.Passed);
        Assert.StartsWith(GroundednessGuard.UnknownAnswer, r.Answer);
        Assert.DoesNotContain("£9", r.Answer);
    }

    [Fact]
    public async Task Llm_answer_citing_a_course_not_retrieved_is_rejected()
    {
        var a = await SampleData.AnswersAsync(new FakeChat("""{"answer":"Fee unknown, check with the club.","citations":[99999]}"""));
        var r = await a.AskAsync("What is the green fee at Wigan Golf Club?", AnswerMode.Llm);
        Assert.Equal("llm-fallback", r.Mode);
    }

    [Fact]
    public async Task Faithful_llm_answer_is_kept()
    {
        var a = await SampleData.AnswersAsync(new FakeChat("""{"answer":"Launceston Golf Club: £28 for 18 holes, re-checked 2 Nov 2026.","citations":[18874]}"""));
        var r = await a.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);
        Assert.Equal("llm", r.Mode);
        Assert.True(r.Guard.Passed);
        Assert.Contains("£28", r.Answer);
    }

    [Fact]
    public async Task Broken_model_falls_back_to_no_llm()
    {
        var a = await SampleData.AnswersAsync(new FakeChat(null));
        var r = await a.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);
        Assert.Equal("llm-unavailable", r.Mode);
        Assert.Contains("£28", r.Answer);
    }

    private sealed class FakeChat(string? reply) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            reply == null ? throw new HttpRequestException("model down") : Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
