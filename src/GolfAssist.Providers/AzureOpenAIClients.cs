using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using GolfAssist.Core;
using GolfAssist.Core.Rag.Local;
using Microsoft.Extensions.AI;

namespace GolfAssist.Providers;

/// <summary>
/// Azure OpenAI chat and embeddings. With <see cref="AiOptions.AzureLive"/> false (the default, and the only mode CI
/// uses) these are local stand-ins: no key, no network, no spend. The live client is built only when AzureLive and
/// AllowAzure are both true. The key is read from the AZURE_OPENAI_API_KEY environment variable and is never stored.
/// </summary>
public static class AzureOpenAIFactory
{
    public const string KeyVariable = "AZURE_OPENAI_API_KEY";

    public static IChatClient Chat(AiOptions o)
    {
        if (!o.AzureLive) return new MockAzureChatClient(o.AzureChatDeployment);
        if (string.IsNullOrWhiteSpace(o.AzureOpenAIEndpoint))
            throw new InvalidOperationException("Azure OpenAI chat needs GolfAssist:Ai:AzureOpenAIEndpoint. Leave AzureLive false to stay on the mock.");
        return new AzureOpenAIChatClient(o.AzureOpenAIEndpoint, o.AzureChatDeployment, o.AzureApiVersion, AzureOpenAIEndpoints.StyleOf(o), Token(o));
    }

    public static IEmbeddingGenerator<string, Embedding<float>> Embeddings(AiOptions o)
    {
        if (!o.AzureLive) return new MockAzureEmbeddingGenerator();
        if (string.IsNullOrWhiteSpace(o.AzureOpenAIEndpoint))
            throw new InvalidOperationException("Azure OpenAI embeddings need GolfAssist:Ai:AzureOpenAIEndpoint. Leave AzureLive false to stay on the mock.");
        return new AzureOpenAIEmbeddingClient(o.AzureOpenAIEndpoint, o.AzureEmbeddingDeployment, o.AzureApiVersion, AzureOpenAIEndpoints.StyleOf(o), Token(o));
    }

    private static Func<CancellationToken, Task<string>> Token(AiOptions o)
    {
        if (o.AzureUseManagedIdentity)
        {
            var cred = new DefaultAzureCredential();
            return async ct => (await cred.GetTokenAsync(new TokenRequestContext(["https://cognitiveservices.azure.com/.default"]), ct)).Token;
        }
        var key = Environment.GetEnvironmentVariable(KeyVariable);
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException($"AzureLive is on but {KeyVariable} is empty. Set the key in the environment, or set AzureUseManagedIdentity, or turn AzureLive off to use the mock.");
        return _ => Task.FromResult("api-key:" + key);
    }
}

/// <summary>
/// Local stand-in for gpt-4.1-mini. It writes a short JSON answer from the records in the prompt and nothing else,
/// so the groundedness guard, citation check and leak check run on the same path a live model would.
/// </summary>
public sealed class MockAzureChatClient(string deployment) : IChatClient
{
    private readonly ChatClientMetadata _meta = new("azure-openai-mock", null, deployment);

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var user = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";
        var answer = new StringBuilder();
        var ids = new List<int>();
        var marker = user.IndexOf("Records:", StringComparison.Ordinal);
        if (marker >= 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(user[(marker + "Records:".Length)..].Trim());
                foreach (var rec in doc.RootElement.EnumerateArray())
                {
                    if (rec.TryGetProperty("id", out var id) && id.TryGetInt32(out var n)) ids.Add(n);
                    var name = rec.TryGetProperty("name", out var nm) ? nm.GetString() : "A course";
                    decimal? fee = null;
                    if (rec.TryGetProperty("rechecked_fees", out var fees) && fees.ValueKind == JsonValueKind.Array)
                        foreach (var f in fees.EnumerateArray())
                            if (f.TryGetProperty("gbp", out var g) && g.TryGetDecimal(out var gbp)) { fee = gbp; break; }
                    answer.Append(name).Append(fee is { } v ? $" green fee £{v:0.##}." : " fee unknown, check with the club.");
                }
            }
            catch (JsonException) { /* the service treats a bad model reply as unavailable and uses the grounded answer */ }
        }
        var text = answer.Length == 0 ? "Unknown." : answer.ToString().Trim();
        var json = JsonSerializer.Serialize(new { answer = text, citations = ids });
        // Like a real model, the reply stops at max_output_tokens (about 4 characters a token here), so a too-small setting
        // in a prompt version shows up in the mock eval as unusable model replies.
        if (options?.MaxOutputTokens is int max && max > 0 && json.Length > max * 4) json = json[..(max * 4)];
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, json))
        {
            ModelId = deployment,
            Usage = new UsageDetails { InputTokenCount = user.Length / 4, OutputTokenCount = json.Length / 4 },
        };
        return Task.FromResult(response);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The Azure mock does not stream.");
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? _meta : serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}

