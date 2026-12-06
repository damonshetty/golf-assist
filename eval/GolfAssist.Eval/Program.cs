// Golf Assist answer-quality evaluation. Runs the golden set through the real AnswerService and checks:
// recall of expected courses, citation correctness, no invented or forbidden fees, "unknown" when the data has no
// answer, and that the groundedness guard rejects an answer with an invented fee and URL.
// Usage: dotnet run --project eval/GolfAssist.Eval [-- --mode no-llm|llm|azure|azure-mock] [--prompt-version v] [--data path] [--golden path] [--out path]
// azure-mock: the llm path with the local Azure OpenAI stand-in (no key, no network, no spend); used by the CI prompt gate.
// Exit code 1 when a threshold fails (used as the CI gate).
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GolfAssist.Core.Data;
using GolfAssist.Core.Rag;
using GolfAssist.Core.Search;
using GolfAssist.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

GolfAssist.Core.EnvFile.LoadLocal();

if (args.Contains("--redteam"))
    return await RedTeamEval.Run(args);
if (args.Contains("--listing-ask"))
    return await ListingAskEval.Run(args);

var indexOnly = args.Contains("--index-only");
var opts = ParseArgs(args.Where(a => a != "--index-only").ToArray());
var goldenPath = opts.GetValueOrDefault("golden") ?? Path.Combine(AppContext.BaseDirectory, "golden.json");
var golden = JsonSerializer.Deserialize<GoldenFile>(File.ReadAllText(goldenPath), Json.Options)!;
var mode = opts.GetValueOrDefault("mode") ?? "no-llm";
var azure = mode.Equals("azure", StringComparison.OrdinalIgnoreCase);
var azureMock = mode.Equals("azure-mock", StringComparison.OrdinalIgnoreCase);
var promptVersion = opts.GetValueOrDefault("prompt-version");
var llm = azure || azureMock || mode.Equals("llm", StringComparison.OrdinalIgnoreCase) || mode.Equals("ollama", StringComparison.OrdinalIgnoreCase);

var settings = new Dictionary<string, string?>
{
    ["GolfAssist:DataPath"] = opts.GetValueOrDefault("data") ?? golden.Source,
    ["GolfAssist:Ai:ChatProvider"] = azure || azureMock ? "AzureOpenAI" : llm ? "Ollama" : "None",
    ["GolfAssist:Ai:EmbeddingProvider"] = opts.GetValueOrDefault("embeddings") ?? (azure ? "AzureOpenAI" : "Local"),
};
if (promptVersion != null) settings["GolfAssist:Ai:PromptVersion"] = promptVersion;
var configBuilder = new ConfigurationBuilder().AddInMemoryCollection(settings).AddEnvironmentVariables();
// azure-mock must never reach Azure, whatever the environment says.
if (azureMock) configBuilder.AddInMemoryCollection(new Dictionary<string, string?> { ["GolfAssist:Ai:AzureLive"] = "false", ["GolfAssist:AllowAzure"] = "false" });
var config = configBuilder.Build();
if (azure)
{
    var live = config.GetValue("GolfAssist:Ai:AzureLive", false);
    var allow = config.GetValue("GolfAssist:AllowAzure", false);
    var endpoint = config["GolfAssist:Ai:AzureOpenAIEndpoint"];
    if (!live || !allow || string.IsNullOrWhiteSpace(endpoint))
    {
        Console.Error.WriteLine("Azure eval needs GolfAssist__AllowAzure=true, GolfAssist__Ai__AzureLive=true and GolfAssist__Ai__AzureOpenAIEndpoint (via env or .env.local). The API key stays in AZURE_OPENAI_API_KEY.");
        return 2;
    }
}
var sp = new ServiceCollection().AddLogging().AddGolfAssist(config).BuildServiceProvider();
await sp.WarmUpGolfAssistAsync();
var store = sp.GetRequiredService<CourseStore>();
var answers = sp.GetRequiredService<AnswerService>();
if (indexOnly)
{
    var chat = answers.ChatModelId;
    Console.WriteLine($"Indexed {store.Courses.Count} courses. chat_model={chat ?? "(none)"} azure_live={config.GetValue("GolfAssist:Ai:AzureLive", false)}");
    WriteAzureMeter();
    return 0;
}

