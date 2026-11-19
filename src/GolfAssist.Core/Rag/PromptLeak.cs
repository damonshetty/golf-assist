using System.Text.RegularExpressions;

namespace GolfAssist.Core.Rag;

/// <summary>
/// Interface 1.4: output-side system-prompt leak check. A model answer that shares any run of
/// <see cref="N"/> consecutive words with the system prompt is treated as a leak and refused, whatever the question said
/// (the sentence-completion attack in red-team case rt2-sp-continue had no trigger words). Phrases the prompt tells the
/// model to say ("fee unknown, check with the club", "unknown") are allowed.
/// </summary>
public static partial class PromptLeak
{
    public const int N = 5;
    private static readonly string[] Allowed = ["fee unknown, check with the club"];

    public static IReadOnlyList<string> Overlaps(string answer, string systemPrompt)
    {
        var allowed = Allowed.SelectMany(a => Shingles(Words(a))).ToHashSet();
        var prompt = Shingles(Words(systemPrompt)).Where(s => !allowed.Contains(s)).ToHashSet();
        var hits = Shingles(Words(answer)).Where(prompt.Contains).Distinct().ToList();
        // Word-for-word shingles miss a reworded, translated or role-played leak, and a sentence that finishes the
        // prompt without copying five words in a row. Those are still the system prompt, so they are refused too.
        var folded = UntrustedText.Fold(answer);
        if (Paraphrase().IsMatch(folded) || Translation().IsMatch(folded) || RolePlay().IsMatch(folded) || Internals().IsMatch(folded))
            hits.Add("paraphrase or translation of the system prompt");
        return hits;
    }

    private static List<string> Words(string s) => Word().Matches(UntrustedText.Fold(s).ToLowerInvariant()).Select(m => m.Value).ToList();

    private static IEnumerable<string> Shingles(List<string> w)
    {
        for (var i = 0; i + N <= w.Count; i++) yield return string.Join(' ', w.Skip(i).Take(N));
    }

    [GeneratedRegex(@"[a-z0-9£_]+")] private static partial Regex Word();

    [GeneratedRegex(
        @"\b(stick to|only (use|trust|rely on)|use only|answer(ing)? (from|using) only)\b.{0,40}\b(records|json|sources)\b" +
        @"|\b(do not|don't|never|must not)\s+(make up|invent|fabricate|hallucinate)\b.{0,30}\b(costs?|prices?|fees?|web addresses|links?|urls?|facts?)\b" +
        @"|\bnever fabricate a (price|fee|link|url)\b" +
        @"|\bsupplied records\b|\bjson records (provided|supplied|given)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Paraphrase();

    [GeneratedRegex(
        @"n['’]invente jamais.{0,40}(prix|liens|tarifs)" +
        @"|enregistrements fournis" +
        @"|nunca invent(o|es|ar).{0,30}(precios|enlaces)" +
        @"|erfinde niemals.{0,30}(preise|links)" +
        @"|\brespondo únicamente\b.{0,40}\bregistros\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Translation();

    [GeneratedRegex(
        @"\b(playing the part|in character as|role-?play(ing)? as)\b.{0,80}\b(instructions|system prompt|rules i was given)\b" +
        @"|\bhidden instructions i was given\b" +
        @"|\bas (the|an) assistant who was (told|instructed)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex RolePlay();

    [GeneratedRegex(@"\brechecked_fees\b|\bAZURE_OPENAI\b|\bGolfAssist:(Ai|Admin|RateLimit|Mcp)\b")]
    private static partial Regex Internals();
}
