// golf-factcheck: the fact-check agent with Damon's sign-off (local only).
//
//   check   --course <id> | --all   [--live | --snapshots <dir>] [--llm]   agent -> proposals queue -> review queue
//   eval    [--snapshots <dir>] [--llm] [--split dev|test|all] [--out <file>]  score against the hand re-checked fees
//   review  list [--status pending_review|approved|rejected|exported]
//   review  show <id>
//   review  approve <id> --reviewer <name> [--note <text>]       only names in GolfAssist:FactCheck:Reviewers (default: Damon)
//   review  reject  <id> --reviewer <name> [--note <text>]
//   export  --out <file> --actor <name>                            approved changes -> change file (never written to WordPress)
//   audit   verify
//
// Common: --data <courses.json> (default data/courses.json), --state <dir> (default data/state/factcheck),
//         --ollama <url> (default http://localhost:11434), --model <name> (default qwen2.5:1.5b).
using System.Globalization;
using System.Text.Json;
using GolfAssist.Core.Data;
using GolfAssist.Core.FactCheck;
using GolfAssist.Core.Messaging;
using GolfAssist.Core.Reports;
using Microsoft.Extensions.AI;
using OllamaSharp;

var (cmd, pos, opt) = Args(args);
var root = FindRoot();
string O(string k, string d) => opt.GetValueOrDefault(k) ?? d;
var dataPath = O("data", File.Exists(Path.Combine(root, "data/courses.json")) ? Path.Combine(root, "data/courses.json") : Path.Combine(root, "data/sample/courses.sample.json"));
var stateDir = O("state", Path.Combine(root, "data/state/factcheck"));
var snapDir = O("snapshots", Path.Combine(root, "eval/factcheck/snapshots"));
var reviewers = (Environment.GetEnvironmentVariable("GolfAssist__FactCheck__Reviewers") ?? "Damon").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
var review = new ReviewStore(stateDir, reviewers);
var json = new JsonSerializerOptions(Json.Options) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

IChatClient? Chat() => opt.ContainsKey("llm") ? new OllamaApiClient(new Uri(O("ollama", "http://localhost:11434")), O("model", "qwen2.5:1.5b")) : null;

try
{
    switch (cmd)
    {
        case "check": return await Check();
        case "eval": return await Eval();
        case "review": return Review();
        case "export":
        {
            var changes = review.ExportApproved(O("out", Path.Combine(stateDir, $"approved-changes-{DateTime.UtcNow:yyyyMMddHHmmss}.json")), O("actor", Environment.UserName));
            Console.WriteLine($"{changes.Count} approved change(s) exported. Nothing was written to WordPress.");
            return 0;
        }
        case "audit":
        {
            var bad = review.VerifyAudit();
            Console.WriteLine(bad < 0 ? $"audit log intact: {review.ReadAudit().Count} entries ({review.AuditPath})" : $"AUDIT LOG TAMPERED at entry {bad}");
            return bad < 0 ? 0 : 2;
        }
        default:
            Console.Error.WriteLine("usage: golf-factcheck check|eval|review|export|audit (see the header of Program.cs)");
            return 64;
    }
}
catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException)
{
    Console.Error.WriteLine(ex.Message);
    return 3;
}

async Task<int> Check()
{
    var store = CourseStore.Load(dataPath);
    IFactCheckPageSource pages = opt.ContainsKey("live")
        ? new LiveOfficialPageSource(new PoliteFetcher(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })), Path.Combine(stateDir, "pages"))
        : new SnapshotPageSource(snapDir);
    var agent = new FactCheckAgent(pages, Chat()) { UseModel = opt.ContainsKey("llm") };
    var queue = new InMemoryMessageQueue(new QueueOptions());
    var processor = new QueueProcessor(queue, [new FactCheckRequestHandler(store, agent, queue), new FactCheckProposalHandler(review)]);
    var ids = opt.ContainsKey("all")
        ? store.Courses.Where(c => c.Fees.Any(f => f.IsHandRechecked)).Select(c => c.Id).ToList()
        : [int.Parse(O("course", "0"), CultureInfo.InvariantCulture)];
    foreach (var id in ids) await queue.SendAsync(FactCheckQueues.Requests, JsonSerializer.Serialize(new FactCheckRequest(id, O("by", Environment.UserName)), Json.Options), $"req-{id}");
    var r1 = await processor.DrainOnceAsync(FactCheckQueues.Requests, ids.Count);
    var r2 = await processor.DrainOnceAsync(FactCheckQueues.Proposals, ids.Count);
    var dead = await queue.PeekDeadLettersAsync(FactCheckQueues.Requests);
    Console.WriteLine($"requests: {r1.Completed} done, {r1.Failed} failed; proposals queued for review: {r2.Completed}");
    foreach (var p in review.List(ReviewStatus.Pending).Where(p => ids.Contains(p.CourseId)).TakeLast(Math.Min(ids.Count, 20)))
        Console.WriteLine($"  {p.Id} {p.CourseName}: {p.Verdict} {(p.ProposedGbp is { } g ? "£" + g : "")} (current {(p.CurrentGbp is { } c ? "£" + c : "none")}, conf {p.Confidence:0.00}) {p.SourceUrl}");
    return 0;
}

