using System.Text.Json;
using GolfAssist.Core.Data;
using GolfAssist.Core.FactCheck;
using GolfAssist.Core.Messaging;
using Microsoft.Extensions.AI;

namespace GolfAssist.Tests;

public class FactCheckTests
{
    private const string Page = """
        <html><head><title>Green fees</title><script>var price='£999';</script></head><body>
        <h1>Visitor Green Fees</h1>
        <h2>Summer (1 April - 31 October)</h2>
        <table><tr><td>18 holes weekday</td><td>£45</td></tr><tr><td>18 holes weekend</td><td>£55</td></tr></table>
        <h2>Winter (1 November - 31 March)</h2>
        <table><tr><td>Adult 18 holes weekday</td><td>£30</td></tr><tr><td>18 holes weekend</td><td>£35</td></tr>
        <tr><td>Junior (under 18)</td><td>£10</td></tr><tr><td>Twilight after 2pm</td><td>£20</td></tr></table>
        <p>Buggy hire £25. Full membership £850 per year.</p>
        </body></html>
        """;

    private static FactCheckTarget Target(string? page = "https://www.club.test/green-fees", decimal? current = 30m, int[]? holes = null) =>
        new(1, "Test Golf Club", "https://www.club.test/", page, holes ?? [18],
            current is { } c ? [new Fee { Gbp = c, Kind = "eighteen_hole", IsHandRechecked = true, CheckedOn = "2026-11-02" }] : []);