/// <summary>
/// Local stand-in for text-embedding-3-small: the same 1,536 dimensions, filled by the hashing embedder.
/// Hybrid retrieval (BM25 + vectors) uses this until AzureLive swaps in the real deployment. The vectors are not Azure's.
/// </summary>
public sealed class MockAzureEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    public const int Dimensions = 1536;
    private readonly HashingEmbeddingGenerator _inner = new(Dimensions);

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = new GeneratedEmbeddings<Embedding<float>>();
        foreach (var v in values)
            list.Add(new Embedding<float>(_inner.Embed(v)) { ModelId = "azure-openai-mock:text-embedding-3-small" });
        return Task.FromResult(list);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}

/// <summary>Live Azure OpenAI chat. Constructed only when AzureLive and AllowAzure are set. Not used by tests or CI.</summary>
public sealed class AzureOpenAIChatClient(string endpoint, string deployment, string apiVersion, string apiStyle, Func<CancellationToken, Task<string>> auth) : IChatClient
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly ChatClientMetadata _meta = new("azure-openai", new Uri(AzureOpenAIEndpoints.Trim(endpoint)), deployment);
    private readonly bool _v1 = AzureOpenAIEndpoints.UseOpenAIV1(endpoint, apiStyle);

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["messages"] = messages.Select(m => new { role = m.Role == ChatRole.System ? "system" : m.Role == ChatRole.Assistant ? "assistant" : "user", content = m.Text }),
            ["temperature"] = options?.Temperature ?? 0,
            ["max_tokens"] = options?.MaxOutputTokens ?? 400,
            ["response_format"] = new { type = "json_object" },
        };
        if (_v1) payload["model"] = deployment;
        var json = JsonSerializer.Serialize(payload);
        var url = AzureOpenAIEndpoints.ChatUrl(endpoint, deployment, apiVersion, apiStyle);
        using var res = await AzureOpenAIHttp.SendAsync(_http, async ct =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            await Authorize(req, ct);
            return req;
        }, cancellationToken);
        var body = await res.Content.ReadAsStringAsync(cancellationToken);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Azure OpenAI chat returned {(int)res.StatusCode}{AzureOpenAIError.Code(body)}.");
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var text = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        long input = root.TryGetProperty("usage", out var u) && u.TryGetProperty("prompt_tokens", out var p) ? p.GetInt64() : 0;
        long output = u.ValueKind == JsonValueKind.Object && u.TryGetProperty("completion_tokens", out var c) ? c.GetInt64() : 0;
        AzureTokenMeter.AddChat(input, output);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { ModelId = deployment, Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output } };
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Streaming is off; the guard checks the finished answer.");
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? _meta : serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() => _http.Dispose();

    private async Task Authorize(HttpRequestMessage req, CancellationToken ct)
    {
        var token = await auth(ct);
        if (token.StartsWith("api-key:", StringComparison.Ordinal)) req.Headers.Add("api-key", token["api-key:".Length..]);
        else req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }
}

