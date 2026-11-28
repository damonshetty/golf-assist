using System.Text.Json;
using System.Text.Json.Serialization;

namespace DirectoryKit.ListingCheck;

public enum Severity { Warning, Error }

/// <summary>One problem found in one listing (or in the site metadata when ListingId is null).</summary>
public sealed record Finding(string? ListingId, string? Name, string Rule, Severity Severity, string Message);

/// <summary>A listing is a flat bag of stored string fields, exactly as the site keeps them.</summary>
public sealed class Listing
{
    private readonly Dictionary<string, string> _f;
    public Listing(IDictionary<string, string> fields) => _f = new(fields, StringComparer.OrdinalIgnoreCase);
    public string? this[string key] => _f.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
    public IEnumerable<KeyValuePair<string, string>> Fields => _f;
    /// <summary>True when the export carries the field at all (an empty value means "the page shows nothing").</summary>
    public bool Has(string key) => _f.ContainsKey(key);
}

public sealed class ListingDocument
{
    public Dictionary<string, string> Meta { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Listing> Listings { get; init; } = new();

    /// <summary>Reads { "meta": {...}, "listings": [ {...}, ... ] }. Numbers and booleans become invariant strings.</summary>
    public static ListingDocument Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var d = new ListingDocument();
        if (root.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
            foreach (var p in meta.EnumerateObject()) d.Meta[p.Name] = Str(p.Value);
        if (!root.TryGetProperty("listings", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new FormatException("Expected a \"listings\" array.");
        foreach (var item in arr.EnumerateArray())
        {
            var f = new Dictionary<string, string>();
            foreach (var p in item.EnumerateObject()) f[p.Name] = Str(p.Value);
            d.Listings.Add(new Listing(f));
        }
        return d;
    }

    private static string Str(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => e.GetRawText(),
    };
}

/// <summary>Which fields mean what, and the site's own limits. Loaded from a JSON profile per site.</summary>
public sealed class CheckProfile
{
    public string IdField { get; init; } = "post_id";
    public string NameField { get; init; } = "post_title";
    public string? ExpectedSiteName { get; init; }
    public string[] BannedBrandNames { get; init; } = [];
    public string LatField { get; init; } = "latitude";
    public string LngField { get; init; } = "longitude";
    public double[] Bounds { get; init; } = [49.8, 61.0, -8.7, 2.0]; // minLat, maxLat, minLng, maxLng (UK)
    public double[][] PlaceholderCoords { get; init; } = [[0, 0]];
    public string? YardageField { get; init; } = "yardage";
    public string? HolesField { get; init; } = "holes";
    public int[] YardageRange { get; init; } = [500, 8500];
    public string[] PriceFields { get; init; } = [];
    public string[] PriceLabelFields { get; init; } = [];
    public string? PriceNotesField { get; init; } = "price_notes";
    public string? NineHolePriceField { get; init; } = "green_fee_9";
    public string[] PriceSourceFields { get; init; } = ["prices_url", "source_url"];
    public string? PriceCheckedField { get; init; } = "prices_checked";
    public decimal MaxPrice { get; init; } = 1000m;
    /// <summary>Price fields where 0 is a real stored value ("juniors free with a paying visitor").</summary>
    public string[] FreeAllowedFields { get; init; } = [];
    /// <summary>Accepted, reviewed exceptions: the finding is kept as a warning with the reason. Never a blanket rule skip.</summary>
    public CheckException[] Exceptions { get; init; } = [];
    public string? SourceTypeField { get; init; } = "source_type";
    public string[] OfficialSourceTypes { get; init; } = ["official_site"];
    public string StreetField { get; init; } = "street";
    public string TownField { get; init; } = "city";
    public string RegionField { get; init; } = "region";
    public string PostcodeField { get; init; } = "zip";
    /// <summary>Optional: the address line as the site renders it (exporter computes it with the theme's own code).</summary>
    public string? AddressDisplayField { get; init; } = "address_display";
    public string PostcodePattern { get; init; } = @"^(GIR 0AA|[A-PR-UWYZ][A-HK-Y]?\d[A-Z\d]? ?\d[ABD-HJLNP-UW-Z]{2})$";
    public string? CheckedField { get; init; } = "last_checked";
    /// <summary>Optional, exporter-computed: the price notes as the page shows them, the page's "From" price and the hole
    /// count it buys (9 / 18 / 0 unknown). Used by price-from-text-holes.</summary>
    public string? PriceNotesDisplayField { get; init; } = "price_notes_display";
    public string? FromHolesField { get; init; } = "from_holes_display";
    /// <summary>Optional: the stored end date of the "from" fee's season (YYYY-MM-DD) and the out-of-date note the page shows.</summary>
    public string? SeasonEndField { get; init; } = "season_end";
    public string? OutOfDateNoteField { get; init; } = "fee_out_of_date";
    /// <summary>Optional: the page's title / meta description / og:title / JSON-LD priceRange, as rendered.</summary>
    public string[] SeoFields { get; init; } = ["seo_title", "seo_description", "og_title", "jsonld_price_range"];
    /// <summary>Lead phrase of the notes that describes the "from" price ("The from price is for:").</summary>
    public string FromTextLead { get; init; } = "The from price is for:";

    public static CheckProfile Load(string json) =>
        JsonSerializer.Deserialize<CheckProfile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip })
        ?? throw new FormatException("Empty profile.");
}

public sealed record CheckException(string Id, string Rule, string Reason);

public sealed class CheckReport
{
    public required int ListingsChecked { get; init; }
    public required IReadOnlyList<Finding> Findings { get; init; }
    [JsonIgnore] public int Errors => Findings.Count(f => f.Severity == Severity.Error);
    [JsonIgnore] public int Warnings => Findings.Count(f => f.Severity == Severity.Warning);
    public int ExitCode => Errors > 0 ? 1 : 0;
}
