using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GolfAssist.Core.Data;
using GolfAssist.Core.Rag;

namespace GolfAssist.Core.Messaging;

/// <summary>HMAC-SHA256 signatures for WordPress webhooks: header X-GolfAssist-Signature: sha256=&lt;hex&gt;.</summary>
public static class WebhookSignature
{
    public const string Header = "X-GolfAssist-Signature";

    public static string Compute(string secret, string body) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));

    public static bool Verify(string? secret, string body, string? header) =>
        !string.IsNullOrEmpty(secret) && header != null &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Compute(secret, body)), Encoding.ASCII.GetBytes(header.Trim()));
}

public sealed record CourseChanged(int CourseId, string? Modified);

/// <summary>Flow (a): a course was saved in WordPress, so fetch its latest checked fields and re-embed it.</summary>
public sealed class ReindexHandler(ICourseSource source, CourseStore store, CourseIndex index) : IMessageHandler
{
    public string Queue => QueueNames.Reindex;

    public async Task HandleAsync(QueueMessage message, CancellationToken ct)
    {
        var evt = JsonSerializer.Deserialize<CourseChanged>(message.Body, Json.Options) ?? throw new InvalidDataException("Bad re-index message");
        if (evt.CourseId <= 0) throw new InvalidDataException("Bad course id");
        var course = await source.FetchAsync(evt.CourseId, ct);
        if (course == null)
        {
            store.Remove(evt.CourseId); // unpublished or deleted
            await index.RemoveAsync(evt.CourseId, ct);
            return;
        }
        store.Upsert(course);
        await index.UpsertAsync(course, ct);
    }
}

/// <summary>Phase 0 course source: re-reads the course from the JSON export (Phase 1: the WordPress export endpoint).</summary>
public sealed class JsonFileCourseSource(string path) : ICourseSource
{
    public Task<Course?> FetchAsync(int courseId, CancellationToken ct = default) =>
        Task.FromResult(CourseStore.Load(path).Get(courseId));
}
