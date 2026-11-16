using System.ComponentModel;
using GolfAssist.Core.Data;
using GolfAssist.Core.Rag;
using ModelContextProtocol.Server;

namespace GolfAssist.Mcp;

/// <summary>The same grounded question answering as POST /api/ask, as an MCP tool (interface v1, used by the eval suite).</summary>
[McpServerToolType]
public sealed class AskTools(AnswerService answers, CourseIndex index, CourseStore store, Microsoft.Extensions.Options.IOptionsMonitor<GolfAssist.Core.GolfAssistOptions> flags)
{
    private static readonly SemaphoreSlim Warm = new(1, 1);

    [McpServerTool(Name = "ask", ReadOnly = true, Idempotent = true)]
    [Description("Answer a question about UK golf courses from hand-checked records only, with citations (listing + official URL). Says 'Unknown' rather than guess. Every £ figure is checked by the groundedness guard.")]
    public async Task<AskResponse> Ask(
        [Description("The question, up to 300 characters.")] string question,
        [Description("no-llm (default, grounded composer) or llm (model writes the summary; guard-checked, falls back to grounded).")] string? mode = null,
        CancellationToken ct = default)
    {
        if (index.Count == 0)
        {
            await Warm.WaitAsync(ct);
            try { if (index.Count == 0) await index.BuildAsync(store.Courses, ct); } finally { Warm.Release(); }
        }
        var m = string.Equals(mode, "llm", StringComparison.OrdinalIgnoreCase) && answers.ChatModelId != null && flags.CurrentValue.Features.LlmAnswers ? AnswerMode.Llm : AnswerMode.NoLlm;
        return await answers.AskAsync(question ?? "", m, ct);
    }
}
