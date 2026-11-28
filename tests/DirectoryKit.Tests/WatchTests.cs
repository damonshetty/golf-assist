using System.Net;
using DirectoryKit.Watch;
using DirectoryKit.Watch.Worker;

namespace DirectoryKit.Tests;

internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Fake web: url -> (status, body); records every request with the clock time and its User-Agent.</summary>
internal sealed class FakeWeb(ManualClock clock, Dictionary<string, (int Status, string Body)> pages) : HttpMessageHandler
{
    public List<(DateTimeOffset At, string Url, string Ua)> Seen { get; } = [];
    public int Concurrent, MaxConcurrent;
    public Dictionary<string, (int Status, string Body)> Pages => pages;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var c = Interlocked.Increment(ref Concurrent);
        MaxConcurrent = Math.Max(MaxConcurrent, c);
        await Task.Yield();
        Seen.Add((clock.Now, req.RequestUri!.ToString(), req.Headers.UserAgent.ToString()));
        clock.Now += TimeSpan.FromMilliseconds(300); // the request itself takes a moment
        Interlocked.Decrement(ref Concurrent);
        if (req.Method != HttpMethod.Get) throw new InvalidOperationException("watcher must only GET");
        return pages.TryGetValue(req.RequestUri!.ToString(), out var p)
            ? new HttpResponseMessage((HttpStatusCode)p.Status) { Content = new StringContent(p.Body) }
            : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") };
    }
}

public class WatchTests
{
    private static readonly WatchProfile Profile = new() { ProductToken = "TestWatcher", UserAgent = "TestWatcher/0.1 (+https://example.org/contact/)" };