/// <summary>Live Azure OpenAI embeddings (text-embedding-3-small). Same switch as chat. Not used by tests or CI.</summary>
public sealed class AzureOpenAIEmbeddingClient(string endpoint, string deployment, string apiVersion, string apiStyle, Func<CancellationToken, Task<string>> auth)
    : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly bool _v1 = AzureOpenAIEndpoints.UseOpenAIV1(endpoint, apiStyle);

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var input = values.ToList();
        object payload = _v1 ? new { model = deployment, input } : new { input };
        var json = JsonSerializer.Serialize(payload);
        var url = AzureOpenAIEndpoints.EmbeddingsUrl(endpoint, deployment, apiVersion, apiStyle);
        using var res = await AzureOpenAIHttp.SendAsync(_http, async ct =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            var token = await auth(ct);
            if (token.StartsWith("api-key:", StringComparison.Ordinal)) req.Headers.Add("api-key", token["api-key:".Length..]);
            else req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return req;
        }, cancellationToken);
        var body = await res.Content.ReadAsStringAsync(cancellationToken);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Azure OpenAI embeddings returned {(int)res.StatusCode}{AzureOpenAIError.Code(body)}.");
        using var doc = JsonDocument.Parse(body);
        var list = new GeneratedEmbeddings<Embedding<float>>();
        foreach (var row in doc.RootElement.GetProperty("data").EnumerateArray().OrderBy(e => e.GetProperty("index").GetInt32()))
        {
            var vec = row.GetProperty("embedding").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            list.Add(new Embedding<float>(vec) { ModelId = "azure-openai:" + deployment });
        }
        if (list.Count != input.Count) throw new InvalidOperationException("Azure OpenAI embeddings returned a different number of vectors than inputs.");
        long embedTok = 0;
        if (doc.RootElement.TryGetProperty("usage", out var usage))
        {
            if (usage.TryGetProperty("total_tokens", out var tot)) embedTok = tot.GetInt64();
            else if (usage.TryGetProperty("prompt_tokens", out var pt)) embedTok = pt.GetInt64();
        }
        AzureTokenMeter.AddEmbeddings(embedTok);
        return list;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() => _http.Dispose();
}


internal static class AzureOpenAIHttp
{
    public static async Task<HttpResponseMessage> SendAsync(HttpClient http, Func<CancellationToken, Task<HttpRequestMessage>> create, CancellationToken ct)
    {
        const int maxAttempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            var req = await create(ct);
            var res = await http.SendAsync(req, ct);
            if ((int)res.StatusCode != 429 || attempt >= maxAttempts) return res;
            var wait = TimeSpan.FromSeconds(10 * attempt);
            if (res.Headers.RetryAfter?.Delta is { } d && d > TimeSpan.Zero && d < TimeSpan.FromMinutes(2)) wait = d;
            res.Dispose();
            AzureTokenMeter.AddRetry();
            await Task.Delay(wait, ct);
        }
    }
}

internal static class AzureOpenAIError
{
    /// <summary>A short error.code / error.type from the JSON body, or empty. Never returns the raw body or any secret.</summary>
    public static string Code(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("error", out var err)) return "";
            if (err.ValueKind == JsonValueKind.String)
            {
                var s = err.GetString();
                return string.IsNullOrEmpty(s) ? "" : " (" + Truncate(s) + ")";
            }
            var code = err.TryGetProperty("code", out var c) ? c.GetString() : null;
            if (string.IsNullOrEmpty(code) && err.TryGetProperty("type", out var typ)) code = typ.GetString();
            return string.IsNullOrEmpty(code) ? "" : " (" + Truncate(code) + ")";
        }
        catch (JsonException) { return ""; }
    }

    private static string Truncate(string s) => s.Length <= 80 ? s : s[..80];
}
