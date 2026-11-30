using System.Text.Json;
using GolfAssist.Core.Data;
using GolfAssist.Core.Geo;
using GolfAssist.Core.Rag;
using GolfAssist.Core.Rag.Local;
using GolfAssist.Core.Search;
using Microsoft.Extensions.AI;

namespace GolfAssist.Tests;

/// <summary>
/// 30 Nov 2026 (Damon on live: "Formby £155 for 18 holes"). A seasonal or day-dependent fee is quoted with its days and
/// season, and with the other bands the club publishes (weekend, later seasons) from the listing's own price details.
/// A course whose fee is not seasonal never gets bands, and no band is ever made up.
/// </summary>
public class SeasonalFeeAnswerTests
{
    // Mirrors Formby Golf Club's record (official https://www.formbygolfclub.co.uk/play/play-formby/, rechecked Nov 2026).
    private static Course Seaside() => new()
    {
        Id = 990201, Name = "Seaside Dunes Golf Club", ListingUrl = "https://dir.test/places/seaside-dunes/", OfficialUrl = "https://www.seasidedunes.test/",
        Holes = [18], Types = ["Golf courses", "Links"], Town = "Testport", County = "Testshire", Lat = 53.56, Lng = -3.07,
        VisitorPolicy = new VisitorPolicy { Access = "visitors_welcome" },
        Fees =
        [
            new Fee { Kind = "unspecified", Label = "From price", Gbp = 180, Covers = "adult, Monday to Friday", Season = "October 2026", SeasonEnded = true, SourceUrl = "https://www.seasidedunes.test/play/" },
            new Fee { Kind = "unspecified", Label = "Current season", Gbp = 155, Covers = "adult Monday - Friday", Season = "November 2026 - February 2027: £155", CheckedOn = "2026-11-02", IsHandRechecked = true, SourceUrl = "https://www.seasidedunes.test/play/" },
        ],
        FeeDetails = "The from price is for: adult, Monday to Friday, November 2026 - February 2027. Same period Saturday/Sunday £175. Juniors half price (£77.50 weekday). March 2027 £180 weekday / £205 weekend. April-September 2027 £320 / £350.",
    };

    // Not seasonal: one all-year fee. Its price details mention other money (buggy hire) that must never be quoted as a band.
    private static Course Plain() => new()
    {
        Id = 990202, Name = "Plainfield Parkland Golf Club", ListingUrl = "https://dir.test/places/plainfield/", OfficialUrl = "https://plainfield.test/",
        Holes = [18], Types = ["Golf courses"], Town = "Plaintown", County = "Testshire", Lat = 53.4, Lng = -2.5,
        VisitorPolicy = new VisitorPolicy { Access = "visitors_welcome" },
        Fees = [new Fee { Kind = "eighteen_hole", Gbp = 30, Covers = "18 holes", Season = "Current", CheckedOn = "2026-11-02", IsHandRechecked = true, SourceUrl = "https://plainfield.test/fees" }],
        FeeDetails = "Buggy hire £25. Society packages £45.",
    };

    // Seasonal, but the seasonal fee has ended (not re-checked for now): no bands, fee unknown.
    private static Course Ended() => new()
    {
        Id = 990203, Name = "Endedmoor Golf Club", ListingUrl = "https://dir.test/places/endedmoor/", OfficialUrl = "https://endedmoor.test/",
        Holes = [18], Types = ["Golf courses"], Town = "Moortown", County = "Testshire", Lat = 53.3, Lng = -2.4,
        VisitorPolicy = new VisitorPolicy { Access = "visitors_welcome" },
        Fees = [new Fee { Kind = "unspecified", Gbp = 40, Covers = "weekday", Season = "Summer 2026", CheckedOn = "2026-07-01", SeasonEnded = true, IsHandRechecked = false }],
        FeeDetails = "Weekend £50. Winter 2026/27 £35.",
    };

    private static async Task<AnswerService> Answers(IChatClient? chat = null)
    {
        var store = new CourseStore(CourseStore.Load(SampleData.Instance.Value.CoursesPath).Courses.Concat([Seaside(), Plain(), Ended()]));
        var geo = new LocalGeocoder(store, SampleData.Instance.Value.GeoPath);
        var index = new CourseIndex(new HashingEmbeddingGenerator(), new InMemoryVectorStore());
        await index.BuildAsync(store.Courses);
        return new AnswerService(store, new CourseSearchService(store, geo), index, new QueryParser(store, geo), chat);
    }

