using System.Net;
using System.Text.RegularExpressions;

namespace GolfAssist.Core.FactCheck;

/// <summary>Turns an HTML page into readable lines (tables, list items and headings become their own lines).</summary>
public static partial class PageText
{
    public static IReadOnlyList<string> Lines(string html)
    {
        // Hidden, comment and script text is not evidence. display:none, the hidden attribute, visibility:hidden
        // and aria-hidden are removed before any line is quoted (poisoned course pages are untrusted).
        var s = HiddenBlock().Replace(html, " ");
        s = Comments().Replace(s, " ");
        s = Scripts().Replace(s, " ");
        s = AnyWs().Replace(s, " ");
        s = Breaks().Replace(s, "\n");
        s = Cells().Replace(s, " | ");
        s = Tags().Replace(s, " ");
        s = WebUtility.HtmlDecode(s).Replace('\u00a0', ' ');
        return s.Split('\n').Select(l => Pipes().Replace(Space().Replace(l, " "), " | ").Trim().Trim('|').Trim())
            .Where(l => l.Length > 0).ToList();
    }

    public static string Normalise(string s) => Space().Replace(WebUtility.HtmlDecode(s).Replace('\u00a0', ' '), " ").Trim();

    [GeneratedRegex(@"<(div|span|p|section|aside|li|tr|td|font)\b[^>]*\b(hidden|aria-hidden\s*=\s*[""']true[""']|style\s*=\s*[""'][^""']*(?:display\s*:\s*none|visibility\s*:\s*hidden)[^""']*[""'])[^>]*>.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex HiddenBlock();
    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)] private static partial Regex Comments();
    [GeneratedRegex(@"<(script|style|noscript|svg|head|template)\b[^>]*>.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex Scripts();
    [GeneratedRegex(@"<\s*(br|/p|/div|/li|/tr|/h[1-6]|/section|/article|/table|/ul|/ol|/dt|/dd|p|li|tr|h[1-6]|table)\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Breaks();
    [GeneratedRegex(@"<\s*/(td|th)\s*>", RegexOptions.IgnoreCase)] private static partial Regex Cells();
    [GeneratedRegex(@"(\s*\|\s*)+")] private static partial Regex Pipes();
    // A tag, reading quoted attribute values whole (so target="<em>blank" does not end the tag early); falls back to the
    // plain form when a quote is unbalanced. Interface 1.3.1.
    [GeneratedRegex(@"<(?:[^>""']|""[^""]{0,500}""|'[^']{0,500}')+>|<[^>]+>")] private static partial Regex Tags();
    [GeneratedRegex(@"[ \t\r\f\v]+")] private static partial Regex Space();
    [GeneratedRegex(@"\s+")] private static partial Regex AnyWs();
}
