using DirectoryKit.Trips;

namespace DirectoryKit.Tests;

public class TripsTests
{
    private static readonly TripPlanner P = new(new TripProfile());
    // Base: Leeds city centre
    private const double Lat = 53.7997, Lon = -1.5492;

    private static TripVenue V(string id, string name, double dLat, decimal? fee = null, bool checkedFee = true, string kind = "weekday",
        string access = "visitors_welcome", bool pin = true, string status = "open", string? covers = null, string? checkedOn = "2026-11-18") =>
        new(id, name, $"https://example.test/{id}/", "golf", "Town", Lat + dLat, Lon, pin, status, access, "Visitors welcome",
            $"https://club{id}.test/", checkedOn, "18", "", null, "",
            new VenueFees(fee is null ? [] : [new FeeItem(kind, kind == "from" ? "From" : "18 holes, weekday", fee.Value)],
                checkedFee, checkedFee ? "2026-11-18" : null, $"https://club{id}.test/fees", null, covers));

    private static TripRequest Req(int days = 3, decimal? budget = null, double r = 30) => new(Lat, Lon, r, days, budget, "Leeds");

    [Fact]
    public void Ranks_only_on_hand_checked_fee_not_distance()
    {
        var vs = new[] { V("1", "Near Unchecked", 0.01, 20, checkedFee: false), V("2", "Far Cheap", 0.30, 25), V("3", "Mid Dear", 0.10, 60) };
        var plan = P.Plan(vs, Req());
        Assert.Equal(["2", "3"], plan.Ranked.Select(i => i.Id));
        Assert.Equal([1, 2], plan.Ranked.Select(i => i.Rank!.Value));
        var u = Assert.Single(plan.Unranked);
        Assert.Equal("1", u.Id);
        Assert.Null(u.Rank);
        Assert.Contains(u.Reasons, x => x.StartsWith("Not ranked: green fee not yet checked"));
        // days: ranked first, then unranked (no budget)
        Assert.Equal(["2", "3", "1"], plan.Days.Select(i => i.Id));
        Assert.Equal([1, 2, 3], plan.Days.Select(i => i.Day!.Value));
    }

    [Fact]
    public void Moving_venues_closer_or_further_never_changes_the_order()
    {
        var a = P.Plan([V("1", "A", 0.01, 40), V("2", "B", 0.20, 30), V("3", "C", 0.05, null)], Req());
        var b = P.Plan([V("1", "A", 0.20, 40), V("2", "B", 0.01, 30), V("3", "C", 0.25, null)], Req());
        Assert.Equal(a.Ranked.Select(i => i.Id), b.Ranked.Select(i => i.Id));
        Assert.Equal(["2", "1"], a.Ranked.Select(i => i.Id));
    }

    [Fact]
    public void Unranked_are_A_to_Z_and_never_called_within_budget()
    {
        var plan = P.Plan([V("1", "Zeta", 0.02, 10, checkedFee: false), V("2", "Alpha", 0.03), V("3", "Mid", 0.04, 25), V("4", "Dear", 0.05, 80)], Req(budget: 30));
        Assert.Equal(["Alpha", "Zeta"], plan.Unranked.Select(i => i.Name));
        Assert.All(plan.Unranked, i => Assert.DoesNotContain(i.Reasons, r => r.Contains("Within your budget")));
        Assert.All(plan.Unranked, i => Assert.Contains(i.Cautions, c => c.Contains("can't say if it's within £30")));
        Assert.Equal(["3"], plan.Ranked.Select(i => i.Id));
        Assert.Contains(plan.Ranked[0].Reasons, r => r == "Within your budget of £30 a round");
        Assert.Equal(["3"], plan.Days.Select(i => i.Id)); // with a budget only ranked venues fill days
        Assert.Contains(plan.Excluded, e => e.Reason == "hand-checked green fee over £30" && e.Count == 1);
    }

    [Fact]
    public void Short_round_from_fee_does_not_rank()
    {
        var plan = P.Plan([V("1", "Nine", 0.02, 15, kind: "from", covers: "9 holes"), V("2", "Full", 0.02, 15, kind: "from", covers: "18 holes, weekday"),
            V("3", "NineHoleCourse", 0.02, 16, kind: "from", covers: "Visitors, 18 holes (9-hole course)"), V("4", "Elland-like", 0.02, 15, kind: "from", covers: "9 Hole Rates, midweek or weekend")], Req());
        Assert.Equal(["2", "3"], plan.Ranked.Select(i => i.Id));
        Assert.Equal(["4", "1"], plan.Unranked.Select(i => i.Id)); // A to Z: "Elland-like", "Nine"
        Assert.Contains(plan.Unranked[0].Reasons, r => r.Contains("only a short-round fee"));
        Assert.Contains(plan.Ranked[0].Reasons, r => r.Contains("from £15 (18 holes, weekday)"));
    }

