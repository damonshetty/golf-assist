using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GolfAssist.Core.Reports;

namespace GolfAssist.Core.FactCheck;

/// <summary>
/// Reads cached snapshots (eval/factcheck/snapshots: manifest.json + &lt;id&gt;.html.gz / .pdf.gz) so the eval is
/// reproducible and makes no network calls. PDFs are converted with poppler's pdftotext when it is installed.
/// </summary>
public sealed class SnapshotPageSource(string dir) : IFactCheckPageSource
{
    private readonly Dictionary<string, JsonElement> _manifest = File.Exists(Path.Combine(dir, "manifest.json"))
        ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(Path.Combine(dir, "manifest.json")))!
        : [];

    public int Count => _manifest.Count;

    public Task<PageSnapshot> GetAsync(FactCheckTarget t, CancellationToken ct = default)
    {
        if (!_manifest.TryGetValue(t.CourseId.ToString(), out var m))
            return Task.FromResult(new PageSnapshot(t.PageUrl ?? "", t.PageUrl ?? "", DateTimeOffset.MinValue, null, null, null, null, "no snapshot", true));
        string S(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        int? status = m.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Number ? st.GetInt32() : null;
        var at = DateTimeOffset.TryParse(S("fetched_at"), out var d) ? d : DateTimeOffset.MinValue;
        var final = S("final_url") is { Length: > 0 } f ? f : S("requested_url");
        string? html = null, err = S("error") is { Length: > 0 } e ? e : null;
        if (S("file") is { Length: > 0 } file)
        {
            using var gz = new GZipStream(File.OpenRead(Path.Combine(dir, file)), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            gz.CopyTo(ms);
            var bytes = ms.ToArray();
            if (file.Contains(".pdf")) { html = PdfToText(bytes); if (html == null) err = "PDF (pdftotext not available)"; }
            else html = Encoding.UTF8.GetString(bytes);
        }
        return Task.FromResult(new PageSnapshot(S("requested_url"), final, at, status, S("content_type"), html, S("sha256"), err, true));
    }

    internal static string? PdfToText(byte[] pdf)
    {
        try
        {
            var psi = new ProcessStartInfo("pdftotext", "-layout - -") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            var read = p.StandardOutput.ReadToEndAsync();
            p.StandardInput.BaseStream.Write(pdf); p.StandardInput.Close();
            p.WaitForExit(20_000);
            var text = read.Result;
            // Keep one PDF line per output line, as "<p>" blocks so PageText keeps the line structure.
            return string.Concat(text.Split('\n').Select(l => "<p>" + System.Net.WebUtility.HtmlEncode(l) + "</p>"));
        }
        catch { return null; }
    }
}

/// <summary>
/// Live reads through <see cref="IOfficialSiteFetcher"/> (robots.txt respected, identified user agent, same-host
/// redirects only, 1-day cache), one request at a time with a minimum gap, saving every page it reads to the snapshot folder.
/// </summary>
public sealed class LiveOfficialPageSource(IOfficialSiteFetcher fetcher, string? saveDir = null, TimeSpan? minGap = null, TimeProvider? time = null) : IFactCheckPageSource
{
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private DateTimeOffset _last = DateTimeOffset.MinValue;

    public async Task<PageSnapshot> GetAsync(FactCheckTarget t, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(t.PageUrl, UriKind.Absolute, out var url) || !OfficialSite.SameSite(t.PageUrl, t.OfficialUrl))
            return new PageSnapshot(t.PageUrl ?? "", t.PageUrl ?? "", _time.GetUtcNow(), null, null, null, null, "not the club's own site", false);
        await _one.WaitAsync(ct);
        try
        {
            var wait = (minGap ?? TimeSpan.FromSeconds(3)) - (_time.GetUtcNow() - _last);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _last = _time.GetUtcNow();
            var r = await fetcher.FetchAsync(url, ct);
            var at = _time.GetUtcNow();
            string? sha = r.Text == null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(r.Text))).ToLowerInvariant();
            if (saveDir != null && r.Text != null && r.StatusCode is >= 200 and < 300) Save(t, r, at, sha!);
            return new PageSnapshot(url.ToString(), r.FinalUrl, at, r.Allowed ? r.StatusCode : null, null, r.Text, sha, r.Allowed ? r.Error : r.Error ?? "not allowed", false);
        }
        finally { _one.Release(); }
    }

    private void Save(FactCheckTarget t, FetchResult r, DateTimeOffset at, string sha)
    {
        Directory.CreateDirectory(saveDir!);
        var file = $"live-{t.CourseId}-{at:yyyyMMddHHmmss}.html.gz";
        using (var gz = new GZipStream(File.Create(Path.Combine(saveDir!, file)), CompressionLevel.Optimal))
            gz.Write(Encoding.UTF8.GetBytes(r.Text!));
        File.AppendAllText(Path.Combine(saveDir!, "live-manifest.jsonl"), JsonSerializer.Serialize(new
        {
            course_id = t.CourseId, requested_url = t.PageUrl, final_url = r.FinalUrl, status = r.StatusCode, fetched_at = at, sha256 = sha, file,
        }) + "\n");
    }
}
