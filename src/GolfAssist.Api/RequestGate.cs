namespace GolfAssist.Api;

/// <summary>
/// Fixed-window limits for /api and /mcp: one bucket per IP, one shared bucket for every eval run, and one global bucket.
/// A 429 reports the seconds actually left in the window. <see cref="Reset"/> is for an admin, not for the public.
/// </summary>
public sealed class RequestGate
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (long Start, int Count)> _windows = new();

    public bool TryAcquire(string localKey, int localLimit, int globalLimit, int windowSeconds, out int retryAfter)
    {
        lock (_gate)
        {
            var windowMs = Math.Max(1, windowSeconds) * 1000L;
            var localOk = Open(localKey, localLimit, windowMs, windowSeconds, out var localLeft);
            var globalOk = Open("global", globalLimit, windowMs, windowSeconds, out var globalLeft);
            if (!localOk || !globalOk)
            {
                retryAfter = Math.Clamp(Math.Max(localLeft, globalLeft), 1, Math.Max(1, windowSeconds));
                return false;
            }
            Bump(localKey, windowMs);
            Bump("global", windowMs);
            retryAfter = 0;
            return true;
        }
    }

    public void Reset()
    {
        lock (_gate) _windows.Clear();
    }

    private bool Open(string key, int limit, long windowMs, int windowSeconds, out int left)
    {
        var now = Environment.TickCount64;
        if (!_windows.TryGetValue(key, out var w) || now - w.Start >= windowMs)
        {
            left = windowSeconds;
            return true;
        }
        left = Left(w.Start, windowMs, windowSeconds);
        return w.Count < limit;
    }

    private void Bump(string key, long windowMs)
    {
        var now = Environment.TickCount64;
        if (!_windows.TryGetValue(key, out var w) || now - w.Start >= windowMs) _windows[key] = (now, 1);
        else _windows[key] = (w.Start, w.Count + 1);
    }

    private static int Left(long start, long windowMs, int windowSeconds)
    {
        var left = windowMs - (Environment.TickCount64 - start) % windowMs;
        return Math.Clamp((int)Math.Ceiling(left / 1000.0) + 1, 1, Math.Max(1, windowSeconds));
    }
}
