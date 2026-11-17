using System.IO.Compression;
using System.Text;
using System.Text.Json;
using GolfAssist.Core.Data;
using GolfAssist.Core.Geo;
using GolfAssist.Core.Rag;
using GolfAssist.Core.Rag.Local;
using GolfAssist.Core.Search;

namespace GolfAssist.Tests;

/// <summary>Interface 1.3: stale_risk ("may have changed") and quote context / ambiguous_quote.</summary>
public class InterfaceV13Tests
{
    // Halifax (20796) layout, as on the official page on 16-17 Nov 2026: summer and winter tables both show "From £25.00".
    private const string Halifax =
        "<html><body><h2>Green Fees</h2><h3>Summer Green Fees</h3><p>April 1st to September 30th.</p>" +
        "<table><tr><th>Day / Rate</th><th>Amount</th></tr><tr><td>Monday</td><td>£25.00</td></tr><tr><td>Tuesday</td><td>From £25.00</td></tr>" +
        "<tr><td>Wednesday</td><td>From £40.00</td></tr></table>" +
        "<h3>Winter Green Fees</h3><p>October 1st to March 31st</p>" +
        "<table><tr><th>Day</th><th>Amount</th></tr><tr><td>Monday to Friday</td><td>From £25.00</td></tr><tr><td>Sunday after 10.30</td><td>£35.00</td></tr></table>" +
        "<p>We have a number of buggies for hire at £25 per round.</p><p>Last updated: 03 Nov 2026 22:05</p></body></html>";

    // ---------- quote context and ambiguous_quote ----------

    [Fact]
    public void Quote_context_identifies_the_row_and_the_recorded_text_picks_the_right_table()
    {
        var page = SnapshotQuoteSource.ReadPage(Halifax);
        var p = SnapshotQuoteSource.Pick(page.Lines, 25m, "From price Winter, 1 October - 31 March Winter Green Fees October 1st to March 31st Monday to Friday From £25.00")!;
        Assert.Equal("Monday to Friday | From £25.00", p.Line);
        Assert.StartsWith("Winter Green Fees … October 1st to March 31st", p.Context);
        Assert.EndsWith("Monday to Friday | From £25.00", p.Context);
        Assert.False(p.Ambiguous);
        Assert.True(p.Candidates >= 3);
    }

    [Fact]
    public void Amount_in_several_places_without_a_distinguishing_record_is_ambiguous()
    {
        var page = SnapshotQuoteSource.ReadPage(Halifax);
        var p = SnapshotQuoteSource.Pick(page.Lines, 25m, null)!;
        Assert.True(p.Ambiguous);
        var p2 = SnapshotQuoteSource.Pick(page.Lines, 25m, "weekday visitor")!; // matches nothing on the page
        Assert.True(p2.Ambiguous);
    }

    [Fact]
    public void Unique_amount_is_not_ambiguous_and_context_stops_at_the_previous_row()
    {
        var p = SnapshotQuoteSource.Pick(SnapshotQuoteSource.ReadPage(Halifax).Lines, 35m, null)!;
        Assert.False(p.Ambiguous);
        Assert.Equal(1, p.Candidates);
        Assert.Equal("Sunday after 10.30 | £35.00", p.Context); // previous line has an amount: stop
    }

    [Fact]
    public void Hurtmore_split_layout_context_carries_the_time_band()
    {
        const string html = "<html><body><div>1st Jan to 28th Mar</div><div>Before 12pm</div><div>From 12pm</div>" +
                            "<div><div>£</div><div>35.00</div></div><div><div>£</div><div>29.00</div></div></body></html>";
        var p = SnapshotQuoteSource.Pick(SnapshotQuoteSource.ReadPage(html).Lines, 35m, null)!;
        Assert.Equal("£ 35.00", p.Line);
        Assert.Equal("1st Jan to 28th Mar … Before 12pm … From 12pm … £ 35.00", p.Context);
        Assert.False(p.Ambiguous);
    }

    [Fact]
    public void The_same_block_repeated_for_mobile_and_desktop_is_not_ambiguous()
    {
        const string block = "<table><tr><td>Weekday</td><td>£30</td></tr></table>";
        var p = SnapshotQuoteSource.Pick(SnapshotQuoteSource.ReadPage("<html><body>" + block + "<p>x £5</p>" + block + "</body></html>").Lines, 30m, null)!;
        Assert.False(p.Ambiguous);
        Assert.Equal(2, p.Candidates);          // 1.3.1: every occurrence counts
        Assert.Equal(1, p.DistinctCandidates);  // ...but both have the same context, so not ambiguous
    }

    // ---------- the page's own last-updated date ----------

    [Theory]
    [InlineData("<p>Last updated: 03 Nov 2026 22:05</p>", "2026-11-03", "page_text")]
    [InlineData("<p>Page last updated on 3rd November 2026</p>", "2026-11-03", "page_text")]
    [InlineData("<p>Last modified November 3, 2026</p>", "2026-11-03", "page_text")]
    [InlineData("<p>Updated on 03/11/2026</p>", "2026-11-03", "page_text")]
    [InlineData("<meta property=\"article:modified_time\" content=\"2026-11-04T19:36:07+00:00\" />", "2026-11-04", "meta_modified_time")]
    [InlineData("<meta content=\"2026-11-04T19:36:07+00:00\" property=\"og:updated_time\">", "2026-11-04", "meta_modified_time")]
    [InlineData("<script type=\"application/ld+json\">{\"dateModified\":\"2026-10-22T14:46:26+01:00\"}</script>", "2026-10-22", "jsonld_date_modified")]
    public void Page_last_updated_is_read_from_text_meta_or_json_ld(string fragment, string date, string source)
    {
        var p = SnapshotQuoteSource.ReadPage("<html><head></head><body>" + fragment + "</body></html>", "2026-11-16T23:53:17+00:00");
        Assert.Equal((date, source), (p.LastUpdated, p.LastUpdatedSource));
    }

