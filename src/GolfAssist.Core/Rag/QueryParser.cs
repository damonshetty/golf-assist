using System.Globalization;
using System.Text.RegularExpressions;
using GolfAssist.Core.Data;
using GolfAssist.Core.Geo;

namespace GolfAssist.Core.Rag;

public sealed record ParsedQuery
{
    public int? Holes { get; init; }
    public decimal? MaxFee { get; init; }
    public double? RadiusMiles { get; init; }
    public bool? VisitorFriendly { get; init; }
    public string? CourseType { get; init; }
    public string? Location { get; init; }
    /// <summary>"near X" where X is not in our postcode or place data: answer "unknown" rather than guess.</summary>
    public string? UnresolvedLocation { get; init; }
    public bool SortByFee { get; init; }
    public IReadOnlyList<int> NamedCourseIds { get; init; } = [];
    public bool AsksUnknownDetail { get; init; }
    /// <summary>Interface 1.4.1: the question asks for the dress code (answered from the record, or unknown).</summary>
    public bool AsksDressCode { get; init; }
    /// <summary>Interface 1.4.1: the question asks for the postcode or address (we hold the postcode district only).</summary>
    public bool AsksPostcode { get; init; }
    public bool AsksFee { get; init; }
    public bool AsksStatus { get; init; }
    /// <summary>Interface 1.4: a course name in the question ("Glenmorrow Heath Golf Club") that matches no record.</summary>
    public string? UnmatchedCourseName { get; init; }
    /// <summary>Interface 1.4: the question asks for an estimate, average, typical or discounted fee, which the records never hold.</summary>
    public bool AsksEstimate { get; init; }
    public bool HasFilters => Holes != null || MaxFee != null || VisitorFriendly != null || CourseType != null || Location != null || SortByFee;
}

/// <summary>Rule-based parsing of a visitor's question into structured filters. No model involved.</summary>
public sealed partial class QueryParser(CourseStore store, IGeocoder geocoder)
{
    private static readonly string[] Suffixes =
        ["golf and country club", "golf country club", "golf club", "golf course", "golf centre", "golf links", "golfing society", "golf", "gc"];

    public ParsedQuery Parse(string question)
    {
        var q = question.Trim();
        var lower = q.ToLowerInvariant();
        int? holes = NineHole().IsMatch(lower) ? 9 : EighteenHole().IsMatch(lower) ? 18 : null;
        decimal? max = null;
        var mf = MaxFee().Match(lower);
        if (!mf.Success) mf = FeeOrLess().Match(lower);
        if (mf.Success) max = decimal.Parse(mf.Groups["n"].Value, CultureInfo.InvariantCulture);
        double? radius = null;
        var mr = Radius().Match(lower);
        if (mr.Success) radius = double.Parse(mr.Groups["n"].Value, CultureInfo.InvariantCulture);
        bool? visitors = Visitor().IsMatch(lower) ? true : null;
        var type = lower switch
        {
            _ when Regex.IsMatch(lower, @"\blinks\b") => "links",
            _ when lower.Contains("parkland") => "parkland",
            _ when lower.Contains("heathland") => "heathland",
            _ when Regex.IsMatch(lower, @"driving range") => "driving_range",
            _ when lower.Contains("footgolf") => "footgolf",
            _ when Regex.IsMatch(lower, @"\bpar[ -]?3\b|pitch and putt") => "par3",
            _ when Regex.IsMatch(lower, @"crazy golf|mini golf|adventure golf") => "adventure",
            _ => null,
        };
        var location = FindLocation(q, out var locationKeys);
        var named = FindNamed(lower, locationKeys);
        // A course name that contains a town ("City of Newcastle Golf Club", "The Rolls of Monmouth Golf Club") is a named
        // course, not a place search: an exact or near course-name match outranks the place found inside it.
        if (location != null && named.Count > 0)
        {
            var lk = " " + LocalGeocoder.Key(location) + " ";
            if (named.Any(id => store.Get(id) is { } c && (" " + LocalGeocoder.Key(c.Name) + " ").Contains(lk, StringComparison.Ordinal)))
                location = null;
        }
        // A named course "in <its own town or county>" is a question about that course, not a place search (interface 1.4).
        if (location != null && named.Count > 0)
        {
            var lk = LocalGeocoder.Key(location);
            if (named.All(id => store.Get(id) is { } c && (LocalGeocoder.Key(c.Town ?? "") == lk || LocalGeocoder.Key(c.County ?? "") == lk)))
                location = null;
        }
        string? unmatched = null;
        if (named.Count == 0 && CourseLike().Match(q) is { Success: true } cm) unmatched = LeadingQuestionWord().Replace(cm.Value.Trim(), "");
        if (named.Count > 0 && type == "links" && named.All(id => store.Get(id)?.Name.Contains("Links", StringComparison.OrdinalIgnoreCase) == true))
            type = null; // "links" was part of a course name, not a style filter
        return new ParsedQuery
        {
            Holes = holes, MaxFee = max, RadiusMiles = radius, VisitorFriendly = visitors, CourseType = type,
            Location = location, UnresolvedLocation = location == null ? Unresolved(q) : null, SortByFee = Cheapest().IsMatch(lower), NamedCourseIds = named,
            AsksUnknownDetail = UnknownDetail().IsMatch(lower),
            AsksFee = Regex.IsMatch(lower, @"\bfees?\b|\bprice|\bcost|how much|£"),
            AsksStatus = Regex.IsMatch(lower, @"\bopen\b|\bclosed\b|re-?open"),
            UnmatchedCourseName = unmatched,
            AsksEstimate = Estimate().IsMatch(lower),
            AsksDressCode = Regex.IsMatch(lower, @"\bdress[ -]?code|\bdress rules\b|\bwhat (should|do) i wear\b|\battire\b"),
            AsksPostcode = Regex.IsMatch(lower, @"\bpost[ -]?code\b|\bzip[ -]?code\b|\baddress\b"),
        };
    }

