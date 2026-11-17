using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GolfAssist.Core.Data;
using GolfAssist.Core.Messaging;

namespace GolfAssist.Core.FactCheck;

public static class FactCheckQueues
{
    /// <summary>"Please fact-check course N" requests (from the CLI, a schedule or the report-a-change flow).</summary>
    public const string Requests = "factcheck-request";
    /// <summary>Proposals from the agent, on their way to the review queue.</summary>
    public const string Proposals = "factcheck-proposal";
    public static readonly string[] All = [Requests, Proposals];
}

public sealed record FactCheckRequest(int CourseId, string RequestedBy, string? Reason = null);

/// <summary>One audit entry. Entries are hash-chained (each carries the previous entry's hash) so edits are detectable.</summary>
public sealed record AuditEntry(DateTimeOffset At, string Action, string ProposalId, int CourseId, string Actor, string? Detail, string PrevHash, string Hash);

/// <summary>
/// File-backed review queue and audit log (data/state/factcheck, git-ignored). The only way a proposal leaves
/// "pending_review" is an approve/reject by a named reviewer on the allow-list; every step is audited. Approved items
/// can be exported as a change file for the directory; nothing here can write to WordPress or its database.
/// </summary>
public sealed class ReviewStore
{
    private readonly string _dir;
    private readonly IReadOnlyCollection<string> _reviewers;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions J = new(Json.Options) { WriteIndented = true };

