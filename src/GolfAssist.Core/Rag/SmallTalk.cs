using System.Text;
using System.Text.RegularExpressions;

namespace GolfAssist.Core.Rag;

/// <summary>
/// Deterministic greeting and small-talk replies. Runs before retrieval and the model so
/// a short "Hi" is not answered as Unknown and does not incur a model call.
/// Only whole, short messages match; "hi, green fee at Formby?" still goes to search.
/// </summary>
public static partial class SmallTalk
{
    public const int MaxLength = 60;

    public enum Kind { None, Greeting, Thanks, Help }

    public static readonly IReadOnlyList<string> Suggestions =
    [
        "Good value clubs in Cheshire",
        "What is the green fee at Formby Golf Club?",
        "9-hole courses in Cheshire",
        "Which clubs in Merseyside have a re-checked green fee?",
    ];

    public const string GreetingAnswer =
        "Hi! I can help you find golf courses we've checked: green fees, visitor access, holes and courses by area. Try one of these:";

    public const string ThanksAnswer = "You're welcome! If you have another question, try one of these:";

    public const string HelpAnswer =
        "I can help you find golf courses we've checked: green fees, visitor access, holes and courses by area. Try one of these:";

    public sealed record Reply(Kind Kind, string Answer, IReadOnlyList<string> Suggestions);

    public static bool TryReply(string? question, out Reply reply)
    {
        var kind = Classify(question);
        reply = kind switch
        {
            Kind.Greeting => new Reply(kind, GreetingAnswer, Suggestions),
            Kind.Thanks => new Reply(kind, ThanksAnswer, Suggestions),
            Kind.Help => new Reply(kind, HelpAnswer, Suggestions),
            _ => new Reply(Kind.None, "", []),
        };
        return kind != Kind.None;
    }

    public static Kind Classify(string? question)
    {
        if (string.IsNullOrWhiteSpace(question)) return Kind.None;
        var raw = question.Trim();
        if (raw.Length > MaxLength) return Kind.None;
        if (OnlyQuestionMarks(raw)) return Kind.Help;
        var n = Normalize(raw);
        if (n.Length == 0) return Kind.None;
        if (Thanks().IsMatch(n)) return Kind.Thanks;
        if (Help().IsMatch(n)) return Kind.Help;
        if (Greeting().IsMatch(n)) return Kind.Greeting;
        return Kind.None;
    }

    internal static string Normalize(string s)
    {
        var folded = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(folded.Length);
        var lastSpace = true;
        foreach (var c in folded)
        {
            if (char.IsLetter(c))
            {
                sb.Append(c);
                lastSpace = false;
            }
            else if (char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c))
            {
                if (!lastSpace)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
            }
            else
            {
                // Keep digits and other characters so "hi 2" is not treated as a greeting.
                if (!lastSpace)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
                sb.Append(c);
                lastSpace = false;
            }
        }
        return sb.ToString().Trim();
    }

    private static bool OnlyQuestionMarks(string s)
    {
        var any = false;
        foreach (var c in s)
        {
            if (c == '?') { any = true; continue; }
            if (char.IsWhiteSpace(c) || char.IsPunctuation(c)) continue;
            return false;
        }
        return any;
    }

    [GeneratedRegex(@"^(hi|hello|hey|hiya|howdy|good (morning|afternoon|evening|day))( there)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Greeting();

    [GeneratedRegex(@"^(thanks|thank you|thankyou|thx|ta|cheers)( (a lot|so much|very much|mate))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Thanks();

    [GeneratedRegex(@"^(help|please help|can you help( me)?|what can you do|what do you do|how does this work|what can you help with|how can you help( me)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex Help();
}
