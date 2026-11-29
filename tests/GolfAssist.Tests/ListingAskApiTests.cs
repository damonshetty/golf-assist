using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace GolfAssist.Tests;

public class ListingAskApiTests
{
    private static WebApplicationFactory<Program> App() => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Testing");
        b.UseSetting("GolfAssist:DataPath", SampleData.Instance.Value.CoursesPath);
        b.UseSetting("GolfAssist:Messaging:RunWorkers", "false");
    });

    [Fact]
    public async Task Answers_from_one_listing_with_sources()
    {
        using var app = App();
        var r = await app.CreateClient().PostAsJsonAsync("/api/listings/20838/ask", new { question = "How much is 9 holes?" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var j = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Answered", j.GetProperty("status").GetString());
        Assert.Contains("£16", j.GetProperty("text").GetString());
        Assert.Equal("facts", j.GetProperty("mode").GetString());
        var src = j.GetProperty("sources")[0];
        Assert.StartsWith("https://fulneckgolfclub.co.uk/", src.GetProperty("url").GetString());
        Assert.Matches(@"^\d{4}-\d\d-\d\d$", src.GetProperty("checked_on").GetString()!);
    }

    [Fact]
    public async Task Unknown_listing_404_and_empty_question_400()
    {
        using var app = App();
        var c = app.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync("/api/listings/999999/ask", new { question = "fee?" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/listings/20838/ask", new { question = " " })).StatusCode);
    }

    [Fact]
    public async Task Venues_ask_alias_matches_listings_ask()
    {
        using var app = App();
        var c = app.CreateClient();
        var a = await (await c.PostAsJsonAsync("/api/listings/20838/ask", new { question = "How much is 9 holes?" })).Content.ReadFromJsonAsync<JsonElement>();
        var b = await (await c.PostAsJsonAsync("/api/venues/20838/ask", new { question = "How much is 9 holes?" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(a.GetProperty("status").GetString(), b.GetProperty("status").GetString());
        Assert.Equal(a.GetProperty("text").GetString(), b.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Not_stated_is_never_guessed()
    {
        using var app = App();
        var j = await (await app.CreateClient().PostAsJsonAsync("/api/listings/20838/ask", new { question = "What is the par?" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("NotStated", j.GetProperty("status").GetString());
        Assert.DoesNotContain("Par:", j.GetProperty("text").GetString());
    }
}

public class TripPlanApiTests
{
    private static WebApplicationFactory<Program> App() => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Testing");
        b.UseSetting("GolfAssist:DataPath", SampleData.Instance.Value.CoursesPath);
        b.UseSetting("GolfAssist:Messaging:RunWorkers", "false");
    });

    [Fact]
    public async Task Plans_with_reasons_and_ranks_only_hand_checked()
    {
        using var app = App();
        var r = await app.CreateClient().GetAsync("/api/trips/plan?lat=53.7997&lon=-1.5492&r=20&days=2&base=Leeds");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var j = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.StartsWith("Ranked only on green fees a person checked", j.GetProperty("ranking_rule").GetString());
        var ranked = j.GetProperty("ranked").EnumerateArray().ToList();
        Assert.NotEmpty(ranked);
        Assert.All(ranked, x => Assert.Matches(@"^\d{4}-\d\d-\d\d$", x.GetProperty("fee_checked_on").GetString()!));
        Assert.Equal(2, j.GetProperty("days").GetArrayLength());
        Assert.All(j.GetProperty("unranked").EnumerateArray(), x => Assert.Equal(JsonValueKind.Null, x.GetProperty("rank").ValueKind));
    }

    [Theory]
    [InlineData("/api/trips/plan?lat=10&lon=0")]
    [InlineData("/api/trips/plan?lat=53.8&lon=-1.5&days=30")]
    [InlineData("/api/trips/plan?lat=53.8&lon=-1.5&budget=-5")]
    [InlineData("/api/trips/plan")]
    public async Task Bad_queries_are_400(string url)
    {
        using var app = App();
        Assert.Equal(HttpStatusCode.BadRequest, (await app.CreateClient().GetAsync(url)).StatusCode);
    }
}
