using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GolfAssist.Core.Data;
using GolfAssist.Core.Messaging;

namespace GolfAssist.Core.Reports;

/// <summary>A "Report a change" item from the WordPress admin queue. Only ids and the visitor's short note.</summary>
public sealed record ChangeReport(string ReportId, int CourseId, string? Field, string? Note);

public sealed record CandidateFact(string Field, string Value, string Quote, string EvidenceUrl);

/// <summary>A suggested fix. It is never applied automatically; Damon approves or rejects it in WordPress.</summary>
public sealed record SuggestedFix(
    string Id, string ReportId, int CourseId, string CourseName, string Status, string? EvidenceUrl,
    IReadOnlyList<CandidateFact> Candidates, string? Note, DateTimeOffset CreatedAt)
{
    public const string PendingApproval = "pending_damon_approval";
}

public interface ISuggestionStore
{
    Task AddAsync(SuggestedFix fix, CancellationToken ct = default);
    Task<IReadOnlyList<SuggestedFix>> ListAsync(CancellationToken ct = default);
}

public sealed class InMemorySuggestionStore : ISuggestionStore
{
    private readonly ConcurrentDictionary<string, SuggestedFix> _items = new();
    public Task AddAsync(SuggestedFix fix, CancellationToken ct = default) { _items[fix.ReportId] = fix; return Task.CompletedTask; }
    public Task<IReadOnlyList<SuggestedFix>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SuggestedFix>>(_items.Values.OrderBy(f => f.CreatedAt).ToList());
}

public sealed record FetchResult(bool Allowed, int? StatusCode, string? Text, string FinalUrl, string? Error);

public interface IOfficialSiteFetcher
{
    /// <summary>Fetch one page on the club's own site, if robots.txt allows. Never follows links off the host.</summary>
    Task<FetchResult> FetchAsync(Uri url, CancellationToken ct = default);
}

/// <summary>
/// Polite fetcher: identifies itself, reads robots.txt first, fetches each URL at most once per day (cached), caps
/// the body at 512 KB, times out after 10 s, and never follows a redirect to another host.
/// </summary>
public sealed class PoliteFetcher(HttpClient http, TimeProvider? time = null) : IOfficialSiteFetcher
{
    public const string UserAgent = "GolfAssistBot/0.1 (directory fact re-check; one page per report)";
    private const int MaxBytes = 512 * 1024;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, FetchResult R)> _cache = new();
    private readonly ConcurrentDictionary<string, RobotsTxt> _robots = new();

    public int NetworkRequests { get; private set; }

    public async Task<FetchResult> FetchAsync(Uri url, CancellationToken ct = default)
    {
        if (url.Scheme is not ("http" or "https")) return new(false, null, null, url.ToString(), "Only http(s) URLs");
        if (_cache.TryGetValue(url.ToString(), out var hit) && _time.GetUtcNow() - hit.At < TimeSpan.FromDays(1)) return hit.R;

        var robots = await GetRobotsAsync(url, ct);
        FetchResult result;
        if (!robots.IsAllowed(UserAgent, url.PathAndQuery))
            result = new(false, null, null, url.ToString(), "Disallowed by robots.txt");
        else
        {
            result = await GetAsync(url, ct);
            if (result.StatusCode is 301 or 302 or 303 or 307 or 308 && result.Text is { } loc && Uri.TryCreate(url, loc, out var next))
                result = next.Host.Equals(url.Host, StringComparison.OrdinalIgnoreCase) && robots.IsAllowed(UserAgent, next.PathAndQuery)
                    ? await GetAsync(next, ct)
                    : new(false, result.StatusCode, null, next.ToString(), "Redirect leaves the club's site or is disallowed");
        }
        if (!(result.Allowed && (result.StatusCode is null || result.StatusCode >= 500)))
            _cache[url.ToString()] = (_time.GetUtcNow(), result); // successes and refusals are kept; outages may be retried
        return result;
    }

    private async Task<RobotsTxt> GetRobotsAsync(Uri url, CancellationToken ct)
    {
        var key = url.GetLeftPart(UriPartial.Authority);
        if (_robots.TryGetValue(key, out var r)) return r;
        var res = await GetAsync(new Uri(key + "/robots.txt"), ct);
        r = res.StatusCode == 200 && res.Text != null ? RobotsTxt.Parse(res.Text)
            : res.StatusCode is 401 or 403 ? RobotsTxt.DisallowAll : RobotsTxt.AllowAll;
        _robots[key] = r;
        return r;
    }

    private async Task<FetchResult> GetAsync(Uri url, CancellationToken ct)
    {
        try
        {
            NetworkRequests++;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(UserAgent);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var code = (int)resp.StatusCode;
            if (code is >= 300 and < 400) return new(true, code, resp.Headers.Location?.ToString(), url.ToString(), null);
            await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
            var buf = new byte[MaxBytes];
            int read = 0, n;
            while (read < MaxBytes && (n = await s.ReadAsync(buf.AsMemory(read, MaxBytes - read), cts.Token)) > 0) read += n;
            return new(true, code, Encoding.UTF8.GetString(buf, 0, read), url.ToString(), resp.IsSuccessStatusCode ? null : $"HTTP {code}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new(true, null, null, url.ToString(), ex.GetType().Name);
        }
    }
}

