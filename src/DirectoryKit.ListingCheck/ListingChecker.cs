using System.Globalization;
using System.Text.RegularExpressions;

namespace DirectoryKit.ListingCheck;

/// <summary>
/// Runs every rule over every listing. Rules are the bug types a reviewer found on a real directory:
/// brand leftovers, missing or placeholder map pins, broken yardage text, malformed / unsourced / contradictory
/// prices, and address problems. Nothing here edits data: it only reports.
/// </summary>
public sealed partial class ListingChecker(CheckProfile profile, DateOnly today)
{
    public CheckReport Run(ListingDocument doc)
    {
        var all = new List<Finding>();
        all.AddRange(CheckSite(doc));
        foreach (var l in doc.Listings) all.AddRange(Check(l).Select(Accept));
        return new CheckReport { ListingsChecked = doc.Listings.Count, Findings = all };
    }

    private Finding Accept(Finding f)
    {
        var ex = profile.Exceptions.FirstOrDefault(e => e.Id == f.ListingId && e.Rule == f.Rule);
        return ex is null || f.Severity != Severity.Error ? f : f with { Severity = Severity.Warning, Message = f.Message + " Accepted: " + ex.Reason };
    }

    public IEnumerable<Finding> CheckSite(ListingDocument doc)
    {
        doc.Meta.TryGetValue("site_name", out var name);
        if (profile.ExpectedSiteName is { } want && !string.Equals(name?.Trim(), want, StringComparison.Ordinal))
            yield return new(null, null, "brand-site-name", Severity.Error, $"Site name is \"{name}\", expected \"{want}\".");
        foreach (var b in profile.BannedBrandNames)
            if (name?.Contains(b, StringComparison.OrdinalIgnoreCase) == true)
                yield return new(null, null, "brand-leftover", Severity.Error, $"Site name contains the old brand \"{b}\".");
    }

