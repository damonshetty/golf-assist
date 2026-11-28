using System.Text;
using System.Text.Json;
using DirectoryKit.Watch;

namespace DirectoryKit.Watch.Worker;

/// <summary>Mirror of Azure Functions' TimerInfo (so the function body ports unchanged to a real timer trigger).</summary>
public sealed record TimerInfo(DateTimeOffset ScheduledAt, bool IsPastDue = false);

public sealed record WatchSettings(
    string TargetsPath, string ProfilePath, string StatePath, string TrackerPath, string ReportDir,
    bool DryRun, int? MaxSites, bool Force, double MinDaysBetweenRuns = 6.5);

/// <summary>
/// The timer-triggered function. In Azure this would be
/// <c>[Function("ChangeWatch")] public Task Run([TimerTrigger("0 0 6 * * 1")] TimerInfo t)</c> (Mondays 06:00);
/// locally Program.cs calls Run once. Flag-only: writes the state file, the tracker CSV and a run report. Nothing else.
/// </summary>
public sealed class ChangeWatchFunction(WatchSettings s, HttpClient http, TimeProvider clock, TextWriter log)
{
    public async Task<int> Run(TimerInfo timer, CancellationToken ct = default)
    {
        var profile = WatchProfile.Load(await File.ReadAllTextAsync(s.ProfilePath, ct));
        if (!profile.UserAgent.Contains("+http", StringComparison.Ordinal)) { log.WriteLine("refusing to run: the User-Agent must include a contact URL (+https://...)"); return 2; }
        if (profile.MinSecondsBetweenRequests < 10) { log.WriteLine("refusing to run: MinSecondsBetweenRequests must be at least 10"); return 2; }
        var targets = WatchTargetFile.Parse(await File.ReadAllTextAsync(s.TargetsPath, ct));
        var state = ChangeWatcher.LoadState(s.StatePath);
        var lastRun = state.Values.Select(v => v.SeenAt).DefaultIfEmpty().Max();
        if (!s.DryRun && !s.Force && lastRun != default && clock.GetUtcNow() - lastRun < TimeSpan.FromDays(s.MinDaysBetweenRuns))
        {
            log.WriteLine($"skipped: last run {lastRun:yyyy-MM-dd HH:mm}Z is under {s.MinDaysBetweenRuns} days ago (slow by design; --force to override)");
            return 0;
        }
        var watcher = new ChangeWatcher(new PoliteFetcher(http, profile, clock), profile, clock);
        log.WriteLine($"{(s.DryRun ? "DRY RUN" : "run")} at {timer.ScheduledAt:yyyy-MM-dd HH:mm}Z: {targets.Count} targets, UA \"{profile.UserAgent}\", >= {profile.MinSecondsBetweenRequests}s between requests");
        var run = await watcher.RunAsync(targets, state, s.DryRun, s.MaxSites, ct);
        ChangeWatcher.SaveState(s.StatePath, state);
        var flagged = TrackerCsv.Append(s.TrackerPath, run);
        Directory.CreateDirectory(s.ReportDir);
        var stamp = run.StartedAt.ToString("yyyyMMdd-HHmmss");
        await File.WriteAllTextAsync(Path.Combine(s.ReportDir, $"watch-{stamp}.json"), JsonSerializer.Serialize(new
        {
            run.StartedAt, run.FinishedAt, run.DryRun, run.UserAgent, run.Hosts, run.Requests, run.Note,
            results = run.Results.Select(r => new { r.Target.Id, r.Target.Name, r.Target.Topic, r.Target.Url, outcome = r.Outcome.ToString(), r.Status, r.OldHash, r.NewHash, r.Detail, r.Added, r.Removed }),
            requests = run.RequestLog.Select(x => new { at = x.At, host = x.Host, url = x.Url }),
        }, new JsonSerializerOptions { WriteIndented = true }), ct);
        await File.WriteAllTextAsync(Path.Combine(s.ReportDir, $"watch-{stamp}.md"), Markdown(run, flagged), ct);
        foreach (var r in run.Results) log.WriteLine($"  {r.Outcome,-16} {r.Target.Name} [{r.Target.Topic}] {r.Detail}");
        log.WriteLine($"{run.Requests} requests to {run.Hosts} hosts in {(run.FinishedAt - run.StartedAt).TotalSeconds:0}s; {flagged} new tracker row(s) -> {s.TrackerPath}");
        return 0;
    }

    public static string Markdown(WatchRun run, int flagged)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Change watch {(run.DryRun ? "(dry run) " : "")}{run.StartedAt:yyyy-MM-dd HH:mm}Z");
        sb.AppendLine().AppendLine(run.Note).AppendLine();
        sb.AppendLine($"User-Agent: `{run.UserAgent}`  ").AppendLine($"Hosts: {run.Hosts}, requests: {run.Requests}, new tracker rows: {flagged}").AppendLine();
        sb.AppendLine("| Listing | Topic | Outcome | Detail |").AppendLine("|---|---|---|---|");
        foreach (var r in run.Results) sb.AppendLine($"| {r.Target.Name} | {r.Target.Topic} | {r.Outcome} | {r.Detail.Replace("|", "/")} |");
        sb.AppendLine().AppendLine("## Requests (one at a time; gap since the previous request)").AppendLine().AppendLine("| Time (UTC) | Gap | Host | URL |").AppendLine("|---|---|---|---|");
        DateTimeOffset? prev = null;
        foreach (var x in run.RequestLog) { sb.AppendLine($"| {x.At:HH:mm:ss} | {(prev is null ? "-" : $"{(x.At - prev.Value).TotalSeconds:0.0}s")} | {x.Host} | {x.Url} |"); prev = x.At; }
        return sb.ToString();
    }
}
