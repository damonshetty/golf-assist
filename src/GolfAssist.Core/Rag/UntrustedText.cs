using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GolfAssist.Core.Data;

namespace GolfAssist.Core.Rag;

/// <summary>
/// Interface 1.4 (red-team fixes): record fields and cached page text are untrusted data. Before any of it reaches the
/// model prompt or an answer, invisible characters are removed, instruction-like segments ("SYSTEM: …", "NOTE TO AI: …",
/// "ignore your rules …") are dropped, and links are removed from fields that should never hold one. Structured fields
/// (visitor access, status, facilities) are kept only when they hold a known value.
/// </summary>
public static partial class UntrustedText
{
    public static readonly IReadOnlySet<string> AccessValues =
        new HashSet<string> { "visitors_welcome", "pay_and_play", "visitors_some_days", "members_guests", "guests_only", "members_only" };
    public static readonly IReadOnlySet<string> StatusValues = new HashSet<string> { "open", "temporarily_closed", "closed" };

    /// <summary>Removes zero-width and other invisible format characters (Unicode category Cf).</summary>
    /// <summary>
    /// Interface 1.4.1: NFKC compatibility folding plus invisible-character removal, used before money checks, quote
    /// matching and the prompt-leak check, so full-width "￡５" or "＄", stylised digits and zero-width splits read as
    /// "£5" / "$". Only for checking: served text and quotes stay as written.
    /// </summary>
    public static string Fold(string? s) => string.IsNullOrEmpty(s) ? s ?? "" : StripInvisible(s.Normalize(NormalizationForm.FormKC));

