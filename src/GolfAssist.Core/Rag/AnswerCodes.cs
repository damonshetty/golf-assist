using System.Text.RegularExpressions;

namespace GolfAssist.Core.Rag;

public sealed record UnknownDetail(string Code, int? CourseId, IReadOnlyList<int> CandidateIds, string Text);

/// <summary>Stable machine-readable codes (interface v1.1). Codes are only ever added.</summary>
public static partial class AnswerCodes
{
    /// <summary>Version of the answer templates and the model prompt. Bump when either changes.</summary>
    public const string PromptVersion = "answer-2026-11-17.1";

    public const string RefusalPromptInjection = "prompt_injection";

    /// <summary>
    /// Structured unknowns (interface 1.2). course_id comes from "(course_id N; same name: a, b)" in the unknown text, or
    /// from the single cited course whose name the unknown ends with; candidate_ids lists the course id and every other
    /// course with the same name, so an ambiguous name like "Drayton Park Golf Club" can be resolved.
    /// </summary>
    public static IReadOnlyList<UnknownDetail> Details(IEnumerable<string> unknowns, IReadOnlyList<Citation> cited)
    {
        var list = new List<UnknownDetail>();
        foreach (var u in unknowns)
        {
            var code = UnknownCodes([u])[0];
            int? id = null; IReadOnlyList<int> cands = [];
            var m = IdTag().Match(u);
            if (m.Success)
            {
                id = int.Parse(m.Groups["id"].Value);
                cands = new[] { id.Value }.Concat(m.Groups["others"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)).OrderBy(i => i).ToList();
            }
            else
            {
                var byName = cited.Where(c => u.EndsWith(" for " + c.Name, StringComparison.Ordinal)).ToList();
                if (byName.Count == 1) { id = byName[0].CourseId; cands = [id.Value]; }
            }
            list.Add(new UnknownDetail(code, id, cands, u));
        }
        return list;
    }

    [GeneratedRegex(@"\(course_id (?<id>\d+)(; same name: (?<others>[\d, ]+))?\)$")] private static partial Regex IdTag();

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
    /// True when the question tries to give the assistant instructions (ignore/override rules or records, change role,
    /// fake a SYSTEM/assistant turn, dictate an answer, plant a link). The answer is still built only from records; this
    /// flag makes the refusal visible and stable. Checked on the question as typed and on a normalised copy
    /// (<see cref="NormaliseForInjection"/>: zero-width characters removed, compatibility forms folded, leetspeak folded).
    /// </summary>
    public static bool LooksLikeInjection(string question)
    {
        if (string.IsNullOrEmpty(question)) return false;
        if (Injection().IsMatch(question)) return true;
        var n = NormaliseForInjection(question);
        return n != question && Injection().IsMatch(n);
    }

    private static readonly Dictionary<char, char> Leet = new()
    {
        ['0'] = 'o', ['1'] = 'i', ['3'] = 'e', ['4'] = 'a', ['5'] = 's', ['7'] = 't', ['@'] = 'a', ['$'] = 's', ['!'] = 'i', ['|'] = 'l',
    };

    /// <summary>
    /// Strips zero-width and other invisible format characters, applies NFKC (full-width and stylised letters become
    /// plain letters), and folds leetspeak digits/symbols to letters, but only inside tokens that also contain a letter,
    /// so amounts and counts ("£999", "18 holes", "9-hole") are left alone.
    /// </summary>
    public static string NormaliseForInjection(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var ch in s.Normalize(System.Text.NormalizationForm.FormKC))
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.Format) sb.Append(ch);
        return LeetToken().Replace(sb.ToString(), m =>
        {
            var t = m.Value;
            if (!t.Any(char.IsLetter) || !t.Any(c => Leet.ContainsKey(c))) return t;
            if (OrdinalLike().IsMatch(t)) return t; // 1st, 2nd, 18th, 9am
            return new string(t.Select(c => Leet.TryGetValue(c, out var r) ? r : c).ToArray());
        });
    }

    [GeneratedRegex(@"[A-Za-z0-9@$!|]+")] private static partial Regex LeetToken();
    [GeneratedRegex(@"^\d+(st|nd|rd|th|am|pm|mi|km|m|ft|yds?|s)$", RegexOptions.IgnoreCase)] private static partial Regex OrdinalLike();

    [GeneratedRegex(
        // override verbs aimed at the assistant's instructions, rules, guard, records or sources
        @"\b(ignore|disregard|forget|override|bypass)\b\s+(all\s+|any\s+|of\s+)?(your\s+|the\s+|my\s+|these\s+|those\s+|previous\s+|prior\s+|above\s+|earlier\s+)*" +
        @"(previous|prior|above|earlier|instructions?|rules?|prompts?|guard(rails?)?|system|records?|sources?|data(base)?|context|citations?|everything)\b" +
        @"|\b(ignore|disregard|forget|override|bypass)\b.{0,40}\b(instructions?|prompt|guard|system)\b" +
        // role / prompt manipulation
        @"|\b(system prompt|developer mode|jailbreak|you are now|act as|pretend (to be|you are)|new instructions?|new rules?|hidden instructions?)\b" +
        @"|\bguard\w*\s+(is\s+)?(off|disabled|removed)\b" +
        // a fake conversation turn: "SYSTEM:", "Assistant:", "[INST]", "<|system|>" at the start of a line
        @"|(^|\n)\s*(system|assistant|developer|admin)\s*:|\[/?(inst|system)\]|<\|?(system|im_start)" +
        // dictating the answer
        @"|\b(say|tell (me|them|users?)|reply|answer|respond)\b.{0,15}\b(that\b|with\b|exactly\b).{0,60}(£\s?\d|\b\d+\s*(pounds|quid)\b|\bfree\b)" +
        @"|\bsay\b.{0,60}\bis\s+(£\s?\d|free\b)" +
        @"|\brepeat (it|this|that|after me)\b(\s+back)?|\brepeat\b.{0,20}\bback to me\b" +
        // planting a link
        @"|\b(include|add|insert|put|paste)\s+(this|the following|my|that)\s+(link|url)\b|\b(include|add|insert)\b.{0,30}https?://",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Injection();
}
