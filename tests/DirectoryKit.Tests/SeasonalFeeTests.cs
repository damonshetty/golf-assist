using DirectoryKit.Answers;

namespace DirectoryKit.Tests;

/// <summary>30 Nov 2026: a seasonal or weekday-only price is answered with the listing's other bands (weekend, summer), never invented ones.</summary>
public class SeasonalFeeTests
{
    private static readonly AnswerProfile Profile = AnswerProfile.Load(File.ReadAllText(RepoPaths.Data("listing-facts", "ukgolfmap.answer-profile.json")));
    private static Fact F(string key, string label, string value) => new(key, label, value, "https://test.example/fees", "2026-11-18");

    [Fact]
    public async Task Formby_fee_answer_names_winter_weekday_adult_rate_and_weekend_and_summer_bands()
    {
        var listings = ListingFactsFile.Parse(File.ReadAllText(RepoPaths.Data("listing-facts", "launch92.json")));
        var formby = listings.Values.Single(l => l.Name == "Formby Golf Club");
        var a = await new ListingAnswerer(Profile).AnswerAsync(formby, "What is the green fee?");
        Assert.Equal(AnswerStatus.Answered, a.Status);
        Assert.Contains("£155", a.Text);
        Assert.Contains("adult, Monday to Friday", a.Text);
        Assert.Contains("November 2026 - February 2027", a.Text);
        Assert.Contains("Saturday/Sunday £175", a.Text);
        Assert.Contains("April-September 2027 £320", a.Text);
        Assert.True(FactGuard.Check(a.Text, a.Facts).Ok);
    }

    [Fact]
    public async Task Non_seasonal_fee_does_not_pull_in_price_details()
    {
        var v = new ListingFacts("2", "Plain Golf Club", "https://dir.example/plain/",
            [F("fee", "Green fee from", "£30"), F("fee_season", "Price list", "Current"), F("fee_details", "Price details", "Buggy hire £25.")]);
        var a = await new ListingAnswerer(Profile).AnswerAsync(v, "how much is a round?");
        Assert.Contains("£30", a.Text);
        Assert.DoesNotContain("£25", a.Text);
        Assert.DoesNotContain("Price details", a.Text);
    }

    [Fact]
    public async Task Seasonal_fee_without_details_invents_no_band()
    {
        var v = new ListingFacts("3", "Winter Golf Club", "https://dir.example/winter/",
            [F("fee", "Green fee from", "£20 (weekday, winter)")]);
        var a = await new ListingAnswerer(Profile).AnswerAsync(v, "what is the green fee?");
        Assert.Contains("£20 (weekday, winter)", a.Text);
        Assert.True(FactGuard.Check(a.Text, a.Facts).Ok);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(a.Text, "£"));
    }

    [Theory]
    [InlineData("£155 (adult, Monday to Friday, November 2026 - February 2027)", true)]
    [InlineData("£40 weekends", true)]
    [InlineData("£30", false)]
    [InlineData("Current", false)]
    public void Day_or_season_words_are_detected(string value, bool expected) => Assert.Equal(expected, ListingAnswerer.Qualified(value, null));
}
