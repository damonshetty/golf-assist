using System.Net;
using System.Text.Json;
using GolfAssist.Core.Data;
using GolfAssist.Core.Messaging;
using GolfAssist.Core.Rag;
using GolfAssist.Core.Rag.Local;
using GolfAssist.Core.Reports;
using Microsoft.Extensions.Time.Testing;

namespace GolfAssist.Tests;

public class QueueTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero));
    private InMemoryMessageQueue NewQueue(int max = 3) => new(new QueueOptions { MaxDeliveryCount = max, BaseBackoff = TimeSpan.FromSeconds(2) }, _time);

    [Fact]
    public async Task Failed_message_retries_with_exponential_backoff()
    {
        var q = NewQueue();
        await q.SendAsync("x", "{}", "m1");
        var m = (await q.ReceiveAsync("x"))!;
        Assert.Equal(1, m.DeliveryCount);
        await q.AbandonAsync(m, "boom");
        Assert.Null(await q.ReceiveAsync("x"));          // hidden during backoff (2 s)
        _time.Advance(TimeSpan.FromSeconds(2));
        m = (await q.ReceiveAsync("x"))!;
        Assert.Equal(2, m.DeliveryCount);
        Assert.Equal("boom", m.LastError);
        await q.AbandonAsync(m, "boom");
        _time.Advance(TimeSpan.FromSeconds(3));
        Assert.Null(await q.ReceiveAsync("x"));          // second backoff is 4 s
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(await q.ReceiveAsync("x"));
    }

    [Fact]
    public async Task Dead_letters_at_max_delivery_count_and_replays()
    {
        var q = NewQueue(max: 2);
        await q.SendAsync("x", "{}", "m1");
        for (var i = 0; i < 2; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(10));
            await q.AbandonAsync((await q.ReceiveAsync("x"))!, "still failing");
        }
        var dead = Assert.Single(await q.PeekDeadLettersAsync("x"));
        Assert.Equal("still failing", dead.LastError);
        Assert.Equal(1, await q.ReplayDeadLettersAsync("x", "m1"));
        Assert.Empty(await q.PeekDeadLettersAsync("x"));
        Assert.Equal(1, (await q.ReceiveAsync("x"))!.DeliveryCount);
    }

    [Fact]
    public async Task Duplicate_pending_message_is_ignored()
    {
        var q = NewQueue();
        await q.SendAsync("x", "{}", "same");
        await q.SendAsync("x", "{}", "same");
        Assert.Equal(1, await q.PendingCountAsync("x"));
    }

    [Fact]
    public async Task Processor_dead_letters_a_handler_that_always_fails()
    {
        var q = NewQueue(max: 2);
        var p = new QueueProcessor(q, [new Failing()]);
        await q.SendAsync("fail", "{}");
        await p.DrainOnceAsync("fail");
        _time.Advance(TimeSpan.FromMinutes(1));
        var r = await p.DrainOnceAsync("fail");
        Assert.Equal(1, r.Failed);
        Assert.Single(await q.PeekDeadLettersAsync("fail"));
    }

    [Fact]
    public void Webhook_signature_round_trip()
    {
        var sig = WebhookSignature.Compute("s3cret", "{\"course_id\":1}");
        Assert.True(WebhookSignature.Verify("s3cret", "{\"course_id\":1}", sig));
        Assert.False(WebhookSignature.Verify("s3cret", "{\"course_id\":2}", sig));
        Assert.False(WebhookSignature.Verify(null, "x", sig));
    }

    private sealed class Failing : IMessageHandler
    {
        public string Queue => "fail";
        public Task HandleAsync(QueueMessage message, CancellationToken ct) => throw new InvalidOperationException("nope");
    }
}

public class ReindexFlowTests
{
    [Fact]
    public async Task Course_saved_in_WordPress_is_re_embedded()
    {
        var store = CourseStore.Load(SampleData.Instance.Value.CoursesPath);
        var index = new CourseIndex(new HashingEmbeddingGenerator(), new InMemoryVectorStore());
        await index.BuildAsync(store.Courses);
        var leven = store.Courses.Single(c => c.Name == "Leven Links");
        var updated = leven with { VisitorPolicy = leven.VisitorPolicy with { Rules = "Zebracorn dress code on Sundays" } };
        var source = new FakeSource(new() { [leven.Id] = updated });
        var q = new InMemoryMessageQueue(new QueueOptions());
        var p = new QueueProcessor(q, [new ReindexHandler(source, store, index)]);

        await q.SendAsync(QueueNames.Reindex, JsonSerializer.Serialize(new CourseChanged(leven.Id, "2026-11-16T10:00"), Json.Options));
        var r = await p.DrainOnceAsync(QueueNames.Reindex);

        Assert.Equal(1, r.Completed);
        Assert.Equal(1, index.Reindexed);
        Assert.Equal(leven.Id, (await index.SearchAsync("zebracorn", 1))[0]);
        Assert.Equal("Zebracorn dress code on Sundays", store.Get(leven.Id)!.VisitorPolicy.Rules);
    }

    [Fact]
    public async Task Unpublished_course_is_removed_from_store_and_index()
    {
        var store = CourseStore.Load(SampleData.Instance.Value.CoursesPath);
        var index = new CourseIndex(new HashingEmbeddingGenerator(), new InMemoryVectorStore());
        await index.BuildAsync(store.Courses);
        var id = store.Courses[0].Id;
        var handler = new ReindexHandler(new FakeSource(new()), store, index);
        await handler.HandleAsync(new QueueMessage("1", QueueNames.Reindex, $"{{\"course_id\":{id}}}", 1, DateTimeOffset.UtcNow), default);
        Assert.Null(store.Get(id));
        Assert.Equal(store.Courses.Count, index.Count);
    }

