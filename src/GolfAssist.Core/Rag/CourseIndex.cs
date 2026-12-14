using GolfAssist.Core.Data;
using GolfAssist.Core.Rag.Local;
using GolfAssist.Core.Search;
using Microsoft.Extensions.AI;

namespace GolfAssist.Core.Rag;

/// <summary>Hybrid retrieval: BM25 keywords plus vectors, fused with reciprocal rank fusion (k = 60).</summary>
public sealed class CourseIndex(IEmbeddingGenerator<string, Embedding<float>> embedder, IVectorStore vectors)
{
    private readonly Bm25Index _bm25 = new();
    public int Count => _bm25.Count;
    public int Reindexed { get; private set; }

    /// <summary>The text that is indexed: checked facts only, and only re-checked fees.</summary>
    public static string DocumentText(Course c)
    {
        var parts = new List<string> { c.Name, c.Town ?? "", c.County ?? "", c.Country ?? "", string.Join(' ', c.Types) };
        if (c.Holes.Length > 0) parts.Add(string.Join(' ', c.Holes.Select(h => $"{h} hole {h}-hole")));
        parts.Add((c.VisitorPolicy.Access ?? "").Replace('_', ' '));
        if (c.VisitorPolicy.Rules != null) parts.Add(c.VisitorPolicy.Rules);
        if (c.VisitorPolicy.Times != null) parts.Add(c.VisitorPolicy.Times);
        parts.Add(string.Join(' ', c.Facilities.Select(f => f.Replace('_', ' '))));
        if (!c.IsOpen) parts.Add("temporarily closed");
        foreach (var f in FeeRules.Rankable(c)) parts.Add($"green fee {f.Kind.Replace('_', ' ')}");
        return string.Join(" | ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    public async Task UpsertAsync(Course c, CancellationToken ct = default)
    {
        var text = DocumentText(c);
        _bm25.Upsert(c.Id, text);
        await vectors.UpsertAsync([new VectorRecord(c.Id, await embedder.EmbedOneAsync(text, ct))], ct);
        Reindexed++;
    }

    public async Task BuildAsync(IEnumerable<Course> courses, CancellationToken ct = default)
    {
        // Batch embeddings so a 92-course rebuild is a handful of calls, not one per course.
        const int batchSize = 16;
        var list = courses as IList<Course> ?? courses.ToList();
        for (var i = 0; i < list.Count; i += batchSize)
        {
            var n = Math.Min(batchSize, list.Count - i);
            var batch = new Course[n];
            var texts = new string[n];
            for (var j = 0; j < n; j++)
            {
                batch[j] = list[i + j];
                texts[j] = DocumentText(batch[j]);
                _bm25.Upsert(batch[j].Id, texts[j]);
            }
            var embeds = await embedder.GenerateAsync(texts, cancellationToken: ct);
            if (embeds.Count != n) throw new InvalidOperationException("Embedding batch size did not match the number of courses.");
            var records = new VectorRecord[n];
            for (var j = 0; j < n; j++) records[j] = new VectorRecord(batch[j].Id, embeds[j].Vector);
            await vectors.UpsertAsync(records, ct);
        }
        Reindexed = 0;
    }

    public async Task<bool> RemoveAsync(int id, CancellationToken ct = default)
    {
        var a = _bm25.Remove(id);
        var b = await vectors.DeleteAsync(id, ct);
        return a || b;
    }

    /// <summary>Best BM25 score for the query. 0 means no content word in the query appears in any checked record.</summary>
    public double BestLexical(string query)
    {
        var hit = _bm25.Search(query, 1);
        return hit.Count == 0 ? 0 : hit[0].Score;
    }

    public Task<IReadOnlyList<int>> SearchAsync(string query, int k, CancellationToken ct = default) => SearchAsync(query, k, null, ct);

    /// <summary>Candidate counts from each half of hybrid retrieval, for telemetry (before fusion and the top-k cut).</summary>
    public sealed record RetrievalStats(int Bm25Hits, int VectorHits);

    /// <summary>Same as <see cref="SearchAsync(string, int, CancellationToken)"/>; when <paramref name="stats"/> is given it reports the BM25 and vector candidate counts.</summary>
    public async Task<IReadOnlyList<int>> SearchAsync(string query, int k, Action<RetrievalStats>? stats, CancellationToken ct = default)
    {
        var kw = _bm25.Search(query, k * 4);
        var vec = await vectors.SearchAsync(await embedder.EmbedOneAsync(query, ct), k * 4, ct);
        stats?.Invoke(new RetrievalStats(kw.Count, vec.Count));
        var fused = new Dictionary<int, double>();
        for (var i = 0; i < kw.Count; i++) fused[kw[i].Id] = fused.GetValueOrDefault(kw[i].Id) + 1.0 / (60 + i + 1);
        for (var i = 0; i < vec.Count; i++) fused[vec[i].CourseId] = fused.GetValueOrDefault(vec[i].CourseId) + 1.0 / (60 + i + 1);
        return fused.OrderByDescending(x => x.Value).ThenBy(x => x.Key).Take(k).Select(x => x.Key).ToList();
    }
}
