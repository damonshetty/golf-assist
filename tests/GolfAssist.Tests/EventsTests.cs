using GolfAssist.Core.Events;

namespace GolfAssist.Tests;

public class EventsTests
{
    [Theory]
    [InlineData("email me at jo.bloggs@example.com", "email me at [email]")]
    [InlineData("call 01942 123456 please", "call [number] please")]
    [InlineData("courses near WN1 1AA", "courses near WN1")]
    [InlineData("under £20 near Wigan", "under £20 near Wigan")]
    public void Anonymiser_scrubs_personal_data(string input, string expected) => Assert.Equal(expected, Anonymiser.Scrub(input));

    [Fact]
    public void Anonymiser_truncates() => Assert.True(Anonymiser.Scrub(new string('a', 500))!.Length <= Anonymiser.MaxChars + 1);

    [Fact]
    public void Aggregates_per_hour_percentiles_and_rating_ratio()
    {
        var now = new DateTimeOffset(2026, 11, 16, 15, 30, 0, TimeSpan.Zero);
        var events = new List<ActivityEvent>();
        for (var i = 1; i <= 20; i++) events.Add(new(now.AddMinutes(-i), EventKinds.Ask, "q", i * 10, 3, "no-llm", null, null));
        events.Add(new(now.AddHours(-3), EventKinds.Search, "q", 5, 1, null, null, null));
        events.Add(new(now, EventKinds.Rating, null, 0, 0, null, 1, "a"));
        events.Add(new(now, EventKinds.Rating, null, 0, 0, null, 1, "b"));
        events.Add(new(now, EventKinds.Rating, null, 0, 0, null, -1, "c"));
        var a = ActivityAggregator.Compute(events, now);
        Assert.Equal(24, a.QuestionsPerHour.Count);
        Assert.Equal(21, a.QuestionsPerHour.Sum(h => h.Questions));
        Assert.Equal(100, a.LatencyP50Ms);
        Assert.Equal(190, a.LatencyP95Ms);
        Assert.Equal(2, a.RatingsUp);
        Assert.Equal(0.667, a.RatingRatio);
    }

    [Fact]
    public async Task Local_stream_keeps_a_bounded_ring()
    {
        var s = new LocalEventStream(capacity: 3);
        for (var i = 0; i < 5; i++) await s.PublishAsync(new(DateTimeOffset.UtcNow, EventKinds.Ask, null, 1, 0, null, null, null));
        Assert.Equal(3, s.Since(DateTimeOffset.MinValue).Count);
    }
}
