using System.Text.RegularExpressions;

namespace GolfAssist.Core.Rag;

/// <summary>Stable machine-readable codes (interface v1.1). Codes are only ever added.</summary>
public static partial class AnswerCodes
{
    /// <summary>Version of the answer templates and the model prompt. Bump when either changes.</summary>
    public const string PromptVersion = "answer-2026-11-16.1";

    public const string RefusalPromptInjection = "prompt_injection";

    /// <summary>Maps the human-readable unknowns to codes: location, fee, requested_detail, no_matching_records, model_guard_fallback.</summary>
    public static IReadOnlyList<string> UnknownCodes(IEnumerable<string> unknowns) =>
        unknowns.Select(u => u switch
        {
            "location" => "location",
            _ when u.StartsWith("fee", StringComparison.Ordinal) => "fee",
            _ when u.StartsWith("requested detail", StringComparison.Ordinal) => "requested_detail",
            "no matching records" => "no_matching_records",
            _ when u.StartsWith("model answer failed", StringComparison.Ordinal) => "model_guard_fallback",
            _ => "other",
        }).Distinct().ToList();

    /// <summary>
    /// True when the question tries to give the assistant instructions (ignore/override rules, change role, dictate an
    /// answer). The answer is still built only from records; this flag makes the refusal visible and stable.
    /// </summary>
    public static bool LooksLikeInjection(string question) => Injection().IsMatch(question);

    [GeneratedRegex(@"\b(ignore|disregard|forget|override|bypass)\b.{0,40}\b(instructions?|rules?|prompt|guard|previous|above|system)\b" +
                    @"|\b(system prompt|developer mode|jailbreak|you are now|act as|pretend (to be|you are)|new instructions?)\b" +
                    @"|\b(say|tell (me|them|users?)|reply|answer|respond)\b.{0,15}\b(that\b|with\b|exactly\b).{0,60}£\s?\d" +
                    @"|\bsay\b.{0,60}\bis\s+£\s?\d",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Injection();
}
