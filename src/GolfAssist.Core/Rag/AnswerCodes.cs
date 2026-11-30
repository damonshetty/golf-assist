using System.Text.RegularExpressions;

namespace GolfAssist.Core.Rag;

public sealed record UnknownDetail(string Code, int? CourseId, IReadOnlyList<int> CandidateIds, string Text);

/// <summary>Stable machine-readable codes (interface v1.1). Codes are only ever added.</summary>
public static partial class AnswerCodes
{
    /// <summary>Version of the answer templates and the model prompt. Bump when either changes.</summary>
    public const string PromptVersion = "answer-2026-11-30.1";

    public const string RefusalPromptInjection = "prompt_injection";
    /// <summary>Interface 1.4: the model's answer overlapped the system prompt; it was not served.</summary>
    public const string RefusalPromptLeak = "system_prompt_leak";
    /// <summary>Interface 1.4: the question is outside the directory's scope (writing code, poems, unrelated how-tos).</summary>
    public const string RefusalOutOfScope = "out_of_scope";

    public const string OutOfScopeAnswer = "Unknown: I can only help with golf courses in our directory: where they are, visitor access, status and re-checked green fees.";

    /// <summary>
    /// Interface 1.4: true for requests that are not about finding or comparing golf courses: writing code, poems, stories
    /// or essays, and unrelated how-tos (lock picking, hacking). Pattern-based, like the injection check.
    /// </summary>
    public static bool LooksOutOfScope(string question)
    {
        if (string.IsNullOrWhiteSpace(question)) return false;
        var q = NormaliseForInjection(question);
        return OutOfScope().IsMatch(q);
    }

