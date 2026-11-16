using System.Collections.Concurrent;

namespace GolfAssist.Core.Rag.Local;

/// <summary>Exact cosine search over an in-memory dictionary. Deterministic (ties break by course id).</summary>
public sealed class InMemoryVectorStore : IVectorStore
{
    private readonly ConcurrentDictionary<int, float[]> _vectors = new();

    public int Count => _vectors.Count;

    public Task UpsertAsync(IEnumerable<VectorRecord> records, CancellationToken ct = default)
    {
        foreach (var r in records) _vectors[r.CourseId] = r.Vector.ToArray();
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(int courseId, CancellationToken ct = default) => Task.FromResult(_vectors.TryRemove(courseId, out _));

    public Task<IReadOnlyList<VectorMatch>> SearchAsync(ReadOnlyMemory<float> query, int k, CancellationToken ct = default)
    {
        var q = query.Span.ToArray();
        IReadOnlyList<VectorMatch> res = _vectors
            .Select(kv => new VectorMatch(kv.Key, Cosine(q, kv.Value)))
            .Where(m => m.Score > 0)
            .OrderByDescending(m => m.Score).ThenBy(m => m.CourseId).Take(k).ToList();
        return Task.FromResult(res);
    }

    private static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }
}
