using GolfAssist.Core.Data;
using GolfAssist.Core.Geo;
using GolfAssist.Core.Rag;
using GolfAssist.Core.Rag.Local;
using GolfAssist.Core.Search;

namespace GolfAssist.Tests;

public class FeeRulesTests
{
    [Fact]
    public void Only_hand_rechecked_fees_are_rankable()
    {
        var c = Make.Course(1, Make.Fee(40, rechecked: false), Make.Fee(28, rechecked: true));
        Assert.Equal(28, FeeRules.For(c, null)!.Gbp);
        Assert.Null(FeeRules.For(Make.Course(2, Make.Fee(10, rechecked: false)), null));
    }

    [Fact]
    public void Season_ended_and_closed_never_count()
    {
        Assert.Null(FeeRules.For(Make.Course(1, Make.Fee(20, true, seasonEnded: true)), null));
        var closed = Make.Course(2, Make.Fee(20, true)) with { Status = "temporarily_closed" };
        Assert.Empty(FeeRules.Rankable(closed));
    }

    [Fact]
    public void Nine_hole_filter_uses_only_nine_hole_fees()
    {
        var c = Make.Course(1, Make.Fee(30, true, "eighteen_hole"), Make.Fee(15, true, "nine_hole")) with { Holes = [18, 9] };
        Assert.Equal(15, FeeRules.For(c, 9)!.Gbp);
        Assert.Equal(30, FeeRules.For(c, 18)!.Gbp);
        Assert.Equal(30, FeeRules.For(c, null)!.Gbp);
        Assert.Null(FeeRules.For(Make.Course(2, Make.Fee(30, true, "unspecified")), 9));
    }

    [Theory]
    [InlineData(15, "£15")]
    [InlineData(22.5, "£22.50")]
    public void Money_formats_like_the_site(decimal v, string expected) => Assert.Equal(expected, FeeRules.Money(v));

