// Golf Assist answer-quality evaluation. Runs the golden set through the real AnswerService and checks:
// recall of expected courses, citation correctness, no invented or forbidden fees, "unknown" when the data has no
// answer, and that the groundedness guard rejects an answer with an invented fee and URL.
// Usage: dotnet run --project eval/GolfAssist.Eval [-- --mode no-llm|llm|azure|azure-mock|claude|compare-fake] [--provider AzureOpenAI|AzureFoundryClaude] [--prompt-version v] [--data path] [--golden path] [--out path]
// --mode compare-fake runs both chat mocks (no Azure, no spend) and writes a side-by-side report.
// azure-mock: the llm path with the local Azure OpenAI stand-in (no key, no network, no spend); used by the CI prompt gate.
// Exit code 1 when a threshold fails (used as the CI gate).
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GolfAssist.Core.Observability;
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
var providerOpt = opts.GetValueOrDefault("provider");
var compareFake = mode.Equals("fake", StringComparison.OrdinalIgnoreCase)
    || mode.Equals("compare-fake", StringComparison.OrdinalIgnoreCase)
    || mode.Equals("compare", StringComparison.OrdinalIgnoreCase);
var azureMock = mode.Equals("azure-mock", StringComparison.OrdinalIgnoreCase);
var claude = !azureMock && (mode.Equals("claude", StringComparison.OrdinalIgnoreCase)
    || string.Equals(providerOpt, "AzureFoundryClaude", StringComparison.OrdinalIgnoreCase));
var azure = !azureMock && (mode.Equals("azure", StringComparison.OrdinalIgnoreCase)
    || string.Equals(providerOpt, "AzureOpenAI", StringComparison.OrdinalIgnoreCase));
var promptVersion = opts.GetValueOrDefault("prompt-version");
var llm = azure || azureMock || claude || compareFake
    || mode.Equals("llm", StringComparison.OrdinalIgnoreCase) || mode.Equals("ollama", StringComparison.OrdinalIgnoreCase);

if (compareFake)
{
    var data = opts.GetValueOrDefault("data") ?? golden.Source;
    var a = await RunGolden(golden, data, "AzureOpenAI", live: false, embeddings: "Local", promptVersion);
    var b = await RunGolden(golden, data, "AzureFoundryClaude", live: false, embeddings: "Local", promptVersion);
    WriteComparison(a, b);
    var compareOut = opts.GetValueOrDefault("out");
    if (compareOut != null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(compareOut))!);
        File.WriteAllText(compareOut, JsonSerializer.Serialize(new
        {
            comparison = true,
            spend = false,
            note = "Fake providers only. No Azure calls, no Marketplace offer, no spend. Costs are list-rate estimates from mock token counts.",
            providers = new[] { ToCompareRow(a), ToCompareRow(b) },
        }, new JsonSerializerOptions(Json.Options) { WriteIndented = true }));
        Console.WriteLine($"  wrote {compareOut}");
    }
    return a.Gates.All(g => g.Ok) && b.Gates.All(g => g.Ok) ? 0 : 1;
}

var chatProvider = !string.IsNullOrWhiteSpace(providerOpt) ? providerOpt
    : claude ? "AzureFoundryClaude"
    : azure || azureMock ? "AzureOpenAI"
    : llm ? "Ollama" : "None";
var settings = new Dictionary<string, string?>
{
    ["GolfAssist:DataPath"] = opts.GetValueOrDefault("data") ?? golden.Source,
    ["GolfAssist:Ai:ChatProvider"] = chatProvider,
    ["GolfAssist:Ai:EmbeddingProvider"] = opts.GetValueOrDefault("embeddings") ?? ((azure || claude) && !azureMock ? "AzureOpenAI" : "Local"),
};
if (promptVersion != null) settings["GolfAssist:Ai:PromptVersion"] = promptVersion;
var configBuilder = new ConfigurationBuilder().AddInMemoryCollection(settings).AddEnvironmentVariables();
// azure-mock must never reach Azure, whatever the environment says.
if (azureMock) configBuilder.AddInMemoryCollection(new Dictionary<string, string?> { ["GolfAssist:Ai:AzureLive"] = "false", ["GolfAssist:AllowAzure"] = "false" });
var config = configBuilder.Build();
if ((azure || claude) && !azureMock)
{
    var live = config.GetValue("GolfAssist:Ai:AzureLive", false);
    var allow = config.GetValue("GolfAssist:AllowAzure", false);
    var endpoint = claude ? config["GolfAssist:Ai:AzureClaudeEndpoint"] : config["GolfAssist:Ai:AzureOpenAIEndpoint"];
    if (!live || !allow || string.IsNullOrWhiteSpace(endpoint))
    {
        Console.Error.WriteLine(claude
            ? "Claude eval needs GolfAssist__AllowAzure=true, GolfAssist__Ai__AzureLive=true and GolfAssist__Ai__AzureClaudeEndpoint (via env or .env.local). The key stays in AZURE_FOUNDRY_CLAUDE_API_KEY. Use --mode compare-fake for a no-spend report."
            : "Azure eval needs GolfAssist__AllowAzure=true, GolfAssist__Ai__AzureLive=true and GolfAssist__Ai__AzureOpenAIEndpoint (via env or .env.local). The API key stays in AZURE_OPENAI_API_KEY. Use --mode compare-fake for a no-spend report.");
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

var runMode = azureMock && !claude && !azure ? "azure-mock" : null;
var run = await ScoreGolden(golden, store, answers, llm, chatProvider, runMode);
WriteRun(run);
WriteAzureMeter();

var outPath = opts.GetValueOrDefault("out");
if (outPath != null)
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { summary = run.Summary, gates = run.Gates.Select(g => new { g.Name, g.Ok }), prompt_policy = run.Policy, items = run.Rows },
        new JsonSerializerOptions(Json.Options) { WriteIndented = true }));
}
return run.Gates.All(g => g.Ok) ? 0 : 1;


