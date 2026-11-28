using DirectoryKit.Trips;

namespace GolfAssist.Api;

/// <summary>
/// Trip planner behind the site's /trip-planner/ page: GET /api/trips/plan?lat&amp;lon&amp;r&amp;days&amp;budget&amp;base.
/// The site geocodes the base town itself and sends coordinates. Deterministic, no model, no network.
/// Data: GolfAssist:TripVenuesPath (default data/trips/launch92.json), profile GolfAssist:TripProfile
/// (default data/trips/ukgolfmap.trip-profile.json).
/// </summary>
public sealed class TripPlanService
{
    private readonly IReadOnlyList<TripVenue> _venues = [];
    private readonly TripPlanner? _planner;
    public string? Error { get; }
    public int Count => _venues.Count;

    public TripPlanService(IConfiguration cfg, IWebHostEnvironment env)
    {
        var data = ListingAskService.FindFile(cfg["GolfAssist:TripVenuesPath"], "data/trips/launch92.json", env.ContentRootPath);
        var prof = ListingAskService.FindFile(cfg["GolfAssist:TripProfile"], "data/trips/ukgolfmap.trip-profile.json", env.ContentRootPath);
        if (data is null || prof is null) { Error = "trip venues not configured"; return; }
        _venues = TripVenueFile.Parse(File.ReadAllText(data));
        _planner = new TripPlanner(TripProfile.Load(File.ReadAllText(prof)));
    }

    public TripPlan Plan(TripRequest req) => _planner!.Plan(_venues, req);

    /// <summary>Validates the query; returns an error message or null.</summary>
    public static string? Validate(double? lat, double? lon, double? r, int? days, decimal? budget, string? baseName)
    {
        if (lat is not (>= 49 and <= 61) || lon is not (>= -9 and <= 3)) return "lat/lon must be in the UK";
        if (r is not null and not (>= 1 and <= 100)) return "r must be 1 to 100 miles";
        if (days is not null and not (>= 1 and <= 7)) return "days must be 1 to 7";
        if (budget is not null and not (> 0 and <= 1000)) return "budget must be 1 to 1000";
        if (baseName is { Length: > 60 }) return "base is too long";
        return null;
    }
}
