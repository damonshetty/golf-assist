using System.Net;

namespace DirectoryKit.Watch;

public sealed record FetchResult(int? Status, string? Body, string Detail);

/// <summary>
/// The only way the watcher touches the network. One request at a time (a single semaphore, so never two at once to
/// any host), at least MinSecondsBetweenRequests between ANY two requests (so &gt;= 10 s per host as well), longer
/// when a host's robots.txt Crawl-delay asks. GET only, no cookies, no redirects off the host, size-capped, honest UA.
/// </summary>
public sealed class PoliteFetcher(HttpClient http, WatchProfile profile, TimeProvider clock, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Dictionary<string, TimeSpan> _hostDelay = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _hostLast = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _last;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((t, ct) => Task.Delay(t, clock, ct));
    public int Requests { get; private set; }
    public List<(DateTimeOffset At, string Host, string Url)> Log { get; } = [];

    public void SetHostDelay(string host, TimeSpan d)
    {
        var floor = TimeSpan.FromSeconds(profile.MinSecondsBetweenRequests);
        _hostDelay[host] = d > floor ? d : floor;
    }

    public async Task<FetchResult> GetAsync(Uri url, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            var gap = TimeSpan.FromSeconds(profile.MinSecondsBetweenRequests);
            var now = clock.GetUtcNow();
            var wait = _last is { } l ? l + gap - now : TimeSpan.Zero;
            if (_hostLast.TryGetValue(url.Host, out var hl) && _hostDelay.TryGetValue(url.Host, out var hd) && hl + hd - now > wait) wait = hl + hd - now;
            if (wait > TimeSpan.Zero) await _delay(wait, ct);
            var at = clock.GetUtcNow();
            _last = at; _hostLast[url.Host] = at; Requests++; Log.Add((at, url.Host, url.ToString()));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", profile.UserAgent);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,text/plain;q=0.9,*/*;q=0.1");
            req.Headers.TryAddWithoutValidation("Accept-Language", "en-GB");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(profile.TimeoutSeconds));
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var status = (int)res.StatusCode;
            if (status is >= 300 and < 400)
            {
                var loc = res.Headers.Location;
                return new FetchResult(status, null, loc is null ? "redirect without a location" : $"redirect to {new Uri(url, loc)} (not followed; update the listing's URL)");
            }
            var len = res.Content.Headers.ContentLength;
            if (len > profile.MaxBytes) return new FetchResult(status, null, $"page too large ({len} bytes)");
            await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buf, cts.Token)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > profile.MaxBytes) return new FetchResult(status, null, "page too large");
            }
            var body = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            return new FetchResult(status, body, $"HTTP {status}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new FetchResult(null, null, "timed out"); }
        catch (HttpRequestException e) { return new FetchResult(null, null, "network error: " + e.HttpRequestError); }
        finally { _one.Release(); }
    }

    /// <summary>HttpClient settings the watcher needs: no cookies, no auto-redirects, decompression on.</summary>
    public static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    }) { Timeout = Timeout.InfiniteTimeSpan };
}
