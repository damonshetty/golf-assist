using Microsoft.Extensions.AI;

namespace GolfAssist.Core.Rag;

/// <summary>Keys and helpers for chat-response metadata. No secrets.</summary>
public static class ChatCall
{
    public const string UsedFallbackKey = "golfassist.used_fallback";
    public const string FallbackReasonKey = "golfassist.fallback_reason";

    public static bool WasFallback(ChatResponse resp) =>
        resp.AdditionalProperties is { } p && p.TryGetValue(UsedFallbackKey, out var v) && v is true;

    public static string? FallbackReason(ChatResponse resp) =>
        resp.AdditionalProperties is { } p && p.TryGetValue(FallbackReasonKey, out var v) ? v?.ToString() : null;

    /// <summary>"provider:model" from the client metadata and optional response model id.</summary>
    public static string ModelIdOf(IChatClient client, ChatResponse? resp = null)
    {
        if (resp?.ModelId is { Length: > 0 } already && already.Contains(':', StringComparison.Ordinal))
            return already;
        var meta = client.GetService<ChatClientMetadata>();
        var provider = (meta?.ProviderName ?? "chat").ToLowerInvariant();
        var model = resp?.ModelId ?? meta?.DefaultModelId ?? "default";
        return $"{provider}:{model}";
    }
}