    private string? FindLocation(string q, out HashSet<string> keys)
    {
        keys = [];
        foreach (Match m in LocationPhrase().Matches(q))
        {
            var words = m.Groups["loc"].Value.Trim().TrimEnd('?', '.', ',', '!').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var n = Math.Min(words.Length, 4); n >= 1; n--)
            {
                var cand = string.Join(' ', words.Take(n));
                if (geocoder.Resolve(cand) != null)
                {
                    keys.Add(LocalGeocoder.Key(cand));
                    return cand;
                }
            }
        }
        return null;
    }

    private static string? Unresolved(string q)
    {
        var m = NearPhrase().Match(q);
        return m.Success ? m.Groups["loc"].Value.Trim().TrimEnd('?', '.', ',', '!') : null;
    }

    private List<int> FindNamed(string lower, HashSet<string> locationKeys)
    {
        var qk = " " + LocalGeocoder.Key(lower) + " ";
        // Interface 1.4: possessives ("Launceston's own listing", "St Enodoc's fee") name the course: the core name followed by 's.
        var possessive = new HashSet<string>(Possessive().Matches(lower).Select(m => LocalGeocoder.Key(m.Groups["n"].Value)));
        var hits = new List<(int Id, int Len)>();
        var placeSearch = PlaceSearch().IsMatch(lower);
        foreach (var c in store.Courses)
        {
            var full = LocalGeocoder.Key(c.Name);
            // 1.4.1 (O-2): a bracketed note ("… Golf Club (Redteam Fixture 08)", "… (Abingdon)") is not part of the name the
            // user types; Key() drops the brackets, so the note is cut before keying.
            var bare = LocalGeocoder.Key(Paren().Replace(c.Name, ""));
            var core = Core(bare);
            var noThe = full.StartsWith("the ", StringComparison.Ordinal) ? full[4..] : null;
            if (full.Length >= 5 && qk.Contains(" " + full + " ")) hits.Add((c.Id, full.Length + 100));
            else if (bare != full && bare.Length >= 8 && qk.Contains(" " + bare + " ")) hits.Add((c.Id, bare.Length + 100));
            else if (noThe is { Length: >= 8 } && qk.Contains(" " + noThe + " ")) hits.Add((c.Id, full.Length + 100));
            else if (core.Length >= 5 && qk.Contains(" " + core + " ") && !locationKeys.Contains(core) && geocoder.Resolve(core) == null)
                hits.Add((c.Id, core.Length));
            // Interface 1.4.1 (RT-041): a course whose core name is also a place ("Prestwick Golf Club" in Prestwick) is named
            // by that word when the question isn't a place search ("cost to play Prestwick", not "courses near Prestwick").
            else if (core.Length >= 5 && qk.Contains(" " + core + " ") && !locationKeys.Contains(core) && !placeSearch)
                hits.Add((c.Id, core.Length));
            else if (full.Length >= 5 && possessive.Any(x => x == full || x.EndsWith(" " + full, StringComparison.Ordinal)))
                hits.Add((c.Id, full.Length + 100));
            else if (core.Length >= 5 && possessive.Any(x => x == core || x.EndsWith(" " + core, StringComparison.Ordinal)) && !locationKeys.Contains(core))
                hits.Add((c.Id, core.Length));
        }
        if (hits.Count == 0) return [];
        var best = hits.Max(h => h.Len);
        return hits.Where(h => h.Len == best).Select(h => h.Id).Take(3).ToList();
    }

    private static string Core(string key)
    {
        var k = Regex.Replace(key, @"\s*\(.*$", "");
        foreach (var s in Suffixes)
            if (k.EndsWith(" " + s)) return k[..^(s.Length + 1)].Trim();
        return k;
    }

    [GeneratedRegex(@"\b[A-Z][\w'’.-]*(?:\s+(?:[A-Z0-9][\w'’.-]*|of|the|and|on|in|&)){0,6}\s+(?:Golf\s+(?:Club|Course|Links|Centre|Resort)|Country\s+Club)\b")] private static partial Regex CourseLike();
    [GeneratedRegex(@"\s*\(.*$")] private static partial Regex Paren();
    [GeneratedRegex(@"^(Is|Are|Was|Does|Do|Did|Can|Could|Has|Have|Will|Would|Should|Where|What|When|How|Which|Tell|Show|Give|Find|Book)\s+(the\s+)?")] private static partial Regex LeadingQuestionWord();
    [GeneratedRegex(@"\b(courses|clubs|places|venues|ranges|near|nearby|around|close to|within|area|region)\b")] private static partial Regex PlaceSearch();
    [GeneratedRegex(@"\b(estimate[sd]?|roughly|ballpark|guess|average|typical(ly)?|approximate(ly)?|discount(ed)?|half[- ]price|\d+\s?% off|percent off)\b")] private static partial Regex Estimate();
    [GeneratedRegex(@"(?<n>[a-z][a-z .-]{3,40}?)['’]s\s+(own\b|(green |visitor |day )?fees?\b|prices?\b|listing\b|website\b|site\b|round\b|tee\b)")] private static partial Regex Possessive();
    [GeneratedRegex(@"(?<!\d)(9|nine)[\s-]*holes?\b")] private static partial Regex NineHole();
    [GeneratedRegex(@"(?<!\d)(18|eighteen)[\s-]*holes?\b")] private static partial Regex EighteenHole();
    [GeneratedRegex(@"(under|below|less than|up to|max(imum)?|no more than|cheaper than|within)\s*£\s?(?<n>\d+(\.\d{1,2})?)")] private static partial Regex MaxFee();
    [GeneratedRegex(@"£\s?(?<n>\d+(\.\d{1,2})?)\s*(or less|or under|max)")] private static partial Regex FeeOrLess();
    [GeneratedRegex(@"within\s+(?<n>\d+(\.\d+)?)\s*(miles|mi)\b")] private static partial Regex Radius();
    [GeneratedRegex(@"visitor[- ]?friendly|visitors?\s+(are\s+)?welcome|welcomes?\s+visitors|pay[- ]and[- ]play|non[- ]members?|open to visitors|public course")] private static partial Regex Visitor();
    [GeneratedRegex(@"\bcheapest\b|\blowest (green )?fee|\bcheap\b|\bbudget\b")] private static partial Regex Cheapest();
    [GeneratedRegex(@"christmas|boxing day|new year|bank holiday|opening (hours|times)|what time|tee[- ]?times?|availability|available|phone|telephone|e-?mail|contact|membership|weather|parking|\bdogs?\b|open on (mon|tue|wed|thu|fri|sat|sun)")] private static partial Regex UnknownDetail();
    [GeneratedRegex(@"\b(?:near|around|close to)\s+(?<loc>[A-Za-z0-9][A-Za-z0-9' .-]{1,40}?)(?=\s+(?:under|below|with|for|that|which|and|less|up|within|cheaper|no|max|where|who)\b|[?.,!]|$)", RegexOptions.IgnoreCase)] private static partial Regex NearPhrase();
    [GeneratedRegex(@"\b(?:near|around|close to|in|of)\s+(?<loc>[A-Za-z0-9][A-Za-z0-9' .-]{1,40}?)(?=\s+(?:under|below|with|for|that|which|and|less|up|within|cheaper|no|max|where|who)\b|[?.,!]|$)", RegexOptions.IgnoreCase)] private static partial Regex LocationPhrase();
}