/// <summary>Minimal robots.txt reader: User-agent groups, Allow/Disallow with longest-match precedence, * and $.</summary>
public sealed class RobotsTxt
{
    private readonly List<(List<string> Agents, List<(bool Allow, string Path)> Rules)> _groups = [];
    public static readonly RobotsTxt AllowAll = new();
    public static readonly RobotsTxt DisallowAll = Parse("User-agent: *\nDisallow: /");

    public static RobotsTxt Parse(string text)
    {
        var r = new RobotsTxt();
        (List<string> Agents, List<(bool, string)> Rules)? cur = null;
        var lastWasAgent = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            var key = line[..i].Trim().ToLowerInvariant();
            var val = line[(i + 1)..].Trim();
            if (key == "user-agent")
            {
                if (cur == null || !lastWasAgent) { cur = ([], []); r._groups.Add(cur.Value); }
                cur.Value.Agents.Add(val.ToLowerInvariant());
                lastWasAgent = true;
            }
            else if (cur != null && key is "allow" or "disallow")
            {
                if (val.Length > 0 || key == "allow") cur.Value.Rules.Add((key == "allow", val));
                lastWasAgent = false;
            }
            else lastWasAgent = false;
        }
        return r;
    }

    public bool IsAllowed(string userAgent, string path)
    {
        var ua = userAgent.ToLowerInvariant();
        var group = _groups.FirstOrDefault(g => g.Agents.Any(a => a != "*" && ua.Contains(a.Split('/')[0])));
        if (group.Agents == null) group = _groups.FirstOrDefault(g => g.Agents.Contains("*"));
        if (group.Agents == null) return true;
        var best = group.Rules.Where(x => x.Path.Length > 0 && Matches(x.Path, path))
            .OrderByDescending(x => x.Path.Length).ThenByDescending(x => x.Allow).FirstOrDefault();
        return best.Path == null || best.Allow;
    }

    private static bool Matches(string rule, string path)
    {
        var pattern = "^" + Regex.Escape(rule).Replace(@"\*", ".*");
        if (pattern.EndsWith(@"\$")) pattern = pattern[..^2] + "$";
        return Regex.IsMatch(path, pattern);
    }
}

