using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using GolfAssist.Core;
using Microsoft.Extensions.AI;

namespace GolfAssist.Providers;

/// <summary>
/// Foundry Claude chat (Anthropic Messages API). With <see cref="AiOptions.AzureLive"/> false these are local
/// stand-ins: no key, no network, no spend. The live client is built only when AzureLive and AllowAzure are both
/// true. The key is read from the AZURE_FOUNDRY_CLAUDE_API_KEY environment variable and is never stored.
/// Entra ID uses scope https://ai.azure.com/.default, not the Cognitive Services OpenAI scope.
/// </summary>
public static class FoundryClaudeFactory
{
    public const string KeyVariable = "AZURE_FOUNDRY_CLAUDE_API_KEY";

    public static IChatClient Chat(AiOptions o, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        var deployment = string.IsNullOrWhiteSpace(o.AzureClaudeDeployment) ? "claude-haiku-5-5" : o.AzureClaudeDeployment;
        if (!o.AzureLive) return new MockFoundryClaudeChatClient(deployment);
        if (string.IsNullOrWhiteSpace(o.AzureClaudeEndpoint))
            throw new InvalidOperationException("Azure Foundry Claude chat needs GolfAssist:Ai:AzureClaudeEndpoint. Leave AzureLive false to stay on the mock.");
        return new FoundryClaudeChatClient(o.AzureClaudeEndpoint, deployment, Token(o), handler, timeout);
    }

    internal static Func<CancellationToken, Task<string>> Token(AiOptions o)
    {
        if (o.AzureUseManagedIdentity)
        {
            var cred = new DefaultAzureCredential();
            return async ct => (await cred.GetTokenAsync(new TokenRequestContext([FoundryClaudeEndpoints.EntraScope]), ct)).Token;
        }
        var key = Environment.GetEnvironmentVariable(KeyVariable);
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException($"AzureLive is on but {KeyVariable} is empty. Set the key in the environment, or set AzureUseManagedIdentity, or turn AzureLive off to use the mock.");
        return _ => Task.FromResult("api-key:" + key);
    }
}

/// <summary>
/// Local stand-in for Claude Haiku on Foundry. Same grounded JSON shape as the Azure OpenAI mock, so the
/// groundedness guard, citation check and leak check run on the same path a live model would.
/// </summary>
public sealed class MockFoundryClaudeChatClient(string deployment) : IChatClient
{
    private readonly ChatClientMetadata _meta = new(FoundryClaudeEndpoints.MockProviderName, null, deployment);

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(MockGroundedChat.Reply(messages, deployment, options));

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The Foundry Claude mock does not stream.");
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? _meta : serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}

/// <summary>Live Foundry Claude chat over the Anthropic Messages API. Constructed only when AzureLive and AllowAzure are set. Tests inject a fake HTTP handler; CI never calls Azure.</summary>
public sealed class FoundryClaudeChatClient : IChatClient
{
    private readonly HttpClient _http;
    private readonly ChatClientMetadata _meta;
    private readonly string _endpoint;
    private readonly string _deployment;
    private readonly Func<CancellationToken, Task<string>> _auth;
    private readonly bool _ownsHandler;