    private sealed class FakeSource(Dictionary<int, Course> courses) : ICourseSource
    {
        public Task<Course?> FetchAsync(int courseId, CancellationToken ct = default) => Task.FromResult(courses.GetValueOrDefault(courseId));
    }
}

public class ReportFlowTests
{
    private const string Page = """
        <html><head><script>var x = "£999";</script></head><body>
        <h1>Visitors</h1><p>Visitors are welcome every day.</p>
        <p>Green fees: 18 holes £32 weekday, £38 weekend. Our 18-hole course is a par 70.</p>
        </body></html>
        """;

    [Fact]
    public async Task Report_fetches_only_the_official_site_and_stores_a_pending_suggestion()
    {
        var (handler, http, suggestions, store) = Build(robots: "User-agent: *\nDisallow: /private", page: Page);
        var course = store.Courses.Single(c => c.Name == "Wigan Golf Club");
        await handler.HandleAsync(Msg(course.Id), default);

        var fix = Assert.Single(await suggestions.ListAsync());
        Assert.Equal(SuggestedFix.PendingApproval, fix.Status);
        Assert.Contains(fix.Candidates, f => f.Field == "fee" && f.Value == "£32" && f.Quote.Contains("Green fees"));
        Assert.Contains(fix.Candidates, f => f.Field == "holes" && f.Value == "18");
        Assert.Contains(fix.Candidates, f => f.Field == "visitor_policy");
        Assert.DoesNotContain(fix.Candidates, f => f.Value == "£999"); // script text ignored
        Assert.All(fix.Candidates, f => Assert.StartsWith(course.OfficialUrl!.TrimEnd('/'), f.EvidenceUrl));
        Assert.All(http.Requests, u => Assert.Equal(new Uri(course.OfficialUrl!).Host, u.Host));
        Assert.Equal(2, http.Requests.Count); // robots.txt + the one page
        Assert.Equal(course.VisitorPolicy, store.Get(course.Id)!.VisitorPolicy); // nothing applied
    }

    [Fact]
    public async Task Robots_disallow_means_no_page_fetch()
    {
        var (handler, http, suggestions, store) = Build(robots: "User-agent: *\nDisallow: /", page: Page);
        await handler.HandleAsync(Msg(store.Courses.Single(c => c.Name == "Wigan Golf Club").Id), default);
        Assert.Single(http.Requests); // robots.txt only
        var fix = Assert.Single(await suggestions.ListAsync());
        Assert.Empty(fix.Candidates);
        Assert.Contains("robots.txt", fix.Note);
    }

    [Fact]
    public async Task Same_url_is_fetched_once_even_for_repeat_reports()
    {
        var (handler, http, _, store) = Build(robots: "", page: Page);
        var id = store.Courses.Single(c => c.Name == "Wigan Golf Club").Id;
        await handler.HandleAsync(Msg(id, "r1"), default);
        await handler.HandleAsync(Msg(id, "r2"), default);
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public async Task Site_down_retries_then_dead_letters()
    {
        var (handler, _, _, store) = Build(robots: "", page: null);
        var time = new FakeTimeProvider();
        var q = new InMemoryMessageQueue(new QueueOptions { MaxDeliveryCount = 2 }, time);
        var p = new QueueProcessor(q, [handler]);
        await q.SendAsync(QueueNames.ReportChange, Msg(store.Courses.Single(c => c.Name == "Wigan Golf Club").Id).Body);
        await p.DrainOnceAsync(QueueNames.ReportChange);
        time.Advance(TimeSpan.FromMinutes(5));
        await p.DrainOnceAsync(QueueNames.ReportChange);
        Assert.Single(await q.PeekDeadLettersAsync(QueueNames.ReportChange));
    }

    [Theory]
    [InlineData("User-agent: *\nDisallow: /admin", "/fees", true)]
    [InlineData("User-agent: *\nDisallow: /", "/fees", false)]
    [InlineData("User-agent: *\nDisallow: /\nAllow: /fees", "/fees", true)]
    [InlineData("User-agent: GolfAssistBot\nDisallow: /\n\nUser-agent: *\nAllow: /", "/fees", false)]
    [InlineData("User-agent: *\nDisallow: /*.pdf$", "/fees.pdf", false)]
    public void Robots_rules(string robots, string path, bool allowed) =>
        Assert.Equal(allowed, RobotsTxt.Parse(robots).IsAllowed(PoliteFetcher.UserAgent, path));

    private static QueueMessage Msg(int courseId, string reportId = "r1") =>
        new("m-" + reportId, QueueNames.ReportChange, JsonSerializer.Serialize(new ChangeReport(reportId, courseId, "fee", "Price looks out of date"), Json.Options), 1, DateTimeOffset.UtcNow);

    private static (ReportChangeHandler, StubHttp, InMemorySuggestionStore, CourseStore) Build(string robots, string? page)
    {
        var http = new StubHttp(robots, page);
        var store = CourseStore.Load(SampleData.Instance.Value.CoursesPath);
        var s = new InMemorySuggestionStore();
        return (new ReportChangeHandler(store, new PoliteFetcher(new HttpClient(http)), s), http, s, store);
    }

    private sealed class StubHttp(string robots, string? page) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            Assert.Contains("GolfAssistBot", request.Headers.UserAgent.ToString());
            if (request.RequestUri!.AbsolutePath == "/robots.txt")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(robots) });
            return Task.FromResult(page == null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("down") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page) });
        }
    }
}
