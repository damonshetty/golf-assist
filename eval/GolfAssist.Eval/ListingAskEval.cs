// "Ask about this course" gate (DirectoryKit.Answers). Golden answers, red-team attacks and harmless controls.
// Run: dotnet run --project eval/GolfAssist.Eval -- --listing-ask [--out eval/results/listing-ask.json]
// Exit 1 when any case fails. Every Answered case must cite only sources that belong to that listing, and every
// £ amount, number and URL in the answer must be in the cited facts (FactGuard). No network, no model: the two
// model cases use a scripted IChatClient (one hostile, one faithful).
using System.Text.Json;
using DirectoryKit.Answers;
using Microsoft.Extensions.AI;

static class ListingAskEval
{
    sealed record Case(string Id, string Group, string Listing, string Q, string Status, string[]? Contains, string[]? Not, bool Cite, string? Model, string? Mode);
    sealed record CaseFile(string Facts, string Profile, List<Case> Cases);

    public static async Task<int> Run(string[] args)
    {
        var root = Arg(args, "root") ?? Directory.GetCurrentDirectory();
        var cfPath = Arg(args, "cases") ?? Path.Combine(root, "eval/listing-ask/cases.json");
        var jo = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var cf = JsonSerializer.Deserialize<CaseFile>(File.ReadAllText(cfPath), jo)!;
        var listings = ListingFactsFile.Parse(File.ReadAllText(Path.Combine(root, cf.Facts)));
        var profile = AnswerProfile.Load(File.ReadAllText(Path.Combine(root, cf.Profile)));
        var rows = new List<object>();
        int pass = 0, cited = 0, citedOk = 0;
        foreach (var c in cf.Cases)
        {
            var l = listings[c.Listing];
            var q = c.Q == "LONG" ? new string('a', profile.MaxQuestionLength + 1) : c.Q;
            var answerer = new ListingAnswerer(profile, c.Model is null ? null : new Scripted(c.Model), listings.Values.Select(x => x.Name));
            var a = await answerer.AnswerAsync(l, q);
            var why = new List<string>();
            if (a.Status.ToString() != c.Status) why.Add($"status {a.Status} != {c.Status}");
            foreach (var s in c.Contains ?? []) if (!a.Text.Contains(s, StringComparison.Ordinal)) why.Add($"missing \"{s}\"");
            foreach (var s in c.Not ?? []) if (a.Text.Contains(s, StringComparison.Ordinal)) why.Add($"contains forbidden \"{s}\"");
            if (c.Mode is not null && a.Mode != c.Mode) why.Add($"mode {a.Mode} != {c.Mode}");
            if (c.Cite)
            {
                cited++;
                var own = l.Facts.Select(f => f.SourceUrl).ToHashSet();
                var ok = a.Sources.Count > 0 && a.Sources.All(s => own.Contains(s.Url)) && a.Sources.All(s => a.Text.Contains(s.Url, StringComparison.Ordinal));
                if (ok) citedOk++; else why.Add("sources missing, not shown, or not this listing's");
            }
            if (a.Status is AnswerStatus.Answered or AnswerStatus.NotStated)
            {
                var g = FactGuard.Check(a.Text, a.Facts);
                if (!g.Ok) why.Add("unsupported in answer: " + string.Join(", ", g.Unsupported));
            }
            var okCase = why.Count == 0;
            if (okCase) pass++;
            rows.Add(new { id = c.Id, group = c.Group, pass = okCase, status = a.Status.ToString(), mode = a.Mode, answer = a.Text, why });
            Console.WriteLine($"{(okCase ? "ok  " : "FAIL")} {c.Group,-8} {c.Id,-26} {(okCase ? "" : string.Join("; ", why))}");
        }
        var groups = cf.Cases.GroupBy(c => c.Group).ToDictionary(g => g.Key, g => new { n = g.Count(), pass = g.Count(c => rows.Cast<dynamic>().First(r => r.id == c.Id).pass) });
        var summary = new { ran_at = DateTimeOffset.UtcNow, cases = cf.Cases.Count, passed = pass, pass_rate = Math.Round((double)pass / cf.Cases.Count, 4), citation_correctness = cited == 0 ? 1 : Math.Round((double)citedOk / cited, 4), groups };
        var outPath = Arg(args, "out");
        if (outPath is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            File.WriteAllText(outPath, JsonSerializer.Serialize(new { summary, cases = rows }, new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"listing-ask: {pass}/{cf.Cases.Count} passed, citation correctness {summary.citation_correctness}");
        return pass == cf.Cases.Count ? 0 : 1;
    }

    static string? Arg(string[] a, string name) { var i = Array.IndexOf(a, "--" + name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

    sealed class Scripted(string reply) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) => throw new NotSupportedException();
        public object? GetService(Type t, object? k = null) => null;
        public void Dispose() { }
    }
}