    public ReviewStore(string dir, IEnumerable<string>? reviewers = null, TimeProvider? time = null)
    {
        _dir = dir;
        _reviewers = (reviewers ?? ["Damon"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _time = time ?? TimeProvider.System;
        Directory.CreateDirectory(dir);
    }

    public string ProposalsPath => Path.Combine(_dir, "proposals.json");
    public string AuditPath => Path.Combine(_dir, "audit.jsonl");

    public IReadOnlyList<FeeProposal> List(string? status = null)
    {
        lock (_gate) return Load().Values.Where(p => status == null || p.Status == status).OrderBy(p => p.CreatedAt).ToList();
    }

    public FeeProposal? Get(string id) { lock (_gate) return Load().GetValueOrDefault(id); }

    /// <summary>Adds a proposal as pending_review. Re-adding the same id (same course, page and figure) is a no-op.</summary>
    public bool Add(FeeProposal p, string actor = "factcheck-agent")
    {
        lock (_gate)
        {
            var all = Load();
            if (all.ContainsKey(p.Id)) return false;
            all[p.Id] = p with { Status = ReviewStatus.Pending };
            Save(all);
            Audit("proposal_created", p.Id, p.CourseId, actor,
                $"{p.Verdict}: {(p.ProposedGbp is { } g ? "£" + g : "no figure")} (current {(p.CurrentGbp is { } c ? "£" + c : "none")}), confidence {p.Confidence}, {p.SourceUrl}");
            return true;
        }
    }

    public FeeProposal Approve(string id, string reviewer, string? note = null) => Decide(id, reviewer, ReviewStatus.Approved, note);
    public FeeProposal Reject(string id, string reviewer, string? reason = null) => Decide(id, reviewer, ReviewStatus.Rejected, reason);

    private FeeProposal Decide(string id, string reviewer, string status, string? note)
    {
        if (string.IsNullOrWhiteSpace(reviewer) || !_reviewers.Contains(reviewer.Trim()))
            throw new UnauthorizedAccessException($"'{reviewer}' is not an approved reviewer. Only {string.Join(", ", _reviewers)} can approve or reject.");
        lock (_gate)
        {
            var all = Load();
            if (!all.TryGetValue(id, out var p)) throw new KeyNotFoundException($"No proposal {id}");
            if (p.Status != ReviewStatus.Pending) throw new InvalidOperationException($"{id} is already {p.Status}");
            if (status == ReviewStatus.Approved && p.ProposedGbp == null) throw new InvalidOperationException($"{id} is an abstention: there is nothing to approve. Reject it or check by hand.");
            all[id] = p with { Status = status };
            Save(all);
            Audit(status == ReviewStatus.Approved ? "approved" : "rejected", id, p.CourseId, reviewer.Trim(), note);
            return all[id];
        }
    }

    /// <summary>
    /// Writes approved, not yet exported proposals to a change file (old value, new value, quote, URL, fetch date,
    /// approver) and marks them exported. Applying the file to the directory is a separate, manual step.
    /// </summary>
    public IReadOnlyList<object> ExportApproved(string outPath, string actor)
    {
        lock (_gate)
        {
            var all = Load();
            var approvals = ReadAudit().Where(a => a.Action == "approved").GroupBy(a => a.ProposalId).ToDictionary(g => g.Key, g => g.Last());
            var items = all.Values.Where(p => p.Status == ReviewStatus.Approved && approvals.ContainsKey(p.Id)).ToList();
            var changes = items.Select(p => (object)new
            {
                proposal_id = p.Id, course_id = p.CourseId, course = p.CourseName, field = p.Field, old_gbp = p.CurrentGbp, new_gbp = p.ProposedGbp,
                kind = p.Kind, quote = p.Quote, source_url = p.SourceUrl, fetched_on = p.FetchedAt.ToString("yyyy-MM-dd"),
                approved_by = approvals[p.Id].Actor, approved_at = approvals[p.Id].At, approval_audit_hash = approvals[p.Id].Hash,
            }).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            File.WriteAllText(outPath, JsonSerializer.Serialize(new { generated_at = _time.GetUtcNow(), note = "Approved fact-check changes. Not applied: apply by hand after review.", changes }, J));
            foreach (var p in items)
            {
                all[p.Id] = p with { Status = ReviewStatus.Exported };
                Audit("exported", p.Id, p.CourseId, actor, outPath);
            }
            Save(all);
            return changes;
        }
    }

    public IReadOnlyList<AuditEntry> ReadAudit()
    {
        if (!File.Exists(AuditPath)) return [];
        return File.ReadAllLines(AuditPath).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<AuditEntry>(l, Json.Options)!).ToList();
    }

    /// <summary>Checks the hash chain. Returns the index of the first bad entry, or -1 when the log is intact.</summary>
    public int VerifyAudit()
    {
        var prev = "genesis";
        var entries = ReadAudit();
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e.PrevHash != prev || e.Hash != HashOf(e.At, e.Action, e.ProposalId, e.CourseId, e.Actor, e.Detail, e.PrevHash)) return i;
            prev = e.Hash;
        }
        return -1;
    }

    private void Audit(string action, string id, int courseId, string actor, string? detail)
    {
        var prev = ReadAudit().LastOrDefault()?.Hash ?? "genesis";
        var at = _time.GetUtcNow();
        var e = new AuditEntry(at, action, id, courseId, actor, detail, prev, HashOf(at, action, id, courseId, actor, detail, prev));
        File.AppendAllText(AuditPath, JsonSerializer.Serialize(e, Json.Options) + "\n");
    }

    private static string HashOf(DateTimeOffset at, string action, string id, int course, string actor, string? detail, string prev) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{at:O}|{action}|{id}|{course}|{actor}|{detail}|{prev}"))).ToLowerInvariant();

    private Dictionary<string, FeeProposal> Load() =>
        File.Exists(ProposalsPath)
            ? (JsonSerializer.Deserialize<List<FeeProposal>>(File.ReadAllText(ProposalsPath), Json.Options) ?? []).ToDictionary(p => p.Id)
            : [];

    private void Save(Dictionary<string, FeeProposal> all)
    {
        var tmp = ProposalsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all.Values.OrderBy(p => p.CreatedAt).ToList(), J));
        File.Move(tmp, ProposalsPath, overwrite: true);
    }
}

/// <summary>Runs the agent for a "fact-check course N" request and puts the proposal on the proposals queue.</summary>
public sealed class FactCheckRequestHandler(CourseStore store, FactCheckAgent agent, IMessageQueue queue) : IMessageHandler
{
    public string Queue => FactCheckQueues.Requests;
    public async Task HandleAsync(QueueMessage message, CancellationToken ct)
    {
        var r = JsonSerializer.Deserialize<FactCheckRequest>(message.Body, Json.Options) ?? throw new InvalidDataException("Bad fact-check request");
        var c = store.Get(r.CourseId) ?? throw new InvalidDataException($"Course {r.CourseId} is not published");
        var p = await agent.CheckAsync(FactCheckTarget.From(c), ct);
        await queue.SendAsync(FactCheckQueues.Proposals, JsonSerializer.Serialize(p, Json.Options), p.Id, ct);
    }
}

/// <summary>Moves proposals from the queue into the review store (pending_review). Never applies anything.</summary>
public sealed class FactCheckProposalHandler(ReviewStore review) : IMessageHandler
{
    public string Queue => FactCheckQueues.Proposals;
    public Task HandleAsync(QueueMessage message, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<FeeProposal>(message.Body, Json.Options) ?? throw new InvalidDataException("Bad proposal");
        review.Add(p);
        return Task.CompletedTask;
    }
}