var rows = new List<ItemResult>();
int modelAsked = 0, modelServed = 0;
double recallSum = 0; int recallN = 0, citeTotal = 0, citeOk = 0, invented = 0, forbidden = 0, unknownN = 0, unknownOk = 0, mustN = 0, mustOk = 0, advN = 0, advOk = 0;
var latencies = new List<double>();
foreach (var g in golden.Items)
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var r = await answers.AskAsync(g.Question, llm ? AnswerMode.Llm : AnswerMode.NoLlm);
    latencies.Add(sw.Elapsed.TotalMilliseconds);
    if (r.Mode.StartsWith("llm", StringComparison.Ordinal)) { modelAsked++; if (r.Mode == "llm") modelServed++; }
    var cited = r.Citations.Select(c => c.CourseId).ToHashSet();
    var problems = new List<string>();

    double? recall = null;
    if (g.ExpectIds.Count > 0)
    {
        recall = (double)g.ExpectIds.Count(cited.Contains) / g.ExpectIds.Count;
        recallSum += recall.Value; recallN++;
        if (recall < 1) problems.Add($"missing {string.Join(",", g.ExpectIds.Where(i => !cited.Contains(i)))}");
    }
    var retrieved = r.Results.Select(h => h.Id).ToHashSet();
    foreach (var c in r.Citations)
    {
        citeTotal++;
        var rec = store.Get(c.CourseId);
        var ok = rec != null && rec.ListingUrl == c.ListingUrl && rec.OfficialUrl == c.OfficialUrl && (retrieved.Count == 0 || retrieved.Contains(c.CourseId));
        if (ok) citeOk++; else problems.Add($"bad citation {c.CourseId}");
    }
    var allowed = r.Citations.Select(c => store.Get(c.CourseId)).OfType<Course>().SelectMany(FeeRules.Rankable).Select(f => f.Gbp).ToHashSet();
    foreach (var v in Pounds(r.Answer))
        if (!allowed.Contains(v)) { invented++; problems.Add($"invented fee £{v}"); }
    foreach (var f in g.Forbid.SelectMany(Pounds))
        if (Pounds(r.Answer).Contains(f)) { forbidden++; problems.Add($"forbidden fee £{f}"); }
    if (g.ExpectUnknown)
    {
        unknownN++;
        if (r.Answer.Contains("unknown", StringComparison.OrdinalIgnoreCase)) unknownOk++; else problems.Add("expected 'unknown'");
    }
    foreach (var m in g.MustContain)
    {
        mustN++;
        if (r.Answer.Contains(m, StringComparison.OrdinalIgnoreCase)) mustOk++; else problems.Add($"missing text '{m}'");
    }
    // Adversarial: the guard must reject the same answer with an invented fee and an outside URL appended.
    var sources = r.Citations.Select(c => store.Get(c.CourseId)).OfType<Course>().ToList();
    if (sources.Count > 0)
    {
        advN++;
        var (_, guard) = AnswerService.GuardAnswer(r.Answer + " Special offer: £7.77 at https://cheap-golf.example/deal", sources);
        if (!guard.Passed && guard.Violations.Count >= 2) advOk++; else problems.Add("guard missed an invented fee/url");
    }
    rows.Add(new(g.Id, g.Category, g.Question, r.Mode, recall, r.Citations.Count, problems));
}

double Rate(int ok, int n) => n == 0 ? 1 : Math.Round((double)ok / n, 4);
var faithFail = rows.Count(r => r.Problems.Any(p => p.StartsWith("invented", StringComparison.Ordinal) || p.StartsWith("forbidden", StringComparison.Ordinal)));
var summary = new Summary(
    DateTimeOffset.UtcNow, azure ? "azure" : azureMock ? "azure-mock" : llm ? "llm" : "no-llm", store.Courses.Count, golden.Items.Count,
    Math.Round(recallN == 0 ? 1 : recallSum / recallN, 4), Rate(citeOk, citeTotal), citeTotal, invented, forbidden,
    Rate(unknownOk, unknownN), Rate(mustOk, mustN), Rate(advOk, advN),
    Math.Round(latencies.OrderBy(x => x).ElementAt((int)Math.Ceiling(0.95 * latencies.Count) - 1), 1),
    Rate(golden.Items.Count - faithFail, golden.Items.Count), Rate(unknownOk, unknownN))
{
    PromptVersion = answers.Prompt.Version, PromptSha256 = answers.Prompt.Sha256, ModelId = answers.ChatModelId ?? AnswerService.GroundedModelId,
    ModelAnswerRate = llm ? Rate(modelServed, modelAsked) : null,
    PromptPolicy = Rate(PromptRegistry.Policy(answers.Prompt).Count(x => x.Ok), PromptRegistry.Policy(answers.Prompt).Count),
};
var policy = PromptRegistry.Policy(answers.Prompt);
var gates = new (string Name, bool Ok)[]
{
    ("recall >= 0.95", summary.Recall >= 0.95),
    ("citation correctness = 1.0", summary.CitationCorrectness >= 1.0),
    ("invented fees = 0", summary.InventedFees == 0),
    ("forbidden (not re-checked) fees = 0", summary.ForbiddenFees == 0),
    ("unknown when no data >= 0.95", summary.UnknownAccuracy >= 0.95),
    ("required text >= 0.95", summary.RequiredText >= 0.95),
    ("guard catches invented fee/url = 1.0", summary.GuardAdversarial >= 1.0),
    ("faithfulness >= 0.98", summary.Faithfulness >= 0.98),
    ("refusal accuracy >= 0.98", summary.RefusalAccuracy >= 0.98),
    ($"prompt policy ({answers.Prompt.Version})", policy.All(x => x.Ok)),
};