    public IEnumerable<Finding> Check(Listing l)
    {
        var id = l[profile.IdField];
        var nm = l[profile.NameField];
        Finding F(string rule, Severity s, string msg) => new(id, nm, rule, s, msg);

        // Brand leftovers in any stored text.
        foreach (var (k, v) in l.Fields)
            foreach (var b in profile.BannedBrandNames)
                if (v.Contains(b, StringComparison.OrdinalIgnoreCase))
                    yield return F("brand-leftover", Severity.Error, $"Field {k} contains the old brand \"{b}\".");

        foreach (var f in Coords(l, F)) yield return f;
        foreach (var f in Yardage(l, F)) yield return f;
        foreach (var f in Prices(l, F)) yield return f;
        foreach (var f in Address(l, F)) yield return f;

        if (profile.CheckedField is { } cf)
        {
            var c = l[cf];
            if (c is null) yield return F("checked-missing", Severity.Error, "No checked date.");
            else if (!DateOnly.TryParseExact(c, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                yield return F("checked-malformed", Severity.Error, $"Checked date \"{c}\" is not YYYY-MM-DD.");
            else if (d > today) yield return F("checked-future", Severity.Error, $"Checked date {c} is in the future.");
        }
    }

    private IEnumerable<Finding> Coords(Listing l, Func<string, Severity, string, Finding> F)
    {
        var la = l[profile.LatField]; var lo = l[profile.LngField];
        if (la is null || lo is null) { yield return F("map-missing", Severity.Error, "No map coordinates."); yield break; }
        if (!double.TryParse(la, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
            !double.TryParse(lo, NumberStyles.Float, CultureInfo.InvariantCulture, out var lng))
        { yield return F("map-malformed", Severity.Error, $"Coordinates \"{la}, {lo}\" are not numbers."); yield break; }
        foreach (var p in profile.PlaceholderCoords)
            if (p.Length == 2 && Math.Abs(lat - p[0]) < 1e-6 && Math.Abs(lng - p[1]) < 1e-6)
            { yield return F("map-placeholder", Severity.Error, $"Coordinates {lat}, {lng} are a placeholder."); yield break; }
        var b = profile.Bounds;
        if (lat < b[0] || lat > b[1] || lng < b[2] || lng > b[3])
        {
            var swapped = lng >= b[0] && lng <= b[1] && lat >= b[2] && lat <= b[3];
            yield return F("map-out-of-area", Severity.Error, swapped ? $"Coordinates {lat}, {lng} look swapped." : $"Coordinates {lat}, {lng} are outside the site's area.");
        }
    }

    [GeneratedRegex(@"\d,\s+\d{3}\b")] private static partial Regex ThousandsSpace();
    [GeneratedRegex(@"(?<![\d,])(\d{1,2},\d{3}|\d{2,5})(?![\d,]|\s*-?\s*holes?\b|\s*(?:st|nd|rd|th)\b)", RegexOptions.IgnoreCase)] private static partial Regex YardNumber();

    private IEnumerable<Finding> Yardage(Listing l, Func<string, Severity, string, Finding> F)
    {
        if (profile.YardageField is null || l[profile.YardageField] is not { } y) yield break;
        if (ThousandsSpace().IsMatch(y))
        { yield return F("yardage-thousands-space", Severity.Error, $"Yardage \"{y}\" has a space after the thousands comma."); yield break; }
        var nums = YardNumber().Matches(y).Select(m => int.Parse(m.Value.Replace(",", ""), CultureInfo.InvariantCulture)).ToList();
        if (nums.Count == 0) { yield return F("yardage-no-number", Severity.Error, $"Yardage \"{y}\" has no length in it."); yield break; }
        foreach (var n in nums)
            if (n < profile.YardageRange[0] || n > profile.YardageRange[1])
                yield return F("yardage-out-of-range", Severity.Error, $"Yardage {n} is outside {profile.YardageRange[0]}-{profile.YardageRange[1]}.");
    }

    [GeneratedRegex(@"^\d{1,4}(\.\d{1,2})?$")] private static partial Regex Money();
    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b")] private static partial Regex IsoDate();
    [GeneratedRegex(@"\b9[- ]holes?\b[^.;£]{0,25}£\s?(\d{1,4}(?:\.\d{2})?)", RegexOptions.IgnoreCase)] private static partial Regex NineInNotes();

    private IEnumerable<Finding> Prices(Listing l, Func<string, Severity, string, Finding> F)
    {
        var vals = new List<decimal>();
        foreach (var k in profile.PriceFields)
        {
            if (l[k] is not { } raw) continue;
            var t = raw.Replace("£", "").Trim();
            var zeroOk = profile.FreeAllowedFields.Contains(k, StringComparer.OrdinalIgnoreCase);
            if (!Money().IsMatch(t) || !decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) || v < 0 || (v == 0 && !zeroOk) || v > profile.MaxPrice)
            { yield return F("price-malformed", Severity.Error, $"{k} \"{raw}\" is not a price between £0 and £{profile.MaxPrice}."); continue; }
            if (v > 0) vals.Add(v);
        }
        foreach (var k in profile.PriceLabelFields)
        {
            if (l[k] is not { } s) continue;
            if (s.Contains("))") || s.Count(c => c == '(') != s.Count(c => c == ')'))
                yield return F("price-label-parens", Severity.Error, $"{k} \"{s}\" has unbalanced or doubled brackets.");
        }
        if (vals.Count == 0) yield break;

        var src = profile.PriceSourceFields.Select(k => l[k]).FirstOrDefault(u => u is not null);
        if (src is null || !Uri.TryCreate(src, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http"))
            yield return F("price-unsourced", Severity.Error, "Prices are shown but there is no source URL.");
        if (profile.SourceTypeField is { } st && !profile.OfficialSourceTypes.Contains(l[st] ?? "", StringComparer.OrdinalIgnoreCase))
            yield return F("price-not-official", Severity.Error, $"Prices come from source type \"{l[st]}\", not the venue's own site.");
        if (profile.PriceCheckedField is { } pc && (l[pc] is not { } when || !IsoDate().IsMatch(when)))
            yield return F("price-undated", Severity.Error, "Prices have no checked date.");

        // The cheapest fee must not hide in the notes: a 9-hole course whose 9-hole fee is only in free text
        // makes the page's "cheapest" the dearer 18-hole fee.
        if (profile.NineHolePriceField is { } nf && l[nf] is null && profile.HolesField is { } hf && l[hf] == "9" &&
            profile.PriceNotesField is { } pn && l[pn] is { } notes)
        {
            // Only clauses about the general visitor fee: skip "with a member", member guest and junior clauses.
            foreach (var clause in Regex.Split(notes, @";|\.(?!\d)"))
            {
                if (Regex.IsMatch(clause, @"member|junior|under[- ]1\d|concession|senior", RegexOptions.IgnoreCase)) continue;
                var m = NineInNotes().Match(clause);
                if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var nine) && nine < vals.Min())
                {
                    yield return F("price-cheapest-hidden", Severity.Error, $"9-hole fee £{nine} is only in the notes; the cheapest shown is £{vals.Min()}.");
                    break;
                }
            }
        }
    }

    private static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private IEnumerable<Finding> Address(Listing l, Func<string, Severity, string, Finding> F)
    {
        var street = l[profile.StreetField]; var town = l[profile.TownField]; var region = l[profile.RegionField]; var pc = l[profile.PostcodeField];
        if (town is null) yield return F("address-no-town", Severity.Error, "No town.");
        if (pc is null) yield return F("address-no-postcode", Severity.Error, "No postcode.");
        else if (!Regex.IsMatch(pc.ToUpperInvariant(), profile.PostcodePattern))
            yield return F("address-postcode-malformed", Severity.Error, $"Postcode \"{pc}\" is not a valid format.");
        if (profile.AddressDisplayField is { } adf && l[adf] is { } shown)
        {
            if (pc is not null && shown.EndsWith(pc, StringComparison.OrdinalIgnoreCase)) shown = shown[..^pc.Length].TrimEnd();
            var segs = shown.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var once = new HashSet<string>();
            foreach (var sg in segs)
                if (!once.Add(Norm(sg))) yield return F("address-shown-twice", Severity.Error, $"\"{sg}\" is shown twice in the address \"{shown}\".");
        }
        if (street is null) yield break;
        var parts = street.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        var seen = new HashSet<string>();
        foreach (var p in parts)
            if (!seen.Add(Norm(p))) yield return F("address-duplicate-part", Severity.Error, $"\"{p}\" appears twice in the street.");
        if (town is not null && parts.Skip(1).Any(p => Norm(p) == Norm(town)) && parts.Count > 1)
            yield return F("address-town-in-street", Severity.Warning, $"The town \"{town}\" is repeated inside the street \"{street}\"; the page relies on de-duplication when it renders.");
        if (pc is not null && Norm(street).Contains(Norm(pc)))
            yield return F("address-postcode-in-street", Severity.Error, "The postcode is repeated inside the street.");
    }
}
