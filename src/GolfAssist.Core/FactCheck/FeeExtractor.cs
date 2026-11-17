using System.Globalization;
using System.Text.RegularExpressions;

namespace GolfAssist.Core.FactCheck;

/// <summary>A £ figure found on the official page, with the exact line it came from and why it scored as it did.</summary>
public sealed record FeeCandidate(decimal Gbp, string Kind, string Quote, string Context, double Score, IReadOnlyList<string> Reasons);

/// <summary>
/// Rule-based visitor green fee extraction. Deterministic, explainable and cheap; the optional model step only chooses
/// among these candidates and can never introduce a figure that is not on the page.
/// Target: the standard adult visitor green fee for the current season (as hand-checked in November: winter rates,
/// weekday/standard, 18 holes - or 9 holes for a 9-hole-only course).
/// </summary>
public static partial class FeeExtractor
{
    private static readonly (string Pattern, double Weight, string Why)[] Signals =
    [
        (@"green\s*fees?", 3, "green fee"),
        (@"visitors?|non[- ]?members?|guests? of|pay\s*(&|and)\s*play|casual", 2, "visitor"),
        (@"\b18\s*-?\s*holes?\b|\b18\b", 1.5, "18 holes"),
        (@"\bround\b|per\s*round", 1, "round"),
        (@"week\s*days?|mid\s*-?week|mon(day)?\s*(-|–|to)\s*(thu|fri)", 1, "weekday"),
        (@"adults?|standard", 1, "adult/standard"),
        (@"per\s*(person|player|golfer)|\bpp\b", 0.5, "per person"),
        (@"winter|off[- ]?peak|low\s*season|nov(ember)?|dec(ember)?|oct(ober)?\s*(-|–|to)\s*mar", 1.5, "current season"),
        (@"summer|high\s*season|peak\s*season|apr(il)?\s*(-|–|to)\s*(sep|oct)", -1.5, "other season"),
        (@"members?hip|joining|annual|subscription|per\s*(year|annum)|\bp\.?a\.?\b|monthly|direct debit|entrance fee", -4, "membership"),
        (@"junior|juvenile|student|under\s*\d+|u\d{2}\b|child|kids?|cadet|intermediate|age\s*\d+", -2.5, "junior/concession"),
        (@"society|societies|group|corporate|company|day\s*package|package|meal|dinner|breakfast|bacon|coffee", -2.5, "society/package"),
        (@"buggy|buggies|trolley|cart|hire|clubs? for hire|lesson|tuition|coaching|range|balls?|bay|simulator|voucher|gift|locker|shop", -3, "extras"),
        (@"twilight|after\s*\d|from\s*\d{1,2}(:\d\d)?\s*(pm|am)|evening|early\s*bird|dawn", -1, "time-restricted"),
        (@"week\s*ends?|sat(urday)?|sun(day)?|bank\s*holiday", -0.5, "weekend"),
        (@"with\s*(a\s*)?members?|member'?s?\s*guest|accompanied", -1.5, "member's guest"),
        (@"\b9\s*-?\s*holes?\b", 0, "9 holes"),
        (@"deposit|per\s*hour|per\s*night|room|stay|b&b|bed", -3, "not a green fee"),
        (@"\b1\s*player|per\s*player|single", 1, "one player"),
        (@"save|saving|discount|reduction|\boff\b|cheaper|offer", -3, "discount, not a fee"),
        (@"foursome|weekly|per\s*week|week\s*ticket|season\s*ticket|\d+\s*rounds|book of|carnet|unlimited", -3, "multi-round ticket"),
        (@"county\s*card|handicap\s*card|affiliat|reciprocal|1895|association", -2, "card/affiliation rate"),
        (@"\b[2-4]\s*(players|people|golfers)|[234]\s*-?\s*ball|four\s*ball|fourball|two\s*ball|2\s*for\s*1", -2.5, "multi-player price"),
    ];
    private const string SeasonWords = @"winter|summer|season|off[- ]?peak|peak|nov(ember)?|apr(il)?|oct(ober)?|mar(ch)?";
    private static readonly HashSet<string> SeasonLabels = ["current season", "other season"];