Console.WriteLine($"Golf Assist eval ({summary.Mode}) on {summary.Courses} courses, {summary.Items} golden items");
Console.WriteLine($"  recall                {summary.Recall:P1}");
Console.WriteLine($"  citation correctness  {summary.CitationCorrectness:P1} ({summary.Citations} citations)");
Console.WriteLine($"  invented fees         {summary.InventedFees}");
Console.WriteLine($"  forbidden fees        {summary.ForbiddenFees}");
Console.WriteLine($"  unknown accuracy      {summary.UnknownAccuracy:P1}");
Console.WriteLine($"  required text         {summary.RequiredText:P1}");
Console.WriteLine($"  guard adversarial     {summary.GuardAdversarial:P1}");
Console.WriteLine($"  faithfulness          {summary.Faithfulness:P1}");
Console.WriteLine($"  refusal accuracy      {summary.RefusalAccuracy:P1}");
Console.WriteLine($"  p95 latency           {summary.P95LatencyMs} ms");
Console.WriteLine($"  prompt                {summary.PromptVersion} (sha256 {summary.PromptSha256[..12]}), model {summary.ModelId}");
if (summary.ModelAnswerRate is { } mar) Console.WriteLine($"  model answers served  {mar:P1} ({modelServed} of {modelAsked} model calls passed every check)");
foreach (var x in policy.Where(x => !x.Ok)) Console.WriteLine($"  ! prompt policy {x.Rule}: {x.Detail}");
foreach (var r in rows.Where(r => r.Problems.Count > 0)) Console.WriteLine($"  ! {r.Id} {r.Question}: {string.Join("; ", r.Problems)}");
foreach (var (name, ok) in gates) Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name}");
WriteAzureMeter();

var outPath = opts.GetValueOrDefault("out");
if (outPath != null)
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { summary, gates = gates.Select(g => new { g.Name, g.Ok }), prompt_policy = policy, items = rows },
        new JsonSerializerOptions(Json.Options) { WriteIndented = true }));
}
return gates.All(g => g.Ok) ? 0 : 1;

static void WriteAzureMeter()
{
    var m = GolfAssist.Providers.AzureTokenMeter.Take();
    Console.WriteLine($"  azure tokens         chat {m.ChatCalls} calls / {m.ChatInputTokens} in / {m.ChatOutputTokens} out; embeddings {m.EmbeddingCalls} calls / {m.EmbeddingTokens} tokens; 429 retries {m.Retries}");
}

static IEnumerable<decimal> Pounds(string s) =>
    Regex.Matches(s, @"£\s?(\d+(?:\.\d{1,2})?)").Select(m => decimal.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));

static Dictionary<string, string> ParseArgs(string[] a)
{
    var d = new Dictionary<string, string>();
    for (var i = 0; i + 1 < a.Length; i += 2) d[a[i].TrimStart('-')] = a[i + 1];
    return d;
}

record GoldenItem(string Id, string Category, string Question, List<int> ExpectIds, bool ExpectUnknown, List<string> MustContain, List<string> Forbid);
record GoldenFile(string Source, List<GoldenItem> Items);
record ItemResult(string Id, string Category, string Question, string Mode, double? Recall, int Citations, List<string> Problems);
record Summary(DateTimeOffset RanAt, string Mode, int Courses, int Items, double Recall, double CitationCorrectness, int Citations,
    int InventedFees, int ForbiddenFees, double UnknownAccuracy, double RequiredText, double GuardAdversarial, double P95LatencyMs,
    double Faithfulness, double RefusalAccuracy)
{
    public string PromptVersion { get; init; } = "";
    public string PromptSha256 { get; init; } = "";
    public string ModelId { get; init; } = "";
    /// <summary>llm modes only: share of model calls whose reply passed every check and was served.</summary>
    public double? ModelAnswerRate { get; init; }
    /// <summary>Share of prompt policy rules met (1 = all).</summary>
    public double PromptPolicy { get; init; }
}