/// <summary>Pulls candidate facts (fees, hole counts, visitor wording, closures) out of a page, each with its quote.</summary>
public static partial class FactExtractor
{
    public static IReadOnlyList<CandidateFact> Extract(string html, string url, int max = 12)
    {
        var text = WebUtility.HtmlDecode(Tags().Replace(Scripts().Replace(html, " "), " "));
        text = Space().Replace(text, " ").Trim();
        var sentences = Sentence().Split(text).Select(s => s.Trim()).Where(s => s.Length is > 8 and < 400);
        var facts = new List<CandidateFact>();
        foreach (var s in sentences)
        {
            var q = s.Length > 200 ? s[..200] + "…" : s;
            foreach (Match m in Fee().Matches(s))
                if (Regex.IsMatch(s, @"green fee|visitor|round|holes?|weekday|weekend|twilight|per person", RegexOptions.IgnoreCase))
                    facts.Add(new("fee", "£" + m.Groups["n"].Value, q, url));
            var h = Holes().Match(s);
            if (h.Success) facts.Add(new("holes", h.Groups["n"].Value, q, url));
            if (Regex.IsMatch(s, @"visitors? (are )?(always )?welcome|welcome visitors|pay and play|members only|members' guests only", RegexOptions.IgnoreCase))
                facts.Add(new("visitor_policy", Regex.Match(s, @"visitors? (are )?(always )?welcome|welcome visitors|pay and play|members only|members' guests only", RegexOptions.IgnoreCase).Value, q, url));
            if (Regex.IsMatch(s, @"\b(temporarily closed|closed until|re-?open(s|ing)? on|closed for the season)\b", RegexOptions.IgnoreCase))
                facts.Add(new("status", "closure mentioned", q, url));
            if (facts.Count >= max) break;
        }
        return facts.DistinctBy(f => (f.Field, f.Value)).Take(max).ToList();
    }

    [GeneratedRegex(@"<(script|style|noscript)[^>]*>.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex Scripts();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Space();
    [GeneratedRegex(@"(?<=[.!?])\s+|\s+\|\s+")] private static partial Regex Sentence();
    [GeneratedRegex(@"£\s?(?<n>\d{1,4}(\.\d{2})?)")] private static partial Regex Fee();
    [GeneratedRegex(@"\b(?<n>9|12|18|27|36)[- ]hole", RegexOptions.IgnoreCase)] private static partial Regex Holes();
}

/// <summary>
/// Flow (b): a report from the WordPress admin queue. Fetch ONLY the course's official site URL (politely, once),
/// extract candidate facts with quotes, and store a suggestion "pending Damon's approval". Nothing is applied and
/// nobody is emailed.
/// </summary>
public sealed class ReportChangeHandler(CourseStore store, IOfficialSiteFetcher fetcher, ISuggestionStore suggestions, TimeProvider? time = null) : IMessageHandler
{
    public string Queue => QueueNames.ReportChange;

    public async Task HandleAsync(QueueMessage message, CancellationToken ct)
    {
        var r = JsonSerializer.Deserialize<ChangeReport>(message.Body, Json.Options) ?? throw new InvalidDataException("Bad report message");
        var course = store.Get(r.CourseId) ?? throw new InvalidDataException($"Course {r.CourseId} is not published");
        var now = (time ?? TimeProvider.System).GetUtcNow();
        var note = r.Note is { Length: > 500 } ? r.Note[..500] : r.Note;
        if (!Uri.TryCreate(course.OfficialUrl, UriKind.Absolute, out var url))
        {
            await suggestions.AddAsync(new("fix-" + r.ReportId, r.ReportId, course.Id, course.Name, SuggestedFix.PendingApproval, null, [],
                "No official website on the listing: check by hand.", now), ct);
            return;
        }
        var res = await fetcher.FetchAsync(url, ct);
        if (res.Allowed && (res.StatusCode is null || res.StatusCode >= 500))
            throw new HttpRequestException($"Official site unavailable ({res.Error}); will retry with backoff");
        var candidates = res.Allowed && res.Text != null && res.StatusCode is >= 200 and < 300
            ? FactExtractor.Extract(res.Text, res.FinalUrl) : [];
        var why = !res.Allowed ? $"Not fetched: {res.Error}. Check by hand." : candidates.Count == 0 ? "No candidate facts found on the official page. Check by hand." : null;
        await suggestions.AddAsync(new("fix-" + r.ReportId, r.ReportId, course.Id, course.Name, SuggestedFix.PendingApproval, res.FinalUrl,
            candidates, why ?? note, now), ct);
    }
}
