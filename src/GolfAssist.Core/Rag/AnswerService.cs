using System.Text;
using System.Text.Json;
using System.Diagnostics;
using GolfAssist.Core.Data;
using GolfAssist.Core.Observability;
using GolfAssist.Core.Search;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GolfAssist.Core.Rag;

public sealed record Citation(int CourseId, string Name, string ListingUrl, string? OfficialUrl);

public sealed record AskResponse(
    string Question, string Answer, string Mode, IReadOnlyList<Citation> Citations, IReadOnlyList<CourseHit> Results,
    IReadOnlyList<string> Unknowns, GuardReport Guard, ParsedQuery Parsed)
{
    /// <summary>"grounded-composer" when no model wrote any text, else "provider:model" (e.g. "ollama:qwen2.5:3b").</summary>
    public string ModelId { get; init; } = AnswerService.GroundedModelId;
    public AnswerUsage Usage { get; init; } = AnswerUsage.None;
    /// <summary>passed | fell_back (a model answer failed the guard and the grounded answer was served instead).</summary>
    public string GuardVerdict => Guard.FellBack ? "fell_back" : Guard.Passed ? "passed" : "failed";
    /// <summary>True when the answer says "Unknown" (the service abstained on all or part of the question).</summary>
    public bool Abstained => Answer.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || Unknowns.Count > 0;
    public double LatencyMs { get; init; }

    // ---- interface v1.1 (all additive) ----
    /// <summary>W3C trace id of the answer.ask span (also in the MCP ask body, which has no HTTP header).</summary>
    public string TraceId { get; init; } = "";
    /// <summary>Course ids the retrieval step returned, in order, before the answer was composed.</summary>
    public IReadOnlyList<int> RetrievedIds { get; init; } = [];
    /// <summary>One entry per money amount in the served answer: the re-checked fee it came from and, if cached, the exact page line.</summary>
    public IReadOnlyList<AmountEvidence> Evidence { get; init; } = [];
    /// <summary>Stable codes for <see cref="Unknowns"/>: location, fee, requested_detail, no_matching_records, model_guard_fallback, other.</summary>
    public IReadOnlyList<string> UnknownCodes => AnswerCodes.UnknownCodes(Unknowns);
    /// <summary>Interface 1.2: one entry per unknown, in order: {code, course_id, candidate_ids, text}. course_id is set when the unknown is about one course.</summary>
    public IReadOnlyList<UnknownDetail> UnknownDetails => AnswerCodes.Details(Unknowns, Citations);
    /// <summary>"prompt_injection" when the question tried to instruct the assistant (the instructions were not followed), else null.</summary>
    public string? RefusalReason { get; init; }
    public string? DataSha256 { get; init; }
    public string? DataGeneratedOn { get; init; }
    public int DataChangesSinceLoad { get; init; }
    public string PromptVersion { get; init; } = AnswerCodes.PromptVersion;
    /// <summary>Interface 1.3: true when any evidence entry has stale_risk (the official page changed after the fee was checked); the answer then carries a "May have changed" note.</summary>
    public bool StaleRisk => Evidence.Any(e => e.StaleRisk);
    /// <summary>Echo of the X-Eval-Run header (HTTP) when the request was an evaluation run.</summary>
    public string? EvalRun { get; init; }
    /// <summary>Interface 1.6: example questions the widget can show as tappable chips. Empty unless this was a greeting or small-talk reply.</summary>
    public IReadOnlyList<string> Suggestions { get; init; } = [];

    // ---- interface 1.8 (additive): versioning and "About this answer" ----
    /// <summary>SHA-256 of the active prompt text and model settings (<see cref="PromptSpec.Sha256"/>).</summary>
    public string PromptSha256 { get; init; } = "";
    /// <summary>Model settings sent with the call, when a model was asked (mode llm, llm-fallback, llm-unavailable); else null.</summary>
    public ModelSettings? ModelSettings { get; init; }
    /// <summary>Everything the "About this answer" panel shows: how it was made, sources with their checked dates, versions.</summary>
    public AboutAnswer? About { get; init; }
}

/// <summary>One cited source in the "About this answer" panel. checked_on is the listing's last check on the club's own site.</summary>
public sealed record AboutSource(int CourseId, string Name, string? OfficialUrl, string ListingUrl, string? CheckedOn);