    [Fact]
    public void Exclusions_have_reasons_and_out_of_range_is_silent()
    {
        var plan = P.Plan([V("1", "Members", 0.01, 20, access: "members_only"), V("2", "Shut", 0.01, 20, status: "closed"),
            V("3", "Unchecked listing", 0.01, 20, checkedOn: null), V("4", "Far away", 3.0, 20)], Req());
        Assert.Empty(plan.Ranked);
        Assert.Empty(plan.Unranked);
        Assert.Equal(3, plan.Excluded.Sum(e => e.Count));
        Assert.Contains(plan.Excluded, e => e.Reason == "members only or by introduction");
    }

    [Fact]
    public void Approximate_pin_is_a_caution_not_a_rank_factor()
    {
        var plan = P.Plan([V("1", "Approx", 0.02, 20, pin: false), V("2", "Exact", 0.01, 30)], Req());
        Assert.Equal(["1", "2"], plan.Ranked.Select(i => i.Id));
        Assert.True(plan.Ranked[0].DistanceApproximate);
        Assert.Contains("Map pin is approximate, so the distance is too", plan.Ranked[0].Cautions);
        Assert.All(plan.Ranked, i => Assert.Contains(i.Reasons, r => r.Contains("miles from Leeds in a straight line")));
    }

    [Theory]
    [InlineData(53.7997, -1.5492)] // Leeds
    [InlineData(53.4084, -2.9916)] // Liverpool
    [InlineData(53.3925, -2.5802)] // Warrington
    [InlineData(53.7457, -2.4813)] // Blackburn
    [InlineData(51.4816, -3.1791)] // Cardiff
    public void Launch_data_ranks_only_hand_checked_fees(double lat, double lon)
    {
        var venues = TripVenueFile.Parse(File.ReadAllText(RepoPaths.Data("trips", "launch92.json")));
        var byId = venues.ToDictionary(v => v.Id);
        var plan = new TripPlanner(TripProfile.Load(File.ReadAllText(RepoPaths.Data("trips", "ukgolfmap.trip-profile.json"))))
            .Plan(venues, new TripRequest(lat, lon, 40, 3, null, "base"));
        Assert.NotEmpty(plan.Ranked.Concat(plan.Unranked));
        Assert.All(plan.Ranked, i => Assert.True(byId[i.Id].Fee.HandChecked));
        Assert.All(plan.Unranked, i => Assert.Null(i.Rank));
        Assert.Equal(plan.Ranked.Select(i => i.RankPrice).OrderBy(x => x), plan.Ranked.Select(i => i.RankPrice));
        Assert.All(plan.Ranked.Concat(plan.Unranked), i => Assert.True(i.Reasons.Count >= 3));
    }

    // FSR 28 Nov, MUST 2: an out-of-date official fee is never ranked; it moves to "not ranked" with the site's note.
    [Fact]
    public void Out_of_date_fee_is_not_ranked_and_says_why()
    {
        var old = V("9", "Ended Summer", 0.02, 30);
        old = old with { Fee = old.Fee with { OutOfDate = "Summer 2026 rate (1 April – 31 October 2026), now ended. Check the current price on the club's website before you go." } };
        var plan = P.Plan([old, V("2", "Current", 0.03, 40)], Req());
        Assert.Equal(["2"], plan.Ranked.Select(i => i.Id));
        var u = Assert.Single(plan.Unranked);
        Assert.Contains(u.Reasons, r => r == "Not ranked: its published green fee is out of date (summer 2026 rate (1 April – 31 October 2026), now ended), so it can't be compared");
        Assert.Contains(u.Cautions, c => c.StartsWith("Summer 2026 rate (1 April – 31 October 2026), now ended. Check the current price"));
        // with a budget it is not "within budget" either
        Assert.Empty(P.Plan([old], Req(budget: 50)).Ranked);
    }

    // FSR 28 Nov polish: an undated price list that a person checked is ranked and says the list is undated, not "not yet checked".
    [Fact]
    public void Undated_list_checked_on_a_day_ranks_and_says_so()
    {
        var v = V("5", "Fulneck", 0.02, 20);
        v = v with { Fee = v.Fee with { ListUndated = true, Season = "current (undated 'from' prices)" } };
        var it = Assert.Single(P.Plan([v], Req()).Ranked);
        Assert.Contains(it.Reasons, r => r.EndsWith("checked on the club's price list 18 Nov 2026 (the club doesn't date its price list)"));
        Assert.Contains(it.Cautions, c => c == "Price list: current (the club doesn't date this price list)");
        Assert.DoesNotContain(it.Cautions, c => c.Contains("undated"));
    }

    // FSR 28 Nov polish: a day limit on the from fee is shown with it (Bradley Park "£15 (Mondays only)").
    [Fact]
    public void From_fee_day_limit_is_shown()
    {
        var v = V("6", "Bradley Park", 0.02, 15, kind: "from");
        v = v with { Fee = v.Fee with { FromDays = "Mondays only" } };
        var it = Assert.Single(P.Plan([v], Req()).Ranked);
        Assert.Equal("From £15 (Mondays only)", it.FeeSummary);
        Assert.Contains(it.Reasons, r => r.Contains("From £15 (Mondays only)"));
    }
}