    [Theory]
    [InlineData("nine_hole", "9 holes")]
    [InlineData("eighteen_hole", "18 holes")]
    [InlineData("unspecified", null)]
    [InlineData(null, null)]
    public void CoversLabel_never_says_unspecified(string? kind, string? expected)
    {
        Assert.Equal(expected, FeeRules.CoversLabel(kind));
        Assert.DoesNotContain("unspecified", FeeRules.Phrase("£155", kind), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Phrase_for_an_unspecified_basis_is_just_the_amount()
        => Assert.Equal("£155", FeeRules.Phrase("£155", "unspecified"));
}

public class KnownFeesLineTests
{
    [Fact]
    public void KnownFeesLine_lists_every_known_fee_cheapest_first()
    {
        var birch = Make.Course(1, Make.Fee(20, true, "eighteen_hole")) with { Name = "Birchwood Park Golf Club" };
        var helsby = Make.Course(2, Make.Fee(30, true, "eighteen_hole")) with { Name = "Helsby Golf Club" };
        var astbury = Make.Course(3, Make.Fee(50, true, "eighteen_hole")) with { Name = "The Astbury" };
        var unknown = Make.Course(4) with { Name = "Missing Fee Club" };
        var line = AnswerService.KnownFeesLine([birch, astbury, unknown, helsby]);
        Assert.Equal("Known green fees, cheapest first: Birchwood Park Golf Club £20 for 18 holes; Helsby Golf Club £30 for 18 holes; The Astbury £50 for 18 holes.", line);
        Assert.DoesNotContain("Missing Fee Club", line);
    }

    [Fact]
    public void KnownFeesLine_is_omitted_when_fewer_than_two_known_fees()
    {
        var formby = Make.Course(1, Make.Fee(155, true, "eighteen_hole")) with { Name = "Formby Golf Club" };
        var unknown = Make.Course(2) with { Name = "Missing Fee Club" };
        Assert.Null(AnswerService.KnownFeesLine([formby, unknown]));
        Assert.Null(AnswerService.KnownFeesLine([formby]));
        Assert.Null(AnswerService.KnownFeesLine([]));
    }
}

public class GeocoderTests
{
    private readonly LocalGeocoder _geo = SampleData.Instance.Value.Geocoder;

    [Fact] public void Postcode_district() => Assert.Equal("postcode_district", _geo.Resolve("HX1")!.Kind);
    [Fact] public void Full_postcode_resolves() => Assert.Contains(_geo.Resolve("HX1 1AA")!.Kind, new[] { "postcode_sector", "postcode_district" });
    [Fact] public void County_filters_by_county() => Assert.Equal("Fife", _geo.Resolve("fife")!.County);

    [Fact]
    public void Town_is_mean_of_listed_pins_and_labelled_approximate()
    {
        var r = _geo.Resolve("Wigan")!;
        Assert.Equal("town", r.Kind);
        Assert.Contains("Approximate", r.Source);
        Assert.InRange(r.Lat!.Value, 53.4, 53.7);
    }

    [Fact] public void Unknown_place_is_null() => Assert.Null(_geo.Resolve("Narnia"));
    [Fact] public void Haversine_known_distance() => Assert.InRange(Haversine.Miles(51.5074, -0.1278, 53.4808, -2.2426), 160, 165);
}

public class SearchTests
{
    private readonly CourseSearchService _search = SampleData.Instance.Value.Search;

    [Fact]
    public void Nine_hole_near_Wigan_under_20_uses_only_rechecked_fees()
    {
        var r = _search.Search(new SearchQuery { Location = "Wigan", Holes = 9, MaxFee = 20 });
        var hit = Assert.Single(r.Results);
        Assert.Equal("Poulton Park Golf Club", hit.Name);
        Assert.Equal(15, hit.Fee!.Gbp);
        Assert.All(r.Results, h => Assert.NotNull(h.OfficialUrl));
        // Porters Wood (9 holes, £16 auto-read, not re-checked) must be "fee unknown", never filtered in as under £20.
        Assert.Contains(r.FeeUnknown, h => h.Name == "Porters Wood Golf Course" && h.Fee == null);
    }

    [Fact]
    public void Every_result_has_listing_and_official_url()
    {
        var r = _search.Search(new SearchQuery { Location = "Fife", CourseType = "links" });
        Assert.Equal(8, r.Results.Count);
        Assert.All(r.Results, h => { Assert.StartsWith("http", h.ListingUrl); Assert.StartsWith("http", h.OfficialUrl); });
    }

    [Fact]
    public void Fee_sort_never_ranks_unknown_fees()
    {
        var r = _search.Search(new SearchQuery { Location = "Warrington", Sort = "fee" });
        Assert.All(r.Results, h => Assert.NotNull(h.Fee));
        Assert.Equal(r.Results.Select(h => h.Fee!.Gbp).OrderBy(x => x), r.Results.Select(h => h.Fee!.Gbp));
        Assert.NotEmpty(r.FeeUnknown);
    }

    [Fact]
    public void Radius_and_distance_order()
    {
        var r = _search.Search(new SearchQuery { Location = "Wigan", RadiusMiles = 5 });
        Assert.All(r.Results, h => Assert.True(h.DistanceMiles <= 5));
        Assert.Equal(r.Results.Select(h => h.DistanceMiles).OrderBy(x => x), r.Results.Select(h => h.DistanceMiles));
    }

    [Fact]
    public void Closed_course_shows_no_fee_and_reopen_date()
    {
        var r = _search.Search(new SearchQuery { Location = "Highland" });
        var cawdor = Assert.Single(r.Results);
        Assert.Null(cawdor.Fee);
        Assert.Contains("2027-04-24", cawdor.FeeNote);
    }

    [Fact]
    public void Unknown_location_is_an_error_not_a_guess()
    {
        var r = _search.Search(new SearchQuery { Location = "Narnia" });
        Assert.Empty(r.Results);
        Assert.NotNull(r.LocationError);
    }

    [Fact] public void Limit_is_clamped() => Assert.True(_search.Search(new SearchQuery { CourseType = "any", Limit = 5000 }).Results.Count <= CourseSearchService.MaxLimit);

    [Fact] public void Counties_listed() => Assert.Contains(_search.Counties(), c => c.County == "Fife" && c.Courses >= 8);
}

public class RetrievalTests
{
    [Fact]
    public void Bm25_ranks_matching_doc_first_and_is_deterministic()
    {
        var bm = new Bm25Index();
        bm.Upsert(1, "Leven Links Fife links 18 hole");
        bm.Upsert(2, "Wigan parkland 18 hole");
        bm.Upsert(3, "Crail links Fife");
        var r = bm.Search("links in Fife", 3);
        Assert.Equal([1, 3], r.Select(x => x.Id).OrderBy(x => x));
        Assert.Equal(r, bm.Search("links in Fife", 3));
        Assert.True(bm.Remove(1));
        Assert.DoesNotContain(bm.Search("links", 3), x => x.Id == 1);
    }

    [Fact]
    public void Hashing_embedding_is_normalised_and_deterministic()
    {
        var e = new HashingEmbeddingGenerator(256);
        var a = e.Embed("9-hole course near Wigan");
        Assert.Equal(a, e.Embed("9-hole course near Wigan"));
        Assert.InRange(Math.Sqrt(a.Sum(x => (double)x * x)), 0.999, 1.001);
    }

    [Fact]
    public async Task Vector_store_returns_nearest_and_deletes()
    {
        var e = new HashingEmbeddingGenerator();
        var store = new InMemoryVectorStore();
        await store.UpsertAsync([new(1, e.Embed("links course Fife")), new(2, e.Embed("crazy golf Chorley"))]);
        var r = await store.SearchAsync(e.Embed("Fife links"), 1);
        Assert.Equal(1, r[0].CourseId);
        Assert.True(await store.DeleteAsync(1));
        Assert.Equal(1, store.Count);
    }
}

public class QueryParserTests
{
    private readonly QueryParser _p = new(SampleData.Instance.Value.Store, SampleData.Instance.Value.Geocoder);

    [Fact]
    public void Parses_holes_fee_and_location()
    {
        var q = _p.Parse("9-hole courses near Wigan under £20");
        Assert.Equal(9, q.Holes);
        Assert.Equal(20m, q.MaxFee);
        Assert.Equal("Wigan", q.Location);
    }

    [Fact] public void Links_in_Fife() { var q = _p.Parse("links courses in Fife"); Assert.Equal("links", q.CourseType); Assert.Equal("Fife", q.Location); }
    [Fact] public void Visitor_friendly() => Assert.True(_p.Parse("visitor-friendly courses in Cornwall").VisitorFriendly);
    [Fact] public void Named_course() => Assert.Equal(SampleData.Find("Wigan Golf Club").Id, Assert.Single(_p.Parse("green fee at Wigan Golf Club").NamedCourseIds));
    [Fact] public void Town_is_not_mistaken_for_a_course() => Assert.Empty(_p.Parse("courses near Wigan").NamedCourseIds);
    [Fact] public void Unknown_details_flagged() => Assert.True(_p.Parse("Is Kingsbarns open on Christmas Day?").AsksUnknownDetail);
    [Fact] public void Unresolved_location() => Assert.Equal("Narnia", _p.Parse("golf near Narnia").UnresolvedLocation);
}

public class GuardTests
{
    private static readonly Course C = Make.Course(7, Make.Fee(28, true), Make.Fee(50, false));

    [Fact] public void Grounded_answer_passes() => Assert.True(GroundednessGuard.Check($"£28 at {C.ListingUrl} and {C.OfficialUrl}", [C]).Passed);
    [Fact] public void Invented_fee_fails() => Assert.False(GroundednessGuard.Check("Only £12 today", [C]).Passed);
    [Fact] public void Auto_read_fee_fails() => Assert.False(GroundednessGuard.Check("It costs £50", [C]).Passed);
    [Fact] public void Invented_url_fails() => Assert.False(GroundednessGuard.Check("Book at https://evil.example/x", [C]).Passed);

    [Fact]
    public void Failed_answer_is_replaced_with_unknown()
    {
        var (answer, g) = AnswerService.GuardAnswer("£12 at https://evil.example", [C]);
        Assert.Equal(GroundednessGuard.UnknownAnswer, answer);
        Assert.Equal(2, g.Violations.Count);
        Assert.True(g.FellBack);
    }
}