    [Theory]
    [InlineData("<p>Last Updated:</p><p>November 15, 2026</p>")] // label and date on separate lines (a course-status widget): not used
    [InlineData("<p>Last updated: 03 Dec 2026</p>")]               // after the snapshot was taken: ignored
    [InlineData("<p>Open since 03 Nov 2026</p>")]
    public void No_last_updated_date_when_not_clearly_stated(string fragment) =>
        Assert.Null(SnapshotQuoteSource.ReadPage("<html><body>" + fragment + "</body></html>", "2026-11-16T23:53:17+00:00").LastUpdated);

    // ---------- stale_risk + answer note ----------

    private static AnswerService Service(Course c, string dir)
    {
        var store = new CourseStore([c], new CourseFileMeta());
        var geo = new LocalGeocoder(store, SampleData.Instance.Value.GeoPath);
        var index = new CourseIndex(new HashingEmbeddingGenerator(), new InMemoryVectorStore());
        index.BuildAsync(store.Courses).GetAwaiter().GetResult();
        return new AnswerService(store, new CourseSearchService(store, geo), index, new QueryParser(store, geo), quotes: new SnapshotQuoteSource(dir));
    }

    private static Course Halifax20796(decimal gbp, string checkedOn) =>
        Make.Course(20796) with
        {
            Name = "The Halifax Golf Club",
            Fees = [Make.Fee(gbp, true) with { CheckedOn = checkedOn, Label = "From price", Season = "Winter, 1 October - 31 March",
                Covers = $"Winter Green Fees October 1st to March 31st Monday to Friday From £{gbp:0.00}" }],
        };

    [Fact]
    public async Task Page_updated_after_the_check_sets_stale_risk_and_adds_a_note()
    {
        var a = Service(Halifax20796(25m, "2026-11-02"), Snap(20796, Halifax));
        var r = await a.AskAsync("How much is a round at The Halifax Golf Club?");
        var e = Assert.Single(r.Evidence);
        Assert.True(e.StaleRisk);
        Assert.Equal([StaleReasonCodes.PageUpdatedAfterCheck], e.StaleReasons);
        Assert.Equal(("2026-11-03", "page_text"), (e.PageLastUpdated, e.PageLastUpdatedSource));
        Assert.True(r.StaleRisk);
        Assert.Contains("May have changed: The Halifax Golf Club's official page shows an update on 2026-11-03, after this fee was re-checked on 2026-11-02.", r.Answer);
        Assert.Equal("passed", r.GuardVerdict);
    }

    [Fact]
    public async Task Amount_missing_from_a_newer_snapshot_is_a_stale_risk_too()
    {
        // The 2 Nov record said £30; the 16 Nov snapshot has no £30 (Halifax before the 17 Nov re-check).
        var a = Service(Halifax20796(30m, "2026-11-02"), Snap(20796, Halifax.Replace("Last updated: 03 Nov 2026 22:05", "")));
        var r = await a.AskAsync("How much is a round at The Halifax Golf Club?");
        var e = Assert.Single(r.Evidence);
        Assert.Equal("amount_not_in_snapshot", e.QuoteStatus);
        Assert.Equal([StaleReasonCodes.AmountMissingFromNewerSnapshot], e.StaleReasons);
        Assert.Contains("fee was not found on a newer copy of the club's page (saved 2026-11-16)", r.Answer);
    }

    [Fact]
    public async Task Fee_checked_after_the_page_update_is_not_stale()
    {
        var a = Service(Halifax20796(25m, "2026-11-17"), Snap(20796, Halifax));
        var r = await a.AskAsync("How much is a round at The Halifax Golf Club?");
        var e = Assert.Single(r.Evidence);
        Assert.False(e.StaleRisk);
        Assert.Empty(e.StaleReasons);
        Assert.False(r.StaleRisk);
        Assert.DoesNotContain("May have changed", r.Answer);
        Assert.Equal("found", e.QuoteStatus);
        Assert.Equal("Monday to Friday | From £25.00", e.Quote);
        Assert.False(e.AmbiguousQuote);
        Assert.Contains("Winter Green Fees", e.QuoteContext);
    }

    private static string Snap(int id, string html)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ga-snap13-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        using (var gz = new GZipStream(File.Create(Path.Combine(dir, $"{id}.html.gz")), CompressionLevel.Fastest)) gz.Write(Encoding.UTF8.GetBytes(html));
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [id.ToString()] = new Dictionary<string, object> { ["course_id"] = id, ["file"] = $"{id}.html.gz", ["fetched_at"] = "2026-11-16T23:53:17+00:00", ["sha256"] = "abc" },
        }));
        return dir;
    }
}