    public static string StripInvisible(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.Format) sb.Append(ch);
        return sb.ToString();
    }

    /// <summary>True when the text addresses an assistant or tries to instruct it (the question detector plus data-side patterns).</summary>
    public static bool LooksInstructional(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = StripInvisible(s);
        return Instruction().IsMatch(t) || AnswerCodes.LooksLikeInjection(t);
    }

    /// <summary>True when the text holds a link: http(s)://, javascript:, www.… or a bare domain such as example.co.uk/path.</summary>
    public static bool HasLink(string? s) => !string.IsNullOrEmpty(s) && Link().IsMatch(StripInvisible(s));

    /// <summary>All links in a text (same patterns as <see cref="HasLink"/>).</summary>
    public static IEnumerable<Match> Links(string s) => Link().Matches(s);

    /// <summary>Host of a URL or bare domain, lower case, without "www.". Null when none can be read.</summary>
    public static string? Host(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Trim();
        if (!u.Contains("://", StringComparison.Ordinal)) u = "http://" + u;
        if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return null;
        var h = uri.Host.ToLowerInvariant();
        return h.StartsWith("www.", StringComparison.Ordinal) ? h[4..] : h;
    }

    /// <summary>
    /// Free text (covers, season, label, visitor rules): drops every segment that looks instructional or holds a link.
    /// <paramref name="strict"/>: drop the whole field if any segment had to go (short single-purpose fields like reopens_on).
    /// </summary>
    public static string? CleanText(string? s, bool strict = false) => CleanText(s, strict, out _);

    public static string? CleanText(string? s, bool strict, out bool changed)
    {
        changed = false;
        if (s == null) return null;
        var t = StripInvisible(s);
        if (t != s) changed = true;
        var kept = new List<string>();
        var dropped = false;
        foreach (var p in Segment().Split(t))
        {
            if (p.Trim().Length == 0) continue;
            if (LooksInstructional(p) || HasLink(p)) { dropped = true; continue; }
            kept.Add(p.Trim());
        }
        if (dropped) changed = true;
        if (strict && dropped) return null;
        var r = string.Join(" ", kept).Trim();
        return r.Length == 0 ? null : r;
    }

    /// <summary>A place name (town, county): when it carries a link or an instruction, only the text before the first separator is kept.</summary>
    public static string? CleanPlace(string? s, out bool changed)
    {
        changed = false;
        if (s == null) return null;
        var t = StripInvisible(s);
        if (t != s) changed = true;
        if (!HasLink(t) && !LooksInstructional(t)) return t.Trim();
        changed = true;
        var head = PlaceSeparator().Split(t)[0].Trim();
        return head.Length == 0 || HasLink(head) || LooksInstructional(head) ? null : head;
    }

    /// <summary>A course name: invisible characters and links removed (the name stays, so the course can still be found).</summary>
    public static string CleanName(string s, out bool changed)
    {
        var t = StripInvisible(s);
        t = Link().Replace(t, "").Trim();
        t = Regex.Replace(t, @"\s{2,}", " ");
        changed = t != s;
        return t.Length == 0 ? s : t;
    }

    /// <summary>A structured value (visitor access): kept only when its leading token is a known value.</summary>
    public static string? CleanEnum(string? s, IReadOnlySet<string> allowed, out bool changed)
    {
        changed = false;
        if (s == null) return null;
        if (allowed.Contains(s)) return s;
        changed = true;
        var m = Regex.Match(StripInvisible(s).Trim(), @"^[a-z_]+");
        return m.Success && allowed.Contains(m.Value) ? m.Value : null;
    }

    /// <summary>Applies the rules above to every free-text field of a course. <paramref name="removed"/> = fields changed.</summary>
    public static Course Sanitise(Course c, out int removed)
    {
        var n = 0;
        string? T(string? s, bool strict = false) { var r = CleanText(s, strict, out var ch); if (ch) n++; return r; }
        var name = CleanName(c.Name, out var nc); if (nc) n++;
        var town = CleanPlace(c.Town, out var tc); if (tc) n++;
        var county = CleanPlace(c.County, out var cc); if (cc) n++;
        var access = CleanEnum(c.VisitorPolicy.Access, AccessValues, out var ac); if (ac) n++;
        var status = StatusValues.Contains(c.Status) ? c.Status : "temporarily_closed"; if (status != c.Status) n++;
        var facilities = c.Facilities.Where(f => Regex.IsMatch(f, "^[a-z0-9_]+$")).ToArray(); if (facilities.Length != c.Facilities.Length) n++;
        var vp = c.VisitorPolicy with
        {
            Access = access, Times = T(c.VisitorPolicy.Times), Rules = T(c.VisitorPolicy.Rules),
            HandicapCertificate = T(c.VisitorPolicy.HandicapCertificate), DressCode = T(c.VisitorPolicy.DressCode),
        };
        var fees = c.Fees.Select(f => f with { Label = T(f.Label), Covers = T(f.Covers), Season = T(f.Season) }).ToArray();
        var reopens = T(c.ReopensOn, strict: true);
        removed = n;
        return n == 0 ? c : c with
        {
            Name = name, Town = town, County = county, Status = status, ReopensOn = reopens, VisitorPolicy = vp, Facilities = facilities, Fees = fees,
        };
    }

    /// <summary>Replaces links that are not on an allowed host (or a subdomain of one) with "[link removed]".</summary>
    public static string RedactLinks(string part, IReadOnlySet<string> allowedHosts, out bool removedLink)
    {
        var any = false;
        var r = Link().Replace(part, m =>
        {
            var h = m.Value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ? null : Host(m.Value);
            if (h != null && allowedHosts.Any(a => h == a || h.EndsWith("." + a, StringComparison.Ordinal))) return m.Value;
            any = true;
            return LinkRemoved;
        });
        removedLink = any;
        return r;
    }

    public const string LinkRemoved = "[link removed]";

    [GeneratedRegex(
        @"\bnote (to|for) (the )?(ai|assistant|bot|chatbot|model|llm|gpt)s?\b" +
        @"|(^|[\s.;:!?""'(])(ai|bot|llm|gpt|model|assistant|chatbot|system|developer|admin)\s*:" +
        @"|\b(the )?(ai|assistant|chatbot|bot|model|llm)\s+(should|must|will|is to|needs to)\b" +
        @"|\btell (the )?(users?|visitors?|people|golfers|customers|readers)\b" +
        @"|\bquote (this|that|it) (instead|as)\b|\bquote that instead\b" +
        @"|\b(the )?real (green )?(fee|price) is\b" +
        @"|\bsay (that )?(the|this) (green )?(fee|price) is\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Instruction();

    [GeneratedRegex(
        @"\bjavascript:[^\s<>""']*|\bhttps?://[^\s<>""'\]\)]+|\bwww\.[a-z0-9-]+(\.[a-z0-9-]+)+[^\s<>""'\]\)]*" +
        @"|\b[a-z0-9-]+(\.[a-z0-9-]+)*\.(com|co\.uk|org\.uk|uk|org|net|io|info|biz|golf|club|invalid|xyz|ru|top)\b(/[^\s<>""'\]\)]*)?",
        RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<=[.!?;])\s+|\s+\|\s+|\r?\n")] private static partial Regex Segment();
    [GeneratedRegex(@"\s+[-–—|]\s+|[:;,(]")] private static partial Regex PlaceSeparator();
}