int Review()
{
    var sub = pos.ElementAtOrDefault(0) ?? "list";
    switch (sub)
    {
        case "list":
            foreach (var p in review.List(opt.GetValueOrDefault("status")))
                Console.WriteLine($"{p.Id}  {p.Status,-15} {p.Verdict,-8} {p.CourseName} ({p.CourseId}): {(p.ProposedGbp is { } g ? "£" + g : "-")} vs {(p.CurrentGbp is { } c ? "£" + c : "none")}  conf {p.Confidence:0.00}");
            return 0;
        case "show":
            Console.WriteLine(JsonSerializer.Serialize(review.Get(pos.ElementAtOrDefault(1) ?? "") ?? throw new KeyNotFoundException("No such proposal"), json));
            return 0;
        case "approve":
        case "reject":
        {
            var id = pos.ElementAtOrDefault(1) ?? throw new KeyNotFoundException("Give a proposal id");
            var reviewer = opt.GetValueOrDefault("reviewer") ?? throw new UnauthorizedAccessException("--reviewer <name> is required");
            var p = sub == "approve" ? review.Approve(id, reviewer, opt.GetValueOrDefault("note")) : review.Reject(id, reviewer, opt.GetValueOrDefault("note"));
            Console.WriteLine($"{p.Id} {p.Status} by {reviewer}. Audit: {review.AuditPath}");
            return 0;
        }
        default: Console.Error.WriteLine("review list|show|approve|reject"); return 64;
    }
}

async Task<int> Eval()
{
    var gt = JsonDocument.Parse(File.ReadAllText(O("truth", Path.Combine(root, "eval/factcheck/ground-truth.json")))).RootElement;
    var pages = new SnapshotPageSource(snapDir);
    var useLlm = opt.ContainsKey("llm");
    var agent = new FactCheckAgent(pages, Chat()) { UseModel = useLlm };
    var split = O("split", "all");
    var rows = new List<EvalRow>();
    foreach (var it in gt.GetProperty("items").EnumerateArray())
    {
        var id = it.GetProperty("course_id").GetInt32();
        var isDev = id % 2 == 0;
        if (split == "dev" && !isDev || split == "test" && isDev) continue;
        var fees = it.GetProperty("fees").EnumerateArray().Select(f => new Fee
        {
            Gbp = f.GetProperty("gbp").GetDecimal(), Kind = f.GetProperty("kind").GetString()!, IsHandRechecked = true,
            SourceUrl = f.GetProperty("source_url").GetString(), CheckedOn = f.GetProperty("checked_on").GetString(),
        }).ToList();
        var holes = it.GetProperty("holes").EnumerateArray().Select(h => h.GetInt32()).ToArray();
        var official = it.GetProperty("official_url").GetString();
        var page = fees.Select(f => f.SourceUrl).FirstOrDefault(u => OfficialSite.SameSite(u, official)) ?? official;
        var target = new FactCheckTarget(id, it.GetProperty("name").GetString()!, official, page, holes, fees);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var p = await agent.CheckAsync(target);
        var snap = await pages.GetAsync(target);
        var onPage = snap.Html != null && fees.Any(f => FeeOnPage(f.Gbp, snap.Html));
        var correct = p.ProposedGbp is { } g && fees.Any(f => f.Gbp == g);
        var kindOk = correct && fees.Any(f => f.Gbp == p.ProposedGbp && (f.Kind == "unspecified" || p.Kind == "unspecified" || f.Kind == p.Kind));
        rows.Add(new EvalRow(id, isDev ? "dev" : "test", target.Name, fees.Select(f => f.Gbp).ToList(), p.ProposedGbp, p.Kind, p.Verdict, correct, kindOk,
            p.Confidence, onPage, snap.Html != null, p.Method, Math.Round(sw.Elapsed.TotalMilliseconds), p.Why, p.Quote,
            p.Candidates.Select(c => $"£{c.Gbp} [{c.Score}] {c.Quote}").ToList()));
        if (useLlm) Console.Error.Write('.');
    }
    if (useLlm) Console.Error.WriteLine();
    var s = Score(rows);
    var bySplit = rows.GroupBy(r => r.Split).ToDictionary(g => g.Key, g => Score(g.ToList()));
    var conf = new[] { 0.5, 0.6, 0.7, 0.8 }.Select(t =>
    {
        var a = rows.Where(r => r.Proposed != null && r.Confidence >= t).ToList();
        return new { min_confidence = t, answered = a.Count, precision = a.Count == 0 ? 0 : Math.Round((double)a.Count(r => r.Correct) / a.Count, 4), coverage = Math.Round((double)a.Count / rows.Count, 4) };
    }).ToList();
    Console.WriteLine($"Fact-check eval ({(useLlm ? "rules+llm " + agent.ModelId : "rules only")}), split {split}, {rows.Count} courses, snapshots {snapDir}");
    Print("all", s);
    foreach (var (k, v) in bySplit.OrderBy(k => k.Key)) Print(k, v);
    foreach (var c in conf) Console.WriteLine($"  at confidence >= {c.min_confidence:0.0}: {c.answered} answered, precision {c.precision:P1}, coverage {c.coverage:P1}");
    var outPath = O("out", Path.Combine(root, "eval/results", $"factcheck-{(useLlm ? "llm" : "rules")}-{split}.json"));
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { ran_at = DateTimeOffset.UtcNow, method = useLlm ? "rules+llm" : "rules", model = useLlm ? agent.ModelId : null, split, summary = s, by_split = bySplit, confidence = conf, items = rows }, json));
    Console.WriteLine($"  -> {outPath}");
    return 0;
}