    private sealed class FakePages(string? html, string? finalUrl = null) : IFactCheckPageSource
    {
        public int Calls;
        public Task<PageSnapshot> GetAsync(FactCheckTarget t, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new PageSnapshot(t.PageUrl!, finalUrl ?? t.PageUrl!, DateTimeOffset.Parse("2026-11-16T12:00:00Z"),
                html == null ? 404 : 200, "text/html", html, "abc123", html == null ? "HTTP 404" : null, true));
        }
    }

    private sealed class FakeChat(string reply) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("Fake", null, "m") : null;
        public void Dispose() { }
    }

    [Fact]
    public void Page_text_keeps_table_rows_and_drops_scripts()
    {
        var lines = PageText.Lines(Page);
        Assert.Contains("Adult 18 holes weekday | £30", lines);
        Assert.DoesNotContain(lines, l => l.Contains("£999"));
    }

    [Fact]
    public void Rules_pick_the_winter_weekday_visitor_fee()
    {
        var c = FeeExtractor.Candidates(PageText.Lines(Page), nineHoleOnly: false);
        var (pick, conf, _) = FeeExtractor.Decide(c);
        Assert.Equal(30m, pick!.Gbp);
        Assert.Equal("Adult 18 holes weekday | £30", pick.Quote);
        Assert.True(conf > 0.5);
        Assert.DoesNotContain(c.Take(3), x => x.Gbp is 850 or 25 or 10);
    }

    [Fact]
    public async Task Agent_confirms_with_exact_quote_url_and_date()
    {
        var p = await new FactCheckAgent(new FakePages(Page)).CheckAsync(Target());
        Assert.Equal("confirm", p.Verdict);
        Assert.Equal(30m, p.ProposedGbp);
        Assert.Contains("£30", p.Quote);
        Assert.Equal("https://www.club.test/green-fees", p.SourceUrl);
        Assert.Equal(DateTimeOffset.Parse("2026-11-16T12:00:00Z"), p.FetchedAt);
        var changed = await new FactCheckAgent(new FakePages(Page)).CheckAsync(Target(current: 28m));
        Assert.Equal("change", changed.Verdict);
        Assert.Equal(28m, changed.CurrentGbp);
    }

    [Theory]
    [InlineData("https://www.golfshake.com/course/view/123")] // aggregator: lead only, never read as the source
    [InlineData(null)]
    public async Task Agent_never_reads_a_page_off_the_clubs_own_site(string? page)
    {
        var pages = new FakePages(Page);
        var p = await new FactCheckAgent(pages).CheckAsync(Target(page));
        Assert.Equal("abstain", p.Verdict);
        Assert.Null(p.ProposedGbp);
        Assert.Equal(0, pages.Calls);
    }

    [Fact]
    public async Task Agent_abstains_when_a_redirect_left_the_site_or_the_page_failed()
    {
        Assert.Equal("abstain", (await new FactCheckAgent(new FakePages(Page, "https://booking-platform.test/x")).CheckAsync(Target())).Verdict);
        Assert.Equal("abstain", (await new FactCheckAgent(new FakePages(null)).CheckAsync(Target())).Verdict);
    }

    [Fact]
    public async Task Model_can_only_choose_a_figure_that_is_on_the_page()
    {
        var outOfRange = new FactCheckAgent(new FakePages(Page), new FakeChat("""{"choice": 42, "confidence": 0.99, "reason": "£12 is the fee"}""")) { UseModel = true };
        var p = await outOfRange.CheckAsync(Target());
        Assert.Equal("abstain", p.Verdict);
        Assert.Null(p.ProposedGbp);
        var picks = new FactCheckAgent(new FakePages(Page), new FakeChat("""{"choice": 0, "confidence": 0.9, "reason": "winter weekday"}""")) { UseModel = true };
        var q = await picks.CheckAsync(Target());
        Assert.Equal("rules+llm", q.Method);
        Assert.Equal(30m, q.ProposedGbp);
        Assert.Equal("fake:m", q.ModelId);
    }

    [Fact]
    public async Task Broken_model_output_falls_back_to_rules()
    {
        var a = new FactCheckAgent(new FakePages(Page), new FakeChat("not json")) { UseModel = true };
        var p = await a.CheckAsync(Target());
        Assert.Equal("rules (model unavailable)", p.Method);
        Assert.Equal(30m, p.ProposedGbp);
    }

    private static string TempDir() => Directory.CreateTempSubdirectory("ga-fc-").FullName;

    [Fact]
    public async Task Only_an_allow_listed_reviewer_can_approve_and_everything_is_audited()
    {
        var dir = TempDir();
        var store = new ReviewStore(dir, ["Damon"]);
        var p = await new FactCheckAgent(new FakePages(Page)).CheckAsync(Target(current: 28m));
        Assert.True(store.Add(p));
        Assert.False(store.Add(p)); // idempotent
        Assert.Throws<UnauthorizedAccessException>(() => store.Approve(p.Id, "factcheck-agent"));
        Assert.Throws<UnauthorizedAccessException>(() => store.Approve(p.Id, ""));
        Assert.Equal(ReviewStatus.Pending, store.Get(p.Id)!.Status);
        store.Approve(p.Id, "Damon", "matches the winter price list");
        Assert.Throws<InvalidOperationException>(() => store.Reject(p.Id, "Damon"));
        var outFile = Path.Combine(dir, "changes.json");
        var changes = store.ExportApproved(outFile, "Damon");
        Assert.Single(changes);
        var j = JsonDocument.Parse(File.ReadAllText(outFile)).RootElement.GetProperty("changes")[0];
        Assert.Equal(28m, j.GetProperty("old_gbp").GetDecimal());
        Assert.Equal(30m, j.GetProperty("new_gbp").GetDecimal());
        Assert.Equal("Damon", j.GetProperty("approved_by").GetString());
        Assert.Empty(store.ExportApproved(outFile, "Damon")); // exported once only
        Assert.Equal(["proposal_created", "approved", "exported"], store.ReadAudit().Select(a => a.Action));
        Assert.Equal(-1, store.VerifyAudit());
        var lines = File.ReadAllLines(store.AuditPath);
        lines[1] = lines[1].Replace("Damon", "Mallory");
        File.WriteAllLines(store.AuditPath, lines);
        Assert.Equal(1, store.VerifyAudit());
    }

    [Fact]
    public async Task Abstentions_cannot_be_approved_and_rejections_are_kept()
    {
        var store = new ReviewStore(TempDir());
        var p = await new FactCheckAgent(new FakePages(null)).CheckAsync(Target());
        store.Add(p);
        Assert.Throws<InvalidOperationException>(() => store.Approve(p.Id, "Damon"));
        store.Reject(p.Id, "Damon", "page gone; check by phone");
        Assert.Equal(ReviewStatus.Rejected, store.Get(p.Id)!.Status);
        Assert.Empty(store.ExportApproved(Path.Combine(TempDir(), "c.json"), "Damon"));
    }

    [Fact]
    public async Task Queue_flow_only_creates_pending_proposals_and_changes_no_data()
    {
        var course = Make.Course(7, Make.Fee(28m, true)) with { OfficialUrl = "https://www.club.test/" };
        course = course with { Fees = [course.Fees[0] with { SourceUrl = "https://club.test/green-fees" }] };
        var store = new CourseStore([course], new CourseFileMeta());
        var before = JsonSerializer.Serialize(store.Courses, Json.Options);
        var review = new ReviewStore(TempDir());
        var queue = new InMemoryMessageQueue(new QueueOptions());
        var agent = new FactCheckAgent(new FakePages(Page));
        var proc = new QueueProcessor(queue, [new FactCheckRequestHandler(store, agent, queue), new FactCheckProposalHandler(review)]);
        await queue.SendAsync(FactCheckQueues.Requests, JsonSerializer.Serialize(new FactCheckRequest(7, "test"), Json.Options));
        Assert.Equal(1, (await proc.DrainOnceAsync(FactCheckQueues.Requests)).Completed);
        Assert.Equal(1, (await proc.DrainOnceAsync(FactCheckQueues.Proposals)).Completed);
        var p = Assert.Single(review.List());
        Assert.Equal(ReviewStatus.Pending, p.Status);
        Assert.Equal("change", p.Verdict);
        Assert.Equal(before, JsonSerializer.Serialize(store.Courses, Json.Options));
    }

    [Fact]
    public void Same_site_ignores_www_and_rejects_other_hosts()
    {
        Assert.True(OfficialSite.SameSite("https://club.test/fees", "https://www.club.test/"));
        Assert.False(OfficialSite.SameSite("https://www.golfshake.com/club", "https://www.club.test/"));
        Assert.False(OfficialSite.SameSite(null, "https://www.club.test/"));
    }

    [Fact]
    public void Nine_hole_course_prefers_the_nine_hole_fee()
    {
        var html = "<table><tr><td>Visitors 9 holes</td><td>£14</td></tr><tr><td>Visitors 18 holes</td><td>£22</td></tr></table>";
        var (pick, _, _) = FeeExtractor.Decide(FeeExtractor.Candidates(PageText.Lines(html), nineHoleOnly: true));
        Assert.Equal(14m, pick!.Gbp);
        Assert.Equal("nine_hole", pick.Kind);
    }
}
