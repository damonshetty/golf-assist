using GolfAssist.Core.Rag;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GolfAssist.Providers;

/// <summary>
/// Tries the primary chat model first, then at most one fallback call if the failure is transient
/// (timeout, 429, 5xx, network). Validation and content-filter errors are not retried on the other model.
/// This is failover, not routing: every question still starts on the primary.
/// </summary>
public sealed class FallbackChatClient(IChatClient primary, IChatClient fallback, ILogger? log = null) : IChatClient
{
    private readonly ILogger _log = log ?? NullLogger.Instance;

    public IChatClient Primary => primary;
    public IChatClient Fallback => fallback;

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        try
        {
            var resp = await primary.GetResponseAsync(list, options, cancellationToken);
            return Mark(resp, primary, usedFallback: false, reason: null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            var failure = ChatFailure.Classify(ex, cancellationToken);
            if (!failure.Transient)
            {
                _log.LogWarning("Primary chat model failed ({Reason}); not falling back", failure.Reason);
                throw;
            }

            _log.LogWarning("Primary chat model failed ({Reason}); trying the fallback model once", failure.Reason);
            try
            {
                var resp = await fallback.GetResponseAsync(list, options, cancellationToken);
                return Mark(resp, fallback, usedFallback: true, reason: failure.Reason);
            }
            catch (Exception fb) when (!cancellationToken.IsCancellationRequested)
            {
                var second = ChatFailure.Classify(fb, cancellationToken);
                _log.LogWarning("Fallback chat model also failed ({Reason}); using the grounded answer", second.Reason);
                throw;
            }
        }
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Streaming is off; the guard checks the finished answer.");

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceType == typeof(FallbackChatClient)) return this;
        if (serviceType == typeof(ChatClientMetadata))
            return primary.GetService(serviceType, serviceKey) ?? new ChatClientMetadata("chat", null, "primary");
        return serviceType.IsInstanceOfType(this) ? this : primary.GetService(serviceType, serviceKey);
    }

    public void Dispose()
    {
        primary.Dispose();
        fallback.Dispose();
    }

    private static ChatResponse Mark(ChatResponse resp, IChatClient source, bool usedFallback, string? reason)
    {
        resp.ModelId = ChatCall.ModelIdOf(source, resp);
        var props = resp.AdditionalProperties ??= new();
        props[ChatCall.UsedFallbackKey] = usedFallback;
        if (usedFallback && reason != null) props[ChatCall.FallbackReasonKey] = reason;
        return resp;
    }
}
