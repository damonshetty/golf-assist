namespace GolfAssist.Core.Rag.Local;

/// <summary>Okapi BM25 keyword index (k1 = 1.2, b = 0.75). Deterministic; ties break by id.</summary>
public sealed class Bm25Index
{
    private readonly object _gate = new();
    private readonly Dictionary<int, Dictionary<string, int>> _docs = new();
    private readonly Dictionary<string, int> _df = new();
    private long _totalLen;
    private const double K1 = 1.2, B = 0.75;

    public int Count { get { lock (_gate) return _docs.Count; } }

    public void Upsert(int id, string text)
    {
        lock (_gate)
        {
            RemoveLocked(id);
            var tf = new Dictionary<string, int>();
            foreach (var t in Tokenizer.Tokens(text)) tf[t] = tf.GetValueOrDefault(t) + 1;
            _docs[id] = tf;
            _totalLen += tf.Values.Sum();
            foreach (var t in tf.Keys) _df[t] = _df.GetValueOrDefault(t) + 1;
        }
    }

    public bool Remove(int id) { lock (_gate) return RemoveLocked(id); }

    private bool RemoveLocked(int id)
    {
        if (!_docs.Remove(id, out var tf)) return false;
        _totalLen -= tf.Values.Sum();
        foreach (var t in tf.Keys) if (--_df[t] == 0) _df.Remove(t);
        return true;
    }

    public IReadOnlyList<(int Id, double Score)> Search(string query, int k)
    {
        lock (_gate)
        {
            if (_docs.Count == 0) return [];
            var q = Tokenizer.Tokens(query).Distinct().ToList();
            var avg = (double)_totalLen / _docs.Count;
            var n = _docs.Count;
            var scores = new List<(int, double)>();
            foreach (var (id, tf) in _docs)
            {
                double s = 0;
                var len = tf.Values.Sum();
                foreach (var t in q)
                {
                    if (!tf.TryGetValue(t, out var f)) continue;
                    var df = _df[t];
                    var idf = Math.Log(1 + (n - df + 0.5) / (df + 0.5));
                    s += idf * f * (K1 + 1) / (f + K1 * (1 - B + B * len / avg));
                }
                if (s > 0) scores.Add((id, s));
            }
            return scores.OrderByDescending(x => x.Item2).ThenBy(x => x.Item1).Take(k).ToList();
        }
    }
}
