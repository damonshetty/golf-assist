using System.Text.Json;
using System.Text.RegularExpressions;
using GolfAssist.Core.Data;

namespace GolfAssist.Core.Geo;

public static class Haversine
{
    private const double EarthRadiusMiles = 3958.8;

    public static double Miles(double lat1, double lng1, double lat2, double lng2)
    {
        static double R(double d) => d * Math.PI / 180;
        var dLat = R(lat2 - lat1);
        var dLng = R(lng2 - lng1);
        var a = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(R(lat1)) * Math.Cos(R(lat2)) * Math.Pow(Math.Sin(dLng / 2), 2);
        return EarthRadiusMiles * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }
}

/// <summary>Where a location string resolved to. County matches filter by county instead of distance.</summary>
public sealed record ResolvedLocation(string Query, string Kind, string Label, double? Lat, double? Lng, string? County, string Source);

public interface IGeocoder
{
    ResolvedLocation? Resolve(string? text);
}

/// <summary>
/// Offline geocoder. Order: GB postcode (sector, then district) from the ONS-derived centroid table (OGL v3.0);
/// county names from our own listings; town names from our own listings (mean of the clubhouse pins of the courses
/// we list in that town, so it is approximate). No outside service is called.
/// </summary>
public sealed partial class LocalGeocoder : IGeocoder
{
    private readonly Dictionary<string, double[]> _districts;
    private readonly Dictionary<string, double[]> _sectors;
    private readonly Dictionary<string, string> _counties; // key -> display name
    private readonly Dictionary<string, (string Label, double Lat, double Lng, int N)> _towns;

    public LocalGeocoder(CourseStore store, string? postcodeFile)
    {
        _districts = new(StringComparer.OrdinalIgnoreCase);
        _sectors = new(StringComparer.OrdinalIgnoreCase);
        if (postcodeFile != null && File.Exists(postcodeFile))
        {
            using var fs = File.OpenRead(postcodeFile);
            var doc = JsonDocument.Parse(fs);
            Fill(doc.RootElement, "districts", _districts);
            Fill(doc.RootElement, "sectors", _sectors);
        }
        _counties = store.Courses.Where(c => !string.IsNullOrWhiteSpace(c.County))
            .GroupBy(c => Key(c.County!)).ToDictionary(g => g.Key, g => g.First().County!);
        _towns = store.Courses.Where(c => !string.IsNullOrWhiteSpace(c.Town) && c.Lat.HasValue && c.Lng.HasValue)
            .GroupBy(c => Key(c.Town!))
            .ToDictionary(g => g.Key, g => (g.First().Town!, g.Average(c => c.Lat!.Value), g.Average(c => c.Lng!.Value), g.Count()));
    }

    public int PostcodeDistricts => _districts.Count;

    public ResolvedLocation? Resolve(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var q = text.Trim();
        var pc = q.ToUpperInvariant().Replace(" ", "");
        // A bare outward code ("WA11") is a district; "WA1 1" (with a space) or a full postcode is a sector.
        if (!q.Contains(' ') && District().IsMatch(pc) && _districts.TryGetValue(pc, out var d))
            return new(q, "postcode_district", pc, d[0], d[1], null, "ONS postcode centroids (OGL)");
        var m = FullOrSector().Match(pc);
        if (m.Success)
        {
            var sector = m.Groups[1].Value + m.Groups[2].Value;
            if (_sectors.TryGetValue(sector, out var s))
                return new(q, "postcode_sector", $"{m.Groups[1].Value} {m.Groups[2].Value}", s[0], s[1], null, "ONS postcode centroids (OGL)");
            if (_districts.TryGetValue(m.Groups[1].Value, out var d1))
                return new(q, "postcode_district", m.Groups[1].Value, d1[0], d1[1], null, "ONS postcode centroids (OGL)");
        }

        var key = Key(q);
        if (_counties.TryGetValue(key, out var county))
            return new(q, "county", county, null, null, county, "Golf Directory listings");
        if (_towns.TryGetValue(key, out var t))
            return new(q, "town", t.Label, Math.Round(t.Lat, 5), Math.Round(t.Lng, 5), null,
                $"Approximate: mean of {t.N} listed course pin(s) in {t.Label}");
        return null;
    }

    public static string Key(string s) =>
        NonAlnum().Replace(s.ToLowerInvariant().Replace("&", " and ").Replace("saint ", "st "), " ").Trim();

    private static void Fill(JsonElement root, string name, Dictionary<string, double[]> into)
    {
        if (!root.TryGetProperty(name, out var obj) || obj.ValueKind != JsonValueKind.Object) return;
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 2)
                into[p.Name.Replace(" ", "")] = [p.Value[0].GetDouble(), p.Value[1].GetDouble()];
        }
    }

    [GeneratedRegex(@"^([A-Z]{1,2}[0-9][0-9A-Z]?)([0-9])(?:[A-Z]{2})?$")] private static partial Regex FullOrSector();
    [GeneratedRegex(@"^[A-Z]{1,2}[0-9][0-9A-Z]?$")] private static partial Regex District();
    [GeneratedRegex(@"[^a-z0-9]+")] private static partial Regex NonAlnum();
}
