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
    public async Task Not_stated_is_never_guessed()
    {
        using var app = App();
        var j = await (await app.CreateClient().PostAsJsonAsync("/api/listings/20838/ask", new { question = "What is the par?" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("NotStated", j.GetProperty("status").GetString());
        Assert.DoesNotContain("Par:", j.GetProperty("text").GetString());
    }
}
