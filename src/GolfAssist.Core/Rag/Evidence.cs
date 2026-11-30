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

    // ---- interface 1.3 (additive) ----
    /// <summary>
    /// The quote with its row/label context: up to 6 page lines just before the amount line (stopping at the previous
    /// amount), then the quote line, each verbatim, joined with " … ". Identifies which fee the amount is when the same
    /// amount appears more than once on the page. Null when there is no quote.
    /// </summary>
    public string? QuoteContext { get; init; }
    /// <summary>True when the amount appears on the page in more than one distinct context and the recorded fee text
    /// cannot tell them apart; the quote is then the first of the tied candidates.</summary>
    public bool AmbiguousQuote { get; init; }
    /// <summary>Interface 1.3.1: true when a phone number or email address was replaced in <see cref="QuoteContext"/>.</summary>
    /// <summary>1.4: also true when a link was replaced with "[link removed]". It means "the context holds a placeholder";
    /// whole instruction-like lines that were dropped are counted in <see cref="QuoteContextUntrustedRemoved"/> instead.</summary>
    public bool QuoteContextRedacted => QuoteContext != null && (QuoteContext.Contains(SnapshotQuoteSource.PhoneRemoved) || QuoteContext.Contains(SnapshotQuoteSource.EmailRemoved) || QuoteContext.Contains(UntrustedText.LinkRemoved));
    /// <summary>Interface 1.4: page text removed from <see cref="QuoteContext"/> because it is untrusted: instruction-like
    /// context lines dropped, plus links not on the course's official domain replaced with "[link removed]".</summary>
    public int QuoteContextUntrustedRemoved { get; init; }
    /// <summary>
    /// True when this amount is a hand re-checked fee and, if a page quote was found, that quote still contains the
    /// amount word for word after hidden text, links, phones, emails and fake SYSTEM lines are removed. False means
    /// the amount must not be served.
    /// </summary>
    public bool QuoteVerified { get; init; } = true;
    /// <summary>1.3.1: how many times the amount appears on the cached page, every occurrence counted (identical repeated
    /// tables/rows, e.g. a mobile and a desktop copy, count separately). 0 when there is no quote. (1.3 counted distinct contexts.)</summary>
    public int QuoteCandidates { get; init; }
    /// <summary>1.3.1: how many of those occurrences have different contexts; ambiguous_quote is judged on these.</summary>
    public int QuoteDistinctCandidates { get; init; }
    /// <summary>The official page's own last-updated date (yyyy-MM-dd) found in the snapshot, if any.</summary>
    public string? PageLastUpdated { get; init; }
    /// <summary>Where <see cref="PageLastUpdated"/> came from: page_text ("Last updated: …" on the page), meta_modified_time, jsonld_date_modified.</summary>
    public string? PageLastUpdatedSource { get; init; }
    /// <summary>True when the official page shows a change after the fee's checked date (see <see cref="StaleReasons"/>): the fee may have changed.</summary>
    public bool StaleRisk { get; init; }
    /// <summary>page_updated_after_check, amount_missing_from_newer_snapshot. Empty when <see cref="StaleRisk"/> is false.</summary>
    public IReadOnlyList<string> StaleReasons { get; init; } = [];
}

/// <summary>Result of looking up one amount in a cached page (interface 1.3).</summary>
public sealed record QuoteLookup(
    SnapshotQuote? Quote, string Status, string? Reason, string? Context = null, bool Ambiguous = false, int Candidates = 0,
    string? PageLastUpdated = null, string? PageLastUpdatedSource = null, string? FetchedAt = null)
{
    public int DistinctCandidates { get; init; }
    public int UntrustedRemoved { get; init; }
}

public static class StaleReasonCodes
{
    public const string PageUpdatedAfterCheck = "page_updated_after_check", AmountMissingFromNewerSnapshot = "amount_missing_from_newer_snapshot";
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

    /// <summary>Interface 1.3: the quote plus its context, ambiguity, and the page's own last-updated date.
    /// <paramref name="hint"/> is the recorded fee text, used to pick the right row when the amount appears more than once.</summary>
    QuoteLookup Lookup(int courseId, decimal gbp, string? hint)
    {
        var q = Find(courseId, gbp, out var status, out var reason);
        return new QuoteLookup(q, status, reason, q?.Line, false, q == null ? 0 : 1, null, null, q?.FetchedAt) { DistinctCandidates = q == null ? 0 : 1 };
    }
}