    [Fact]
    public async Task Seasonal_weekday_fee_names_days_season_and_the_other_published_bands()
    {
        var r = await (await Answers()).AskAsync("What is the green fee at Seaside Dunes Golf Club?");
        Assert.True(r.Guard.Passed, string.Join("; ", r.Guard.Violations));
        Assert.Contains("Green fee: £155 (adult Monday - Friday; November 2026 - February 2027)", r.Answer);
        Assert.Contains("Other prices the club publishes:", r.Answer);
        Assert.Contains("Saturday/Sunday £175", r.Answer);
        Assert.Contains("April-September 2027 £320", r.Answer);
        Assert.DoesNotContain("£155 for 18 holes", r.Answer);
    }

    [Fact]
    public async Task Non_seasonal_fee_gets_no_bands_and_no_invented_amounts()
    {
        var r = await (await Answers()).AskAsync("What is the green fee at Plainfield Parkland Golf Club?");
        Assert.True(r.Guard.Passed);
        Assert.Contains("Green fee: £30 (18 holes)", r.Answer);
        Assert.DoesNotContain("Other prices", r.Answer);
        Assert.DoesNotContain("£25", r.Answer);
        Assert.DoesNotContain("£45", r.Answer);
        Assert.Empty(FeeRules.OtherBandAmounts(Plain()));
    }

    [Fact]
    public async Task Ended_seasonal_fee_shows_no_bands()
    {
        var r = await (await Answers()).AskAsync("What is the green fee at Endedmoor Golf Club?");
        Assert.DoesNotContain("Other prices", r.Answer);
        Assert.DoesNotContain("£50", r.Answer);
        Assert.DoesNotContain("£35", r.Answer);
        Assert.Empty(FeeRules.OtherBandAmounts(Ended()));
    }

    [Fact]
    public async Task Model_may_quote_published_bands_of_the_seasonal_course_only()
    {
        var ok = JsonSerializer.Serialize(new { answer = "Seaside Dunes Golf Club is £155 for adults on weekdays this winter; weekends are £175 and summer weekdays £320.", citations = new[] { 990201 } });
        var r = await (await Answers(new FakeChat(ok))).AskAsync("What is the green fee at Seaside Dunes Golf Club?", AnswerMode.Llm);
        Assert.Equal("llm", r.Mode);
        Assert.StartsWith("Seaside Dunes Golf Club is £155", r.Answer);

        // £25 is in Plainfield's details, but Plainfield's fee isn't seasonal, so it is not a quotable band.
        var bad = JsonSerializer.Serialize(new { answer = "Plainfield Parkland Golf Club is £25.", citations = new[] { 990202 } });
        var r2 = await (await Answers(new FakeChat(bad))).AskAsync("What is the green fee at Plainfield Parkland Golf Club?", AnswerMode.Llm);
        Assert.Equal("llm-fallback", r2.Mode);
        Assert.DoesNotContain("£25", r2.Answer);
    }

    [Theory]
    [InlineData("adult Monday - Friday", null, true)]
    [InlineData("18 holes", "Current", false)]
    [InlineData("18 holes", null, false)]
    [InlineData(null, "April - September 2027", true)]
    [InlineData("weekend", null, true)]
    public void Qualified_fee_detection(string? covers, string? season, bool expected) =>
        Assert.Equal(expected, FeeRules.IsQualified(new Fee { Covers = covers, Season = season, Gbp = 10 }));

    [Fact]
    public void Basis_drops_the_trailing_price_and_a_repeated_season()
    {
        Assert.Equal("adult Monday - Friday; November 2026 - February 2027", FeeRules.Basis(new Fee { Covers = "adult Monday - Friday", Season = "November 2026 - February 2027: £155" }));
        Assert.Equal("adult, Monday to Friday, November 2026 - February 2027", FeeRules.Basis(new Fee { Covers = "adult, Monday to Friday, November 2026 - February 2027", Season = "November 2026 – February 2027" }));
    }

    private sealed class FakeChat(string reply) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("Fake", null, "m") : null;
        public void Dispose() { }
    }
}
