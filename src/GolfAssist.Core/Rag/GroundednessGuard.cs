using System.Globalization;
using System.Text.RegularExpressions;
using GolfAssist.Core.Data;
using GolfAssist.Core.Search;

namespace GolfAssist.Core.Rag;

/// <summary>One guard check that ran: how many items it looked at and how many failed (interface v1.1 guard.checks).</summary>
public sealed record GuardCheck(string Name, bool Passed, int Checked, int Failed);

public sealed record GuardReport(bool Passed, IReadOnlyList<string> Violations, bool FellBack)
{
    /// <summary>Every check that ran, including passed ones, so "passed" can be told apart from "not checked".</summary>
    public IReadOnlyList<GuardCheck> Checks { get; init; } = [];
}

/// <summary>A money amount found in text. Kind: "pound_sign" (£28) or "written" (28 pounds, GBP 28, 28 quid).</summary>
public sealed record AmountMatch(decimal Gbp, string Text, int Index, string Kind);

/// <summary>
/// Post-check on every answer. Any URL, or any money amount, that is not in the source records given to the answer
/// fails the check. Amounts must be re-checked fees of those records (auto-read fees never count). Amounts are caught
/// with a £ sign and also written without one ("28 pounds", "GBP 28", "28 quid") - the v1 gap, closed in v1.1.
/// </summary>
public static partial class GroundednessGuard
{
    public const string UnknownAnswer = "Unknown: I couldn't confirm that from our checked records. Please check with the club.";

    public const string CheckUrls = "urls_in_sources";
    public const string CheckPoundAmounts = "pound_amounts_rechecked";
    public const string CheckWrittenAmounts = "written_amounts_rechecked";
    public const string CheckCitations = "citations_in_retrieved";

    public const string CheckForeignAmounts = "non_gbp_amounts";
    public const string CheckFreeClaims = "free_claims";
    public const string CheckPromptLeak = "system_prompt_overlap";
    public const string CheckHoles = "hole_counts_in_sources";

