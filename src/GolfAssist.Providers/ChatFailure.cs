using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace GolfAssist.Providers;

/// <summary>
/// Classifies a chat-model failure as transient (safe to try the fallback once) or not.
/// Timeouts, 429, 5xx and network errors are transient. Validation and content-filter errors are not.
/// Reasons are short codes only; they never include the exception message or any secret.
/// </summary>
public readonly record struct ChatFailure(bool Transient, string Reason)
{
    public static ChatFailure Classify(Exception ex, CancellationToken requestCt = default)
    {
        for (var e = ex; e != null; e = e.InnerException!)
        {
            if (e is OperationCanceledException or TimeoutException)
                return requestCt.IsCancellationRequested ? new(false, "cancelled") : new(true, "timeout");
            if (e is ModelCircuitOpenException) return new(true, "circuit_open");
            if (e is HttpRequestException http)
            {
                if (http.StatusCode is { } sc) return FromStatus((int)sc, http.Message);
                if (e.InnerException is SocketException or IOException) return new(true, "network");
                return new(true, "network");
            }
            if (e is SocketException or IOException) return new(true, "network");
        }

        var msg = ex.Message ?? "";
        if (Status.IsMatch(msg) && int.TryParse(Status.Match(msg).Groups[1].Value, out var status))
            return FromStatus(status, msg);
        if (LooksLikeContentFilter(msg)) return new(false, "content_filter");
        return new(false, "error");
    }

    public static ChatFailure FromStatus(int status, string? message = null)
    {
        var msg = message ?? "";
        if (LooksLikeContentFilter(msg)) return new(false, "content_filter");
        if (status == 429) return new(true, "rate_limit");
        if (status is 408 or 504) return new(true, "timeout");
        if (status >= 500 && status <= 599) return new(true, "server_error");
        if (status is 400 or 422) return new(false, "validation");
        if (status >= 400 && status < 500) return new(false, "client_error");
        return new(false, "error");
    }

    public static bool LooksLikeContentFilter(string message) =>
        message.Contains("content_filter", StringComparison.OrdinalIgnoreCase)
        || message.Contains("content filter", StringComparison.OrdinalIgnoreCase)
        || message.Contains("content_filtering", StringComparison.OrdinalIgnoreCase)
        || message.Contains("responsibleai", StringComparison.OrdinalIgnoreCase);

    private static readonly Regex Status = new(@"returned\s+(\d{3})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
