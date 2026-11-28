namespace DirectoryKit.Watch;

public enum RobotsVerdict { Allowed, Disallowed, Unreachable }

public sealed record RobotsDecision(RobotsVerdict Verdict, string Reason, TimeSpan? CrawlDelay = null)
{
    public bool IsAllowed => Verdict == RobotsVerdict.Allowed;
}

/// <summary>
/// Small RFC 9309 robots.txt matcher (no dependencies): groups by user-agent (our product token, else "*"),
/// Allow/Disallow with * and $ wildcards, longest match wins, Allow wins a tie. Status handling as RFC 9309 2.3.1:
/// 2xx parse; 4xx no rules (allowed); 5xx / network error = complete disallow. Crawl-delay is read (we only ever
/// slow down for it, never speed up).
/// </summary>
public static class RobotsTxt
{
    public static RobotsDecision Evaluate(string productToken, Uri page, int? status, string? body)
    {
        if (status is null) return new(RobotsVerdict.Unreachable, "robots.txt unreachable: treated as disallow (RFC 9309 2.3.1.4)");
        if (status >= 500) return new(RobotsVerdict.Unreachable, $"robots.txt HTTP {status}: treated as disallow (RFC 9309 2.3.1.4)");
        if (status >= 400) return new(RobotsVerdict.Allowed, $"robots.txt HTTP {status}: no rules, allowed (RFC 9309 2.3.1.3)");
        if (status is < 200 or >= 300) return new(RobotsVerdict.Unreachable, $"robots.txt HTTP {status}: treated as disallow");

        var groups = Parse(body ?? "");
        var token = productToken.ToLowerInvariant();
        var mine = groups.Where(g => g.Agents.Any(a => a != "*" && token.StartsWith(a, StringComparison.Ordinal))).ToList();
        var use = mine.Count > 0 ? mine : groups.Where(g => g.Agents.Contains("*")).ToList();
        var rules = use.SelectMany(g => g.Rules).ToList();
        var delay = use.Select(g => g.CrawlDelay).Where(d => d is > 0).Select(d => (TimeSpan?)TimeSpan.FromSeconds(d!.Value)).Max();
        var path = page.PathAndQuery;
        if (path == "/robots.txt") return new(RobotsVerdict.Allowed, "robots.txt itself", delay);
        (bool Allow, int Len)? best = null;
        foreach (var r in rules)
        {
            if (r.Pattern.Length == 0) continue; // "Disallow:" (empty) allows everything
            if (!Matches(r.Pattern, path)) continue;
            var len = r.Pattern.Length;
            if (best is null || len > best.Value.Len || (len == best.Value.Len && r.Allow)) best = (r.Allow, len);
        }
        return best is { Allow: false }
            ? new(RobotsVerdict.Disallowed, $"disallowed by robots.txt for {(mine.Count > 0 ? productToken : "*")}", delay)
            : new(RobotsVerdict.Allowed, "allowed by robots.txt", delay);
    }

    private sealed record Rule(bool Allow, string Pattern);
    private sealed class Group { public List<string> Agents { get; } = []; public List<Rule> Rules { get; } = []; public double? CrawlDelay { get; set; } }

    private static List<Group> Parse(string body)
    {
        var groups = new List<Group>();
        Group? cur = null;
        var lastWasAgent = false;
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            var key = line[..i].Trim().ToLowerInvariant();
            var val = line[(i + 1)..].Trim();
            if (key == "user-agent")
            {
                if (cur is null || !lastWasAgent) { cur = new Group(); groups.Add(cur); }
                cur.Agents.Add(val.ToLowerInvariant());
                lastWasAgent = true;
                continue;
            }
            lastWasAgent = false;
            if (cur is null) continue;
            if (key is "allow" or "disallow") cur.Rules.Add(new Rule(key == "allow", val));
            else if (key == "crawl-delay" && double.TryParse(val, System.Globalization.CultureInfo.InvariantCulture, out var d)) cur.CrawlDelay = d;
        }
        return groups;
    }

    private static bool Matches(string pattern, string rawPath)
    {
        var path = Uri.UnescapeDataString(rawPath);
        var anchored = pattern.EndsWith('$');
        var parts = (anchored ? pattern[..^1] : pattern).Split('*').Select(Uri.UnescapeDataString).ToArray();
        if (!path.StartsWith(parts[0], StringComparison.Ordinal)) return false;
        var pos = parts[0].Length;
        if (parts.Length == 1) return !anchored || pos == path.Length;
        for (var k = 1; k < parts.Length; k++)
        {
            var part = parts[k];
            if (anchored && k == parts.Length - 1)
                return part.Length == 0 || (path.EndsWith(part, StringComparison.Ordinal) && path.Length - part.Length >= pos);
            var idx = path.IndexOf(part, pos, StringComparison.Ordinal);
            if (idx < 0) return false;
            pos = idx + part.Length;
        }
        return true;
    }
}
