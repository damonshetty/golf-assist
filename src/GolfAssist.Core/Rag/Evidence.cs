using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GolfAssist.Core.Data;
using GolfAssist.Core.FactCheck;
using GolfAssist.Core.Search;

namespace GolfAssist.Core.Rag;

/// <summary>
/// Evidence for one money amount in a served answer (interface v1.1). course_id / gbp / source_url / checked_on come
/// from the hand re-checked fee record. recorded_text is the line the editor recorded when checking. quote is the exact
/// line from a cached copy of the official page, only when a snapshot is configured and the amount is found in it;
/// otherwise null with quote_status saying why. Nothing here is fetched live.
/// </summary>
public sealed record AmountEvidence(
    string AmountText, decimal Gbp, int? CourseId, string? SourceUrl, string? CheckedOn, string? RecordedText,
    string? Quote, string QuoteStatus, string? SnapshotFetchedAt, string? SnapshotSha256);

public sealed record SnapshotQuote(string Line, string FetchedAt, string? Sha256);

/// <summary>Finds the exact line for an amount in a cached official page. Implementations must not fetch anything.</summary>
public interface IFeeQuoteSource
{
    SnapshotQuote? Find(int courseId, decimal gbp, out string status);
}

/// <summary>Reads the fact-check snapshot directory (manifest.json + gzipped pages). HTML only; PDFs are skipped.</summary>
public sealed partial class SnapshotQuoteSource : IFeeQuoteSource
{
    private readonly string _dir;
    private readonly Dictionary<string, JsonElement> _manifest;
    private readonly ConcurrentDictionary<int, IReadOnlyList<string>?> _lines = new();

    public SnapshotQuoteSource(string dir)
    {
        _dir = dir;
        var m = Path.Combine(dir, "manifest.json");
        _manifest = File.Exists(m) ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(m)) ?? [] : [];
    }

    public int Count => _manifest.Count;

    public SnapshotQuote? Find(int courseId, decimal gbp, out string status)
    {
        if (!_manifest.TryGetValue(courseId.ToString(), out var e)) { status = "no_snapshot"; return null; }
        var lines = _lines.GetOrAdd(courseId, _ => Read(e));
        if (lines == null) { status = "snapshot_unreadable"; return null; }
        var whole = gbp == decimal.Truncate(gbp);
        var rx = new Regex(@"£\s?" + (whole ? $"{(int)gbp}(\\.00)?" : gbp.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "\\.")) + @"(?![\d])");
        var line = lines.FirstOrDefault(l => rx.IsMatch(l));
        if (line == null) { status = "amount_not_in_snapshot"; return null; }
        status = "found";
        return new SnapshotQuote(line, S(e, "fetched_at") ?? "", S(e, "sha256"));
    }

    private IReadOnlyList<string>? Read(JsonElement e)
    {
        var file = S(e, "file");
        if (string.IsNullOrEmpty(file) || file.Contains(".pdf")) return null;
        try
        {
            using var gz = new GZipStream(File.OpenRead(Path.Combine(_dir, file)), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            gz.CopyTo(ms);
            return PageText.Lines(Encoding.UTF8.GetString(ms.ToArray()));
        }
        catch (IOException) { return null; }
        catch (InvalidDataException) { return null; }
    }

    private static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

public static class EvidenceBuilder
{
    /// <summary>One entry per amount in the answer (in order), matched to a re-checked fee of a cited course.</summary>
    public static IReadOnlyList<AmountEvidence> For(string answer, IEnumerable<Course> cited, IFeeQuoteSource? quotes)
    {
        var courses = cited.ToList();
        var list = new List<AmountEvidence>();
        foreach (var a in GroundednessGuard.Amounts(answer))
        {
            // Prefer the course named closest before the amount (answers list one course per line), else the first match.
            var before = answer[..a.Index];
            var matches = courses.SelectMany(c => FeeRules.Rankable(c).Where(f => f.Gbp == a.Gbp).Select(f => (c, f))).ToList();
            if (matches.Count == 0)
            {
                list.Add(new AmountEvidence(a.Text, a.Gbp, null, null, null, null, null, "no_matching_fee", null, null));
                continue;
            }
            var (course, fee) = matches.OrderByDescending(m => before.LastIndexOf(m.c.Name, StringComparison.OrdinalIgnoreCase)).First();
            string status = "no_snapshot_configured";
            var q = quotes?.Find(course.Id, fee.Gbp, out status);
            list.Add(new AmountEvidence(a.Text, a.Gbp, course.Id, fee.SourceUrl, fee.CheckedOn, fee.Season ?? fee.Covers ?? fee.Label,
                q?.Line, status, q?.FetchedAt, q?.Sha256));
        }
        return list;
    }
}
