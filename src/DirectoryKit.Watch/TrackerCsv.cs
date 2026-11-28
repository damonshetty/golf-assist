using System.Text;

namespace DirectoryKit.Watch;

/// <summary>
/// Appends flags to the manual recheck tracker (CSV, Excel-friendly, UTF-8). Only Changed, RobotsDisallowed and
/// FetchProblem are flagged; Baseline/Unchanged are not. A flag already open for the same URL and page hash is not
/// repeated. Status starts as "to recheck"; a person edits it after checking the official page.
/// </summary>
public static class TrackerCsv
{
    public static readonly string[] Header =
        ["flagged_on", "listing_id", "listing", "topic", "url", "what", "detail", "added_lines", "removed_lines", "old_hash", "new_hash", "listing_checked_on", "status"];

    public static IReadOnlyList<string[]> Rows(WatchRun run) => run.Results
        .Where(r => r.Outcome is WatchOutcome.Changed or WatchOutcome.RobotsDisallowed or WatchOutcome.FetchProblem)
        .Select(r => new[]
        {
            r.At.ToString("yyyy-MM-dd"), r.Target.Id, r.Target.Name, r.Target.Topic, r.Target.Url,
            r.Outcome switch { WatchOutcome.Changed => "page changed", WatchOutcome.RobotsDisallowed => "robots.txt disallows: check by hand", _ => "could not fetch: check by hand" },
            r.Detail, string.Join(" | ", r.Added), string.Join(" | ", r.Removed), r.OldHash ?? "", r.NewHash ?? "", r.Target.ListingCheckedOn ?? "", "to recheck",
        }).ToList();

    /// <summary>Appends new rows; returns how many were written.</summary>
    public static int Append(string path, WatchRun run)
    {
        var rows = Rows(run);
        var exists = File.Exists(path);
        var open = new HashSet<string>();
        if (exists)
            foreach (var line in File.ReadLines(path).Skip(1))
            {
                var f = Split(line);
                if (f.Count >= 13 && f[12] == "to recheck") open.Add(f[4] + "|" + f[10] + "|" + f[5]);
            }
        var sb = new StringBuilder();
        if (!exists) sb.AppendLine(string.Join(",", Header.Select(Esc)));
        var n = 0;
        foreach (var r in rows)
        {
            if (!open.Add(r[4] + "|" + r[10] + "|" + r[5])) continue;
            sb.AppendLine(string.Join(",", r.Select(Esc)));
            n++;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
        return n;
    }

    /// <summary>CSV-escape, and neutralise spreadsheet formulas (a page line starting with = + - @ can't run in Excel).</summary>
    public static string Esc(string v)
    {
        v = v.Replace("\r", " ").Replace("\n", " ");
        if (v.Length > 0 && "=+-@".Contains(v[0])) v = "'" + v;
        return v.IndexOfAny([',', '"']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    public static List<string> Split(string line)
    {
        var o = new List<string>(); var sb = new StringBuilder(); var q = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (q) { if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else if (c == '"') q = false; else sb.Append(c); }
            else if (c == '"') q = true;
            else if (c == ',') { o.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        o.Add(sb.ToString());
        return o;
    }
}
