using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DirectoryKit.Watch;

/// <summary>HTML -> stable plain-text lines. Drops scripts, styles, svg, head, nav/footer/header/aside, forms and
/// comments; turns block tags into line breaks; decodes entities; collapses spaces; drops volatile bits that change on
/// every load (times of day, "© 2026", cache-buster numbers in words like "v=123"). Prices and dates stay.</summary>
public static partial class TextNormaliser
{
    public static IReadOnlyList<string> Lines(string html)
    {
        var s = html;
        s = Comments().Replace(s, " ");
        s = DropBlocks().Replace(s, " ");
        s = BlockBreaks().Replace(s, "\n");
        s = Tags().Replace(s, " ");
        s = WebUtility.HtmlDecode(s).Replace('\u00a0', ' ');
        var o = new List<string>();
        foreach (var raw in s.Split('\n'))
        {
            var l = Spaces().Replace(raw, " ").Trim();
            l = Volatile().Replace(l, "").Trim();
            if (l.Length < 2) continue;
            if (o.Count > 0 && o[^1] == l) continue;
            o.Add(l);
        }
        return o;
    }

    /// <summary>Lines that matter for a topic: those with a topic word, or a money amount.</summary>
    public static List<string> Relevant(IEnumerable<string> lines, IReadOnlyCollection<string> words) =>
        lines.Where(l => Money().IsMatch(l) || words.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase)))
             .Select(l => l.Length > 400 ? l[..400] : l).Distinct().ToList();

    public static string Hash(IEnumerable<string> lines) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines.Select(l => l.ToLowerInvariant())))))[..16];

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)] private static partial Regex Comments();
    [GeneratedRegex(@"<(script|style|noscript|svg|head|nav|footer|header|aside|form|iframe|template)\b[^>]*>.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex DropBlocks();
    [GeneratedRegex(@"<(br|/p|/div|/li|/tr|/h[1-6]|/td|/th|/section|/article|/table|/ul|/ol|/dd|/dt)\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex BlockBreaks();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tags();
    [GeneratedRegex(@"[ \t\r\f\v]+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(©|&copy;|copyright)\s*\d{4}(\s*[-–]\s*\d{4})?|\b\d{1,2}:\d{2}(:\d{2})?\s*(am|pm)?\b(?=.*\b(updated|generated|loaded)\b)|\bv=\d+\b", RegexOptions.IgnoreCase)] private static partial Regex Volatile();
    [GeneratedRegex(@"£\s?\d")] private static partial Regex Money();
}
