using DirectoryKit.ListingCheck;

namespace DirectoryKit.Tests;

public class ListingCheckTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);
    private static CheckProfile Profile() => CheckProfile.Load(File.ReadAllText(RepoPaths.Data("listing-check", "ukgolfmap.profile.json")));
    private static CheckReport RunFile(string name) =>
        new ListingChecker(Profile(), Today).Run(ListingDocument.Parse(File.ReadAllText(RepoPaths.Data("listing-check", name))));
    private static IEnumerable<string> Rules(CheckReport r, string id) => r.Findings.Where(f => f.ListingId == id && f.Severity == Severity.Error).Select(f => f.Rule);

    [Fact]
    public void Committed_launch_fixture_has_no_errors()
    {
        var r = RunFile("launch92.json");
        Assert.Equal(92, r.ListingsChecked);
        Assert.Equal(0, r.Errors);
        Assert.Equal(0, r.ExitCode);
    }

    [Fact]
    public void Seeded_fixture_fails_with_exit_code_1() => Assert.Equal(1, RunFile("seeded-bugs.json").ExitCode);

    [Fact]
    public void Clean_listing_has_no_findings() => Assert.DoesNotContain(RunFile("seeded-bugs.json").Findings, f => f.ListingId == "1");

    [Theory]
    [InlineData("2", "map-missing")]
    [InlineData("3", "map-placeholder")]
    [InlineData("4", "map-out-of-area")]
    [InlineData("5", "yardage-thousands-space")]
    [InlineData("6", "yardage-out-of-range")]
    [InlineData("7", "price-malformed")]
    [InlineData("8", "price-unsourced")]
    [InlineData("8", "price-not-official")]
    [InlineData("8", "price-undated")]
    [InlineData("9", "price-label-parens")]
    [InlineData("10", "price-cheapest-hidden")]
    [InlineData("11", "address-duplicate-part")]
    [InlineData("11", "address-shown-twice")]
    [InlineData("12", "address-postcode-malformed")]
    [InlineData("13", "brand-leftover")]
    [InlineData("13", "checked-future")]
    public void Seeded_bug_is_reported(string id, string rule) => Assert.Contains(rule, Rules(RunFile("seeded-bugs.json"), id));

    [Fact]
    public void Old_site_name_is_a_brand_error()
    {
        var r = RunFile("seeded-bugs.json");
        Assert.Contains(r.Findings, f => f.ListingId is null && f.Rule == "brand-site-name" && f.Severity == Severity.Error);
        Assert.Contains(r.Findings, f => f.ListingId is null && f.Rule == "brand-leftover");
    }

    [Fact]
    public void Swapped_coordinates_are_named_as_swapped() =>
        Assert.Contains("swapped", RunFile("seeded-bugs.json").Findings.First(f => f.ListingId == "4").Message);

    [Fact]
    public void Member_and_junior_nine_hole_fees_do_not_count_as_hidden_cheapest()
    {
        var doc = ListingDocument.Parse("""
        { "meta": { "site_name": "UK Golf Map" }, "listings": [ { "post_id": "1", "post_title": "Sandbach", "city": "Sandbach", "zip": "CW11 1AA",
          "latitude": "53.1", "longitude": "-2.4", "holes": "9", "green_fee_from": "40.00",
          "price_notes": "The from price is for: 18 holes, non member. With a member: 18 holes £30, 9 holes £20. Juniors 9 holes £5.",
          "prices_url": "https://x.example/", "prices_checked": "2026-11-18", "source_type": "official_site", "last_checked": "2026-11-18" } ] }
        """);
        Assert.Equal(0, new ListingChecker(Profile(), Today).Run(doc).Errors);
    }

    [Fact]
    public void Free_junior_rate_is_allowed_but_free_headline_is_not()
    {
        var doc = ListingDocument.Parse("""
        { "meta": { "site_name": "UK Golf Map" }, "listings": [
          { "post_id": "1", "post_title": "A", "city": "Bacup", "zip": "OL13 8HN", "latitude": "53.7", "longitude": "-2.2", "green_fee_from": "20.00", "green_fee_junior": "0.00",
            "prices_url": "https://x.example/", "prices_checked": "2026-11-18", "source_type": "official_site", "last_checked": "2026-11-18" },
          { "post_id": "2", "post_title": "B", "city": "Bacup", "zip": "OL13 8HN", "latitude": "53.7", "longitude": "-2.2", "green_fee_from": "0.00",
            "prices_url": "https://x.example/", "prices_checked": "2026-11-18", "source_type": "official_site", "last_checked": "2026-11-18" } ] }
        """);
        var r = new ListingChecker(Profile(), Today).Run(doc);
        Assert.Empty(Rules(r, "1"));
        Assert.Contains("price-malformed", Rules(r, "2"));
    }

    [Fact]
    public void Decimal_point_in_notes_is_not_a_clause_break()
    {
        var doc = ListingDocument.Parse("""
        { "meta": { "site_name": "UK Golf Map" }, "listings": [ { "post_id": "1", "post_title": "A", "city": "Halifax", "zip": "HX3 8SW",
          "latitude": "53.7", "longitude": "-1.8", "holes": "9", "green_fee_from": "17.00", "price_notes": "9 holes from £17.50.",
          "prices_url": "https://x.example/", "prices_checked": "2026-11-18", "source_type": "official_site", "last_checked": "2026-11-18" } ] }
        """);
        Assert.Equal(0, new ListingChecker(Profile(), Today).Run(doc).Errors); // £17.50 is dearer than £17, so nothing hidden
    }

    [Fact]
    public void Accepted_exception_downgrades_only_that_rule_for_that_listing()
    {
        var p = Profile();
        Assert.Contains(p.Exceptions, e => e.Id == "19263" && e.Rule == "address-no-postcode");
        var doc = ListingDocument.Parse("""
        { "meta": { "site_name": "UK Golf Map" }, "listings": [
          { "post_id": "19263", "post_title": "Gotts Park", "city": "Leeds", "latitude": "53.8", "longitude": "-1.6", "last_checked": "2026-11-18" },
          { "post_id": "99", "post_title": "Other", "city": "Leeds", "latitude": "53.8", "longitude": "-1.6", "last_checked": "2026-11-18" } ] }
        """);
        var r = new ListingChecker(p, Today).Run(doc);
        Assert.Empty(Rules(r, "19263"));
        Assert.Contains("address-no-postcode", Rules(r, "99"));
    }
}
