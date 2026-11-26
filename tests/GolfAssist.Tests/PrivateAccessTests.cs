using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace GolfAssist.Tests;

public class PrivateAccessTests
{
    private static WebApplicationFactory<Program> App(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["GolfAssist:DataPath"] = SampleData.Instance.Value.CoursesPath,
            ["GolfAssist:Messaging:RunWorkers"] = "false",
        };
        foreach (var kv in extra ?? []) settings[kv.Key] = kv.Value;
        foreach (var kv in settings) Environment.SetEnvironmentVariable(kv.Key.Replace(":", "__"), null);
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            foreach (var kv in settings) b.UseSetting(kv.Key, kv.Value);
        });
    }

    [Fact]
    public async Task Health_stays_open_and_api_is_closed_without_the_private_token()
    {
        using var app = App(new() { ["GolfAssist:Private:Token"] = "private-test-token" });
        var c = app.CreateClient();
        var health = await c.GetFromJsonAsync<System.Text.Json.JsonElement>("/healthz");
        Assert.True(health.GetProperty("private_access_required").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/search?location=Wigan")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/ask", new { question = "9-hole courses near Wigan" })).StatusCode);
    }

    [Fact]
    public async Task Api_opens_with_the_private_token_header()
    {
        using var app = App(new() { ["GolfAssist:Private:Token"] = "private-test-token" });
        var c = app.CreateClient();
        c.DefaultRequestHeaders.Add("X-GolfAssist-Token", "private-test-token");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/search?location=Wigan&holes=9")).StatusCode);
    }
}