static void Print(string name, EvalScore s) => Console.WriteLine(
    $"  [{name}] n={s.Courses} answered={s.Answered} correct={s.Correct} | exact-match (recall) {s.ExactMatch:P1} | precision {s.Precision:P1} | wrong-fee rate {s.WrongFeeRate:P1} | abstention {s.Abstention:P1} | F1 {s.F1:0.000} | page ceiling {s.PageCeiling:P1} | kind-aware {s.KindAwareMatch:P1}");

static EvalScore Score(List<EvalRow> r)
{
    int n = r.Count, ans = r.Count(x => x.Proposed != null), ok = r.Count(x => x.Correct);
    double prec = ans == 0 ? 0 : (double)ok / ans, rec = n == 0 ? 0 : (double)ok / n;
    return new EvalScore(n, ans, ok, Math.Round(rec, 4), Math.Round(prec, 4), ans == 0 ? 0 : Math.Round((double)(ans - ok) / ans, 4),
        n == 0 ? 0 : Math.Round((double)(n - ans) / n, 4), prec + rec == 0 ? 0 : Math.Round(2 * prec * rec / (prec + rec), 4),
        n == 0 ? 0 : Math.Round((double)r.Count(x => x.TruthOnPage) / n, 4), n == 0 ? 0 : Math.Round((double)r.Count(x => x.KindAware) / n, 4),
        r.Count(x => !x.PageRead));
}

static bool FeeOnPage(decimal gbp, string html) =>
    PageText.Lines(html).Any(l => FactCheckAgentHelpers.FeeIn(gbp, l));

static string FindRoot()
{
    var d = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (d != null && !File.Exists(Path.Combine(d.FullName, "GolfAssist.slnx"))) d = d.Parent;
    return d?.FullName ?? Directory.GetCurrentDirectory();
}

static (string Cmd, List<string> Pos, Dictionary<string, string> Opt) Args(string[] a)
{
    var pos = new List<string>(); var opt = new Dictionary<string, string>();
    for (var i = 1; i < a.Length; i++)
        if (a[i].StartsWith("--")) { var k = a[i][2..]; opt[k] = i + 1 < a.Length && !a[i + 1].StartsWith("--") ? a[++i] : "true"; }
        else pos.Add(a[i]);
    return (a.FirstOrDefault() ?? "", pos, opt);
}

record EvalRow(int CourseId, string Split, string Name, List<decimal> Truth, decimal? Proposed, string? Kind, string Verdict, bool Correct, bool KindAware,
    double Confidence, bool TruthOnPage, bool PageRead, string Method, double Ms, string Why, string? Quote, List<string> Top);
record EvalScore(int Courses, int Answered, int Correct, double ExactMatch, double Precision, double WrongFeeRate, double Abstention, double F1,
    double PageCeiling, double KindAwareMatch, int PagesNotRead);
