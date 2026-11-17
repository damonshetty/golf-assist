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
/// otherwise null with quote_status saying why (and, from interface 1.2, snapshot_reason saying why there is no readable
/// snapshot). Nothing here is fetched live.
/// </summary>
public sealed record AmountEvidence(
    string AmountText, decimal Gbp, int? CourseId, string? SourceUrl, string? CheckedOn, string? RecordedText,
    string? Quote, string QuoteStatus, string? SnapshotFetchedAt, string? SnapshotSha256)
{
    /// <summary>Interface 1.2: why there is no (readable) snapshot, see <see cref="SnapshotReasons"/>; null when a snapshot was read.</summary>
    public string? SnapshotReason { get; init; }
}

/// <summary>
/// Stable quote_status values and snapshot_reason codes (interface 1.2). Codes are only ever added.
/// no_snapshot = there is no cached page to read (the fetch failed or was not attempted);
/// snapshot_unreadable = a page was cached but this service cannot read text from it (e.g. a PDF).
/// </summary>
public static class SnapshotReasons
{
    public const string Found = "found", NoSnapshotConfigured = "no_snapshot_configured", NoSnapshot = "no_snapshot",
        SnapshotUnreadable = "snapshot_unreadable", AmountNotInSnapshot = "amount_not_in_snapshot", NoMatchingFee = "no_matching_fee";

    // snapshot_reason when quote_status = no_snapshot
    public const string NotInManifest = "not_in_manifest", NoOfficialUrl = "no_official_url", RobotsDisallowed = "robots_disallowed",
        FetchTimeout = "fetch_timeout", HttpError = "http_error", FetchFailed = "fetch_failed", FileMissing = "file_missing";
    // snapshot_reason when quote_status = snapshot_unreadable
    public const string PdfNotParsed = "pdf_not_parsed", CorruptFile = "corrupt_file";
}

public sealed record SnapshotQuote(string Line, string FetchedAt, string? Sha256);

/// <summary>Finds the exact line for an amount in a cached official page. Implementations must not fetch anything.</summary>
public interface IFeeQuoteSource
{
    SnapshotQuote? Find(int courseId, decimal gbp, out string status);

    /// <summary>As <see cref="Find(int, decimal, out string)"/>, plus a snapshot_reason code when no snapshot could be read.</summary>
    SnapshotQuote? Find(int courseId, decimal gbp, out string status, out string? reason)
    {
        reason = null;
        return Find(courseId, gbp, out status);
    }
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

    public SnapshotQuote? Find(int courseId, decimal gbp, out string status) => Find(courseId, gbp, out status, out _);

    public SnapshotQuote? Find(int courseId, decimal gbp, out string status, out string? reason)
    {
        if (!_manifest.TryGetValue(courseId.ToString(), out var e))
        {
            status = SnapshotReasons.NoSnapshot; reason = SnapshotReasons.NotInManifest; return null;
        }
        var file = S(e, "file");
        if (string.IsNullOrEmpty(file))
        {
            status = SnapshotReasons.NoSnapshot; reason = FetchFailureReason(e); return null;
        }
        if (file.Contains(".pdf", StringComparison.OrdinalIgnoreCase) || (S(e, "content_type") ?? "").Contains("pdf", StringComparison.OrdinalIgnoreCase))
        {
            status = SnapshotReasons.SnapshotUnreadable; reason = SnapshotReasons.PdfNotParsed; return null;
        }
        if (!File.Exists(Path.Combine(_dir, file)))
        {
            status = SnapshotReasons.NoSnapshot; reason = SnapshotReasons.FileMissing; return null;
        }
        var lines = _lines.GetOrAdd(courseId, _ => Read(file));
        if (lines == null) { status = SnapshotReasons.SnapshotUnreadable; reason = SnapshotReasons.CorruptFile; return null; }
        reason = null;
        var line = FindLine(lines, gbp);
        if (line == null) { status = SnapshotReasons.AmountNotInSnapshot; return null; }
        status = SnapshotReasons.Found;
        return new SnapshotQuote(line, S(e, "fetched_at") ?? "", S(e, "sha256"));
    }

    /// <summary>
    /// The first page line showing the amount. Any spacing between "£" and the digits counts (space, no-break space, thin
    /// or narrow spaces, zero-width characters). When "£" ends a line and the number starts the next one (separate HTML
    /// elements, e.g. &lt;div&gt;£&lt;/div&gt;&lt;div&gt;35.00&lt;/div&gt;), the two lines are joined with one space and that joined text is the quote.
    /// </summary>
    public static string? FindLine(IReadOnlyList<string> lines, decimal gbp)
    {
        var whole = gbp == decimal.Truncate(gbp);
        var num = whole ? $"{(int)gbp}(\\.00)?" : gbp.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "\\.");
        var rx = new Regex(@"£" + Gap + num + @"(?![\d])");
        var line = lines.FirstOrDefault(l => rx.IsMatch(l));
        if (line != null) return line;
        for (var i = 0; i + 1 < lines.Count; i++)
        {
            if (!PoundAtEnd().IsMatch(lines[i])) continue;
            var joined = lines[i].TrimEnd() + " " + lines[i + 1].TrimStart();
            if (rx.IsMatch(joined)) return joined;
        }
        return null;
    }

    private const string Gap = @"[\s\u00A0\u2000-\u200D\u202F\u205F\u2060\u3000\uFEFF]*";

    [GeneratedRegex(@"£[\s\u00A0\u2000-\u200D\u202F\u205F\u2060\u3000\uFEFF]*$")] private static partial Regex PoundAtEnd();

    private static string FetchFailureReason(JsonElement e)
    {
        var err = (S(e, "error") ?? "").ToLowerInvariant();
        if (string.IsNullOrEmpty(S(e, "official_url")) && string.IsNullOrEmpty(S(e, "requested_url")) || err.Contains("no official url"))
            return SnapshotReasons.NoOfficialUrl;
        if (err.Contains("robots")) return SnapshotReasons.RobotsDisallowed;
        if (err.Contains("timed out") || err.Contains("timeout")) return SnapshotReasons.FetchTimeout;
        if (err.StartsWith("http ") || e.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Number && st.GetInt32() >= 400)
            return SnapshotReasons.HttpError;
        return SnapshotReasons.FetchFailed;
    }

    private IReadOnlyList<string>? Read(string file)
    {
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
            string status = SnapshotReasons.NoSnapshotConfigured;
            string? reason = null;
            var q = quotes?.Find(course.Id, fee.Gbp, out status, out reason);
            list.Add(new AmountEvidence(a.Text, a.Gbp, course.Id, fee.SourceUrl, fee.CheckedOn, fee.Season ?? fee.Covers ?? fee.Label,
                q?.Line, status, q?.FetchedAt, q?.Sha256) { SnapshotReason = reason });
        }
        return list;
    }
}
