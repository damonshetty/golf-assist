using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GolfAssist.Core.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace GolfAssist.Tests;

public class ListingUrlTests
{
    [Theory]
    [InlineData("http://localhost:8083/places/ganton-golf-club/", "https://ukgolfmap.co.uk", "https://ukgolfmap.co.uk/places/ganton-golf-club/")]
    [InlineData("http://localhost:8083/places/ganton-golf-club/", "https://ukgolfmap.co.uk/", "https://ukgolfmap.co.uk/places/ganton-golf-club/")]
    [InlineData("https://ukgolfmap.co.uk/places/ganton-golf-club/", "https://ukgolfmap.co.uk", "https://ukgolfmap.co.uk/places/ganton-golf-club/")]
    public void Rewrite_keeps_the_places_path_and_changes_the_origin(string from, string basis, string expected)
        => Assert.Equal(expected, ListingUrls.Rewrite(from, basis));

    [Fact]
    public void Rewrite_is_a_no_op_when_the_base_is_empty()
        => Assert.Equal("http://localhost:8083/places/ganton-golf-club/", ListingUrls.Rewrite("http://localhost:8083/places/ganton-golf-club/", null));

    [Fact]
    public void Load_rewrites_sample_listing_urls_when_a_base_is_set()
    {
        var store = CourseStore.Load(SampleData.Instance.Value.CoursesPath, "https://ukgolfmap.co.uk");
        Assert.NotEmpty(store.Courses);
        Assert.All(store.Courses, c =>
        {
            Assert.StartsWith("https://ukgolfmap.co.uk/places/", c.ListingUrl);
            Assert.DoesNotContain("localhost", c.ListingUrl, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Load_leaves_exported_urls_when_no_base_is_set()
    {
        var store = CourseStore.Load(SampleData.Instance.Value.CoursesPath);
        Assert.Contains(store.Courses, c => c.ListingUrl.Contains("localhost:8083", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Api_search_uses_the_configured_listing_base()
    {
        var settings = new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Messaging:RunWorkers"] = "false",
            ["GolfAssist:ListingBaseUrl"] = "https://ukgolfmap.co.uk",
        };
        foreach (var kv in settings) Environment.SetEnvironmentVariable(kv.Key.Replace(":", "__"), null);
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            foreach (var kv in settings) b.UseSetting(kv.Key, kv.Value);
        });
        var c = app.CreateClient();
        var json = await c.GetFromJsonAsync<JsonElement>("/api/search?location=Wigan&holes=9&max_fee=20");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/search?location=Wigan&holes=9&max_fee=20")).StatusCode);
        var url = json.GetProperty("results")[0].GetProperty("listing_url").GetString();
        Assert.StartsWith("https://ukgolfmap.co.uk/places/", url);
        Assert.DoesNotContain("localhost", url, StringComparison.OrdinalIgnoreCase);
    }
}