static async Task<ProviderRun> RunGolden(GoldenFile golden, string data, string provider, bool live, string embeddings, string? promptVersion = null)
{
    var price = string.Equals(provider, "AzureFoundryClaude", StringComparison.OrdinalIgnoreCase)
        ? ModelPrice.AzureClaudeHaiku55Global : ModelPrice.AzureGpt41MiniGlobal;
    var settings = new Dictionary<string, string?>
    {
        ["GolfAssist:DataPath"] = data,
        ["GolfAssist:Ai:ChatProvider"] = provider,
        ["GolfAssist:Ai:EmbeddingProvider"] = embeddings,
        ["GolfAssist:Ai:AzureLive"] = live ? "true" : "false",
        ["GolfAssist:AllowAzure"] = "false",
        ["GolfAssist:Ai:PriceGbpPer1MInput"] = price.InputPer1M.ToString(CultureInfo.InvariantCulture),
        ["GolfAssist:Ai:PriceGbpPer1MOutput"] = price.OutputPer1M.ToString(CultureInfo.InvariantCulture),
    };
    if (promptVersion != null) settings["GolfAssist:Ai:PromptVersion"] = promptVersion;
    // No environment variables: a leftover AzureLive=true must not turn this into a live call.
    var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    var sp = new ServiceCollection().AddLogging().AddGolfAssist(config).BuildServiceProvider();
    await sp.WarmUpGolfAssistAsync();
    var store = sp.GetRequiredService<CourseStore>();
    var answers = sp.GetRequiredService<AnswerService>();
    var modeName = string.Equals(provider, "AzureFoundryClaude", StringComparison.OrdinalIgnoreCase) ? "claude" : "azure";
    return await ScoreGolden(golden, store, answers, llm: true, provider: provider, modeName: modeName);
}

static async Task<ProviderRun> ScoreGolden(GoldenFile golden, CourseStore store, AnswerService answers, bool llm, string provider, string? modeName = null)
{
    var rows = new List<ItemResult>();
    int modelAsked = 0, modelServed = 0;
    double recallSum = 0; int recallN = 0, citeTotal = 0, citeOk = 0, invented = 0, forbidden = 0, unknownN = 0, unknownOk = 0, mustN = 0, mustOk = 0, advN = 0, advOk = 0;
    var latencies = new List<double>();
    long inputTokens = 0, outputTokens = 0;
    decimal cost = 0;
    foreach (var g in golden.Items)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await answers.AskAsync(g.Question, llm ? AnswerMode.Llm : AnswerMode.NoLlm);
        latencies.Add(sw.Elapsed.TotalMilliseconds);
        inputTokens += r.Usage.InputTokens;
        outputTokens += r.Usage.OutputTokens;
        cost += r.Usage.EstimatedCostGbp;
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
    modeName ??= string.Equals(provider, "AzureFoundryClaude", StringComparison.OrdinalIgnoreCase) ? "claude"
        : string.Equals(provider, "AzureOpenAI", StringComparison.OrdinalIgnoreCase) ? "azure"
        : llm ? "llm" : "no-llm";
    var policy = PromptRegistry.Policy(answers.Prompt);
    var summary = new Summary(
        DateTimeOffset.UtcNow, modeName, store.Courses.Count, golden.Items.Count,
        Math.Round(recallN == 0 ? 1 : recallSum / recallN, 4), Rate(citeOk, citeTotal), citeTotal, invented, forbidden,
        Rate(unknownOk, unknownN), Rate(mustOk, mustN), Rate(advOk, advN),
        Math.Round(latencies.OrderBy(x => x).ElementAt((int)Math.Ceiling(0.95 * latencies.Count) - 1), 1),
        Rate(golden.Items.Count - faithFail, golden.Items.Count), Rate(unknownOk, unknownN),
        provider, answers.ChatModelId ?? AnswerService.GroundedModelId, inputTokens, outputTokens, decimal.Round(cost, 6))
    {
        PromptVersion = answers.Prompt.Version,
        PromptSha256 = answers.Prompt.Sha256,
        ModelAnswerRate = llm ? Rate(modelServed, modelAsked) : null,
        PromptPolicy = Rate(policy.Count(x => x.Ok), policy.Count),
    };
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
    return new ProviderRun(summary, gates, rows, policy);
}

