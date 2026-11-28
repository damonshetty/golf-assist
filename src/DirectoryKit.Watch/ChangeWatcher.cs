using System.Text.Json;

namespace DirectoryKit.Watch;

public sealed record WatchRun(
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, bool DryRun, string UserAgent, int Hosts, int Requests,
    IReadOnlyList<WatchResult> Results, IReadOnlyList<(DateTimeOffset At, string Host, string Url)> RequestLog)
{
    public string Note => "Flag-only: nothing was changed on any listing, website or database. A person must recheck each flagged page against the listing.";
}

/// <summary>
/// Watches official pages and reports what changed since last time. Flag-only by construction: its only outputs are
/// the state file (hashes + relevant lines) and rows for a manual recheck tracker; it has no way to write listings.
/// </summary>
public sealed class ChangeWatcher(PoliteFetcher fetcher, WatchProfile profile, TimeProvider clock)
{
    public async Task<WatchRun> RunAsync(IEnumerable<WatchTarget> targets, IDictionary<string, PageState> state, bool dryRun, int? maxSites, CancellationToken ct)
    {
        var started = clock.GetUtcNow();
        var picked = Pick(targets, dryRun, maxSites, out var skipped);
        var results = new List<WatchResult>(skipped.Select(t => new WatchResult(t, WatchOutcome.SkippedNotHttps, started, null, null, null, [], [], "not an http(s) URL")));
        var robots = new Dictionary<string, (int? Status, string? Body)>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in picked)
        {
            var uri = new Uri(t.Url);
            var hostKey = uri.Scheme + "://" + uri.Authority;
            if (!robots.TryGetValue(hostKey, out var rb))
            {
                var rr = await fetcher.GetAsync(new Uri(uri, "/robots.txt"), ct);
                // a redirected robots.txt is not followed: treated as "no robots file" (4xx), as RFC 9309 allows
                rb = (rr.Status is >= 300 and < 400 ? 404 : rr.Status, rr.Body);
                robots[hostKey] = rb;
            }
            var dec = RobotsTxt.Evaluate(profile.ProductToken, uri, rb.Status, rb.Body);
            if (dec.CrawlDelay is { } cd) fetcher.SetHostDelay(uri.Host, cd);
            if (!dec.IsAllowed) { results.Add(new(t, WatchOutcome.RobotsDisallowed, clock.GetUtcNow(), null, null, null, [], [], dec.Reason)); continue; }

            var page = await fetcher.GetAsync(uri, ct);
            if (page.Status != 200 || page.Body is null)
            {
                results.Add(new(t, WatchOutcome.FetchProblem, clock.GetUtcNow(), page.Status, state.TryGetValue(t.Url, out var ps) ? ps.Hash : null, null, [], [], page.Detail));
                continue;
            }
            var lines = TextNormaliser.Lines(page.Body);
            var words = profile.TopicWords.TryGetValue(t.Topic, out var w) ? w : profile.TopicWords.Values.SelectMany(x => x).ToArray();
            var rel = TextNormaliser.Relevant(lines, words);
            var hash = TextNormaliser.Hash(rel);
            var full = TextNormaliser.Hash(lines);
            var now = clock.GetUtcNow();
            if (!state.TryGetValue(t.Url, out var old))
            {
                results.Add(new(t, WatchOutcome.Baseline, now, 200, null, hash, [], [], $"first look: {rel.Count} relevant lines recorded"));
            }
            else if (old.Hash == hash)
            {
                results.Add(new(t, WatchOutcome.Unchanged, now, 200, old.Hash, hash, [], [], old.FullHash == full ? "page text unchanged" : "relevant lines unchanged (other page text changed)"));
            }
            else
            {
                var added = rel.Except(old.Lines).Take(12).ToList();
                var removed = old.Lines.Except(rel).Take(12).ToList();
                results.Add(new(t, WatchOutcome.Changed, now, 200, old.Hash, hash, added, removed, $"{added.Count} line(s) added, {removed.Count} removed since {old.SeenAt:yyyy-MM-dd}"));
            }
            state[t.Url] = new PageState(t.Url, hash, full, now, rel);
        }
        return new WatchRun(started, clock.GetUtcNow(), dryRun, profile.UserAgent, picked.Select(p => new Uri(p.Url).Host).Distinct().Count(), fetcher.Requests, results, fetcher.Log);
    }

    /// <summary>Choose what to fetch: http(s) only, capped per run; a dry run never touches more than DryRunMaxSites hosts.</summary>
    public List<WatchTarget> Pick(IEnumerable<WatchTarget> targets, bool dryRun, int? maxSites, out List<WatchTarget> skipped)
    {
        skipped = [];
        var cap = dryRun ? Math.Min(maxSites ?? profile.DryRunMaxSites, profile.DryRunMaxSites) : (maxSites ?? int.MaxValue);
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var o = new List<WatchTarget>();
        foreach (var t in targets)
        {
            if (!Uri.TryCreate(t.Url, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) { skipped.Add(t); continue; }
            if (!hosts.Contains(u.Host) && hosts.Count >= cap) continue;
            hosts.Add(u.Host);
            o.Add(t);
            if (o.Count >= profile.MaxTargetsPerRun) break;
        }
        return o;
    }

    public static Dictionary<string, PageState> LoadState(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, PageState>>(File.ReadAllText(path)) ?? new() : new();

    public static void SaveState(string path, IDictionary<string, PageState> state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
    }
}
