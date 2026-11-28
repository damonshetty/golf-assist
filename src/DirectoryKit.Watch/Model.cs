using System.Text.Json;
using System.Text.Json.Serialization;

namespace DirectoryKit.Watch;

/// <summary>One official page to watch for one listing. Topic is the site's word for what the page holds (e.g. "fees").</summary>
public sealed record WatchTarget(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("topic")] string Topic,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("listing_checked_on")] string? ListingCheckedOn = null);

public static class WatchTargetFile
{
    public static IReadOnlyList<WatchTarget> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement.TryGetProperty("targets", out var t) ? t : doc.RootElement;
        return arr.Deserialize<List<WatchTarget>>() ?? [];
    }
}

/// <summary>Per site: honest identity, politeness and which words make a line "relevant" to each topic.</summary>
public sealed record WatchProfile
{
    /// <summary>robots.txt product token (what Disallow groups match).</summary>
    public string ProductToken { get; init; } = "DirectoryKitChangeWatcher";
    /// <summary>Full User-Agent. Must name the site and a working contact page.</summary>
    public string UserAgent { get; init; } = "DirectoryKitChangeWatcher/0.1 (+https://example.org/contact/)";
    public int MinSecondsBetweenRequests { get; init; } = 10;
    public int TimeoutSeconds { get; init; } = 20;
    public int MaxBytes { get; init; } = 2_000_000;
    public int MaxTargetsPerRun { get; init; } = 40;
    public int DryRunMaxSites { get; init; } = 5;
    /// <summary>Topic -> words; a text line is hashed when it holds one of the words (or a money amount for money topics).</summary>
    public Dictionary<string, string[]> TopicWords { get; init; } = new()
    {
        ["fees"] = ["green fee", "green fees", "visitor", "twilight", "holes", "round", "weekday", "weekend", "junior", "price", "rate", "£"],
        ["visitors"] = ["visitor", "visitors", "handicap", "dress", "tee time", "society", "guest", "times"],
    };

    public static WatchProfile Load(string json) =>
        JsonSerializer.Deserialize<WatchProfile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new WatchProfile();
}

public enum WatchOutcome { Baseline, Unchanged, Changed, RobotsDisallowed, FetchProblem, SkippedNotHttps }

public sealed record WatchResult(
    WatchTarget Target, WatchOutcome Outcome, DateTimeOffset At, int? Status,
    string? OldHash, string? NewHash, IReadOnlyList<string> Added, IReadOnlyList<string> Removed, string Detail);

/// <summary>What was seen last time for a URL (only hashes and the relevant lines, no full pages).</summary>
public sealed record PageState(string Url, string Hash, string FullHash, DateTimeOffset SeenAt, List<string> Lines);
