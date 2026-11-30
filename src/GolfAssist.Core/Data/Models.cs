using System.Text.Json;
using System.Text.Json.Serialization;

namespace GolfAssist.Core.Data;

/// <summary>One fee as exported from the directory. Only <see cref="IsHandRechecked"/> fees may be filtered or ranked.</summary>
public sealed record Fee
{
    public string Kind { get; init; } = "unspecified"; // nine_hole | eighteen_hole | unspecified
    public string? Label { get; init; }
    public decimal Gbp { get; init; }
    public string? Covers { get; init; }
    public string? Season { get; init; }
    public string? CheckedOn { get; init; }
    public string? SourceUrl { get; init; }
    public bool SeasonEnded { get; init; }
    public bool IsHandRechecked { get; init; }
}

public sealed record VisitorPolicy
{
    public string? Access { get; init; }
    public string? Times { get; init; }
    public string? Rules { get; init; }
    public string? HandicapCertificate { get; init; }
    public string? DressCode { get; init; }
}

/// <summary>A published course listing: facts checked on the club's own website.</summary>
public sealed record Course
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string ListingUrl { get; init; } = "";
    public string? OfficialUrl { get; init; }
    public int[] Holes { get; init; } = [];
    public int? Par { get; init; }
    public string[] Types { get; init; } = [];
    public string[] Style { get; init; } = [];
    public string? Town { get; init; }
    public string? County { get; init; }
    public string? Country { get; init; }
    public string? PostcodeDistrict { get; init; }
    public double? Lat { get; init; }
    public double? Lng { get; init; }
    public string Status { get; init; } = "open";
    public string? ReopensOn { get; init; }
    public VisitorPolicy VisitorPolicy { get; init; } = new();
    public string[] Facilities { get; init; } = [];
    public Fee[] Fees { get; init; } = [];
    /// <summary>
    /// The club's other published prices, as written on the listing from the club's own price page (weekend, junior,
    /// later seasons). Read on the same check as the current fee. Quoted only next to a current re-checked fee whose
    /// basis is seasonal or day-dependent (<see cref="Search.FeeRules.OtherBands"/>); never ranked or filtered.
    /// </summary>
    public string? FeeDetails { get; init; }
    public string? LastChecked { get; init; }
    public string? SourceUrl { get; init; }
    public string? SourceType { get; init; }

    [JsonIgnore] public bool IsOpen => Status == "open";
}

public sealed record CourseFileMeta
{
    public string? GeneratedOn { get; init; }
    public string? Source { get; init; }
    public int Count { get; init; }
    public string? Note { get; init; }
}

public sealed record CourseFile
{
    public CourseFileMeta Meta { get; init; } = new();
    public Course[] Courses { get; init; } = [];
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false,
    };
}
