using GolfAssist.Core;

namespace GolfAssist.Providers;

/// <summary>Builds Azure OpenAI / Foundry request URLs. No network and no secrets.</summary>
public static class AzureOpenAIEndpoints
{
    public static bool UseOpenAIV1(string endpoint, string? apiStyle)
    {
        if (string.Equals(apiStyle, "OpenAIV1", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(apiStyle, "Deployments", StringComparison.OrdinalIgnoreCase)) return false;
        if (!TryHost(endpoint, out var host)) return false;
        return host.EndsWith("services.ai.azure.com", StringComparison.OrdinalIgnoreCase);
    }

    public static string ChatUrl(string endpoint, string deployment, string apiVersion, string? apiStyle) =>
        UseOpenAIV1(endpoint, apiStyle)
            ? $"{Trim(endpoint)}/openai/v1/chat/completions"
            : $"{Trim(endpoint)}/openai/deployments/{Uri.EscapeDataString(deployment)}/chat/completions?api-version={Uri.EscapeDataString(apiVersion)}";

    public static string EmbeddingsUrl(string endpoint, string deployment, string apiVersion, string? apiStyle) =>
        UseOpenAIV1(endpoint, apiStyle)
            ? $"{Trim(endpoint)}/openai/v1/embeddings"
            : $"{Trim(endpoint)}/openai/deployments/{Uri.EscapeDataString(deployment)}/embeddings?api-version={Uri.EscapeDataString(apiVersion)}";

    public static string Trim(string endpoint) => endpoint.Trim().TrimEnd('/');

    public static bool TryHost(string endpoint, out string host)
    {
        host = "";
        var raw = endpoint.Trim();
        if (raw.Length == 0) return false;
        if (!raw.Contains("://", StringComparison.Ordinal)) raw = "https://" + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;
        host = uri.Host;
        return true;
    }

    public static string StyleOf(AiOptions o) => string.IsNullOrWhiteSpace(o.AzureApiStyle) ? "Auto" : o.AzureApiStyle;
}
