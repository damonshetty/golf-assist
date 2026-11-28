using System.Globalization;

namespace DirectoryKit.Trips;

/// <summary>
/// Plans a short trip from a base point. Rules (the reason this library exists):
///  1. Eligible = right kind, open, takes visitors, has an official check date, within the radius (straight line).
///  2. RANKED = has a hand-checked full-round price (venue's own price list, dated by a person). Order: that price,
///     cheapest first; ties A to Z. Nothing else ranks: not distance, not visitor notes, not booking links, not
///     auto-read or undated prices, not approximate pins.
///  3. UNRANKED = eligible but no hand-checked full-round price. Listed A to Z after the ranked ones, each saying why
///     it isn't ranked. With a budget, unranked venues are never called "within budget".
///  4. Over-budget venues (hand-checked price above the cap) are left out and counted.
///  Days are filled from Ranked first, then (only with no budget) from Unranked.
/// </summary>
public sealed class TripPlanner(TripProfile profile)
{
    private static readonly CultureInfo Uk = CultureInfo.GetCultureInfo("en-GB");

    public TripPlan Plan(IEnumerable<TripVenue> venues, TripRequest req)
    {
        var days = Math.Clamp(req.Days, 1, 7);
        var radius = Math.Clamp(req.RadiusMiles, 1, 100);
        var excluded = new Dictionary<string, int>();
        void Ex(string why) => excluded[why] = excluded.GetValueOrDefault(why) + 1;
        var ranked = new List<(TripVenue V, double Mi, decimal Price, FeeItem Fee)>();
        var unranked = new List<(TripVenue V, double Mi, string Why)>();

        foreach (var v in venues)
        {
            if (!string.Equals(v.Kind, profile.Kind, StringComparison.OrdinalIgnoreCase)) continue; // not this planner's kind: silent
            if (v.Lat is not double lat || v.Lon is not double lon) { Ex("no map location"); continue; }
            var mi = Haversine(req.Lat, req.Lon, lat, lon);
            if (mi > radius) continue; // out of range: silent
            if (!string.Equals(v.Status, "open", StringComparison.OrdinalIgnoreCase)) { Ex($"closed at present"); continue; }
            if (!profile.VisitorAccess.Contains(v.Access)) { Ex("members only or by introduction"); continue; }
            if (string.IsNullOrWhiteSpace(v.CheckedOn)) { Ex($"not yet checked on the {profile.Owner}'s own website"); continue; }

            var (fee, why) = RankFee(v);
            if (fee is not null)
            {
                if (req.BudgetPerRound is decimal cap && fee.Amount > cap) { Ex($"hand-checked green fee over {Money(cap)}"); continue; }
                ranked.Add((v, mi, fee.Amount, fee));
            }
            else unranked.Add((v, mi, why!));
        }

        var r = ranked.OrderBy(x => x.Price).ThenBy(x => x.V.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var u = unranked.OrderBy(x => x.V.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var rankedItems = r.Select((x, i) => Item(x.V, x.Mi, i + 1, x.Fee, null, req, "ranked")).ToList();
        var unrankedItems = u.Select(x => Item(x.V, x.Mi, null, null, x.Why, req, "unranked")).ToList();

        var dayItems = new List<TripItem>();
        foreach (var it in rankedItems.Concat(req.BudgetPerRound is null ? unrankedItems : []).Take(days))
            dayItems.Add(it with { Day = dayItems.Count + 1 });

        var rule = $"Ranked only on green fees a person checked on each {profile.Owner}'s own price list (cheapest first). "
                 + $"{Cap(profile.Many)} without a checked fee are listed A to Z, not ranked. Distance only decides what is in range.";
        return new TripPlan(rule, dayItems, rankedItems, unrankedItems,
            excluded.Select(kv => new TripExclusion(kv.Key, kv.Value)).OrderByDescending(e => e.Count).ToList());
    }

    /// <summary>The hand-checked full-round price used to rank, or null with the reason it can't rank.</summary>
    public (FeeItem? Fee, string? WhyNot) RankFee(TripVenue v)
    {
        if (v.Fee.Items.Count == 0) return (null, $"no green fee published on the {profile.Owner}'s own website");
        if (!v.Fee.HandChecked || string.IsNullOrWhiteSpace(v.Fee.CheckedOn))
            return (null, $"green fee not yet checked against the {profile.Owner}'s price list");
        if (!string.IsNullOrWhiteSpace(v.Fee.OutOfDate))
            return (null, $"its published green fee is out of date ({OutOfDateShort(v.Fee.OutOfDate)}), so it can't be compared");
        foreach (var k in profile.RankFeeKinds)
        {
            var f = v.Fee.Items.FirstOrDefault(i => i.Kind == k && i.Amount > 0);
            if (f is null) continue;
            if (k == "from" && IsShortRound(v.Fee.FromCovers)) continue;
            return (f, null);
        }
        return (null, $"only a short-round fee is published, so it can't be compared with {profile.FullRoundLabel} prices");
    }

    /// <summary>"Summer 2026 rate (1 April – 31 October 2026), now ended. Check …" -> the first sentence, lower-cased start.</summary>
    private static string OutOfDateShort(string note)
    {
        var first = note.Split(". ", 2)[0].TrimEnd('.');
        return first.Length > 0 && char.IsUpper(first[0]) && !char.IsDigit(first[0]) ? char.ToLowerInvariant(first[0]) + first[1..] : first;
    }

    /// <summary>"From £15 (Mondays only)": a fee's day limit is shown wherever the fee is.</summary>
    private static string FeeName(TripVenue v, FeeItem i) =>
        i.Kind == "from" && !string.IsNullOrWhiteSpace(v.Fee.FromDays)
            ? $"{i.Label} {Money(i.Amount)} ({v.Fee.FromDays})"
            : $"{i.Label} {Money(i.Amount)}";

    private bool IsShortRound(string? covers)
    {
        var c = covers ?? "";
        return profile.ShortRoundWords.Any(w => c.Contains(w, StringComparison.OrdinalIgnoreCase))
            && !profile.FullRoundWords.Any(w => c.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private TripItem Item(TripVenue v, double mi, int? rank, FeeItem? fee, string? whyNot, TripRequest req, string group)
    {
        var reasons = new List<string>();
        var cautions = new List<string>();
        var from = string.IsNullOrWhiteSpace(req.BaseName) ? "your base" : req.BaseName;
        reasons.Add($"{mi.ToString("0.0", Uk)} miles from {from} in a straight line (your limit: {req.RadiusMiles.ToString("0", Uk)} miles)");
        if (!v.PinConfirmed) cautions.Add("Map pin is approximate, so the distance is too");
        reasons.Add($"{(string.IsNullOrWhiteSpace(v.AccessLabel) ? "Takes visitors" : v.AccessLabel)} (from the {profile.Owner}'s own website, checked {Day(v.CheckedOn)})");
        if (fee is not null)
        {
            var what = fee.Kind == "from" && !string.IsNullOrWhiteSpace(v.Fee.FromCovers) ? $"from {Money(fee.Amount)} ({v.Fee.FromCovers})" : FeeName(v, fee);
            reasons.Add($"Ranked #{rank} on its green fee: {what}, checked on the {profile.Owner}'s price list {Day(v.Fee.CheckedOn)}"
                + (v.Fee.ListUndated ? $" (the {profile.Owner} doesn't date its price list)" : ""));
            if (req.BudgetPerRound is decimal cap) reasons.Add($"Within your budget of {Money(cap)} a round");
            if (!string.IsNullOrWhiteSpace(v.Fee.Season)) cautions.Add($"Price list: {PlainSeason(v.Fee.Season!, v.Fee.ListUndated)}");
        }
        else
        {
            reasons.Add($"Not ranked: {whyNot}");
            if (!string.IsNullOrWhiteSpace(v.Fee.OutOfDate)) cautions.Add(v.Fee.OutOfDate!);
            if (req.BudgetPerRound is decimal cap) cautions.Add($"We can't say if it's within {Money(cap)}: check the fee with the {profile.Owner}");
        }
        if (string.IsNullOrWhiteSpace(v.VisitorTimes) && v.Access == "visitors_some_days") cautions.Add($"Visitor days aren't listed: ask the {profile.Owner}");
        var summary = v.Fee.Items.Count == 0 ? null : string.Join(" · ", v.Fee.Items.Select(i => FeeName(v, i)));
        return new TripItem(v.Id, v.Name, v.Url, v.Town, Math.Round(mi, 1), !v.PinConfirmed, rank, fee?.Amount, fee?.Label, group, null,
            reasons, cautions, summary, v.Fee.HandChecked ? v.Fee.CheckedOn : null, v.Fee.SourceUrl, v.CheckedOn, string.IsNullOrWhiteSpace(v.BookingUrl) ? null : v.BookingUrl);
    }

    public static double Haversine(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 3958.8;
        double dLat = (lat2 - lat1) * Math.PI / 180, dLon = (lon2 - lon1) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>"current (undated 'from' prices)" -> "current (the club doesn't date this price list)": no jargon.</summary>
    private string PlainSeason(string season, bool undated)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(season, @",?\s*\(?\b(?:undated|not dated)\b[^),;]*\)?", "").Trim(' ', ',', ';');
        if (s.Length == 0) s = "current";
        return undated ? $"{s} (the {profile.Owner} doesn't date this price list)" : s;
    }

    private static string Money(decimal m) => "£" + (m == Math.Floor(m) ? m.ToString("0", Uk) : m.ToString("0.00", Uk));
    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    private static string Day(string? iso) =>
        DateOnly.TryParseExact(iso ?? "", "yyyy-MM-dd", Uk, DateTimeStyles.None, out var d) ? d.ToString("d MMM yyyy", Uk) : "date not recorded";
}
