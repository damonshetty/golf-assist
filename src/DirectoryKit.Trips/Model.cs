using System.Text.Json;
using System.Text.Json.Serialization;

namespace DirectoryKit.Trips;

public sealed record FeeItem(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("amount")] decimal Amount);

public sealed record VenueFees(
    [property: JsonPropertyName("items")] IReadOnlyList<FeeItem> Items,
    [property: JsonPropertyName("hand_checked")] bool HandChecked,
    [property: JsonPropertyName("checked_on")] string? CheckedOn,
    [property: JsonPropertyName("source_url")] string? SourceUrl,
    [property: JsonPropertyName("season")] string? Season,
    [property: JsonPropertyName("from_covers")] string? FromCovers,
    /// <summary>True when the venue doesn't date its price list (the fee was still checked on CheckedOn).</summary>
    [property: JsonPropertyName("list_undated")] bool ListUndated = false,
    /// <summary>Set when the official fee is out of date (season ended, or an earlier year's list): the site's note. Never ranked.</summary>
    [property: JsonPropertyName("out_of_date")] string? OutOfDate = null,
    /// <summary>Day limit on the "from" fee in the venue's words ("Mondays only").</summary>
    [property: JsonPropertyName("from_days")] string? FromDays = null);

/// <summary>One listing as exported by the site (see tools/trips/export-trip-venues.php for the golf export).</summary>
public sealed record TripVenue(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("town")] string? Town,
    [property: JsonPropertyName("lat")] double? Lat,
    [property: JsonPropertyName("lon")] double? Lon,
    [property: JsonPropertyName("pin_confirmed")] bool PinConfirmed,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("access")] string Access,
    [property: JsonPropertyName("access_label")] string? AccessLabel,
    [property: JsonPropertyName("source_url")] string? SourceUrl,
    [property: JsonPropertyName("checked_on")] string? CheckedOn,
    [property: JsonPropertyName("holes")] string? Holes,
    [property: JsonPropertyName("visitor_times")] string? VisitorTimes,
    [property: JsonPropertyName("booking_url")] string? BookingUrl,
    [property: JsonPropertyName("stays")] string? Stays,
    [property: JsonPropertyName("fee")] VenueFees Fee);

/// <summary>Site wording and rules, so another directory (e.g. fisheries) can reuse the planner with its own words.</summary>
public sealed record TripProfile
{
    public string Kind { get; init; } = "golf";
    public string One { get; init; } = "course";
    public string Many { get; init; } = "courses";
    public string Owner { get; init; } = "club";
    /// <summary>Access codes that take visitors. Anything else is excluded with a reason.</summary>
    public IReadOnlyList<string> VisitorAccess { get; init; } = ["visitors_welcome", "visitors_some_days", "pay_and_play"];
    /// <summary>Fee kinds that can be the rank price, in order of preference (the "from" fee is skipped when it only covers a short round).</summary>
    public IReadOnlyList<string> RankFeeKinds { get; init; } = ["weekday", "from", "weekend"];
    /// <summary>Words in from_covers that mean the "from" price is not a full round (so not comparable).</summary>
    public IReadOnlyList<string> ShortRoundWords { get; init; } = ["9 hole", "9-hole", "nine hole"];
    /// <summary>Words that mean the "from" price IS a full round even if a short-round word also appears ("18 holes (9-hole course)").</summary>
    public IReadOnlyList<string> FullRoundWords { get; init; } = ["18 hole", "twice round"];
    public string FullRoundLabel { get; init; } = "18 holes";

    public static TripProfile Load(string json) =>
        JsonSerializer.Deserialize<TripProfile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new TripProfile();
}

public sealed record TripRequest(double Lat, double Lon, double RadiusMiles, int Days, decimal? BudgetPerRound, string? BaseName = null);

/// <summary>Why a venue is on the plan. Every line is a fact from the venue's own export plus where it came from.</summary>
public sealed record TripItem(
    string Id, string Name, string Url, string? Town,
    double DistanceMiles, bool DistanceApproximate,
    int? Rank, decimal? RankPrice, string? RankPriceLabel,
    string Group, int? Day,
    IReadOnlyList<string> Reasons, IReadOnlyList<string> Cautions,
    string? FeeSummary, string? FeeCheckedOn, string? FeeSourceUrl, string? CheckedOn, string? BookingUrl);

public sealed record TripExclusion(string Reason, int Count);

public sealed record TripPlan(
    string RankingRule,
    IReadOnlyList<TripItem> Days,
    IReadOnlyList<TripItem> Ranked,
    IReadOnlyList<TripItem> Unranked,
    IReadOnlyList<TripExclusion> Excluded);

public static class TripVenueFile
{
    public static IReadOnlyList<TripVenue> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement.TryGetProperty("venues", out var v) ? v : doc.RootElement;
        return arr.Deserialize<List<TripVenue>>() ?? [];
    }
}