    public static IReadOnlyList<FeeCandidate> Candidates(IReadOnlyList<string> lines, bool nineHoleOnly, int max = 12)
    {
        var list = new List<FeeCandidate>();
        string? heading = null, season = null;
        string[]? header = null;
        var headerAge = 99;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            headerAge++;
            if (!line.Contains('£'))
            {
                if (line.Length <= 80) heading = line;
                if (line.Length <= 120 && Regex.IsMatch(line, SeasonWords, RegexOptions.IgnoreCase)) season = line;
                if (line.Contains(" | ") && line.Length <= 200) { header = line.Split(" | "); headerAge = 0; }
                continue;
            }
            if (line.Length > 400) line = line[..400];
            var prev = i > 0 && lines[i - 1].Length <= 200 ? lines[i - 1] : "";
            var context = string.Join(" / ", new[] { season, heading, prev, line }.Where(x => !string.IsNullOrEmpty(x)).Distinct());
            var cells = line.Split(" | ");
            var rowLabel = cells.Length > 1 && !cells[0].Contains('£') ? cells[0] : null;
            foreach (Match m in Pound().Matches(line))
            {
                var gbp = decimal.Parse(m.Groups["n"].Value.Replace(",", ""), CultureInfo.InvariantCulture);
                if (gbp is < 5 or > 400) continue;
                string near;
                if (cells.Length > 1)
                {
                    // Table row: the row label, this cell, and its column header (plus the season block it sits under).
                    int pos = 0, k = 0;
                    for (; k < cells.Length; k++) { if (m.Index < pos + cells[k].Length + 3) break; pos += cells[k].Length + 3; }
                    k = Math.Min(k, cells.Length - 1);
                    string? col = null, colSeason = null;
                    if (header != null && headerAge <= 12)
                    {
                        var idx = header.Length == cells.Length ? k : header.Length == cells.Length - 1 ? k - 1 : -1;
                        if (idx >= 0 && idx < header.Length)
                        {
                            col = header[idx];
                            for (var h = idx; h >= 0 && colSeason == null; h--)
                                if (Regex.IsMatch(header[h], SeasonWords, RegexOptions.IgnoreCase)) colSeason = header[h];
                        }
                    }
                    near = string.Join(" ", new[] { rowLabel, cells[k], col, colSeason }.Where(x => x != null));
                }
                else
                {
                    // Sentence: the words since the previous figure (max 60 chars), so "Members £10, Visitors £15" keeps them apart.
                    var prevEnd = 0;
                    foreach (Match o in Pound().Matches(line)) { if (o.Index >= m.Index) break; prevEnd = o.Index + o.Length; }
                    var lo = Math.Max(prevEnd, m.Index - 60);
                    near = line[lo..Math.Min(line.Length, m.Index + m.Length + 25)];
                }
                double score = 0;
                var why = new List<string>();
                foreach (var (p, w, label) in Signals)
                {
                    var inNear = Regex.IsMatch(near, p, RegexOptions.IgnoreCase);
                    // A season heading over the block counts in full: it decides which table applies.
                    var inSeason = !inNear && SeasonLabels.Contains(label) && season != null && Regex.IsMatch(season, p, RegexOptions.IgnoreCase);
                    var inCtx = !inNear && !inSeason && Regex.IsMatch(context, p, RegexOptions.IgnoreCase);
                    if (!inNear && !inSeason && !inCtx) continue;
                    var weight = inNear || inSeason ? w : w * 0.5;
                    if (label == "18 holes" && nineHoleOnly) weight = 0;
                    if (label == "9 holes") weight = nineHoleOnly ? (inNear ? 2 : 1) : (inNear ? -1 : 0);
                    if (weight == 0) continue;
                    score += weight;
                    why.Add($"{label} {(weight > 0 ? "+" : "")}{weight:0.#}");
                }
                var kind = Regex.IsMatch(near, @"\b9\s*-?\s*holes?\b", RegexOptions.IgnoreCase) ? "nine_hole"
                    : Regex.IsMatch(near, @"\b18\s*-?\s*holes?\b", RegexOptions.IgnoreCase) ? "eighteen_hole" : "unspecified";
                list.Add(new FeeCandidate(gbp, kind, line, (near + " // " + context) is var cx && cx.Length > 500 ? cx[..500] : near + " // " + context, Math.Round(score, 2), why));
            }
        }
        // Best first; ties go to the earlier-listed (pages usually list the standard fee first), then the lower figure.
        return list.Select((c, i) => (c, i)).OrderByDescending(x => x.c.Score).ThenBy(x => x.i).Select(x => x.c)
            .DistinctBy(c => (c.Gbp, c.Quote)).Take(max).ToList();
    }

    /// <summary>Rules-only decision: the best candidate if it clearly looks like a visitor green fee, else abstain.</summary>
    public static (FeeCandidate? Pick, double Confidence, string Why) Decide(IReadOnlyList<FeeCandidate> c, double minScore = 2.0)
    {
        if (c.Count == 0) return (null, 0, "no £ figures that look like a green fee on the official page");
        var best = c[0];
        if (best.Score < minScore) return (null, 0, $"best candidate £{best.Gbp} scored {best.Score} (< {minScore}): not clearly a visitor green fee");
        var runnerUp = c.Skip(1).FirstOrDefault(x => x.Gbp != best.Gbp);
        var margin = runnerUp == null ? 3 : best.Score - runnerUp.Score;
        var conf = Math.Round(Math.Clamp(0.35 + 0.08 * best.Score + 0.08 * margin, 0.05, 0.95), 2);
        return (best, conf, $"score {best.Score} ({string.Join(", ", best.Reasons)}); margin {margin:0.#} over the next figure");
    }

    [GeneratedRegex(@"£\s?(?<n>\d{1,3}(,\d{3})*(\.\d{1,2})?|\d+(\.\d{1,2})?)")] private static partial Regex Pound();
}
