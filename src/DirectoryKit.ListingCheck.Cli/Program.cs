// listing-check --data <export.json> --profile <profile.json> [--today YYYY-MM-DD] [--json <report.json>] [--max-warnings N]
// Exit codes: 0 = no errors, 1 = at least one error (or more warnings than --max-warnings), 2 = bad usage / unreadable input.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DirectoryKit.ListingCheck;

string? data = null, profilePath = null, jsonOut = null; var today = DateOnly.FromDateTime(DateTime.UtcNow); int? maxWarn = null;
for (var i = 0; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
    try
    {
        switch (args[i])
        {
            case "--data": data = Next(); break;
            case "--profile": profilePath = Next(); break;
            case "--json": jsonOut = Next(); break;
            case "--today": today = DateOnly.ParseExact(Next(), "yyyy-MM-dd", CultureInfo.InvariantCulture); break;
            case "--max-warnings": maxWarn = int.Parse(Next(), CultureInfo.InvariantCulture); break;
            default: Console.Error.WriteLine($"Unknown argument {args[i]}"); return 2;
        }
    }
    catch (Exception e) { Console.Error.WriteLine(e.Message); return 2; }
}
if (data is null || profilePath is null) { Console.Error.WriteLine("Usage: listing-check --data <export.json> --profile <profile.json> [--today YYYY-MM-DD] [--json out.json]"); return 2; }

CheckReport report;
try
{
    var profile = CheckProfile.Load(File.ReadAllText(profilePath));
    report = new ListingChecker(profile, today).Run(ListingDocument.Parse(File.ReadAllText(data)));
}
catch (Exception e) when (e is IOException or JsonException or FormatException or UnauthorizedAccessException)
{ Console.Error.WriteLine($"Cannot read input: {e.Message}"); return 2; }

foreach (var f in report.Findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Rule))
    Console.WriteLine($"{(f.Severity == Severity.Error ? "ERROR" : "warn ")} {f.Rule,-26} {f.ListingId ?? "site",-6} {f.Name ?? ""}: {f.Message}");
Console.WriteLine($"{report.ListingsChecked} listings checked: {report.Errors} errors, {report.Warnings} warnings.");
if (jsonOut is not null)
    File.WriteAllText(jsonOut, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } }));
return report.ExitCode == 1 || (maxWarn is { } m && report.Warnings > m) ? 1 : 0;
