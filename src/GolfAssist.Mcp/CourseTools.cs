using System.ComponentModel;
using GolfAssist.Core.Data;
using GolfAssist.Core.Search;
using ModelContextProtocol.Server;

namespace GolfAssist.Mcp;

/// <summary>Public view of a course for MCP clients: only re-checked fees are included.</summary>
public sealed record CourseDetail(
    int Id, string Name, string ListingUrl, string? OfficialUrl, int[] Holes, int? Par, string[] Types, string? Town, string? County,
    string? Country, double? Lat, double? Lng, string Status, string? ReopensOn, VisitorPolicy VisitorPolicy, string[] Facilities,
    IReadOnlyList<FeeView> RecheckedFees, string FeeNote, string? LastChecked, string FeeRule);

/// <summary>
/// MCP tools over the checked course data. Deterministic (no LLM): filters, distance and ranking are plain C#.
/// Every result carries our listing URL and the club's official URL.
/// </summary>
[McpServerToolType]
public sealed class CourseTools(CourseSearchService search)
{
    [McpServerTool(Name = "search_courses", ReadOnly = true, Idempotent = true)]
    [Description("Search UK golf courses checked on the clubs' own websites. Fee filters and 'cheapest' ranking use only fees re-checked by hand; other courses are listed under fee_unknown. Example: 9-hole courses near Wigan under £20 -> location='Wigan', holes=9, max_fee=20.")]
    public SearchResult SearchCourses(
        [Description("Town, county, or GB postcode/outward code (e.g. 'Wigan', 'Fife', 'HX1', 'WN1 1AA'). Counties filter by county; others by distance.")] string? location = null,
        [Description("Radius in miles around the location (default 15, max 100).")] double radius_miles = 15,
        [Description("Hole count to require: 9 or 18.")] int? holes = null,
        [Description("Maximum green fee in GBP. Only hand re-checked fees are compared.")] decimal? max_fee = null,
        [Description("Only courses whose own site says visitors are welcome or pay and play.")] bool? visitor_friendly = null,
        [Description("golf (default), links, parkland, heathland, par3, driving_range, footgolf, adventure, any.")] string? course_type = null,
        [Description("distance (default with a point), fee (cheapest re-checked first) or name.")] string? sort = null,
        [Description("Max results (1-50, default 20).")] int limit = 20) =>
        search.Search(new SearchQuery
        {
            Location = location, RadiusMiles = radius_miles, Holes = holes, MaxFee = max_fee, VisitorFriendly = visitor_friendly,
            CourseType = course_type, Sort = sort, Limit = limit,
        });

    [McpServerTool(Name = "get_course", ReadOnly = true, Idempotent = true)]
    [Description("Get one course's checked facts by id: holes, location, visitor policy, facilities, status and re-checked fees, with the listing and official URLs.")]
    public CourseDetail? GetCourse([Description("Course id from search_courses.")] int id) =>
        search.Store.Get(id) is { } c ? ToDetail(c) : null;

    [McpServerTool(Name = "list_counties", ReadOnly = true, Idempotent = true)]
    [Description("List counties (and nations) with the number of listed courses in each.")]
    public IReadOnlyList<CountyCount> ListCounties() => search.Counties();

    public static CourseDetail ToDetail(Course c)
    {
        var fees = FeeRules.Rankable(c)
            .Select(f => new FeeView(f.Gbp, FeeRules.Money(f.Gbp), f.Kind, CourseSearchService.NoPounds(f.Covers), f.CheckedOn!, f.SourceUrl)).ToList();
        var hit = CourseSearchService.ToHit(c, null, FeeRules.For(c, null));
        return new(c.Id, c.Name, c.ListingUrl, c.OfficialUrl, c.Holes, c.Par, c.Types, c.Town, c.County, c.Country, c.Lat, c.Lng,
            c.Status, c.ReopensOn, c.VisitorPolicy, c.Facilities, fees, hit.FeeNote, c.LastChecked, FeeRules.RuleText);
    }
}