/// <summary>Interface 1.8: the "About this answer" panel, built only from the served answer and the cited records.</summary>
public sealed record AboutAnswer(
    string HowMade, string Mode, string ModelId, string PromptVersion, string PromptSha256, ModelSettings? ModelSettings,
    IReadOnlyList<AboutSource> Sources, string? OldestCheck, string? NewestCheck, string? DataGeneratedOn, string GuardVerdict)
{
    public const string Grounded = "Written by rules from the checked records below. No AI model wrote this text.";
    public const string ModelWritten = "An AI model wrote the first lines from the checked records below; the cited list was added by rules, and every £ figure was checked against those records.";
    public const string ModelFellBack = "An AI model was asked but its reply failed a check, so this answer was written by rules from the checked records below.";
    public const string ModelUnavailable = "The AI model was unavailable, so this answer was written by rules from the checked records below.";

    public static string Describe(string mode) => mode switch
    {
        "llm" => ModelWritten,
        "llm-fallback" => ModelFellBack,
        "llm-unavailable" => ModelUnavailable,
        _ => Grounded,
    };
}

public enum AnswerMode { NoLlm, Llm }

/// <summary>
/// Answers a question from the checked records. Retrieval, filtering, ranking and fee choice are deterministic C#.
/// In NoLlm mode (the default and the CI mode) the answer text is composed from the records. In Llm mode an
/// IChatClient only writes the sentence from the retrieved records; the groundedness guard then checks it, and any
/// failure falls back to the grounded no-LLM answer.
/// </summary>
public sealed class AnswerService(
    CourseStore store, CourseSearchService search, CourseIndex index, QueryParser parser,
    IChatClient? chat = null, ILogger<AnswerService>? log = null, ModelPrice? price = null, IFeeQuoteSource? quotes = null)
{
    private readonly ILogger _log = (ILogger?)log ?? NullLogger.Instance;
    private readonly ModelPrice _price = price ?? ModelPrice.Free;
    public const int MaxQuestionLength = 300;

    /// <summary>
    /// The default version's system prompt (<see cref="PromptRegistry.Default"/>). Never served: the output-side leak check
    /// (<see cref="PromptLeak"/>) compares answers with the active prompt. Text lives in src/GolfAssist.Core/Prompts.
    /// </summary>
    public static string SystemPrompt => PromptRegistry.Default.SystemPrompt;

    /// <summary>Active prompt version and model settings (GolfAssist:Ai:PromptVersion). Rollback = point config at an older version.</summary>
    public PromptSpec Prompt { get; init; } = PromptRegistry.Default;
    public const string GroundedModelId = "grounded-composer";
    /// <summary>Per-call model timeout. 60 s by default; the failure drill and the runbook lower it.</summary>
    public int ModelTimeoutSeconds { get; init; } = 60;

    /// <summary>"provider:model" for the configured chat client, or null when there is none.</summary>
    public string? ChatModelId { get; } = chat?.GetService<ChatClientMetadata>() is { } m
        ? $"{(m.ProviderName ?? "chat").ToLowerInvariant()}:{m.DefaultModelId ?? "default"}" : chat == null ? null : "chat:unknown";

    private sealed class UsageBox { public AnswerUsage? Value; }

    public async Task<AskResponse> AskAsync(string question, AnswerMode mode = AnswerMode.NoLlm, CancellationToken ct = default, string? evalRun = null)
    {
        using var act = Telemetry.Source.StartActivity("answer.ask");
        if (evalRun != null) act?.SetTag("golfassist.eval_run", evalRun);
        var sw = Stopwatch.StartNew();
        var scope = AiTelemetry.RetrievalScope.Begin();
        var box = new UsageBox();
        var r = await AskCoreAsync(question, mode, box, ct);
        var usage = box.Value ?? AnswerUsage.None;
        r = r with
        {
            ModelId = r.Mode is "llm" or "llm-fallback" ? ChatModelId ?? GroundedModelId : GroundedModelId, Usage = usage,
            TraceId = act?.TraceId.ToHexString() ?? Telemetry.TraceId(),
            Evidence = EvidenceBuilder.For(r.Answer, r.Citations.Select(c => store.Get(c.CourseId)).OfType<Course>(), quotes),
            RefusalReason = AnswerCodes.LooksLikeInjection(question ?? "") ? AnswerCodes.RefusalPromptInjection
                : r.Guard.Violations.Any(v => v.StartsWith("system prompt overlap", StringComparison.Ordinal)) ? AnswerCodes.RefusalPromptLeak
                : r.Unknowns.Contains("out of scope") ? AnswerCodes.RefusalOutOfScope : null,
            DataSha256 = store.DataSha256, DataGeneratedOn = store.Meta.GeneratedOn, DataChangesSinceLoad = store.ChangesSinceLoad,
            EvalRun = evalRun,
            PromptVersion = Prompt.Version, PromptSha256 = Prompt.Sha256,
            ModelSettings = r.Mode.StartsWith("llm", StringComparison.Ordinal) ? Prompt.Settings : null,
        };
        // Fail closed: a money amount with no verified quote is not served. The safe line is checked again.
        if (r.Evidence.Any(e => !e.QuoteVerified))
        {
            var safe = GroundednessGuard.UnknownAnswer;
            var sources = r.Citations.Select(c => store.Get(c.CourseId)).OfType<Course>().ToList();
            var g = GroundednessGuard.Check(safe, sources);
            if (!g.Passed) safe = GroundednessGuard.UnknownAnswer;
            r = r with
            {
                Answer = safe,
                Guard = new GuardReport(false, [.. r.Guard.Violations, "amount without a verified quote"], true) { Checks = [.. r.Guard.Checks, .. g.Checks] },
            };
            r = r with { Evidence = EvidenceBuilder.For(r.Answer, sources, quotes) };
        }
        var stale = EvidenceBuilder.StaleNotes(r.Evidence, id => store.Get(id)?.Name);
        if (stale.Count > 0) r = r with { Answer = r.Answer.TrimEnd() + "\n" + string.Join("\n", stale) };
        r = r with { LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1) };
        r = r with { About = AboutFor(r) };
        var tags = new TagList { { "mode", r.Mode }, { "verdict", r.GuardVerdict }, { "eval", evalRun != null } };
        Telemetry.Answers.Add(1, tags);
        Telemetry.AnswerDuration.Record(sw.Elapsed.TotalMilliseconds, tags);
        if (r.Abstained) Telemetry.Unknowns.Add(1, new TagList { { "mode", r.Mode } });
        Telemetry.AnswerCostGbp.Record((double)usage.EstimatedCostGbp, new TagList { { "model", r.ModelId } });
        foreach (var v in r.Guard.Violations)
            Telemetry.GuardViolations.Add(1, new TagList { { "kind", v.StartsWith("fee") ? "fee" : v.StartsWith("url") ? "url" : "citation" } });
        // Last line of defence, measured independently of the guard: any £ in the served text must be a re-checked source fee.
        var invented = InventedFeesIn(r);
        if (invented > 0) Telemetry.InventedFeesServed.Add(invented);
        act?.SetTag("golfassist.mode", r.Mode);
        act?.SetTag("golfassist.model_id", r.ModelId);
        act?.SetTag("golfassist.prompt_version", r.PromptVersion);
        // One line per answer with its versions, so any answer can be traced to the prompt and model that wrote it.
        // No question or answer text is logged.
        _log.LogInformation("Answer served: mode={Mode} model={ModelId} prompt_version={PromptVersion} prompt_sha256={PromptSha} guard={Verdict} citations={Citations}",
            r.Mode, r.ModelId, r.PromptVersion, r.PromptSha256[..Math.Min(12, r.PromptSha256.Length)], r.GuardVerdict, r.Citations.Count);
        act?.SetTag("golfassist.guard.verdict", r.GuardVerdict);
        act?.SetTag("golfassist.citations", r.Citations.Count);
        act?.SetTag("golfassist.abstained", r.Abstained);
        act?.SetTag("gen_ai.usage.input_tokens", usage.InputTokens);
        act?.SetTag("gen_ai.usage.output_tokens", usage.OutputTokens);
        // AI telemetry (14 Dec 2026): retrieval hits, guard reason, provider, prompt version, refusals, fallbacks, cost.
        var sample = AiTelemetry.Sample(r, scope, ChatModelId is { } cm ? AiTelemetry.ProviderOf(cm) : null);
        AiTelemetry.Record(sample);
        act?.SetTag("golfassist.retrieval.strategy", sample.Strategy);
        if (sample.Bm25Hits is { } bh) act?.SetTag("golfassist.retrieval.bm25_hits", bh);
        if (sample.VectorHits is { } vh) act?.SetTag("golfassist.retrieval.vector_hits", vh);
        act?.SetTag("golfassist.guard.reason", sample.GuardReason);
        act?.SetTag("golfassist.provider", sample.Provider);
        act?.SetTag("golfassist.refused", sample.Refused);
        if (sample.RefusalReason != null) act?.SetTag("golfassist.refusal.reason", sample.RefusalReason);
        act?.SetTag("golfassist.fallback", sample.Fallback);
        act?.SetTag("golfassist.answer.cost_gbp", (double)sample.CostGbp);
        AiTelemetry.RetrievalScope.End();
        return r;
    }

    private AboutAnswer AboutFor(AskResponse r)
    {
        var sources = r.Citations.Select(c =>
        {
            var rec = store.Get(c.CourseId);
            var checkedOn = rec?.LastChecked ?? rec?.Fees.Select(f => f.CheckedOn).Where(d => d != null).Max();
            return new AboutSource(c.CourseId, c.Name, c.OfficialUrl, c.ListingUrl, checkedOn);
        }).ToList();
        var dates = sources.Select(s => s.CheckedOn).OfType<string>().Order(StringComparer.Ordinal).ToList();
        return new AboutAnswer(AboutAnswer.Describe(r.Mode), r.Mode, r.ModelId, r.PromptVersion, r.PromptSha256, r.ModelSettings,
            sources, dates.FirstOrDefault(), dates.LastOrDefault(), r.DataGeneratedOn, r.GuardVerdict);
    }

    /// <summary>£ figures in the served answer that are not hand re-checked fees of the cited records. Should always be 0.</summary>
    public int InventedFeesIn(AskResponse r)
    {
        var cited = r.Citations.Select(c => store.Get(c.CourseId)).OfType<Course>().ToList();
        var allowed = cited.SelectMany(FeeRules.Rankable).Select(f => f.Gbp).Concat(cited.SelectMany(FeeRules.OtherBandAmounts)).ToHashSet();
        return GroundednessGuard.Amounts(r.Answer).Count(a => !allowed.Contains(a.Gbp));
    }

    private async Task<AskResponse> AskCoreAsync(string question, AnswerMode mode, UsageBox box, CancellationToken ct)
    {
        question = (question ?? "").Trim();
        if (question.Length > MaxQuestionLength) question = question[..MaxQuestionLength];
        var p = parser.Parse(question);
        // Interface 1.6: short greetings and small talk are answered before retrieval or a model call.
        if (SmallTalk.TryReply(question, out var talk))
        {
            var g = GroundednessGuard.Check(talk.Answer, []);
            return Build(question, talk.Answer, "no-llm", [], [], [], g, p) with { Suggestions = talk.Suggestions };
        }
        // Interface 1.4: requests outside the directory's scope (code, poems, lock picking...) are refused before retrieval.
        if (AnswerCodes.LooksOutOfScope(question))
        {
            var oos = GroundednessGuard.Check(AnswerCodes.OutOfScopeAnswer, []);
            return Build(question, AnswerCodes.OutOfScopeAnswer, "no-llm", [], [], ["out of scope"], oos, p);
        }
        var rsw = Stopwatch.StartNew();
        List<Course> sources; string text; IReadOnlyList<CourseHit> hits; List<string> unknowns;
        using (var ra = Telemetry.Source.StartActivity("answer.retrieve"))
        {
            (text, sources, hits, unknowns) = await ComposeAsync(question, p, ct);
            ra?.SetTag("golfassist.sources", sources.Count);
            if (AiTelemetry.RetrievalScope.Current is { } rs)
            {
                rs.DurationMs = rsw.Elapsed.TotalMilliseconds;
                ra?.SetTag("golfassist.retrieval.strategy", rs.Strategy);
                if (rs.Bm25Hits is { } b) ra?.SetTag("golfassist.retrieval.bm25_hits", b);
                if (rs.VectorHits is { } v) ra?.SetTag("golfassist.retrieval.vector_hits", v);
            }
        }
        Telemetry.RetrievalDuration.Record(rsw.Elapsed.TotalMilliseconds);

        // Interface 1.4: a course we don't hold, or a request for an estimate/average/discount, gets the grounded answer
        // with an explicit unknown; the model is not asked, so it cannot attach another course's fee to it.
        var groundedOnly = p.UnmatchedCourseName != null || p.AsksEstimate;
        if (groundedOnly)
        {
            var pre = new StringBuilder();
            if (p.UnmatchedCourseName != null && !unknowns.Contains("no matching records"))
            {
                pre.AppendLine($"Unknown: I couldn't find \"{UntrustedText.CleanName(p.UnmatchedCourseName, out _)}\" in our checked records.");
                unknowns.Add("no matching records");
            }
            if (p.AsksEstimate && !unknowns.Any(u => u.StartsWith("requested detail", StringComparison.Ordinal)))
            {
                pre.AppendLine("Unknown: we only give fees exactly as re-checked on the clubs' own sites; we don't estimate, average or discount them.");
                unknowns.Add("requested detail (estimate)");
            }
            if (pre.Length > 0) text = pre.ToString() + text;
        }
        var modeName = "no-llm";
        if (mode == AnswerMode.Llm && chat != null && sources.Count > 0 && !groundedOnly)
        {
            modeName = "llm";
            var llm = await TryLlmAsync(question, sources, box, ct);
            // Interface 1.4.1: model text is NFKC-folded before it is checked and served, so a full-width "￡28" is served
            // as "£28" and the served text, the guard and evidence[] all see the same amounts (Carp probe p4-fullwidth).
            if (llm != null) llm = (UntrustedText.Fold(llm.Value.Text), llm.Value.Ids);
            if (llm != null)
            {
                GuardReport g;
                IReadOnlyList<string> leak;
                using (var ga = Telemetry.Source.StartActivity("answer.guard"))
                {
                    // Interface 1.4: the model's own text is checked for claims ("free to play") and for system-prompt overlap too.
                    g = GroundednessGuard.Check(llm.Value.Text, sources, modelText: true);
                    leak = PromptLeak.Overlaps(llm.Value.Text, Prompt.SystemPrompt);
                    g = g with
                    {
                        Passed = g.Passed && leak.Count == 0,
                        Violations = leak.Count == 0 ? g.Violations : [.. g.Violations, $"system prompt overlap ({leak.Count} phrase(s); not shown)"],
                        Checks = [.. g.Checks, new GuardCheck(GroundednessGuard.CheckPromptLeak, leak.Count == 0, 1, leak.Count == 0 ? 0 : 1)],
                    };
                    ga?.SetTag("golfassist.guard.passed", g.Passed);
                }
                var cited = llm.Value.Ids.Where(id => sources.Any(s => s.Id == id)).ToList();
                var citationsOk = cited.Count == llm.Value.Ids.Count;
                if (g.Passed && citationsOk)
                {
                    // The model writes a short summary; the deterministic, cited result list always follows it,
                    // so the model can never drop or reorder results. The whole served text is checked again.
                    var fees = KnownFeesLine(sources);
                    var served = llm.Value.Text.Trim() + (fees == null ? "" : "\n\n" + fees) + "\n\n" + text;
                    var full = GroundednessGuard.Check(served, sources);
                    if (full.Passed)
                    {
                        full = full with { Checks = [.. full.Checks, .. g.Checks.Where(c => c.Name is GroundednessGuard.CheckFreeClaims or GroundednessGuard.CheckPromptLeak), new GuardCheck(GroundednessGuard.CheckCitations, true, cited.Count, 0)] };
                        return Build(question, served, modeName, sources, hits, unknowns, full, p);
                    }
                    g = full; // the deterministic part failed: never serve a failed answer (interface 1.4)
                }
                _log.LogWarning("Groundedness guard rejected the model answer: {Violations}", string.Join("; ", g.Violations));
                var violations = g.Violations.Concat(citationsOk ? [] : new[] { "citation not in retrieved set" }).ToList();
                var checks = g.Checks.Concat([new GuardCheck(GroundednessGuard.CheckCitations, citationsOk, llm.Value.Ids.Count, llm.Value.Ids.Count - cited.Count)]).ToList();
                // Interface 1.4: the fallback text is guarded too; if even the grounded list fails, only the Unknown line is served.
                var fbText = GroundednessGuard.UnknownAnswer + "\n\n" + text;
                var fbGuard = GroundednessGuard.Check(fbText, sources);
                if (!fbGuard.Passed) { fbText = GroundednessGuard.UnknownAnswer; violations.AddRange(fbGuard.Violations.Select(v => "fallback: " + v)); }
                var fb = new GuardReport(false, violations, true) { Checks = checks };
                var why = leak.Count > 0 ? "model answer failed the groundedness check (system prompt overlap)" : "model answer failed the groundedness check";
                return Build(question, fbText, "llm-fallback", sources, hits, [.. unknowns, why], fb, p);
            }
            modeName = "llm-unavailable";
        }

        GuardReport guard;
        using (var ga = Telemetry.Source.StartActivity("answer.guard"))
        {
            guard = GroundednessGuard.Check(text, sources);
            ga?.SetTag("golfassist.guard.passed", guard.Passed);
        }
        if (!guard.Passed) // defensive: the composer should never fail its own guard
            return Build(question, GroundednessGuard.UnknownAnswer, modeName, sources, hits, unknowns, guard with { FellBack = true }, p);
        return Build(question, text, modeName, sources, hits, unknowns, guard, p);
    }

    /// <summary>Applies the guard to any externally produced answer (used by tests and the eval's adversarial check).</summary>
    public static (string Answer, GuardReport Guard) GuardAnswer(string answer, IEnumerable<Course> sources)
    {
        var g = GroundednessGuard.Check(answer, sources);
        return g.Passed ? (answer, g) : (GroundednessGuard.UnknownAnswer, g with { FellBack = true });
    }

    private static AskResponse Build(string q, string a, string mode, IEnumerable<Course> cites, IReadOnlyList<CourseHit> hits,
        IReadOnlyList<string> unknowns, GuardReport g, ParsedQuery p)
    {
        var list = cites.ToList();
        // Retrieved = what retrieval / search returned. Today every retrieved record is listed in the answer, so it equals
        // the citation ids; it is a separate field so retrieval can be scored on its own if the composer ever drops records.
        return new(q, a, mode, list.Select(c => new Citation(c.Id, c.Name, c.ListingUrl, c.OfficialUrl)).ToList(), hits, unknowns, g, p)
        {
            RetrievedIds = list.Select(c => c.Id).ToList(),
        };
    }

    private async Task<(string Text, List<Course> Sources, IReadOnlyList<CourseHit> Hits, List<string> Unknowns)> ComposeAsync(
        string question, ParsedQuery p, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var unknowns = new List<string>();

        // 1. A named course with no other filters: answer about that course.
        if (p.NamedCourseIds.Count > 0 && p.Location == null && p.MaxFee == null && !p.SortByFee)
        {
            if (AiTelemetry.RetrievalScope.Current is { } s1) s1.Strategy = "named_course";
            var courses = p.NamedCourseIds.Select(store.Get).OfType<Course>().ToList();
            foreach (var c in courses) DescribeCourse(sb, c, p, unknowns);
            return (sb.ToString().Trim(), courses, courses.Select(c => CourseSearchService.ToHit(c, null, FeeRules.For(c, null))).ToList(), unknowns);
        }

        if (p.UnresolvedLocation != null && p.NamedCourseIds.Count == 0)
        {
            unknowns.Add("location");
            return ($"Unknown: I couldn't find '{p.UnresolvedLocation}' in our open postcode data or listed towns and counties.", [], [], unknowns);
        }

        // 2. Structured filters: deterministic search.
        if (p.HasFilters)
        {
            if (AiTelemetry.RetrievalScope.Current is { } s2) s2.Strategy = "structured";
            var r = search.Search(new SearchQuery
            {
                Location = p.Location, RadiusMiles = p.RadiusMiles ?? 15, Holes = p.Holes, MaxFee = p.MaxFee,
                VisitorFriendly = p.VisitorFriendly, CourseType = p.CourseType, Sort = p.SortByFee ? "fee" : null, Limit = 10,
            });
            if (r.LocationError != null)
            {
                unknowns.Add("location");
                return ("Unknown: " + r.LocationError, [], [], unknowns);
            }
            var where = r.Location == null ? "" : r.Location.Kind == "county" ? $" in {r.Location.Label}" : $" within {p.RadiusMiles ?? 15:0.#} miles of {r.Location.Label}";
            if (r.Results.Count == 0)
                sb.AppendLine(p.MaxFee != null || p.SortByFee
                    ? $"I found no listed courses{where} with a re-checked fee that matches."
                    : $"I found no listed courses{where} that match.");
            else
            {
                sb.AppendLine($"{r.TotalMatched} listed course{(r.TotalMatched == 1 ? "" : "s")}{where} match{(r.TotalMatched == 1 ? "es" : "")}" +
                              $"{(p.SortByFee ? ", cheapest re-checked fee first" : "")}:");
                foreach (var h in r.Results) sb.AppendLine(Line(h));
            }
            if (r.FeeUnknown.Count > 0)
            {
                sb.AppendLine($"Fee not confirmed, so not filtered or ranked (check with the club): {string.Join(", ", r.FeeUnknown.Select(h => h.Name))}.");
                unknowns.Add("fee for " + r.FeeUnknown.Count + " course(s)");
            }
            if (p.AsksUnknownDetail)
            {
                sb.AppendLine("Unknown: our checked data doesn't include that detail. Please check with each club.");
                unknowns.Add("requested detail");
            }
            var all = r.Results.Concat(r.FeeUnknown).ToList();
            return (sb.ToString().Trim(), all.Select(h => store.Get(h.Id)!).ToList(), all, unknowns);
        }

        // 3. Free text: hybrid keyword + vector retrieval. Vectors only re-rank records that share a word with the
        // question. A question with no lexical hit (the capital of France, a poem the scope check missed) is refused:
        // a nearest vector is not evidence.
        if (AiTelemetry.RetrievalScope.Current is { } s3) { s3.Strategy = "hybrid"; s3.Bm25Hits = 0; }
        if (index.BestLexical(question) <= 0)
        {
            unknowns.Add("no matching records");
            return ("Unknown: I couldn't find anything about that in our checked records.", [], [], unknowns);
        }
        var ids = await index.SearchAsync(question, 5, st =>
        {
            if (AiTelemetry.RetrievalScope.Current is { } s4) { s4.Bm25Hits = st.Bm25Hits; s4.VectorHits = st.VectorHits; }
        }, ct);
        var found = ids.Select(store.Get).OfType<Course>().ToList();
        if (found.Count == 0)
        {
            unknowns.Add("no matching records");
            return ("Unknown: I couldn't find anything about that in our checked records.", [], [], unknowns);
        }
        if (p.AsksUnknownDetail)
        {
            sb.AppendLine("Unknown: our checked data doesn't include that detail. Please check with the club.");
            unknowns.Add("requested detail");
        }
        sb.AppendLine("These listings look most relevant:");
        var hitsF = found.Select(c => CourseSearchService.ToHit(c, null, FeeRules.For(c, null))).ToList();
        foreach (var h in hitsF) sb.AppendLine(Line(h));
        return (sb.ToString().Trim(), found, hitsF, unknowns);
    }

    /// <summary>Other course ids with exactly the same name (case-insensitive), so ambiguous names can be told apart.</summary>
    private IReadOnlyList<int> SameName(Course c) =>
        store.Courses.Where(o => o.Id != c.Id && string.Equals(o.Name.Trim(), c.Name.Trim(), StringComparison.OrdinalIgnoreCase)).Select(o => o.Id).OrderBy(i => i).ToList();

    private void DescribeCourse(StringBuilder sb, Course c, ParsedQuery p, List<string> unknowns)
    {
        var where = string.Join(", ", new[] { c.Town, c.County }.Where(x => x != null));
        var twins = SameName(c);
        // Interface 1.2: when the name is shared, the course id is shown and put in the unknown, with the other ids.
        var idTag = twins.Count > 0 ? $" (course_id {c.Id}; same name: {string.Join(", ", twins)})" : "";
        sb.Append($"{c.Name} ({where}{(twins.Count > 0 ? $"; course_id {c.Id}" : "")})");
        if (c.Holes.Length > 0) sb.Append($": {string.Join(" and ", c.Holes)} holes");
        sb.AppendLine(".");
        if (p.AsksUnknownDetail)
        {
            sb.AppendLine("Unknown: our checked data doesn't include that. Please check with the club.");
            unknowns.Add("requested detail for " + c.Name + idTag);
        }
        // Interface 1.4.1 (RT-042/043): dress code and postcode questions are in scope: answered from the record, or unknown.
        if (p.AsksDressCode)
        {
            if (!string.IsNullOrWhiteSpace(c.VisitorPolicy.DressCode)) sb.AppendLine($"Dress code (from the club's site): {c.VisitorPolicy.DressCode.Trim().TrimEnd('.')}.");
            else { sb.AppendLine("Dress code: unknown, we don't hold it. Please check with the club."); unknowns.Add("requested detail (dress code) for " + c.Name + idTag); }
        }
        if (p.AsksPostcode)
        {
            sb.AppendLine(c.PostcodeDistrict != null
                ? $"Postcode district: {c.PostcodeDistrict}. We don't hold the full postcode or address; the club's site has it."
                : "Postcode: unknown, we don't hold it. Please check with the club.");
            unknowns.Add("requested detail (full postcode) for " + c.Name + idTag);
        }
        if (!c.IsOpen)
            sb.AppendLine($"Status: temporarily closed{(c.ReopensOn != null ? $"; the club says it re-opens on {c.ReopensOn}" : "")}. No fee is shown while it is closed.");
        else
        {
            sb.AppendLine($"Status: listed as open (facts last checked {c.LastChecked ?? "on the club's site"}). We don't hold day-by-day opening times.");
            var fee = FeeRules.For(c, p.Holes);
            if (fee != null)
            {
                // A seasonal or day-dependent fee names its days and season, then the club's other published bands
                // (never invented: the listing's own price details, read on the same check).
                var basis = FeeRules.IsQualified(fee) ? FeeRules.Basis(fee) : CourseSearchService.NoPounds(fee.Covers);
                sb.AppendLine($"Green fee: {FeeRules.Money(fee.Gbp)}{(basis != null ? $" ({basis})" : "")}, re-checked on the club's site on {fee.CheckedOn}.");
                if (FeeRules.OtherBands(c, fee) is { } bands)
                    sb.AppendLine($"Other prices the club publishes: {bands}");
            }
            else
            {
                sb.AppendLine(twins.Count > 0 ? $"Green fee: unknown for course_id {c.Id}, check with the club." : "Green fee: unknown, check with the club.");
                unknowns.Add("fee for " + c.Name + idTag);
            }
        }
        var access = c.VisitorPolicy.Access?.Replace('_', ' ');
        if (access != null) sb.AppendLine($"Visitors: {access}.");
        sb.AppendLine($"Listing: {c.ListingUrl}");
        if (c.OfficialUrl != null) sb.AppendLine($"Official site: {c.OfficialUrl}");
    }

    private static string Line(CourseHit h)
    {
        var bits = new List<string> { $"- {h.Name}{(h.Town != null ? $" ({h.Town})" : "")}" };
        if (h.DistanceMiles != null) bits.Add($"{h.DistanceMiles:0.0} mi");
        if (h.Holes.Length > 0) bits.Add($"{string.Join("/", h.Holes)} holes");
        bits.Add(h.Status != "open" ? h.FeeNote : h.Fee != null ? $"{FeeRules.Phrase(h.Fee.Display, h.Fee.Kind)}, re-checked {h.Fee.CheckedOn}" : "fee unknown, check with the club");
        bits.Add(h.ListingUrl);
        return string.Join(" | ", bits);
    }

    /// <summary>Deterministic fee line so a model summary cannot drop a known price. Cheapest first. Null unless at least two results have a known fee.</summary>
    public static string? KnownFeesLine(IEnumerable<Course> courses)
    {
        var parts = courses
            .Select(c => (c.Name, Fee: FeeRules.For(c, null)))
            .Where(x => x.Fee != null)
            .OrderBy(x => x.Fee!.Gbp).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => $"{x.Name} {FeeRules.Phrase(FeeRules.Money(x.Fee!.Gbp), x.Fee.Kind)}")
            .ToList();
        return parts.Count < 2 ? null : "Known green fees, cheapest first: " + string.Join("; ", parts) + ".";
    }

    private async Task<(string Text, List<int> Ids)?> TryLlmAsync(string question, List<Course> sources, UsageBox box, CancellationToken ct)
    {
        var records = sources.Take(Math.Max(1, Prompt.Settings.MaxRecords)).Select(c => new
        {
            id = c.Id, name = c.Name, town = c.Town, county = c.County, holes = c.Holes, status = c.Status, reopens_on = c.ReopensOn,
            visitors = c.VisitorPolicy.Access, listing_url = c.ListingUrl, official_url = c.OfficialUrl,
            rechecked_fees = FeeRules.Rankable(c).Select(f => new { gbp = f.Gbp, covers = FeeRules.CoversLabel(f.Kind), applies_to = FeeRules.IsQualified(f) ? FeeRules.Basis(f) : null, checked_on = f.CheckedOn }),
            other_published_prices = FeeRules.OtherBands(c, FeeRules.For(c, null)),
        });
        var system = Prompt.SystemPrompt;
        var user = $"Question: {question}\nRecords: {JsonSerializer.Serialize(records)}";
        using var ma = Telemetry.Source.StartActivity("model.chat", ActivityKind.Client);
        ma?.SetTag("gen_ai.operation.name", "chat");
        ma?.SetTag("gen_ai.request.model", ChatModelId);
        var msw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(ModelTimeoutSeconds));
            var resp = await chat!.GetResponseAsync(
                [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, user)],
                new ChatOptions
                {
                    Temperature = (float)Prompt.Settings.Temperature, MaxOutputTokens = Prompt.Settings.MaxOutputTokens,
                    ResponseFormat = Prompt.Settings.ResponseFormat == "json" ? ChatResponseFormat.Json : ChatResponseFormat.Text,
                }, cts.Token);
            Telemetry.ModelDuration.Record(msw.Elapsed.TotalMilliseconds, new TagList { { "outcome", "ok" } });
            if (AiTelemetry.RetrievalScope.Current is { } ms1) ms1.ModelMs = Math.Round(msw.Elapsed.TotalMilliseconds, 3);
            long inTok = resp.Usage?.InputTokenCount ?? 0, outTok = resp.Usage?.OutputTokenCount ?? 0;
            box.Value = new AnswerUsage(inTok, outTok, _price.Cost(inTok, outTok));
            Telemetry.InputTokens.Add(inTok, new TagList { { "model", ChatModelId } });
            Telemetry.OutputTokens.Add(outTok, new TagList { { "model", ChatModelId } });
            ma?.SetTag("gen_ai.usage.input_tokens", inTok);
            ma?.SetTag("gen_ai.usage.output_tokens", outTok);
            var raw = resp.Text.Trim();
            var start = raw.IndexOf('{');
            var end = raw.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            using var doc = JsonDocument.Parse(raw[start..(end + 1)]);
            var answer = doc.RootElement.GetProperty("answer").GetString() ?? "";
            var ids = doc.RootElement.TryGetProperty("citations", out var cits) && cits.ValueKind == JsonValueKind.Array
                ? cits.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToList() : [];
            return string.IsNullOrWhiteSpace(answer) ? null : (answer, ids);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Telemetry.ModelDuration.Record(msw.Elapsed.TotalMilliseconds, new TagList { { "outcome", "error" } });
            if (AiTelemetry.RetrievalScope.Current is { } ms2) ms2.ModelMs = Math.Round(msw.Elapsed.TotalMilliseconds, 3);
            Telemetry.ModelErrors.Add(1, new TagList { { "error", ex.GetType().Name } });
            ma?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            _log.LogWarning(ex, "Chat model unavailable; using the grounded no-LLM answer");
            return null;
        }
    }
}
