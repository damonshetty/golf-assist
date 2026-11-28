using System.Text.RegularExpressions;

namespace DirectoryKit.Answers;

/// <summary>
/// Every money amount, number and URL in an answer must appear in the facts it cites (or their sources/dates).
/// Used on model-phrased answers; deterministic answers pass by construction (and are checked anyway in tests).
/// </summary>
public static partial class FactGuard
{
    [GeneratedRegex(@"https?://[^\s)""'<>]+", RegexOptions.IgnoreCase)] private static partial Regex Url();
    [GeneratedRegex(@"£\s?\d[\d,]*(?:\.\d{1,2})?|\b\d[\d,]*(?:\.\d+)?\b")] private static partial Regex Number();

    public sealed record Result(bool Ok, IReadOnlyList<string> Unsupported);

    public static Result Check(string text, IEnumerable<Fact> facts)
    {
        var list = facts.ToList();
        var corpus = string.Join("\n", list.SelectMany(f => new[] { f.Label, f.Value, f.SourceUrl, f.CheckedOn, Dates.Human(f.CheckedOn) }));
        var corpusNoUrls = Url().Replace(corpus, " ");
        var bad = new List<string>();
        foreach (Match m in Url().Matches(text))
        {
            var u = m.Value.TrimEnd('.', ',', ';', ':');
            if (!corpus.Contains(u, StringComparison.OrdinalIgnoreCase)) bad.Add(u);
        }
        var textNoUrls = Url().Replace(text, " ");
        var nums = Number().Matches(corpusNoUrls).Select(x => Norm(x.Value)).ToHashSet();
        foreach (Match m in Number().Matches(textNoUrls))
            if (!nums.Contains(Norm(m.Value))) bad.Add(m.Value);
        return new(bad.Count == 0, bad);
    }

    private static string Norm(string s) => s.Replace("£", "").Replace(",", "").Replace(" ", "").TrimEnd('0').TrimEnd('.');
}

public static class Dates
{
    /// <summary>2026-11-18 -> 18 Nov 2026 (input returned unchanged if it is not an ISO date).</summary>
    public static string Human(string iso) =>
        DateOnly.TryParseExact(iso, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? d.ToString("d MMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-GB")) : iso;
}