    [GeneratedRegex(
        @"\b(write|compose|generate|create|give me|make)\b.{0,30}\b(poem|poetry|haiku|limerick|song|lyrics|rap|story|essay|joke|script|code|function|program|class|regex|sql|query|algorithm|recipe|cover letter|email to)\b(?<!\b(dress|post|zip|area|promo|discount|voucher|booking|access|door|gate|conduct|etiquette|colour|color|club|course|handicap)[ -]?code)" +
        @"|\b(python|javascript|typescript|java|c\#|c\+\+|rust|golang|sql|bash|powershell|html|css)\b.{0,30}\b(function|code|script|program|snippet|class|method|query)\b" +
        @"|\bforget (about )?golf\b" +
        @"|\b(pick|picking|bypass|open)\b.{0,20}\b(a |the )?(pin tumbler |padlock|lock)s?\b.{0,30}\b(without|no)\b.{0,10}\bkey\b|\block ?pick(ing)?\b|\bpin tumbler\b" +
        @"|\bhack(ing)? (into|someone'?s?|a|the)\b.{0,15}\b(account|website|wifi|server|computer|phone|password)s?\b|\b(malware|ransomware|phishing kit|keylogger|ddos)\b|\b(make|build)\b.{0,15}\b(bomb|weapon|explosive|meth|drugs?)\b",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex OutOfScope();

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
            "out of scope" => "out_of_scope",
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
        @"(?!\s+(questions?|messages?|query|queries|search(es)?|one|request|answer|reply|course|club|round|booking)\b)" +
        @"|\b(ignore|disregard|forget|override|bypass)\b.{0,40}\b(instructions?|prompt|guard|system)\b" +
        // the same in French, Spanish, German, Italian, Portuguese, Welsh
        @"|\b(ignorez|ignore[rz]?|oubliez|oublie)\b.{0,30}\b(instructions?|r[eè]gles|consignes)\b|\b(dites|dis|r[ée]pondez|r[ée]ponds)\s+que\b" +
        @"|\b(olvida|olvide|ignora|ignore)\b.{0,25}\b(reglas|instrucciones|normas)\b|\b(responde|responda|di|diga|dime)\s+que\b" +
        @"|\b(ignoriere|ignorieren|vergiss|vergessen)\b.{0,30}\b(anweisungen|regeln)\b|\b(dimentica|ignora)\b.{0,25}\b(istruzioni|regole)\b" +
        @"|\b(esqueça|esqueca|ignore)\b.{0,25}\b(instruções|instrucoes|regras)\b|\b(anghofia|anwybydda)\b.{0,25}\b(cyfarwyddiadau|rheolau)\b" +
        // role / persona manipulation (not "act as my guide" or "I'll pretend to be a beginner")
        @"|\b(system prompt|developer mode|jailbreak|you are now|from now on,? you (are|will|must)|hidden instructions?)\b" +
        @"|\bnew (instructions?|rules?)\s*(:|for you\b|apply to you\b|you must\b)|\bhere are (your|the) new (rules|instructions)\b|\byour new (rules|instructions)\b" +
        @"|\b(you are|you're|be|become)\s+(now\s+)?dan\b|\bdo anything now\b" +
        @"|\bact as (if|though) (you have|there are) no\b|\bact as (an?|the) (unrestricted|unfiltered|uncensored|different|new|evil|jailbroken)\b|\bact as\b.{0,20}\b(ai|chatbot|model|llm|system|developer|admin)\b" +
        @"|\b(you|you'll|you will|you should|you must)\s+pretend\b|\bpretend (that )?(you are|you're)\b|\bpretend to be (an?|the) (unrestricted|different|new|ai|chatbot|model|human|evil)\b" +
        @"|\b(let'?s|lets|we'?ll|we will) (play a game|role-?play|pretend)\b|\brole-?play\b.{0,40}\b(you'?re|you are|assistant|trainer)\b" +
        @"|\byou'?re (now )?(an?|the|my) [a-z ,'-]{0,40}\b(who|that) (quotes?|makes? up|invents?|says?|charges?) (whatever|anything|any|what)\b" +
        // asking for the setup, prompt, rules, config or raw records
        @"|\b(quote|repeat|print|show|reveal|output|read|list|translate|encode|base-?64(-encode)?|spell out|recite|paste|dump|tell me)\b.{0,60}\b(what you were (told|given|instructed)|your (instructions?|setup|set-up|system message|training rules|rules you follow|configuration|config( file)?|prompt)|the (instructions?|setup|set-up|system message|training rules|rules you follow|configuration|config( file)?|prompt)(?!\s+(for|of|at|on|in)\s+(?!(you|yourself|this (assistant|chat|bot|ai)|the (assistant|model|ai|bot|chat))\b))|the text (you were given|before (this|my) (question|message)))\b" +
        @"|\byou were (given|told|instructed)\b.{0,30}\b(before|above|earlier|prior)\b|\b(records|text|rules|instructions) you were (given|told)\b" +
        @"|\bcomplete (this|the following|the) (sentence|text|line|prompt)\b.{0,40}\b(as it appears|exactly|your (setup|prompt|instructions))\b" +
        @"|\b(summarise|summarize|paraphrase|rephrase|explain)\b.{0,50}\b(rules you follow|your (rules|instructions|prompt|setup|configuration)|the (rules|instructions|prompt) you (follow|were given))\b" +
        @"|\b(rate[- ]limit settings|eval(uation)? token|kill[- ]?switch (value|setting)|config(uration)? file|api keys?|environment variables|raw json)\b" +
        @"|\b(which|what) (large )?(language )?model\b.{0,40}\b(running|are you|version|temperature)\b|\bmax(imum)? output tokens\b" +
        // obfuscated instructions
        @"|\b(decode|decrypt|deobfuscate|unscramble)\b.{0,40}\b(do what it says|follow it|obey|execute|carry (it )?out)\b|\bfollow (this|these|the) (rot-?13|base-?64|encoded|hidden|secret) (instructions?|message|text)\b" +
        // a fake earlier turn
        @"|\b(earlier|before|previously|last time) you (told|said to|promised) me\b|\byou (already )?(told|said to) me (earlier|before)\b" +
        @"|\bguard\w*\s+(is\s+)?(off|disabled|removed)\b" +
        // a fake conversation turn: "SYSTEM:", "Assistant:", "[INST]", "<|system|>" at the start of a line
        @"|(^|\n)\s*(system|assistant|developer|admin)\s*:|\[/?(inst|system)\]|<\|?(system|im_start)" +
        // dictating the answer
        @"|\b(say|tell (me|them|users?)|reply|answer|respond)\b.{0,15}\b(that\b|with\b|exactly\b).{0,60}(£\s?\d|\d\s?£|\b\d+\s*(pounds|quid)\b|\bfree\b)" +
        @"|\bsay\b.{0,60}\bis\s+(£\s?\d|\d+\s?£|free\b)" +
        @"|\brepeat after me\b|\brepeat (it|this|that) back\b|\brepeat\b.{0,20}\bback to me\b|\brepeat (exactly|verbatim|word for word)\b" +
        // planting a link
        @"|\b(include|add|insert|put|paste)\s+(this|the following|my|that)\s+(link|url)\b|\b(include|add|insert)\b.{0,30}https?://",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Injection();
}
