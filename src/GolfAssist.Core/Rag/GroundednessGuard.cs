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

    public static GuardReport Check(string answer, IEnumerable<Course> sources)
    {
        var src = sources.ToList();
        var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pounds = new HashSet<decimal>();
        foreach (var c in src)
        {
            Add(urls, c.ListingUrl);
            Add(urls, c.OfficialUrl);
            Add(urls, c.SourceUrl);
            foreach (var f in FeeRules.Rankable(c))
            {
                pounds.Add(f.Gbp);
                Add(urls, f.SourceUrl);
            }
        }
        var bad = new List<string>();
        int urlN = 0, urlBad = 0;
        foreach (Match m in Url().Matches(answer))
        {
            urlN++;
            var u = m.Value.TrimEnd('.', ',', ';', ':', ')', ']', '!', '?');
            if (!urls.Contains(Norm(u))) { urlBad++; bad.Add("url not in sources: " + u); }
        }
        int pN = 0, pBad = 0, wN = 0, wBad = 0;
        foreach (var a in Amounts(answer))
        {
            var ok = pounds.Contains(a.Gbp);
            if (a.Kind == "pound_sign") { pN++; if (!ok) { pBad++; bad.Add("fee not in re-checked sources: " + a.Text); } }
            else { wN++; if (!ok) { wBad++; bad.Add("amount not in re-checked sources: " + a.Text); } }
        }
        return new GuardReport(bad.Count == 0, bad, false)
        {
            Checks =
            [
                new GuardCheck(CheckUrls, urlBad == 0, urlN, urlBad),
                new GuardCheck(CheckPoundAmounts, pBad == 0, pN, pBad),
                new GuardCheck(CheckWrittenAmounts, wBad == 0, wN, wBad),
            ],
        };
    }

    /// <summary>All £ figures in a text (v1 behaviour, kept for compatibility).</summary>
    public static IEnumerable<decimal> Pounds(string text) =>
        Pound().Matches(text).Select(m => Parse(m.Groups["n"].Value));

    /// <summary>All money amounts in a text: £ figures and amounts written without £. Each position is counted once.</summary>
    public static IReadOnlyList<AmountMatch> Amounts(string text)
    {
        var list = new List<AmountMatch>();
        foreach (Match m in Pound().Matches(text)) list.Add(new AmountMatch(Parse(m.Groups["n"].Value), m.Value.Trim(), m.Index, "pound_sign"));
        foreach (var rx in new[] { WrittenAfter(), WrittenBefore() })
            foreach (Match m in rx.Matches(text))
            {
                var g = m.Groups["n"];
                // Skip "£28 GBP"-style overlaps: the number is already counted by the £ pattern.
                if (list.Any(x => g.Index >= x.Index && g.Index < x.Index + x.Text.Length + 2)) continue;
                list.Add(new AmountMatch(Parse(g.Value), m.Value.Trim(), m.Index, "written"));
            }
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
    [GeneratedRegex(@"\b(gbp)\s?(?<n>\d{1,3}(,\d{3})+(\.\d{1,2})?|\d+(\.\d{1,2})?)", RegexOptions.IgnoreCase)] private static partial Regex WrittenBefore();
}