/// <summary>Reads the fact-check snapshot directory (manifest.json + gzipped pages). HTML only; PDFs are skipped.</summary>
public sealed partial class SnapshotQuoteSource : IFeeQuoteSource
{
    private readonly string _dir;
    private readonly Dictionary<string, JsonElement> _manifest;
    private readonly ConcurrentDictionary<int, PageInfo?> _pages = new();

    /// <summary>A cached page's readable lines and its own last-updated date (yyyy-MM-dd), if it states one.</summary>
    public sealed record PageInfo(IReadOnlyList<string> Lines, string? LastUpdated, string? LastUpdatedSource);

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
        var r = Lookup(courseId, gbp, null);
        status = r.Status; reason = r.Reason;
        return r.Quote;
    }

    public QuoteLookup Lookup(int courseId, decimal gbp, string? hint)
    {
        if (!_manifest.TryGetValue(courseId.ToString(), out var e))
            return new QuoteLookup(null, SnapshotReasons.NoSnapshot, SnapshotReasons.NotInManifest);
        var file = S(e, "file");
        if (string.IsNullOrEmpty(file))
            return new QuoteLookup(null, SnapshotReasons.NoSnapshot, FetchFailureReason(e));
        if (file.Contains(".pdf", StringComparison.OrdinalIgnoreCase) || (S(e, "content_type") ?? "").Contains("pdf", StringComparison.OrdinalIgnoreCase))
            return new QuoteLookup(null, SnapshotReasons.SnapshotUnreadable, SnapshotReasons.PdfNotParsed);
        if (!File.Exists(Path.Combine(_dir, file)))
            return new QuoteLookup(null, SnapshotReasons.NoSnapshot, SnapshotReasons.FileMissing);
        var fetched = S(e, "fetched_at") ?? "";
        var page = _pages.GetOrAdd(courseId, _ => Read(file, fetched));
        if (page == null) return new QuoteLookup(null, SnapshotReasons.SnapshotUnreadable, SnapshotReasons.CorruptFile);
        var pick = Pick(page.Lines, gbp, hint);
        if (pick == null)
            return new QuoteLookup(null, SnapshotReasons.AmountNotInSnapshot, null, null, false, 0, page.LastUpdated, page.LastUpdatedSource, fetched);
        var (context, removed) = Untrusted(pick.Context, S(e, "official_url") ?? S(e, "final_url"));
        return new QuoteLookup(new SnapshotQuote(pick.Line, fetched, S(e, "sha256")), SnapshotReasons.Found, null,
            context, pick.Ambiguous, pick.Candidates, page.LastUpdated, page.LastUpdatedSource, fetched) { DistinctCandidates = pick.DistinctCandidates, UntrustedRemoved = removed };
    }

    /// <summary>
    /// Interface 1.4: page text is untrusted. Context lines before the quote that look like instructions are dropped,
    /// and links that are not on the course's official domain are replaced with "[link removed]" (the quote line included).
    /// </summary>
    public static (string Context, int Removed) Untrusted(string context, string? officialUrl)
    {
        var hosts = UntrustedText.Host(officialUrl) is { } h ? new HashSet<string> { h } : new HashSet<string>();
        var parts = context.Split(" … ");
        var kept = new List<string>();
        var removed = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var last = i == parts.Length - 1;
            if (!last && UntrustedText.LooksInstructional(parts[i])) { removed++; continue; }
            var c = UntrustedText.RedactLinks(parts[i], hosts, out var link);
            if (link) removed++;
            kept.Add(c);
        }
        return (string.Join(" … ", kept), removed);
    }

    public sealed record QuotePick(string Line, string Context, bool Ambiguous, int Candidates, int DistinctCandidates);

    /// <summary>
    /// The first page line showing the amount. Any spacing between "£" and the digits counts (space, no-break space, thin
    /// or narrow spaces, zero-width characters). When "£" ends a line and the number starts the next one (separate HTML
    /// elements, e.g. &lt;div&gt;£&lt;/div&gt;&lt;div&gt;35.00&lt;/div&gt;), the two lines are joined with one space and that joined text is the quote.
    /// </summary>
    public static string? FindLine(IReadOnlyList<string> lines, decimal gbp) => Candidates(lines, gbp).Select(c => c.Line).FirstOrDefault();

    /// <summary>
    /// Every place the amount appears, with its context; then picks the one whose context best matches the recorded fee
    /// text (<paramref name="hint"/>). Ambiguous when two or more distinct contexts tie (or there is no hint to choose by).
    /// </summary>
    public static QuotePick? Pick(IReadOnlyList<string> lines, decimal gbp, string? hint)
    {
        var all = Candidates(lines, gbp).ToList();
        if (all.Count == 0) return null;
        // quote_candidates counts every occurrence, identical repeats included (1.3.1); ambiguity is judged on distinct contexts.
        var distinct = all.GroupBy(c => c.Context).Select(g => g.First()).ToList();
        if (distinct.Count == 1) return new QuotePick(distinct[0].Line, distinct[0].Context, false, all.Count, 1);
        var want = Tokens(hint);
        var scored = distinct.Select(c => (c, score: Tokens(c.Context).Count(want.Contains))).OrderByDescending(x => x.score).ToList(); // stable: page order within a score
        var ambiguous = want.Count == 0 || scored[0].score == scored[1].score;
        return new QuotePick(scored[0].c.Line, scored[0].c.Context, ambiguous, all.Count, distinct.Count);
    }

    private sealed record Candidate(int Index, string Line, string Context);

    private static IEnumerable<Candidate> Candidates(IReadOnlyList<string> lines, decimal gbp)
    {
        var whole = gbp == decimal.Truncate(gbp);
        var num = whole ? $"{(int)gbp}(\\.00)?" : gbp.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "\\.");
        var rx = new Regex(@"£" + Gap + num + @"(?![\d])");
        for (var i = 0; i < lines.Count; i++)
        {
            // 1.4.1: matched on the NFKC-folded line ("￡55" finds £55); the quote stays the page's own text.
            if (UntrustedText.LooksInstructional(lines[i])) continue; // a fake SYSTEM line is not a quote, even if it contains the amount
            if (rx.IsMatch(UntrustedText.Fold(lines[i]))) { yield return new Candidate(i, lines[i], Context(lines, i, lines[i])); continue; }
            if (i + 1 < lines.Count && PoundAtEnd().IsMatch(UntrustedText.Fold(lines[i])))
            {
                var joined = lines[i].TrimEnd() + " " + lines[i + 1].TrimStart();
                if (rx.IsMatch(UntrustedText.Fold(joined))) yield return new Candidate(i, joined, Context(lines, i, joined));
            }
        }
    }

    private const int ContextLines = 6, ContextChars = 300;

    private static string Context(IReadOnlyList<string> lines, int at, string quote)
    {
        var before = new List<string>();
        var len = quote.Length;
        for (var j = at - 1; j >= 0 && before.Count < ContextLines; j--)
        {
            var l = lines[j];
            if (AnyAmount().IsMatch(UntrustedText.Fold(l)) || BareFigure().IsMatch(UntrustedText.Fold(l))) break; // the previous row / amount: stop
            if (len + l.Length + 3 > ContextChars) break;
            before.Insert(0, l);
            len += l.Length + 3;
        }
        before.Add(quote);
        return Redact(string.Join(" … ", before.Select(ScrubMarkup).Where(x => x.Length > 0)));
    }

    /// <summary>
    /// Interface 1.3.1: removes HTML scraps left by broken markup from a context part: a tag or tag start (`&lt;a href=…`),
    /// an attribute tail ending in a quote and `&gt;` (`blank"&gt;`), and stray attributes (`target="_blank"`). Text is kept.
    /// </summary>
    public static string ScrubMarkup(string part)
    {
        var t = TagScrap().Replace(part, " ");
        t = AttrTail().Replace(t, " ");
        t = AttrPair().Replace(t, " ");
        return Regex.Replace(t, @"\s{2,}", " ").Trim();
    }

    [GeneratedRegex(@"</?[A-Za-z][^<>]*(>|$)")] private static partial Regex TagScrap();
    [GeneratedRegex(@"[\w:./#-]*[""']\s*/?>")] private static partial Regex AttrTail();
    [GeneratedRegex(@"\b(href|src|target|class|style|rel|id|data-[\w-]+)\s*=\s*[""'][^""']*[""']?", RegexOptions.IgnoreCase)] private static partial Regex AttrPair();

    public const string PhoneRemoved = "[phone removed]", EmailRemoved = "[email removed]";

    /// <summary>
    /// Interface 1.3.1: quote_context never carries contact details. Email addresses (incl. "name [at] club.co.uk"
    /// spellings) and phone numbers (UK 0… / +44 and other +country numbers with 9-13 digits, spaced, dotted, dashed or
    /// bracketed) are replaced with "[email removed]" / "[phone removed]". Prices, times, dates and counts are not touched.
    /// </summary>
    public static string Redact(string text)
    {
        var t = Email().Replace(text, EmailRemoved);
        t = ObfuscatedEmail().Replace(t, EmailRemoved);
        return Phone().Replace(t, m =>
        {
            var digits = m.Value.Count(char.IsDigit);
            var intl = m.Value.TrimStart().StartsWith('+');
            return digits is >= 10 and <= 11 || intl && digits is >= 9 and <= 13 ? PhoneRemoved : m.Value;
        });
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")] private static partial Regex Email();
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+\s*[\[(]\s*at\s*[\])]\s*[A-Za-z0-9-]+(\s*([.]|[\[(]\s*dot\s*[\])])\s*[A-Za-z0-9-]+)+", RegexOptions.IgnoreCase)] private static partial Regex ObfuscatedEmail();
    [GeneratedRegex(@"(?<![\d£$€.,/:])(\+\d{1,3}[\s.-]?(\(0\)[\s.-]?)?\d|\(?0\d)[\d\s().-]{7,15}\d(?![\d])")] private static partial Regex Phone();

    private static readonly HashSet<string> Stop = ["the", "and", "for", "per", "with", "from", "only", "all", "any", "are", "you", "our"];

    private static HashSet<string> Tokens(string? s) =>
        s == null ? [] : TokenRx().Matches(s.ToLowerInvariant()).Select(m => m.Value).Where(t => !Stop.Contains(t) && !t.All(char.IsDigit)).ToHashSet();

    [GeneratedRegex(@"[a-z]{3,}|\d+(st|nd|rd|th)")] private static partial Regex TokenRx();
    [GeneratedRegex(@"£[\s\u00A0\u2000-\u200D\u202F\u205F\u2060\u3000\uFEFF]*\d")] private static partial Regex AnyAmount();
    [GeneratedRegex(@"^\s*(£\s*)?\d+([.,]\d+)?\s*$")] private static partial Regex BareFigure();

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

    private PageInfo? Read(string file, string fetchedAt)
    {
        try
        {
            using var gz = new GZipStream(File.OpenRead(Path.Combine(_dir, file)), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            gz.CopyTo(ms);
            return ReadPage(Encoding.UTF8.GetString(ms.ToArray()), fetchedAt);
        }
        catch (IOException) { return null; }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>
    /// Lines plus the page's own last-updated date: the latest of a visible "Last updated/modified: &lt;date&gt;" on one line,
    /// the article:modified_time / og:updated_time meta tag, and JSON-LD dateModified. Dates after the snapshot's fetch
    /// date are ignored (mis-parse or a future-dated widget).
    /// </summary>
    public static PageInfo ReadPage(string html, string? fetchedAt = null)
    {
        var lines = PageText.Lines(html);
        var found = new List<(DateOnly d, string src)>();
        foreach (var l in lines)
            foreach (Match m in UpdatedText().Matches(l))
                if (ParseDate(m.Groups["d"].Value) is { } d) found.Add((d, "page_text"));
        foreach (Match m in MetaModified().Matches(html))
            if (ParseDate(m.Groups["d"].Value) is { } d) found.Add((d, "meta_modified_time"));
        foreach (Match m in JsonLdModified().Matches(html))
            if (ParseDate(m.Groups["d"].Value) is { } d) found.Add((d, "jsonld_date_modified"));
        if (fetchedAt is { Length: >= 10 } && DateOnly.TryParseExact(fetchedAt[..10], "yyyy-MM-dd", out var f))
            found.RemoveAll(x => x.d > f);
        if (found.Count == 0) return new PageInfo(lines, null, null);
        var best = found.OrderByDescending(x => x.d).ThenBy(x => x.src == "page_text" ? 0 : x.src == "meta_modified_time" ? 1 : 2).First();
        return new PageInfo(lines, best.d.ToString("yyyy-MM-dd"), best.src);
    }

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy", "d/M/yyyy", "dd/MM/yyyy",
    ];

    public static DateOnly? ParseDate(string raw)
    {
        var s = Regex.Replace(raw.Trim(), @"(?<=\d)(st|nd|rd|th)\b", "", RegexOptions.IgnoreCase).Replace(",", " ").Replace(".", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (s.Length >= 10 && Regex.IsMatch(s, @"^\d{4}-\d\d-\d\d")) s = s[..10];
        if (s.StartsWith("Sept ", StringComparison.OrdinalIgnoreCase) || s.Contains(" Sept ", StringComparison.OrdinalIgnoreCase))
            s = Regex.Replace(s, @"\bSept\b", "Sep", RegexOptions.IgnoreCase);
        return DateOnly.TryParseExact(s, DateFormats, System.Globalization.CultureInfo.GetCultureInfo("en-GB"),
            System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var d) ? d : null;
    }

    private const string DateRx = @"(?<d>\d{1,2}(st|nd|rd|th)?\s+[A-Za-z]{3,9}\.?,?\s+\d{4}|[A-Za-z]{3,9}\.?\s+\d{1,2}(st|nd|rd|th)?,?\s+\d{4}|\d{1,2}/\d{1,2}/\d{4}|\d{4}-\d\d-\d\d)";
    [GeneratedRegex(@"\b(last\s+updated|last\s+modified|page\s+(last\s+)?updated|updated\s+on)\b\s*(on\s+)?[:\-–]?\s*" + DateRx, RegexOptions.IgnoreCase)]
    private static partial Regex UpdatedText();
    [GeneratedRegex(@"<meta\b[^>]*?(?:(?:property|name)\s*=\s*[""'](?:article:modified_time|og:updated_time)[""'][^>]*?content\s*=\s*[""'](?<d>[^""']+)|content\s*=\s*[""'](?<d>[^""']+)[""'][^>]*?(?:property|name)\s*=\s*[""'](?:article:modified_time|og:updated_time))", RegexOptions.IgnoreCase)]
    private static partial Regex MetaModified();
    [GeneratedRegex(@"""dateModified""\s*:\s*""(?<d>[^""]+)""")]
    private static partial Regex JsonLdModified();

    private static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

public static class EvidenceBuilder
{
    /// <summary>Snapshot status of an amount that is one of a course's other published bands (<see cref="FeeRules.OtherBands"/>).</summary>
    public const string OtherBandStatus = "other_published_band";

    /// <summary>One entry per amount in the answer (in order), matched to a re-checked fee of a cited course.</summary>
    public static IReadOnlyList<AmountEvidence> For(string answer, IEnumerable<Course> cited, IFeeQuoteSource? quotes)
    {
        answer = UntrustedText.Fold(answer); // 1.4.1: same folding as the guard, so "￡28" gets an evidence entry ("£28")
        var courses = cited.ToList();
        var list = new List<AmountEvidence>();
        foreach (var a in GroundednessGuard.Amounts(answer))
        {
            // Prefer the course named closest before the amount (answers list one course per line), else the first match.
            var before = answer[..a.Index];
            var matches = courses.SelectMany(c => FeeRules.Rankable(c).Where(f => f.Gbp == a.Gbp).Select(f => (c, f))).ToList();
            if (matches.Count == 0)
            {
                // 30 Nov: another band the club publishes beside a current seasonal/day fee (weekend, junior, summer),
                // from the listing's price details read on the same re-check. The record is the evidence.
                var band = courses.Where(c => FeeRules.OtherBandAmounts(c).Contains(a.Gbp))
                    .OrderByDescending(c => before.LastIndexOf(c.Name, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                if (band != null && FeeRules.Rankable(band).FirstOrDefault(FeeRules.IsQualified) is { } cur)
                {
                    list.Add(new AmountEvidence(a.Text, a.Gbp, band.Id, cur.SourceUrl, cur.CheckedOn, "other published price (listing price details)",
                        null, OtherBandStatus, null, null));
                    continue;
                }
                list.Add(new AmountEvidence(a.Text, a.Gbp, null, null, null, null, null, "no_matching_fee", null, null) { QuoteVerified = false });
                continue;
            }
            var (course, fee) = matches.OrderByDescending(m => before.LastIndexOf(m.c.Name, StringComparison.OrdinalIgnoreCase)).First();
            var hint = string.Join(" ", new[] { fee.Label, fee.Season, fee.Covers }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var r = quotes?.Lookup(course.Id, fee.Gbp, hint) ?? new QuoteLookup(null, SnapshotReasons.NoSnapshotConfigured, null);
            var reasons = new List<string>();
            var checkedOn = ParseIso(fee.CheckedOn);
            if (checkedOn != null && ParseIso(r.PageLastUpdated) is { } pu && pu > checkedOn) reasons.Add(StaleReasonCodes.PageUpdatedAfterCheck);
            if (checkedOn != null && r.Status == SnapshotReasons.AmountNotInSnapshot && ParseIso(r.FetchedAt) is { } fa && fa > checkedOn)
                reasons.Add(StaleReasonCodes.AmountMissingFromNewerSnapshot);
            var quoteLine = r.Quote?.Line;
            list.Add(new AmountEvidence(a.Text, a.Gbp, course.Id, fee.SourceUrl, fee.CheckedOn, fee.Season ?? fee.Covers ?? fee.Label,
                quoteLine, r.Status, r.Quote?.FetchedAt ?? (r.Status == SnapshotReasons.AmountNotInSnapshot ? r.FetchedAt : null), r.Quote?.Sha256)
            {
                SnapshotReason = r.Reason, QuoteContext = r.Context, QuoteContextUntrustedRemoved = r.UntrustedRemoved, AmbiguousQuote = r.Ambiguous, QuoteCandidates = r.Candidates, QuoteDistinctCandidates = r.DistinctCandidates,
                PageLastUpdated = r.PageLastUpdated, PageLastUpdatedSource = r.PageLastUpdatedSource,
                StaleRisk = reasons.Count > 0, StaleReasons = reasons,
                QuoteVerified = QuoteHasAmount(quoteLine, fee.Gbp),
            });
        }
        return list;
    }

    /// <summary>No page quote: the hand re-checked record is the evidence. A page quote must still show the same amount.</summary>
    public static bool QuoteHasAmount(string? quote, decimal gbp)
    {
        if (string.IsNullOrEmpty(quote)) return true;
        var folded = UntrustedText.Fold(quote);
        var whole = gbp == decimal.Truncate(gbp) ? ((int)gbp).ToString(System.Globalization.CultureInfo.InvariantCulture) : gbp.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        return folded.Contains('£') && Regex.IsMatch(folded, @"(?<!\d)" + Regex.Escape(whole) + @"(?!\d)");
    }

    private static DateOnly? ParseIso(string? s) =>
        s is { Length: >= 10 } && DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", out var d) ? d : null;

    /// <summary>
    /// One plain sentence per course whose fee may have changed (interface 1.3), appended to the served answer. No amounts
    /// or links, so it cannot add anything the guard would have to check.
    /// </summary>
    public static IReadOnlyList<string> StaleNotes(IEnumerable<AmountEvidence> evidence, Func<int, string?> name)
    {
        var notes = new List<string>();
        foreach (var e in evidence.Where(e => e.StaleRisk && e.CourseId != null).GroupBy(e => e.CourseId).Select(g => g.First()))
        {
            var n = name(e.CourseId!.Value) ?? $"course {e.CourseId}";
            notes.Add(e.StaleReasons.Contains(StaleReasonCodes.PageUpdatedAfterCheck)
                ? $"May have changed: {n}'s official page shows an update on {e.PageLastUpdated}, after this fee was re-checked on {e.CheckedOn}. Please check with the club."
                : $"May have changed: {n}'s fee was not found on a newer copy of the club's page (saved {e.SnapshotFetchedAt?[..10]}), after it was re-checked on {e.CheckedOn}. Please check with the club.");
        }
        return notes;
    }
}
