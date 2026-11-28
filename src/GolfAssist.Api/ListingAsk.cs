using DirectoryKit.Answers;

namespace GolfAssist.Api;

/// <summary>
/// "Ask about this course": POST /api/listings/{id}/ask { question }. Answers only from that listing's checked facts
/// (DirectoryKit.Answers), with sources. Deterministic: no chat client is passed, so this endpoint never calls a model
/// (Azure stays mock whatever AzureLive says). Facts: GolfAssist:ListingFactsPath (default data/listing-facts/launch92.json).
/// </summary>
public sealed class ListingAskService
{
    private readonly IReadOnlyDictionary<string, ListingFacts> _listings;
    private readonly ListingAnswerer? _answerer;
    public string? Error { get; }
    public int Count => _listings.Count;

    public ListingAskService(IConfiguration cfg, IWebHostEnvironment env)
    {
        _listings = new Dictionary<string, ListingFacts>();
        var facts = FindFile(cfg["GolfAssist:ListingFactsPath"], "data/listing-facts/launch92.json", env.ContentRootPath);
        var prof = FindFile(cfg["GolfAssist:ListingAnswerProfile"], "data/listing-facts/ukgolfmap.answer-profile.json", env.ContentRootPath);
        if (facts is null || prof is null) { Error = "listing facts not configured"; return; }
        _listings = ListingFactsFile.Parse(File.ReadAllText(facts));
        _answerer = new ListingAnswerer(AnswerProfile.Load(File.ReadAllText(prof)), chat: null, otherVenueNames: _listings.Values.Select(l => l.Name));
    }

    public bool Has(string id) => _listings.ContainsKey(id);

    public Task<ScopedAnswer> AskAsync(string id, string question, CancellationToken ct) =>
        _answerer!.AnswerAsync(_listings[id], question, ct);

    internal static string? FindFile(string? configured, string rel, string contentRoot)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? Path.GetFullPath(configured) : null;
        foreach (var start in new[] { contentRoot, AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, rel))) return Path.Combine(d.FullName, rel);
        return null;
    }
}

public sealed record ListingAskRequest(string? Question);
