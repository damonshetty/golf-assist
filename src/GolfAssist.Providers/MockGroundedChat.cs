using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace GolfAssist.Providers;

/// <summary>Shared local stand-in: write a short JSON answer from the records in the prompt. No network, no spend.</summary>
internal static class MockGroundedChat
{
    public static ChatResponse Reply(IEnumerable<ChatMessage> messages, string deployment)
    {
        var user = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";
        var answer = new StringBuilder();
        var ids = new List<int>();
        var marker = user.IndexOf("Records:", StringComparison.Ordinal);
        if (marker >= 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(user[(marker + "Records:".Length)..].Trim());
                foreach (var rec in doc.RootElement.EnumerateArray())
                {
                    if (rec.TryGetProperty("id", out var id) && id.TryGetInt32(out var n)) ids.Add(n);
                    var name = rec.TryGetProperty("name", out var nm) ? nm.GetString() : "A course";
                    decimal? fee = null;
                    if (rec.TryGetProperty("rechecked_fees", out var fees) && fees.ValueKind == JsonValueKind.Array)
                        foreach (var f in fees.EnumerateArray())
                            if (f.TryGetProperty("gbp", out var g) && g.TryGetDecimal(out var gbp)) { fee = gbp; break; }
                    answer.Append(name).Append(fee is { } v ? $" green fee £{v:0.##}." : " fee unknown, check with the club.");
                }
            }
            catch (JsonException) { /* the service treats a bad model reply as unavailable and uses the grounded answer */ }
        }
        var text = answer.Length == 0 ? "Unknown." : answer.ToString().Trim();
        var json = JsonSerializer.Serialize(new { answer = text, citations = ids });
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, json))
        {
            ModelId = deployment,
            Usage = new UsageDetails { InputTokenCount = user.Length / 4, OutputTokenCount = json.Length / 4 },
        };
    }
}