    public FoundryClaudeChatClient(string endpoint, string deployment, Func<CancellationToken, Task<string>> auth, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _endpoint = endpoint;
        _deployment = deployment;
        _auth = auth;
        if (handler is null)
        {
            _http = new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
            _ownsHandler = true;
        }
        else
        {
            _http = new HttpClient(handler, disposeHandler: false) { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
            _ownsHandler = false;
        }
        _meta = new(FoundryClaudeEndpoints.ProviderName, new Uri(FoundryClaudeEndpoints.Trim(endpoint)), deployment);
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var system = string.Join("\n", list.Where(m => m.Role == ChatRole.System).Select(m => m.Text).Where(s => !string.IsNullOrWhiteSpace(s)));
        var turns = list.Where(m => m.Role != ChatRole.System)
            .Select(m => new Dictionary<string, string>
            {
                ["role"] = m.Role == ChatRole.Assistant ? "assistant" : "user",
                ["content"] = m.Text ?? "",
            })
            .ToList();
        var payload = new Dictionary<string, object?>
        {
            ["model"] = _deployment,
            ["max_tokens"] = options?.MaxOutputTokens ?? 400,
            ["messages"] = turns,
        };
        if (system.Length > 0) payload["system"] = system;
        var json = JsonSerializer.Serialize(payload);
        var url = FoundryClaudeEndpoints.MessagesUrl(_endpoint);
        using var res = await AzureOpenAIHttp.SendAsync(_http, async ct =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            req.Headers.TryAddWithoutValidation("anthropic-version", FoundryClaudeEndpoints.AnthropicVersion);
            await Authorize(req, ct);
            return req;
        }, cancellationToken);
        var body = await res.Content.ReadAsStringAsync(cancellationToken);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Foundry Claude chat returned {(int)res.StatusCode}{FoundryClaudeError.Code(body)}.");
        var (text, input, output, model) = FoundryClaudeResponse.Parse(body);
        AzureTokenMeter.AddChat(input, output);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
        {
            ModelId = string.IsNullOrWhiteSpace(model) ? _deployment : model,
            Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output },
        };
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Streaming is off; the guard checks the finished answer.");
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? _meta : serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose()
    {
        _http.Dispose();
        // handler is left to the caller when injected
        _ = _ownsHandler;
    }

    private async Task Authorize(HttpRequestMessage req, CancellationToken ct)
    {
        var token = await _auth(ct);
        if (token.StartsWith("api-key:", StringComparison.Ordinal))
            req.Headers.TryAddWithoutValidation("x-api-key", token["api-key:".Length..]);
        else
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }
}

/// <summary>Parses an Anthropic Messages API response. Public for unit tests. Never returns secrets.</summary>
public static class FoundryClaudeResponse
{
    public static (string Text, long InputTokens, long OutputTokens, string? Model) Parse(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var text = new StringBuilder();
        if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                var type = block.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (type is null or "text")
                {
                    if (block.TryGetProperty("text", out var tx)) text.Append(tx.GetString());
                }
            }
        }
        long input = 0, output = 0;
        if (root.TryGetProperty("usage", out var u))
        {
            if (u.TryGetProperty("input_tokens", out var inn)) input = inn.GetInt64();
            if (u.TryGetProperty("output_tokens", out var outt)) output = outt.GetInt64();
        }
        var model = root.TryGetProperty("model", out var m) ? m.GetString() : null;
        return (text.ToString(), input, output, model);
    }

    /// <summary>Course ids listed in a model JSON reply of the form {"answer":"...","citations":[...]}.</summary>
    public static IReadOnlyList<int> CitationIds(string modelText)
    {
        try
        {
            using var doc = JsonDocument.Parse(modelText);
            if (!doc.RootElement.TryGetProperty("citations", out var cites) || cites.ValueKind != JsonValueKind.Array)
                return [];
            var ids = new List<int>();
            foreach (var c in cites.EnumerateArray())
                if (c.TryGetInt32(out var n)) ids.Add(n);
            return ids;
        }
        catch (JsonException) { return []; }
    }
}

internal static class FoundryClaudeError
{
    /// <summary>A short error.type / error.code from the JSON body, or empty. Never returns the raw body or any secret.</summary>
    public static string Code(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            JsonElement err = default;
            var hasErr = root.TryGetProperty("error", out err);
            if (!hasErr) return "";
            if (err.ValueKind == JsonValueKind.String)
            {
                var s = err.GetString();
                return string.IsNullOrEmpty(s) ? "" : " (" + Truncate(s) + ")";
            }
            var code = err.TryGetProperty("type", out var typ) ? typ.GetString() : null;
            if (string.IsNullOrEmpty(code) && err.TryGetProperty("code", out var c)) code = c.GetString();
            return string.IsNullOrEmpty(code) ? "" : " (" + Truncate(code) + ")";
        }
        catch (JsonException) { return ""; }
    }

    private static string Truncate(string s) => s.Length <= 80 ? s : s[..80];
}
