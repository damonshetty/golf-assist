using System.Globalization;
using System.Text.RegularExpressions;
using GolfAssist.Core.Data;
using GolfAssist.Core.Search;

namespace GolfAssist.Core.Rag;

public sealed record GuardReport(bool Passed, IReadOnlyList<string> Violations, bool FellBack);

/// <summary>
/// Post-check on every answer. Any URL, or any £ figure, that is not in the source records given to the answer
/// fails the check. £ figures must be re-checked fees of those records (auto-read fees never count).
/// </summary>
public static partial class GroundednessGuard
{
    public const string UnknownAnswer = "Unknown: I couldn't confirm that from our checked records. Please check with the club.";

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
        foreach (Match m in Url().Matches(answer))
        {
            var u = m.Value.TrimEnd('.', ',', ';', ':', ')', ']', '!', '?');
            if (!urls.Contains(Norm(u))) bad.Add("url not in sources: " + u);
        }
        foreach (Match m in Pound().Matches(answer))
        {
            var v = decimal.Parse(m.Groups["n"].Value.Replace(",", ""), CultureInfo.InvariantCulture);
            if (!pounds.Contains(v)) bad.Add("fee not in re-checked sources: £" + m.Groups["n"].Value);
        }
        return new GuardReport(bad.Count == 0, bad, false);
    }

    /// <summary>All £ figures in a text (same pattern the guard uses).</summary>
    public static IEnumerable<decimal> Pounds(string text) =>
        Pound().Matches(text).Select(m => decimal.Parse(m.Groups["n"].Value.Replace(",", ""), CultureInfo.InvariantCulture));

    private static void Add(HashSet<string> set, string? url)
    {
        if (!string.IsNullOrWhiteSpace(url)) set.Add(Norm(url));
    }

    private static string Norm(string u) => u.Trim().TrimEnd('/');

    [GeneratedRegex(@"https?://[^\s<>""'\]\)]+", RegexOptions.IgnoreCase)] private static partial Regex Url();
    [GeneratedRegex(@"£\s?(?<n>\d{1,3}(,\d{3})*(\.\d{1,2})?|\d+(\.\d{1,2})?)")] private static partial Regex Pound();
}