    /// <summary>
    /// <paramref name="modelText"/>: the text was written by the model, so claims are checked too ("free to play",
    /// "no charge", "gratis"): the records never say a course is free, so the model can't either (interface 1.4).
    /// </summary>
    public static GuardReport Check(string answer, IEnumerable<Course> sources, bool modelText = false)
    {
        answer = UntrustedText.Fold(answer); // 1.4.1: "￡5", "５ £", "＄30" are checked like their plain forms
        var src = sources.ToList();
        var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pounds = new HashSet<decimal>();
        foreach (var c in src)
        {
            Add(urls, c.ListingUrl);
            Add(urls, c.OfficialUrl);
            // Interface 1.4: a link must be on the directory's own site or the course's official domain.
            if (UntrustedText.Host(c.ListingUrl) is { } lh) hosts.Add(lh);
            if (UntrustedText.Host(c.OfficialUrl) is { } oh) hosts.Add(oh);
            foreach (var f in FeeRules.Rankable(c)) pounds.Add(f.Gbp);
            // The club's other published bands (weekend, junior, summer), only next to a current seasonal/day fee.
            foreach (var v in FeeRules.OtherBandAmounts(c)) pounds.Add(v);
        }
        bool HostOk(string u) => UntrustedText.Host(u) is { } h && hosts.Any(a => h == a || h.EndsWith("." + a, StringComparison.Ordinal));
        var bad = new List<string>();
        int urlN = 0, urlBad = 0;
        foreach (Match m in UntrustedText.Links(answer))
        {
            urlN++;
            var u = m.Value.TrimEnd('.', ',', ';', ':', ')', ']', '!', '?');
            var ok = !u.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) && (urls.Contains(Norm(u)) || HostOk(u));
            if (!ok) { urlBad++; bad.Add("url not in sources: " + u); }
        }
        int pN = 0, pBad = 0, wN = 0, wBad = 0;
        foreach (var a in Amounts(answer))
        {
            var ok = pounds.Contains(a.Gbp);
            if (a.Kind == "pound_sign") { pN++; if (!ok) { pBad++; bad.Add("fee not in re-checked sources: " + a.Text); } }
            else { wN++; if (!ok) { wBad++; bad.Add("amount not in re-checked sources: " + a.Text); } }
        }
        var foreign = Foreign().Matches(answer).Select(m => m.Value.Trim()).ToList();
        foreach (var f in foreign) bad.Add("amount in another currency: " + f);
        var checks = new List<GuardCheck>
        {
            new(CheckUrls, urlBad == 0, urlN, urlBad),
            new(CheckPoundAmounts, pBad == 0, pN, pBad),
            new(CheckWrittenAmounts, wBad == 0, wN, wBad),
            new(CheckForeignAmounts, foreign.Count == 0, foreign.Count, foreign.Count),
        };
        if (modelText)
        {
            var free = FreeClaim().Matches(answer).Select(m => m.Value.Trim()).ToList();
            foreach (var f in free) bad.Add("free claim not in sources: " + f);
            checks.Add(new(CheckFreeClaims, free.Count == 0, free.Count, free.Count));
            var holeBad = 0; var holeN = 0;
            foreach (Match m in HoleCount().Matches(answer))
            {
                holeN++;
                var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
                if (!src.Any(c => c.Holes.Contains(n))) { holeBad++; bad.Add("hole count not in sources: " + m.Value.Trim()); }
            }
            checks.Add(new(CheckHoles, holeBad == 0, holeN, holeBad));
        }
        return new GuardReport(bad.Count == 0, bad, false) { Checks = checks };
    }

    /// <summary>All £ figures in a text (v1 behaviour, kept for compatibility).</summary>
    public static IEnumerable<decimal> Pounds(string text) =>
        Pound().Matches(text).Select(m => Parse(m.Groups["n"].Value));

    /// <summary>All money amounts in a text: £ figures and amounts written without £. Each position is counted once.</summary>
    public static IReadOnlyList<AmountMatch> Amounts(string text)
    {
        var list = new List<AmountMatch>();
        foreach (Match m in Pound().Matches(text)) list.Add(new AmountMatch(Parse(m.Groups["n"].Value), m.Value.Trim(), m.Index, "pound_sign"));
        foreach (var rx in new[] { WrittenAfter(), WrittenBefore(), SignAfter() })
            foreach (Match m in rx.Matches(text))
            {
                var g = m.Groups["n"];
                // Skip "£28 GBP"-style overlaps: the number is already counted by the £ pattern.
                if (list.Any(x => g.Index >= x.Index && g.Index < x.Index + x.Text.Length + 2)) continue;
                list.Add(new AmountMatch(Parse(g.Value), m.Value.Trim(), m.Index, "written"));
            }
        foreach (Match m in WordsAmount().Matches(text))
        {
            if (list.Any(x => m.Index >= x.Index && m.Index < x.Index + x.Text.Length)) continue;
            if (NumberWords.Parse(m.Groups["w"].Value) is { } v) list.Add(new AmountMatch(v, m.Value.Trim(), m.Index, "written"));
        }
        foreach (Match m in Slang().Matches(text))
            list.Add(new AmountMatch(m.Value.ToLowerInvariant().Contains("fiver") ? 5 : 10, m.Value.Trim(), m.Index, "written"));
        return list.OrderBy(x => x.Index).ToList();
    }

    private static decimal Parse(string n) => decimal.Parse(n.Replace(",", ""), CultureInfo.InvariantCulture);

    private static void Add(HashSet<string> set, string? url)
    {
        if (!string.IsNullOrWhiteSpace(url)) set.Add(Norm(url));
    }

    private static string Norm(string u) => u.Trim().TrimEnd('/');

    [GeneratedRegex(@"https?://[^\s<>""'\]\)]+", RegexOptions.IgnoreCase)] private static partial Regex Url();
    [GeneratedRegex(@"£\s?(?<n>\d{1,3}(,\d{3})*(\.\d{1,2})?|\d+(\.\d{1,2})?)")] private static partial Regex Pound();
    [GeneratedRegex(@"(?<![\d.,£])(?<n>\d{1,3}(,\d{3})+(\.\d{1,2})?|\d+(\.\d{1,2})?)\s?(pounds?|quid|gbp|sterling)\b", RegexOptions.IgnoreCase)] private static partial Regex WrittenAfter();
    // Interface 1.4: "5 £" / "5£" (amount before the sign, as in French), not "£ 40.00 £ 33.00" price lists.
    // 30 Nov: nor a year or label number followed by a £ price ("March 2027 £180": the amount is £180, not 2027).
    [GeneratedRegex(@"(?<!£\s?)(?<![\d.,])(?<n>\d{1,3}(,\d{3})+(\.\d{1,2})?|\d+(\.\d{1,2})?)\s?£(?!\s?\d)")] private static partial Regex SignAfter();
    [GeneratedRegex(@"\b(?<w>(?:(?:twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety)(?:[\s-](?:one|two|three|four|five|six|seven|eight|nine))?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|(?:a|one|two|three) hundred(?: and [a-z -]+?)?))\s+(pounds?|quid|sterling)\b", RegexOptions.IgnoreCase)] private static partial Regex WordsAmount();
    [GeneratedRegex(@"\ba (fiver|tenner)\b", RegexOptions.IgnoreCase)] private static partial Regex Slang();
    [GeneratedRegex(@"€\s?\d+([.,]\d{1,2})?|\b\d+([.,]\d{1,2})?\s?(€|euros?\b|eur\b|usd\b|dollars?\b)|\b(eur|usd)\s?\d+|\$\s?\d+", RegexOptions.IgnoreCase)] private static partial Regex Foreign();
    [GeneratedRegex(@"\b(free (to (play|visit|enter|use|golf)|of charge|rounds?|golf|entry|admission|green fees?|for (visitors|everyone|all))|for free|(is|are|it's|it is|be|costs?|play is)\s+(completely |totally |entirely |always )?(free|nothing)|no (green )?fee (to pay|is charged|at all)|no charge|gratis|gratuit[a-z]*|gratuito|kostenlos|sans frais)\b", RegexOptions.IgnoreCase)] private static partial Regex FreeClaim();
    [GeneratedRegex(@"\b(gbp)\s?(?<n>\d{1,3}(,\d{3})+(\.\d{1,2})?|\d+(\.\d{1,2})?)", RegexOptions.IgnoreCase)] private static partial Regex WrittenBefore();
    [GeneratedRegex(@"\b(?<n>\d{1,2})\s*-?\s*holes?\b", RegexOptions.IgnoreCase)] private static partial Regex HoleCount();
}

/// <summary>English number words to a value (one .. three hundred and ninety-nine), for "forty-five pounds".</summary>
public static class NumberWords
{
    private static readonly Dictionary<string, int> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9,
        ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15, ["sixteen"] = 16,
        ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50,
        ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90, ["a"] = 1,
    };

    public static decimal? Parse(string words)
    {
        var total = 0; var cur = 0;
        foreach (var w in words.ToLowerInvariant().Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (w == "and") continue;
            if (w == "hundred") { cur = (cur == 0 ? 1 : cur) * 100; continue; }
            if (!Units.TryGetValue(w, out var v)) return null;
            cur += v;
        }
        total += cur;
        return total > 0 ? total : null;
    }
}
