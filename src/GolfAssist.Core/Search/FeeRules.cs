using GolfAssist.Core.Data;

namespace GolfAssist.Core.Search;

/// <summary>
/// The one fee rule: only fees a person re-checked on the club's own site (is_hand_rechecked) are ever filtered,
/// ranked or quoted. Season-ended fees and closed courses never count. Everything else is "fee unknown".
/// The exporter applies the directory's rules; this class never relaxes them.
/// </summary>
public static class FeeRules
{
    public const string UnknownNote = "Fee unknown: check with the club";
    public const string RuleText = "Only fees re-checked by hand on the club's own website, with a date, are used for fee filters and ranking. Others count as fee unknown.";

    public static IEnumerable<Fee> Rankable(Course c) =>
        c.IsOpen ? c.Fees.Where(f => f.IsHandRechecked && !f.SeasonEnded && f.Gbp > 0 && f.CheckedOn != null) : [];

    /// <summary>
    /// The fee to compare for a course. holes=9: a re-checked 9-hole fee only. holes=18: an 18-hole fee, else an
    /// unspecified-basis fee. No holes filter: 18-hole/unspecified first, else 9-hole. Lowest of the chosen basis.
    /// </summary>
    public static Fee? For(Course c, int? holes)
    {
        var fees = Rankable(c).ToList();
        if (fees.Count == 0) return null;
        IEnumerable<Fee> pick = holes switch
        {
            9 => fees.Where(f => f.Kind == "nine_hole"),
            18 => Prefer(fees.Where(f => f.Kind == "eighteen_hole"), fees.Where(f => f.Kind == "unspecified")),
            _ => Prefer(fees.Where(f => f.Kind != "nine_hole"), fees.Where(f => f.Kind == "nine_hole")),
        };
        return pick.OrderBy(f => f.Gbp).FirstOrDefault();
    }

    private static IEnumerable<Fee> Prefer(IEnumerable<Fee> first, IEnumerable<Fee> second)
    {
        var a = first.ToList();
        return a.Count > 0 ? a : second;
    }

    private static readonly System.Text.RegularExpressions.Regex Qualifier = new(
        @"\b(mon|tues?|wed|thur?s?|fri|sat|sun)(day)?s?\b|\bweekdays?\b|\bweekends?\b|\bwinter\b|\bsummer\b|\bspring\b|\bautumn\b|\bseason|\b(january|february|march|april|may|june|july|august|september|october|november|december)\b|\bpeak\b|\boff[- ]peak\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The season of a fee without a trailing price ("November 2026 - February 2027: £155" -> "November 2026 - February 2027"). Null for "Current" or empty.</summary>
    public static string? SeasonLabel(Fee f)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(f.Season ?? "", @"\s*[:,;-]?\s*£\s?\d[\d,]*(\.\d{1,2})?\s*$", "").Trim().TrimEnd(':', ',', ';').Trim();
        return s.Length == 0 || s.Equals("current", StringComparison.OrdinalIgnoreCase) ? null : s;
    }

    /// <summary>True when the fee only applies on some days or in one season (its covers or season names a day, weekday/weekend, month or season).</summary>
    public static bool IsQualified(Fee f) => SeasonLabel(f) != null || (f.Covers != null && Qualifier.IsMatch(f.Covers));

    /// <summary>
    /// "adult Monday - Friday; November 2026 - February 2027": what the fee covers and when, from the record only.
    /// Null when the record says neither.
    /// </summary>
    public static string? Basis(Fee f)
    {
        var covers = f.Covers?.Trim();
        if (covers != null && System.Text.RegularExpressions.Regex.IsMatch(covers, @"£\s?\d")) covers = null; // a price, not a basis
        static string N(string x) => System.Text.RegularExpressions.Regex.Replace(x.Replace('\u2013', '-').Replace('\u2014', '-'), @"\s+", " ");
        var season = SeasonLabel(f);
        var parts = new[] { string.IsNullOrWhiteSpace(covers) ? null : covers, season }
            .Where(x => x != null && !(x == season && covers != null && N(covers).Contains(N(season!), StringComparison.OrdinalIgnoreCase))).ToList();
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    /// <summary>
    /// The club's other published prices for a course, but only when its quoted current fee is seasonal or day-dependent
    /// and re-checked (so a winter weekday rate is never shown without the weekend and summer bands the club publishes).
    /// Null otherwise. Never invents a band: the text is the listing's own price details, unchanged.
    /// </summary>
    public static string? OtherBands(Course c, Fee? quoted)
    {
        if (quoted == null || string.IsNullOrWhiteSpace(c.FeeDetails) || !IsQualified(quoted)) return null;
        if (!Rankable(c).Contains(quoted)) return null;
        var d = System.Text.RegularExpressions.Regex.Replace(c.FeeDetails, @"\s+", " ").Trim();
        return d.Length == 0 ? null : d.TrimEnd('.') + ".";
    }

    /// <summary>£ amounts in <see cref="OtherBands"/> for a course (empty unless the bands may be quoted). The groundedness guard accepts these.</summary>
    public static IEnumerable<decimal> OtherBandAmounts(Course c)
    {
        var quoted = Rankable(c).FirstOrDefault(IsQualified);
        var d = OtherBands(c, quoted);
        if (d == null) yield break;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(d, @"£\s?(\d{1,3}(,\d{3})*(\.\d{1,2})?|\d+(\.\d{1,2})?)"))
            if (decimal.TryParse(m.Groups[1].Value.Replace(",", ""), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v)) yield return v;
    }

    public static string Money(decimal v) => v == Math.Floor(v) ? $"£{v:0}" : $"£{v:0.00}";

    /// <summary>What a re-checked fee covers, for prompts and answers. Null when the listing does not say 9 or 18 holes. Never returns "unspecified".</summary>
    public static string? CoversLabel(string? kind) => kind switch
    {
        "nine_hole" => "9 holes",
        "eighteen_hole" => "18 holes",
        _ => null,
    };

    /// <summary>£15, or "£15 for 9 holes" / "£15 for 18 holes". An unspecified-basis fee is just the amount.</summary>
    public static string Phrase(string display, string? kind)
    {
        var covers = CoversLabel(kind);
        return covers is null ? display : $"{display} for {covers}";
    }
}
