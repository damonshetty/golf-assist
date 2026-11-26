using System.Text.Json;

namespace GolfAssist.Core.Data;

/// <summary>Read-only, in-memory store of the exported courses. Loaded once at start-up.</summary>
public sealed class CourseStore
{
    private readonly object _gate = new();
    private readonly string? _listingBaseUrl;
    private Dictionary<int, Course> _byId;
    private Course[] _snapshot;

    public CourseStore(IEnumerable<Course> courses, CourseFileMeta? meta = null, string? path = null, string? listingBaseUrl = null)
    {
        _listingBaseUrl = string.IsNullOrWhiteSpace(listingBaseUrl) ? null : listingBaseUrl.Trim();
        // Interface 1.4: record text is untrusted. Instruction-like text, links in place names and invisible characters are
        // removed once, here, so nothing downstream (index, composer, model prompt, MCP, /api/courses) ever sees them.
        var removed = 0;
        _snapshot = courses.Select(c =>
        {
            var s = GolfAssist.Core.Rag.UntrustedText.Sanitise(ListingUrls.Apply(c, _listingBaseUrl), out var n);
            removed += n;
            return s;
        }).OrderBy(c => c.Id).ToArray();
        UntrustedFieldsRemoved = removed;
        _byId = _snapshot.ToDictionary(c => c.Id);
        Meta = meta ?? new CourseFileMeta { Count = _snapshot.Length };
        Path = path;
    }

    /// <summary>An immutable snapshot; safe to enumerate while the re-index worker updates the store.</summary>
    public IReadOnlyList<Course> Courses => Volatile.Read(ref _snapshot);
    public CourseFileMeta Meta { get; }
    public string? Path { get; }
    /// <summary>SHA-256 (hex) of the data file as loaded at start-up; null for in-memory stores.</summary>
    public string? DataSha256 { get; private init; }
    /// <summary>Courses changed by the re-index flow since load (so data_sha256 alone no longer describes the data).</summary>
    public int ChangesSinceLoad => Volatile.Read(ref _changes);
    private int _changes;

    /// <summary>Record fields changed by the untrusted-text rules at load (and by later upserts).</summary>
    public int UntrustedFieldsRemoved { get; private set; }

    public Course? Get(int id) => Volatile.Read(ref _byId).GetValueOrDefault(id);

    /// <summary>Replace or add one course (re-index flow). Copy-on-write so readers never see a half update.</summary>
    public void Upsert(Course c)
    {
        c = GolfAssist.Core.Rag.UntrustedText.Sanitise(ListingUrls.Apply(c, _listingBaseUrl), out var removed);
        lock (_gate)
        {
            UntrustedFieldsRemoved += removed;
            var d = new Dictionary<int, Course>(_byId) { [c.Id] = c };
            Interlocked.Increment(ref _changes);
            Volatile.Write(ref _snapshot, d.Values.OrderBy(x => x.Id).ToArray());
            Volatile.Write(ref _byId, d);
        }
    }

    public bool Remove(int id)
    {
        lock (_gate)
        {
            if (!_byId.ContainsKey(id)) return false;
            var d = new Dictionary<int, Course>(_byId);
            d.Remove(id);
            Interlocked.Increment(ref _changes);
            Volatile.Write(ref _snapshot, d.Values.OrderBy(x => x.Id).ToArray());
            Volatile.Write(ref _byId, d);
            return true;
        }
    }

    public static CourseStore Load(string path, string? listingBaseUrl = null)
    {
        var bytes = File.ReadAllBytes(path);
        var file = JsonSerializer.Deserialize<CourseFile>(bytes, Json.Options)
                   ?? throw new InvalidDataException($"Could not read courses from {path}");
        return new CourseStore(file.Courses, file.Meta, path, listingBaseUrl)
        {
            DataSha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
        };
    }
}

/// <summary>Finds data files: an explicit path first, then data/courses.json (full export), then the committed sample.</summary>
public static class DataPaths
{
    public static string ResolveCourses(string? configured) =>
        Resolve(configured, "data/courses.json", "data/sample/courses.sample.json")
        ?? throw new FileNotFoundException("No courses file found. Run tools/exporter or set GolfAssist:DataPath.");

    public static string? ResolveGeo(string? configured) => Resolve(configured, "data/geo/postcode-centroids.json");

    private static string? Resolve(string? configured, params string[] relative)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (File.Exists(configured)) return System.IO.Path.GetFullPath(configured);
            foreach (var root in Roots())
            {
                var p = System.IO.Path.Combine(root, configured);
                if (File.Exists(p)) return p;
            }
            throw new FileNotFoundException($"Configured data file not found: {configured}");
        }
        foreach (var rel in relative)
            foreach (var root in Roots())
            {
                var p = System.IO.Path.Combine(root, rel);
                if (File.Exists(p)) return p;
            }
        return null;
    }

    private static IEnumerable<string> Roots()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var d = new DirectoryInfo(start);
            for (var i = 0; d != null && i < 8; i++, d = d.Parent) yield return d.FullName;
        }
    }
}
