using Microsoft.Extensions.AI;

namespace GolfAssist.Core.Rag.Local;

/// <summary>
/// Deterministic local "embedding": feature-hashed unigrams and bigrams (FNV-1a), L2-normalised. No model, no network.
/// It is a fallback that keeps CI and laptops model-free; Ollama (nomic-embed-text) or Azure OpenAI replace it by config.
/// </summary>
public sealed class HashingEmbeddingGenerator(int dimensions = 512) : IEmbeddingGenerator<string, Embedding<float>>
{
    public int Dimensions => dimensions;

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = new GeneratedEmbeddings<Embedding<float>>();
        foreach (var v in values) list.Add(new Embedding<float>(Embed(v)) { ModelId = "local-hashing-" + dimensions });
        return Task.FromResult(list);
    }

    public float[] Embed(string text)
    {
        var vec = new float[dimensions];
        var toks = Tokenizer.Tokens(text).ToList();
        for (var i = 0; i < toks.Count; i++)
        {
            Add(vec, toks[i], 1f);
            if (i + 1 < toks.Count) Add(vec, toks[i] + "_" + toks[i + 1], 0.5f);
        }
        var norm = Math.Sqrt(vec.Sum(x => (double)x * x));
        if (norm > 0) for (var i = 0; i < vec.Length; i++) vec[i] = (float)(vec[i] / norm);
        return vec;
    }

    private void Add(float[] vec, string token, float w)
    {
        uint h = 2166136261;
        foreach (var ch in token) { h ^= ch; h *= 16777619; }
        vec[h % (uint)dimensions] += (h & 0x80000000) != 0 ? -w : w;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey == null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
