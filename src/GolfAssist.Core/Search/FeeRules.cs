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

    public static string Money(decimal v) => v == Math.Floor(v) ? $"£{v:0}" : $"£{v:0.00}";
}
