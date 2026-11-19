namespace GolfAssist.Mcp;

/// <summary>
/// Shared by the stdio server and HTTP /mcp. A fixed window of tool calls so a stuck client cannot hammer the tools.
/// The HTTP host also applies the per-IP and global limits. This one covers stdio, which has no IP.
/// </summary>
public sealed class McpCallBudget(int perMinute)
{
    private readonly object _gate = new();
    private long _start;
    private int _count;
    public int PerMinute { get; } = Math.Max(1, perMinute);

    public void Ensure()
    {
        lock (_gate)
        {
            var now = Environment.TickCount64;
            if (_start == 0 || now - _start >= 60_000) { _start = now; _count = 0; }
            if (_count >= PerMinute)
            {
                var left = (int)Math.Ceiling((60_000 - (now - _start)) / 1000.0);
                throw new InvalidOperationException($"Rate limit reached for MCP tools. Try again in {Math.Max(1, left)} seconds.");
            }
            _count++;
        }
    }
}

/// <summary>Rejects tool arguments that are not a real search. The message names the first problem.</summary>
public static class McpInput
{
    public static readonly string[] CourseTypes =
        ["golf", "links", "parkland", "heathland", "par3", "par_3", "pitch_and_putt", "driving_range", "range", "footgolf", "adventure", "crazy", "mini", "any", "all"];

    public static readonly string[] Sorts = ["distance", "fee", "name"];

    public static void CheckSearch(string? location, double radiusMiles, int? holes, decimal? maxFee, string? courseType, string? sort, int limit)
    {
        if (holes is not (null or 9 or 18)) throw new ArgumentException("holes must be 9 or 18.");
        if (radiusMiles is < 0.5 or > 100) throw new ArgumentException("radius_miles must be between 0.5 and 100.");
        if (maxFee is < 0) throw new ArgumentException("max_fee must be zero or more.");
        if (limit is < 1 or > 50) throw new ArgumentException("limit must be from 1 to 50.");
        if (location is { Length: > 60 }) throw new ArgumentException("location is too long (60 characters).");
        if (courseType != null && !CourseTypes.Contains(courseType.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_')))
            throw new ArgumentException("course_type must be golf, links, parkland, heathland, par3, driving_range, footgolf, adventure or any.");
        if (sort != null && !Sorts.Contains(sort.Trim().ToLowerInvariant()))
            throw new ArgumentException("sort must be distance, fee or name.");
    }

    public static void CheckQuestion(string? question, string? mode)
    {
        if (string.IsNullOrWhiteSpace(question)) throw new ArgumentException("question is required.");
        if (question.Length > 300) throw new ArgumentException("question must be 300 characters or fewer.");
        if (mode is not (null or "" or "no-llm" or "grounded" or "llm")) throw new ArgumentException("mode must be no-llm, grounded or llm.");
    }

    public static void CheckId(int id)
    {
        if (id <= 0) throw new ArgumentException("id must be a positive course id from search_courses.");
    }
}
