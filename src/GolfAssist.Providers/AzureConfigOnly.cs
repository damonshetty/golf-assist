using GolfAssist.Core.Rag;
using Microsoft.Extensions.AI;

namespace GolfAssist.Providers;

/// <summary>Thrown when an Azure provider is selected in Phase 0. Nothing on Azure is called until Damon says go.</summary>
public sealed class AzureNotEnabledException(string what)
    : InvalidOperationException($"{what} is config-only in Phase 0 and is never called. Set GolfAssist:AllowAzure=true only after the Azure subscription exists and the go-ahead is given.");

/// <summary>
/// Azure OpenAI chat (gpt-4.1-mini, UK South, keyless via managed identity) - config-only placeholder.
/// Phase 1 wiring: new AzureOpenAIClient(endpoint, new DefaultAzureCredential()).GetChatClient(deployment).AsIChatClient().
/// </summary>
public sealed class AzureOpenAIChatClientStub(string? endpoint, string deployment) : IChatClient
{
    public string? Endpoint => endpoint;
    public string Deployment => deployment;
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => throw new AzureNotEnabledException("Azure OpenAI chat");
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => throw new AzureNotEnabledException("Azure OpenAI chat");
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}

/// <summary>Azure OpenAI embeddings (text-embedding-3-small) - config-only placeholder.</summary>
public sealed class AzureOpenAIEmbeddingStub(string? endpoint, string deployment) : IEmbeddingGenerator<string, Embedding<float>>
{
    public string? Endpoint => endpoint;
    public string Deployment => deployment;
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        => throw new AzureNotEnabledException("Azure OpenAI embeddings");
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}

/// <summary>Azure AI Search (Free tier, hybrid BM25 + vector) - config-only placeholder.</summary>
public sealed class AzureAISearchVectorStoreStub(string? endpoint, string index) : IVectorStore
{
    public string? Endpoint => endpoint;
    public string Index => index;
    public int Count => 0;
    public Task UpsertAsync(IEnumerable<VectorRecord> records, CancellationToken ct = default) => throw new AzureNotEnabledException("Azure AI Search");
    public Task<bool> DeleteAsync(int courseId, CancellationToken ct = default) => throw new AzureNotEnabledException("Azure AI Search");
    public Task<IReadOnlyList<VectorMatch>> SearchAsync(ReadOnlyMemory<float> query, int k, CancellationToken ct = default) => throw new AzureNotEnabledException("Azure AI Search");
}
