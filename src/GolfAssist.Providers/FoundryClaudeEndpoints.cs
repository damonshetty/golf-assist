namespace GolfAssist.Providers;

/// <summary>Builds Foundry Claude Messages API URLs. No network and no secrets.</summary>
public static class FoundryClaudeEndpoints
{
    public const string AnthropicVersion = "2023-06-01";
    public const string EntraScope = "https://ai.azure.com/.default";
    public const string ProviderName = "azure-foundry-claude";
    public const string MockProviderName = "azure-foundry-claude-mock";

    /// <summary>Normalises a Foundry resource or /anthropic base URL to the Messages endpoint.</summary>
    public static string MessagesUrl(string endpoint)
    {
        var root = Trim(endpoint);
        if (root.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase)) return root;
        if (root.EndsWith("/anthropic/v1", StringComparison.OrdinalIgnoreCase)) return root + "/messages";
        if (root.EndsWith("/anthropic", StringComparison.OrdinalIgnoreCase)) return root + "/v1/messages";
        return root + "/anthropic/v1/messages";
    }

    public static string Trim(string endpoint) => endpoint.Trim().TrimEnd('/');
}
