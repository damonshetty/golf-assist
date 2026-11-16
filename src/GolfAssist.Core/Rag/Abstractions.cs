using Microsoft.Extensions.AI;

namespace GolfAssist.Core.Rag;

// Chat and embeddings use the Microsoft.Extensions.AI abstractions (IChatClient, IEmbeddingGenerator), so the model
// is swapped by configuration: none (grounded no-LLM mode), Ollama locally, Azure OpenAI later.
// The vector store is our own small interface so Azure AI Search can replace the in-memory store.

public sealed record VectorRecord(int CourseId, ReadOnlyMemory<float> Vector);
public sealed record VectorMatch(int CourseId, double Score);

public interface IVectorStore
{
    int Count { get; }
    Task UpsertAsync(IEnumerable<VectorRecord> records, CancellationToken ct = default);
    Task<bool> DeleteAsync(int courseId, CancellationToken ct = default);
    Task<IReadOnlyList<VectorMatch>> SearchAsync(ReadOnlyMemory<float> query, int k, CancellationToken ct = default);
}

/// <summary>Where the re-index worker gets the latest version of one course (Phase 0: the JSON export).</summary>
public interface ICourseSource
{
    /// <returns>The course, or null when it is no longer published.</returns>
    Task<Data.Course?> FetchAsync(int courseId, CancellationToken ct = default);
}

public static class EmbeddingExtensions
{
    public static async Task<ReadOnlyMemory<float>> EmbedOneAsync(this IEmbeddingGenerator<string, Embedding<float>> g, string text, CancellationToken ct = default)
    {
        var r = await g.GenerateAsync([text], cancellationToken: ct);
        return r[0].Vector;
    }
}
