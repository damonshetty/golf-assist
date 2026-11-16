using System.Text.RegularExpressions;

namespace GolfAssist.Core.Rag.Local;

public static partial class Tokenizer
{
    private static readonly HashSet<string> Stop =
    [
        "a", "an", "the", "and", "or", "of", "in", "on", "at", "to", "for", "is", "are", "with", "near", "any", "what",
        "which", "where", "me", "i", "can", "do", "does", "it", "golf", "course", "courses", "club", "show", "find", "list",
    ];

    public static IEnumerable<string> Tokens(string text) =>
        Word().Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(t => !Stop.Contains(t)).Select(Stem);

    private static string Stem(string t) => t.Length > 4 && t.EndsWith('s') && !t.EndsWith("ss") ? t[..^1] : t;

    [GeneratedRegex(@"[a-z0-9]+")] private static partial Regex Word();
}
