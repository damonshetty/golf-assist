using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using GolfAssist.Core.Data;

namespace GolfAssist.Core.Events;

/// <summary>
/// One anonymised activity event. No IP address, no user id, no cookie. The question text is truncated and scrubbed
/// (emails, phone-like digit runs and the inward half of postcodes are removed).
/// </summary>
public sealed record ActivityEvent(
    DateTimeOffset At, string Kind, string? Text, double LatencyMs, int ResultCount, string? Mode, int? Rating, string? AnswerId, string? ModelId = null, bool UsedFallback = false);

public static class EventKinds
{
    public const string Search = "search";
    public const string Ask = "ask";
    public const string Rating = "rating";
}

public interface IEventStream
{
    bool Enabled { get; }
    Task PublishAsync(ActivityEvent e, CancellationToken ct = default);
}

public interface IEventReader
{
    IReadOnlyList<ActivityEvent> Since(DateTimeOffset from);
}

/// <summary>Default: activity streaming is off and nothing is kept.</summary>
public sealed class NullEventStream : IEventStream, IEventReader
{
    public bool Enabled => false;
    public Task PublishAsync(ActivityEvent e, CancellationToken ct = default) => Task.CompletedTask;
    public IReadOnlyList<ActivityEvent> Since(DateTimeOffset from) => [];
}

/// <summary>Local demo sink: a bounded in-memory ring, optionally appended to a JSON-lines file.</summary>
public sealed class LocalEventStream(int capacity = 10_000, string? filePath = null, bool storeText = true) : IEventStream, IEventReader
{
    private readonly ConcurrentQueue<ActivityEvent> _ring = new();
    private readonly SemaphoreSlim _fileLock = new(1, 1);
    public bool Enabled => true;

    public async Task PublishAsync(ActivityEvent e, CancellationToken ct = default)
    {
        if (!storeText) e = e with { Text = null };
        _ring.Enqueue(e);
        while (_ring.Count > capacity) _ring.TryDequeue(out _);
        if (filePath == null) return;
        await _fileLock.WaitAsync(ct);
        try { await File.AppendAllTextAsync(filePath, JsonSerializer.Serialize(e, Json.Options) + "\n", ct); }
        finally { _fileLock.Release(); }
    }

    public IReadOnlyList<ActivityEvent> Since(DateTimeOffset from) => _ring.Where(e => e.At >= from).ToList();
}

public static partial class Anonymiser
{
    public const int MaxChars = 80;

    public static string? Scrub(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = Email().Replace(text, "[email]");
        t = Digits().Replace(t, "[number]");
        t = Postcode().Replace(t, m => m.Groups[1].Value.ToUpperInvariant()); // keep the district only
        t = Regex.Replace(t, @"\s+", " ").Trim();
        return t.Length > MaxChars ? t[..MaxChars] + "…" : t;
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")] private static partial Regex Email();
    [GeneratedRegex(@"(?<![£\d])\+?\d[\d\s-]{5,}\d")] private static partial Regex Digits();
    [GeneratedRegex(@"\b([A-Za-z]{1,2}\d[A-Za-z\d]?)\s*\d[A-Za-z]{2}\b")] private static partial Regex Postcode();
}

public sealed record HourCount(DateTimeOffset Hour, int Questions);

public sealed record ModelCount(string ModelId, int Questions);

public sealed record ActivityAggregates(
    DateTimeOffset From, DateTimeOffset To, int Events, IReadOnlyList<HourCount> QuestionsPerHour,
    double? LatencyP50Ms, double? LatencyP95Ms, int RatingsUp, int RatingsDown, double? RatingRatio,
    string? CurrentModel = null, IReadOnlyList<ModelCount>? QuestionsByModel = null, int Fallbacks = 0);

public static class ActivityAggregator
{
    public static ActivityAggregates Compute(IEnumerable<ActivityEvent> events, DateTimeOffset now, int hours = 24, string? currentModel = null)
    {
        var from = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Offset).AddHours(-(hours - 1));
        var list = events.Where(e => e.At >= from && e.At <= now).ToList();
        var questions = list.Where(e => e.Kind is EventKinds.Ask or EventKinds.Search).ToList();
        var perHour = Enumerable.Range(0, hours).Select(i => from.AddHours(i))
            .Select(h => new HourCount(h, questions.Count(e => e.At >= h && e.At < h.AddHours(1)))).ToList();
        var lat = questions.Select(e => e.LatencyMs).OrderBy(x => x).ToList();
        int up = list.Count(e => e.Kind == EventKinds.Rating && e.Rating > 0), down = list.Count(e => e.Kind == EventKinds.Rating && e.Rating < 0);
        var byModel = questions
            .GroupBy(e => string.IsNullOrWhiteSpace(e.ModelId) ? "(none)" : e.ModelId)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new ModelCount(g.Key, g.Count()))
            .ToList();
        var fallbacks = list.Count(e => e.Kind == EventKinds.Ask && e.UsedFallback);
        return new(from, now, list.Count, perHour, Percentile(lat, 0.50), Percentile(lat, 0.95), up, down,
            up + down == 0 ? null : Math.Round((double)up / (up + down), 3),
            currentModel, byModel, fallbacks);
    }

    /// <summary>Nearest-rank percentile.</summary>
    public static double? Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return null;
        var rank = (int)Math.Ceiling(p * sorted.Count);
        return Math.Round(sorted[Math.Clamp(rank - 1, 0, sorted.Count - 1)], 1);
    }
}
