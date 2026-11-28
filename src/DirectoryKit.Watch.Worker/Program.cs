using DirectoryKit.Watch;
using DirectoryKit.Watch.Worker;

// change-watch --targets t.json --profile p.json --state s.json --tracker recheck.csv --reports dir [--dry-run] [--max-sites 5] [--force] [--seed-dir DIR]
var a = args.ToList();
string? Opt(string k) { var i = a.IndexOf(k); return i >= 0 && i + 1 < a.Count ? a[i + 1] : null; }
var targets = Opt("--targets"); var profile = Opt("--profile"); var statePath = Opt("--state"); var tracker = Opt("--tracker"); var reports = Opt("--reports");
if (targets is null || profile is null || statePath is null || tracker is null || reports is null)
{
    Console.Error.WriteLine("usage: change-watch --targets T.json --profile P.json --state S.json --tracker recheck.csv --reports DIR [--dry-run] [--max-sites N] [--force]");
    return 2;
}
var maxSites = int.TryParse(Opt("--max-sites"), out var m) ? m : (int?)null;
var settings = new WatchSettings(targets, profile, statePath, tracker, reports, a.Contains("--dry-run"), maxSites, a.Contains("--force"));
// --seed-dir DIR: before the run, record DIR/<listing id>.html (official pages saved by hand earlier) as the last-seen
// state for that listing's "fees" target, so the first run compares against them. Reads local files only.
if (Opt("--seed-dir") is { } seedDir)
{
    var prof = WatchProfile.Load(File.ReadAllText(profile));
    var st = ChangeWatcher.LoadState(statePath);
    foreach (var t in WatchTargetFile.Parse(File.ReadAllText(targets)).Where(t => t.Topic == "fees"))
    {
        var f = Path.Combine(seedDir, t.Id + ".html");
        if (!File.Exists(f) || st.ContainsKey(t.Url)) continue;
        var lines = TextNormaliser.Lines(File.ReadAllText(f));
        var rel = TextNormaliser.Relevant(lines, prof.TopicWords["fees"]);
        st[t.Url] = new PageState(t.Url, TextNormaliser.Hash(rel), TextNormaliser.Hash(lines), new DateTimeOffset(File.GetLastWriteTimeUtc(f), TimeSpan.Zero), rel);
        Console.WriteLine($"seeded {t.Name} from {f}");
    }
    ChangeWatcher.SaveState(statePath, st);
}
using var http = PoliteFetcher.CreateClient();
var fn = new ChangeWatchFunction(settings, http, TimeProvider.System, Console.Out);
return await fn.Run(new TimerInfo(DateTimeOffset.UtcNow));
