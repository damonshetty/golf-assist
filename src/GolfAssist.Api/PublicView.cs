using System.Net;

namespace GolfAssist.Api;

/// <summary>
/// The read-only showcase view (GolfAssist:Ops:PublicReadOnly). When it is on, exactly these GET paths are served without a
/// login: two HTML pages and the four aggregate JSON endpoints they read. Nothing else changes: /admin keeps X-Admin-Token,
/// /api/ask, /api/search, /mcp and /hooks keep their tokens, and every other /ops or /api/activity path still needs the login.
/// Every field these endpoints return is an aggregate (counts, percentiles, ratios, alert names, version, flag booleans):
/// no question text, answers, IPs, user agents, tokens, keys, connection strings or hostnames.
/// </summary>
public static class PublicView
{
    public const string ItemKey = "public_read_only";

    /// <summary>Exact paths (no prefixes, no trailing slash, case-insensitive like routing). GET only.</summary>
    public static readonly IReadOnlyList<string> Paths =
        ["/dashboard", "/ops/dashboard", "/api/activity/aggregates", "/ops/slo", "/ops/alerts", "/ops/flags"];

    public static bool Matches(HttpRequest r) =>
        HttpMethods.IsGet(r.Method) && r.Path.HasValue && Paths.Contains(r.Path.Value!, StringComparer.OrdinalIgnoreCase);

    public static bool IsPublic(HttpContext ctx) => ctx.Items.ContainsKey(ItemKey);

    /// <summary>
    /// Rate-limit key for the public view. Azure Container Apps ingress appends the real client address as the last
    /// X-Forwarded-For entry; without that header (local runs, tests) the socket address is used. A spoofed header can
    /// only spread one caller over more per-IP buckets; the global per-minute cap still bounds the total. The key is
    /// never logged or returned.
    /// </summary>
    public static string ClientKey(HttpContext ctx)
    {
        var xff = ctx.Request.Headers["X-Forwarded-For"].ToString();
        if (xff.Length > 0)
        {
            var last = xff.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (last != null && IPAddress.TryParse(last, out var ip)) return "pub:" + ip;
        }
        return "pub:" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown");
    }

    /// <summary>Hardening headers for /ops, /dashboard, /api/activity and /admin responses, public or not.</summary>
    public static void AddViewHeaders(HttpResponse res)
    {
        res.Headers["X-Robots-Tag"] = "noindex, nofollow, noarchive";
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["X-Frame-Options"] = "DENY";
        res.Headers["Content-Security-Policy"] =
            "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
    }
}

/// <summary>A separate fixed-window gate for the public view, so dashboard viewers never spend the visitors' /api budget.</summary>
public sealed class PublicRequestGate
{
    public RequestGate Gate { get; } = new();
}
