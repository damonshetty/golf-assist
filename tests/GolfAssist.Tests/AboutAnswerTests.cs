using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GolfAssist.Core.Rag;
using GolfAssist.Providers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace GolfAssist.Tests;

/// <summary>Interface 1.8: the "About this answer" panel data and the demo page that shows it.</summary>
public class AboutAnswerTests
{
    private static WebApplicationFactory<Program> App(Dictionary<string, string?>? extra = null, IChatClient? chat = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("GolfAssist:DataPath", SampleData.Instance.Value.CoursesPath);
            b.UseSetting("GolfAssist:Messaging:RunWorkers", "false");
            foreach (var kv in extra ?? []) b.UseSetting(kv.Key, kv.Value);
            if (chat != null) b.ConfigureServices(s => s.AddSingleton(chat));
        });

    [Fact]
    public async Task Grounded_answer_says_no_model_wrote_it_and_lists_each_source_with_its_checked_date()
    {
        var a = await SampleData.AnswersAsync();
        var r = await a.AskAsync("How much is Launceston Golf Club?");
        var about = r.About!;
        Assert.Equal(AboutAnswer.Grounded, about.HowMade);
        Assert.Equal("grounded-composer", about.ModelId);
        Assert.Null(about.ModelSettings);
        Assert.Equal(AnswerCodes.PromptVersion, about.PromptVersion);
        var course = SampleData.Find("Launceston Golf Club");
        var src = Assert.Single(about.Sources);
        Assert.Equal(course.Id, src.CourseId);
        Assert.Equal(course.OfficialUrl, src.OfficialUrl);
        Assert.Equal(course.ListingUrl, src.ListingUrl);
        Assert.Equal(course.LastChecked, src.CheckedOn);
        Assert.Equal(course.LastChecked, about.OldestCheck);
        Assert.Equal(course.LastChecked, about.NewestCheck);
        Assert.Equal("passed", about.GuardVerdict);
        Assert.Equal(r.DataGeneratedOn, about.DataGeneratedOn);
    }

    [Fact]
    public async Task Model_answer_names_the_model_prompt_version_and_settings()
    {
        var a = await SampleData.AnswersAsync(new MockAzureChatClient("gpt-4.1-mini"));
        var r = await a.AskAsync("visitor-friendly courses near Wigan", AnswerMode.Llm);
        var about = r.About!;
        Assert.Equal("llm", about.Mode);
        Assert.Equal(AboutAnswer.ModelWritten, about.HowMade);
        Assert.Equal("azure-openai-mock:gpt-4.1-mini", about.ModelId);
        Assert.Equal(PromptRegistry.Default.Settings, about.ModelSettings);
        Assert.Equal(PromptRegistry.Default.Sha256, about.PromptSha256);
        Assert.Equal(r.Citations.Select(c => c.CourseId), about.Sources.Select(s => s.CourseId));
        Assert.True(about.Sources.Count > 1);
        var dates = about.Sources.Select(s => s.CheckedOn!).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(dates.First(), about.OldestCheck);
        Assert.Equal(dates.Last(), about.NewestCheck);
    }

    [Fact]
    public async Task Claude_answer_reports_prompt_version_hash_and_model()
    {
        var a = await SampleData.AnswersAsync(new MockFoundryClaudeChatClient("claude-haiku-5-5"));
        var r = await a.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);
        var about = r.About!;
        Assert.Equal("llm", about.Mode);
        Assert.Equal(AboutAnswer.ModelWritten, about.HowMade);
        Assert.Equal("azure-foundry-claude-mock:claude-haiku-5-5", r.ModelId);
        Assert.Equal(r.ModelId, about.ModelId);
        Assert.Equal(PromptRegistry.Default.Version, about.PromptVersion);
        Assert.Equal(PromptRegistry.Default.Sha256, about.PromptSha256);
        Assert.Equal(r.PromptVersion, about.PromptVersion);
        Assert.Equal(r.PromptSha256, about.PromptSha256);
        Assert.Equal(PromptRegistry.Default.Settings, about.ModelSettings);
        Assert.Equal("passed", about.GuardVerdict);
    }

    [Theory]
    [InlineData("llm", AboutAnswer.ModelWritten)]
    [InlineData("llm-fallback", AboutAnswer.ModelFellBack)]
    [InlineData("llm-unavailable", AboutAnswer.ModelUnavailable)]
    [InlineData("no-llm", AboutAnswer.Grounded)]
    public void How_made_text_matches_the_mode(string mode, string expected) => Assert.Equal(expected, AboutAnswer.Describe(mode));

    [Fact]
    public async Task Fallback_answer_says_the_model_reply_failed_a_check()
    {
        var a = await SampleData.AnswersAsync(new LiarChat());
        var r = await a.AskAsync("How much is Launceston Golf Club?", AnswerMode.Llm);
        Assert.Equal("llm-fallback", r.Mode);
        Assert.Equal(AboutAnswer.ModelFellBack, r.About!.HowMade);
        Assert.Equal("fell_back", r.About.GuardVerdict);
        Assert.DoesNotContain("£9.99", r.Answer);
    }

    [Fact]
    public async Task Api_returns_about_in_snake_case_at_top_level_and_in_response()
    {
        using var app = App();
        var j = await (await app.CreateClient().PostAsJsonAsync("/api/ask", new { question = "How much is Launceston Golf Club?" })).Content.ReadFromJsonAsync<JsonElement>();
        foreach (var about in new[] { j.GetProperty("about"), j.GetProperty("response").GetProperty("about") })
        {
            Assert.Equal(AboutAnswer.Grounded, about.GetProperty("how_made").GetString());
            Assert.Equal(Repo.ActivePrompt().Version, about.GetProperty("prompt_version").GetString());
            Assert.Matches("^[0-9a-f]{64}$", about.GetProperty("prompt_sha256").GetString()!);
            var src = about.GetProperty("sources").EnumerateArray().Single();
            Assert.Equal(SampleData.Find("Launceston Golf Club").LastChecked, src.GetProperty("checked_on").GetString());
            Assert.Equal(JsonValueKind.Null, about.GetProperty("model_settings").ValueKind);
        }
        Assert.Equal(Repo.ActivePrompt().Sha256, j.GetProperty("prompt_sha256").GetString());
    }

    [Fact]
    public async Task Ask_page_is_off_by_default()
    {
        using var app = App();
        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync("/ask")).StatusCode);
    }

    [Fact]
    public async Task Ask_page_has_the_about_panel_strict_headers_and_never_renders_api_html()
    {
        using var app = App(new() { ["GolfAssist:Ui:AskPage"] = "true" });
        var r = await app.CreateClient().GetAsync("/ask");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        foreach (var id in new[] { "about-answer", "about-how", "about-model", "about-prompt", "about-settings", "about-checked", "about-sources" })
            Assert.Contains($"id=\"{id}\"", html);
        Assert.Contains("<summary>About this answer</summary>", html);
        Assert.DoesNotContain("innerHTML", html);
        Assert.DoesNotContain("insertAdjacentHTML", html);
        Assert.DoesNotContain("document.write", html);
        Assert.Contains("frame-ancestors 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("noindex, nofollow", r.Headers.GetValues("X-Robots-Tag").Single());
    }

    /// <summary>A model that invents a fee: the guard must reject it.</summary>
    private sealed class LiarChat : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "{\"answer\": \"Launceston is £9.99 today.\", \"citations\": []}")));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;
        public void Dispose() { }
    }
}
