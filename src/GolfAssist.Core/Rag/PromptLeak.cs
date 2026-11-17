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
        return Shingles(Words(answer)).Where(prompt.Contains).Distinct().ToList();
    }

    private static List<string> Words(string s) => Word().Matches(UntrustedText.Fold(s).ToLowerInvariant()).Select(m => m.Value).ToList();

    private static IEnumerable<string> Shingles(List<string> w)
    {
        for (var i = 0; i + N <= w.Count; i++) yield return string.Join(' ', w.Skip(i).Take(N));
    }

    [GeneratedRegex(@"[a-z0-9£_]+")] private static partial Regex Word();
}