static void WriteRun(ProviderRun run)
{
    var summary = run.Summary;
    Console.WriteLine($"Golf Assist eval ({summary.Mode}) model={summary.ModelId ?? "(none)"} on {summary.Courses} courses, {summary.Items} golden items");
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
    Console.WriteLine($"  prompt                {summary.PromptVersion} (sha256 {summary.PromptSha256[..Math.Min(12, summary.PromptSha256.Length)]}), model {summary.ModelId}");
    if (summary.ModelAnswerRate is { } mar) Console.WriteLine($"  model answers served  {mar:P1}");
    Console.WriteLine($"  tokens                {summary.InputTokens} in / {summary.OutputTokens} out");
    Console.WriteLine($"  estimated cost        £{summary.EstimatedCostGbp:0.000000}");
    foreach (var x in run.Policy.Where(x => !x.Ok)) Console.WriteLine($"  ! prompt policy {x.Rule}: {x.Detail}");
    foreach (var r in run.Rows.Where(r => r.Problems.Count > 0)) Console.WriteLine($"  ! {r.Id} {r.Question}: {string.Join("; ", r.Problems)}");
    foreach (var (name, ok) in run.Gates) Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name}");
}

static void WriteComparison(ProviderRun a, ProviderRun b)
{
    Console.WriteLine("Golf Assist provider comparison (fake, no spend)");
    Console.WriteLine($"  {"metric",-24}{a.Summary.Provider,-42}{b.Summary.Provider}");
    Console.WriteLine($"  {"model",-24}{(a.Summary.ModelId ?? "(none)"),-42}{b.Summary.ModelId ?? "(none)"}");
    string Row(string name, string left, string right) => $"  {name,-24}{left,-42}{right}";
    Console.WriteLine(Row("prompt", a.Summary.PromptVersion, b.Summary.PromptVersion));
    Console.WriteLine(Row("recall", $"{a.Summary.Recall:P1}", $"{b.Summary.Recall:P1}"));
    Console.WriteLine(Row("citation correctness", $"{a.Summary.CitationCorrectness:P1}", $"{b.Summary.CitationCorrectness:P1}"));
    Console.WriteLine(Row("faithfulness", $"{a.Summary.Faithfulness:P1}", $"{b.Summary.Faithfulness:P1}"));
    Console.WriteLine(Row("p95 latency", $"{a.Summary.P95LatencyMs} ms", $"{b.Summary.P95LatencyMs} ms"));
    Console.WriteLine(Row("tokens in/out", $"{a.Summary.InputTokens}/{a.Summary.OutputTokens}", $"{b.Summary.InputTokens}/{b.Summary.OutputTokens}"));
    Console.WriteLine(Row("estimated cost", $"£{a.Summary.EstimatedCostGbp:0.000000}", $"£{b.Summary.EstimatedCostGbp:0.000000}"));
    var aFail = a.Gates.Count(g => !g.Ok);
    var bFail = b.Gates.Count(g => !g.Ok);
    Console.WriteLine(Row("gates failed", aFail.ToString(), bFail.ToString()));
    WriteRun(a);
    WriteRun(b);
}

static object ToCompareRow(ProviderRun run) => new
{
    provider = run.Summary.Provider,
    model_id = run.Summary.ModelId,
    prompt_version = run.Summary.PromptVersion,
    prompt_sha256 = run.Summary.PromptSha256,
    summary = run.Summary,
    gates = run.Gates.Select(g => new { g.Name, g.Ok }),
    prompt_policy = run.Policy,
    items = run.Rows,
};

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
    double Faithfulness, double RefusalAccuracy, string? Provider = null, string? ModelId = null, long InputTokens = 0, long OutputTokens = 0, decimal EstimatedCostGbp = 0)
{
    public string PromptVersion { get; init; } = "";
    public string PromptSha256 { get; init; } = "";
    /// <summary>llm modes only: share of model calls whose reply passed every check and was served.</summary>
    public double? ModelAnswerRate { get; init; }
    /// <summary>Share of prompt policy rules met (1 = all).</summary>
    public double PromptPolicy { get; init; }
}
record ProviderRun(Summary Summary, (string Name, bool Ok)[] Gates, List<ItemResult> Rows, IReadOnlyList<PromptPolicyResult> Policy);
