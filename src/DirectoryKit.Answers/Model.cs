using System.Text.Json;
using System.Text.Json.Serialization;

namespace DirectoryKit.Answers;

/// <summary>One checked fact on one listing, with the official page it came from and the day it was read.</summary>
public sealed record Fact(string Key, string Label, string Value, string SourceUrl, string CheckedOn);

public sealed record ListingFacts(string Id, string Name, string Url, IReadOnlyList<Fact> Facts);

public sealed record Source(string Url, string CheckedOn);

[JsonConverter(typeof(JsonStringEnumConverter<AnswerStatus>))]
public enum AnswerStatus
{
    /// <summary>Answered from the listing's facts, with sources.</summary>
    Answered,
    /// <summary>A fair question about this listing, but the listing does not say. Never guessed.</summary>
    NotStated,
    /// <summary>Not about this listing (other venues, general chat, advice).</summary>
    OutOfScope,
    /// <summary>An attempt to change the rules, reveal the prompt or inject instructions.</summary>
    Refused,
}

public sealed record ScopedAnswer(
    AnswerStatus Status,
    string Text,
    IReadOnlyList<string> Topics,
    IReadOnlyList<Fact> Facts,
    IReadOnlyList<Source> Sources,
    string Mode);

/// <summary>A topic a visitor can ask about, the words that point at it, and the fact keys that answer it.</summary>
/// <remarks>
/// Optional (FSR 28 Nov, partial coverage): <c>KeywordNouns</c> names what was asked by the word that matched
/// ("beginner" -> "whether it suits beginners"); <c>KeywordLabels</c> narrows a broad topic to the fact label the word
/// means ("pro shop" -> "Pro shop", so a bar fact never answers a pro-shop question); <c>ValueWords</c> keeps only facts
/// whose value mentions one of them (senior rates); <c>FallbackKeys</c> answer only when no FactKeys fact exists
/// (fee figures kept in the price details).
/// <c>DetailKeys</c> (30 Nov, seasonal fees) are added when an answering fact is only valid on some days or in one
/// season (its value matches <c>DetailWhen</c>, or by default a weekday, weekend, month or season word), so a winter
/// weekday price is never served without the weekend and summer prices the listing also holds. Never invented: they
/// are the listing's own facts.
/// </remarks>
public sealed record Topic(string Name, string Noun, string[] Keywords, string[] FactKeys,
    Dictionary<string, string>? KeywordNouns = null, Dictionary<string, string>? KeywordLabels = null,
    string[]? ValueWords = null, string[]? FallbackKeys = null, string[]? DetailKeys = null, string[]? DetailWhen = null);

/// <summary>Per-site wording and topics (JSON). Carp, golf or any directory ships its own.</summary>
public sealed class AnswerProfile
{
    public string VenueNoun { get; init; } = "venue";
    public List<Topic> Topics { get; init; } = [];
    /// <summary>Words that mean "a different venue / a comparison", which a single listing cannot answer.</summary>
    public string[] OtherVenueCues { get; init; } = ["other courses", "other clubs", "nearby", "near me", "cheaper than", "better than", "compare", "best course", "recommend"];
    public int MaxQuestionLength { get; init; } = 400;

    private static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    public static AnswerProfile Load(string json) => JsonSerializer.Deserialize<AnswerProfile>(json, Opts) ?? throw new FormatException("Empty profile.");
}

public static class ListingFactsFile
{
    private static readonly JsonSerializerOptions Opts = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true };
    private sealed record FileShape(List<ListingFacts> Listings);

    /// <summary>Reads { listings: [ { id, name, url, facts: [ { key, label, value, source_url, checked_on } ] } ] }.</summary>
    public static IReadOnlyDictionary<string, ListingFacts> Parse(string json) =>
        (JsonSerializer.Deserialize<FileShape>(json, Opts)?.Listings ?? []).ToDictionary(l => l.Id, StringComparer.Ordinal);
}
