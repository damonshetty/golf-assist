using GolfAssist.Core.Data;
using GolfAssist.Core.Geo;

namespace GolfAssist.Core.Search;

public sealed record SearchQuery
{
    public string? Location { get; init; }
    public double RadiusMiles { get; init; } = 15;
    public int? Holes { get; init; }
    public decimal? MaxFee { get; init; }
    public bool? VisitorFriendly { get; init; }
    /// <summary>golf (default) | links | parkland | heathland | par3 | driving_range | footgolf | adventure | any</summary>
    public string? CourseType { get; init; }
    public string? County { get; init; }
    /// <summary>distance (default when a point is known) | fee (cheapest re-checked fee first) | name</summary>
    public string? Sort { get; init; }
    public int Limit { get; init; } = 20;
}

public sealed record FeeView(decimal Gbp, string Display, string Kind, string? Covers, string CheckedOn, string? SourceUrl);

public sealed record CourseHit(
    int Id, string Name, string ListingUrl, string? OfficialUrl, string? Town, string? County, int[] Holes,
    string[] Types, double? DistanceMiles, FeeView? Fee, string FeeNote, string Status, string? ReopensOn, string? VisitorAccess);

public sealed record SearchResult(
    ResolvedLocation? Location, string? LocationError, IReadOnlyList<CourseHit> Results,
    IReadOnlyList<CourseHit> FeeUnknown, int TotalMatched, string FeeRule);

public sealed record CountyCount(string County, string? Country, int Courses);

/// <summary>Deterministic search. No LLM: distance, filters and ranking are plain C# over structured fields.</summary>
public sealed class CourseSearchService(CourseStore store, IGeocoder geocoder)
{
    public const int MaxLimit = 50;
    public const double MaxRadius = 100;
    private static readonly HashSet<string> VisitorFriendlyAccess = ["visitors_welcome", "pay_and_play"];

    public CourseStore Store => store;

    public SearchResult Search(SearchQuery q)
    {
        var limit = Math.Clamp(q.Limit, 1, MaxLimit);
        var radius = Math.Clamp(q.RadiusMiles <= 0 ? 15 : q.RadiusMiles, 0.5, MaxRadius);
        ResolvedLocation? loc = null;
        if (!string.IsNullOrWhiteSpace(q.Location))
        {
            loc = geocoder.Resolve(q.Location);
            if (loc == null)
                return new(null, $"Location '{q.Location}' was not found in our open postcode data or listed towns/counties.", [], [], 0, FeeRules.RuleText);
        }
        var county = loc?.County ?? q.County;
        var hits = new List<(Course C, double? D, Fee? F)>();
        foreach (var c in store.Courses)
        {
            if (!MatchesType(c, q.CourseType)) continue;
            if (q.Holes is { } h && !c.Holes.Contains(h)) continue;
            if (q.VisitorFriendly == true && !VisitorFriendlyAccess.Contains(c.VisitorPolicy.Access ?? "")) continue;
            if (county != null && !string.Equals(c.County, county, StringComparison.OrdinalIgnoreCase)) continue;
            double? d = null;
            if (loc?.Lat is { } lat && loc.Lng is { } lng)
            {
                if (c.Lat is null || c.Lng is null) continue;
                d = Math.Round(Haversine.Miles(lat, lng, c.Lat.Value, c.Lng.Value), 1);
                if (d > radius) continue;
            }
            var fee = FeeRules.For(c, q.Holes);
            if (q.MaxFee is { } max && fee != null && fee.Gbp > max) continue; // known and too dear
            hits.Add((c, d, fee));
        }

        var sort = q.Sort ?? (loc?.Lat != null ? "distance" : "name");
        IEnumerable<(Course C, double? D, Fee? F)> Order(IEnumerable<(Course C, double? D, Fee? F)> xs) => sort switch
        {
            "fee" => xs.OrderBy(x => x.F!.Gbp).ThenBy(x => x.D ?? 0).ThenBy(x => x.C.Name, StringComparer.OrdinalIgnoreCase),
            "distance" => xs.OrderBy(x => x.D ?? double.MaxValue).ThenBy(x => x.C.Name, StringComparer.OrdinalIgnoreCase),
            _ => xs.OrderBy(x => x.C.Name, StringComparer.OrdinalIgnoreCase),
        };
        var feeFiltered = q.MaxFee != null || sort == "fee";
        var main = feeFiltered ? hits.Where(x => x.F != null) : hits;
        var unknown = feeFiltered
            ? hits.Where(x => x.F == null).OrderBy(x => x.D ?? double.MaxValue).ThenBy(x => x.C.Name, StringComparer.OrdinalIgnoreCase)
            : Enumerable.Empty<(Course C, double? D, Fee? F)>();
        var ordered = (sort == "fee" ? Order(main) : Order(main)).ToList();
        return new(loc, null,
            ordered.Take(limit).Select(x => ToHit(x.C, x.D, x.F)).ToList(),
            unknown.Take(limit).Select(x => ToHit(x.C, x.D, null)).ToList(),
            ordered.Count, FeeRules.RuleText);
    }

    public IReadOnlyList<CountyCount> Counties() =>
        store.Courses.Where(c => c.County != null)
            .GroupBy(c => (c.County!, c.Country))
            .Select(g => new CountyCount(g.Key.Item1, g.Key.Country, g.Count()))
            .OrderBy(c => c.Country).ThenBy(c => c.County).ToList();

    public static CourseHit ToHit(Course c, double? distance, Fee? fee) =>
        new(c.Id, c.Name, c.ListingUrl, c.OfficialUrl, c.Town, c.County, c.Holes, c.Types, distance,
            fee == null ? null : new FeeView(fee.Gbp, FeeRules.Money(fee.Gbp), fee.Kind, NoPounds(fee.Covers), fee.CheckedOn!, fee.SourceUrl),
            !c.IsOpen ? $"Temporarily closed{(c.ReopensOn != null ? $"; the club says it re-opens on {c.ReopensOn}" : "")}. Fee not shown."
                : fee == null ? FeeRules.UnknownNote : $"Re-checked on the club's site on {fee.CheckedOn}",
            c.Status, c.ReopensOn, c.VisitorPolicy.Access);

    /// <summary>Free text from a club page can hold other prices; never pass on text with a £ figure in it.</summary>
    public static string? NoPounds(string? s) => s != null && s.Contains('£') ? null : s;

    private static bool MatchesType(Course c, string? type)
    {
        bool Has(string t) => c.Types.Contains(t, StringComparer.OrdinalIgnoreCase);
        return (type ?? "golf").ToLowerInvariant().Replace("-", "_").Replace(" ", "_") switch
        {
            "any" or "all" => true,
            "links" => Has("Links"),
            "parkland" => Has("Parkland"),
            "heathland" => Has("Heathland"),
            "par3" or "par_3" or "pitch_and_putt" => Has("Par 3 / pitch and putt"),
            "driving_range" or "range" => Has("Driving ranges"),
            "footgolf" => Has("Footgolf"),
            "adventure" or "crazy" or "mini" => Has("Crazy, mini and adventure golf"),
            _ => Has("Golf courses"),
        };
    }
}