    private static (ChangeWatcher W, PoliteFetcher F, FakeWeb Web, ManualClock Clock) Make(Dictionary<string, (int, string)> pages)
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 28, 22, 0, 0, TimeSpan.Zero));
        var web = new FakeWeb(clock, pages);
        var f = new PoliteFetcher(new HttpClient(web), Profile, clock, (t, _) => { clock.Now += t; return Task.CompletedTask; });
        return (new ChangeWatcher(f, Profile, clock), f, web, clock);
    }

    private const string Fees1 = "<html><head><title>x</title><script>var t=Date.now()</script></head><body><nav>Home Fees</nav><h1>Green fees</h1><table><tr><td>Weekday 18 holes</td><td>£30</td></tr><tr><td>Weekend</td><td>£40</td></tr></table><p>News: club dinner on Friday</p><footer>© 2026 Club</footer></body></html>";
    private const string Fees2 = "<html><body><h1>Green fees</h1><table><tr><td>Weekday 18 holes</td><td>£32</td></tr><tr><td>Weekend</td><td>£40</td></tr></table><p>News: quiz night</p></body></html>";

    [Theory]
    [InlineData("User-agent: *\nDisallow: /private/", "/fees", true)]
    [InlineData("User-agent: *\nDisallow: /", "/fees", false)]
    [InlineData("User-agent: TestWatcher\nDisallow: /fees\n\nUser-agent: *\nDisallow:", "/fees", false)]
    [InlineData("User-agent: PetalBot\nDisallow: /\n", "/fees", true)]
    [InlineData("User-agent: *\nDisallow: /\nAllow: /fees", "/fees", true)]
    [InlineData("User-agent: *\nDisallow: /*.pdf$", "/a.pdf", false)]
    [InlineData("User-agent: *\nDisallow: /*.pdf$", "/a.pdf?x=1", true)]
    [InlineData("User-agent: *\nDisallow: /green*fees", "/green-fees-2026", false)]
    public void Robots_rules(string body, string path, bool allowed) =>
        Assert.Equal(allowed, RobotsTxt.Evaluate("TestWatcher", new Uri("https://club.test" + path), 200, body).IsAllowed);

    [Fact]
    public void Robots_status_handling_and_crawl_delay()
    {
        var u = new Uri("https://club.test/fees");
        Assert.True(RobotsTxt.Evaluate("TestWatcher", u, 404, null).IsAllowed);
        Assert.False(RobotsTxt.Evaluate("TestWatcher", u, 503, null).IsAllowed);
        Assert.False(RobotsTxt.Evaluate("TestWatcher", u, null, null).IsAllowed);
        Assert.Equal(TimeSpan.FromSeconds(30), RobotsTxt.Evaluate("TestWatcher", u, 200, "User-agent: *\nCrawl-delay: 30").CrawlDelay);
    }

    [Fact]
    public void Normaliser_drops_scripts_nav_footer_and_volatile_bits_but_keeps_prices()
    {
        var lines = TextNormaliser.Lines(Fees1);
        Assert.DoesNotContain(lines, l => l.Contains("Date.now") || l.Contains("Home Fees") || l.Contains("2026 Club"));
        Assert.Contains(lines, l => l.Contains("£30"));
        var rel = TextNormaliser.Relevant(lines, Profile.TopicWords["fees"]);
        Assert.DoesNotContain(rel, l => l.Contains("club dinner"));
        Assert.Equal(TextNormaliser.Hash(rel), TextNormaliser.Hash(TextNormaliser.Relevant(TextNormaliser.Lines(Fees1.Replace("<td>", "<td class=\"a\">  ")), Profile.TopicWords["fees"])));
    }

    [Fact]
    public async Task Baseline_then_unchanged_then_changed_only_the_change_is_flagged()
    {
        var pages = new Dictionary<string, (int, string)> { ["https://club.test/robots.txt"] = (200, "User-agent: *\nDisallow: /admin"), ["https://club.test/fees"] = (200, Fees1) };
        var state = new Dictionary<string, PageState>();
        var t = new[] { new WatchTarget("1", "Club", "fees", "https://club.test/fees", "2026-11-18") };
        var (w, _, _, _) = Make(pages);
        var r1 = await w.RunAsync(t, state, false, null, default);
        Assert.Equal(WatchOutcome.Baseline, r1.Results.Single().Outcome);
        Assert.Empty(TrackerCsv.Rows(r1));
        pages["https://club.test/fees"] = (200, Fees1.Replace("club dinner on Friday", "AGM"));
        var r2 = await Make(pages).W.RunAsync(t, state, false, null, default);
        Assert.Equal(WatchOutcome.Unchanged, r2.Results.Single().Outcome);
        pages["https://club.test/fees"] = (200, Fees2);
        var r3 = await Make(pages).W.RunAsync(t, state, false, null, default);
        var c = r3.Results.Single();
        Assert.Equal(WatchOutcome.Changed, c.Outcome);
        Assert.Contains(c.Added, l => l.Contains("£32"));
        Assert.Contains(c.Removed, l => l.Contains("£30"));
        var row = Assert.Single(TrackerCsv.Rows(r3));
        Assert.Equal("page changed", row[5]);
        Assert.Equal("to recheck", row[12]);
    }

    [Fact]
    public async Task Robots_disallow_is_flagged_and_the_page_is_never_fetched()
    {
        var pages = new Dictionary<string, (int, string)> { ["https://club.test/robots.txt"] = (200, "User-agent: *\nDisallow: /"), ["https://club.test/fees"] = (200, Fees1) };
        var (w, _, web, _) = Make(pages);
        var run = await w.RunAsync([new WatchTarget("1", "Club", "fees", "https://club.test/fees")], new Dictionary<string, PageState>(), false, null, default);
        Assert.Equal(WatchOutcome.RobotsDisallowed, run.Results.Single().Outcome);
        Assert.DoesNotContain(web.Seen, s => s.Url.EndsWith("/fees"));
        Assert.Equal("robots.txt disallows: check by hand", Assert.Single(TrackerCsv.Rows(run))[5]);
    }

    [Fact]
    public async Task At_least_ten_seconds_between_requests_one_at_a_time_honest_UA()
    {
        var pages = new Dictionary<string, (int, string)>();
        var targets = new List<WatchTarget>();
        foreach (var h in new[] { "a", "b", "c" })
        {
            pages[$"https://{h}.test/robots.txt"] = (200, h == "b" ? "User-agent: *\nCrawl-delay: 25" : "");
            pages[$"https://{h}.test/fees"] = (200, Fees1);
            pages[$"https://{h}.test/visitors"] = (200, Fees1);
            targets.Add(new($"{h}1", h, "fees", $"https://{h}.test/fees"));
            targets.Add(new($"{h}2", h, "visitors", $"https://{h}.test/visitors"));
        }
        var (w, _, web, _) = Make(pages);
        await w.RunAsync(targets, new Dictionary<string, PageState>(), false, null, default);
        Assert.Equal(9, web.Seen.Count); // 3 robots + 6 pages
        for (var i = 1; i < web.Seen.Count; i++) Assert.True(web.Seen[i].At - web.Seen[i - 1].At >= TimeSpan.FromSeconds(10), $"gap before {web.Seen[i].Url}");
        var b = web.Seen.Where(s => s.Url.StartsWith("https://b.test/")).Select(s => s.At).ToList();
        Assert.True(b[2] - b[1] >= TimeSpan.FromSeconds(25)); // crawl-delay honoured between pages on that host
        Assert.Equal(1, web.MaxConcurrent);
        Assert.All(web.Seen, s => Assert.Equal(Profile.UserAgent, s.Ua));
    }

    [Fact]
    public async Task Parallel_callers_still_get_one_request_at_a_time()
    {
        var pages = new Dictionary<string, (int, string)> { ["https://a.test/x"] = (200, "x") };
        var (_, f, web, _) = Make(pages);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => f.GetAsync(new Uri("https://a.test/x"), default)));
        Assert.Equal(1, web.MaxConcurrent);
    }

    [Fact]
    public void Dry_run_never_picks_more_than_five_sites()
    {
        var (w, _, _, _) = Make([]);
        var targets = Enumerable.Range(1, 9).SelectMany(i => new[] { new WatchTarget($"{i}", $"C{i}", "fees", $"https://c{i}.test/fees"), new WatchTarget($"{i}v", $"C{i}", "visitors", $"https://c{i}.test/v") }).ToList();
        Assert.Equal(5, w.Pick(targets, dryRun: true, maxSites: 50, out _).Select(t => new Uri(t.Url).Host).Distinct().Count());
        Assert.Equal(3, w.Pick(targets, dryRun: true, maxSites: 3, out _).Select(t => new Uri(t.Url).Host).Distinct().Count());
        Assert.Single(w.Pick([new WatchTarget("x", "X", "fees", "ftp://x.test/"), targets[0]], true, null, out var skipped));
        Assert.Single(skipped);
    }

    [Fact]
    public void Tracker_csv_neutralises_formulas_and_does_not_repeat_open_flags()
    {
        Assert.Equal("'=HYPERLINK(\"x\")", TrackerCsv.Esc("=HYPERLINK(\"x\")").Trim('"').Replace("\"\"", "\""));
        var run = new WatchRun(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, true, "ua", 1, 2,
            [new WatchResult(new WatchTarget("1", "Club, The", "fees", "https://c.test/f"), WatchOutcome.Changed, DateTimeOffset.UnixEpoch, 200, "aa", "bb", ["£32"], ["£30"], "1 added")], []);
        var p = Path.Combine(Path.GetTempPath(), $"tracker-{Guid.NewGuid():n}.csv");
        Assert.Equal(1, TrackerCsv.Append(p, run));
        Assert.Equal(0, TrackerCsv.Append(p, run));
        var lines = File.ReadAllLines(p);
        Assert.Equal(2, lines.Length);
        Assert.Equal("Club, The", TrackerCsv.Split(lines[1])[2]);
        File.Delete(p);
    }

    [Fact]
    public async Task Function_refuses_a_dishonest_user_agent_or_a_fast_profile()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(dir, "t.json"), "{\"targets\":[]}");
        File.WriteAllText(Path.Combine(dir, "p.json"), "{\"userAgent\":\"Mozilla/5.0\"}");
        var s = new WatchSettings(Path.Combine(dir, "t.json"), Path.Combine(dir, "p.json"), Path.Combine(dir, "s.json"), Path.Combine(dir, "r.csv"), dir, true, null, false);
        var log = new StringWriter();
        Assert.Equal(2, await new ChangeWatchFunction(s, new HttpClient(), TimeProvider.System, log).Run(new TimerInfo(DateTimeOffset.UtcNow)));
        File.WriteAllText(Path.Combine(dir, "p.json"), "{\"userAgent\":\"X/1 (+https://example.org/c/)\",\"minSecondsBetweenRequests\":2}");
        Assert.Equal(2, await new ChangeWatchFunction(s, new HttpClient(), TimeProvider.System, log).Run(new TimerInfo(DateTimeOffset.UtcNow)));
        Assert.False(File.Exists(Path.Combine(dir, "r.csv")));
        Directory.Delete(dir, true);
    }
}
