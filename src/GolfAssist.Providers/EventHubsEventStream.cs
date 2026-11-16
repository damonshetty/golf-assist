using System.Text.Json;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Producer;
using GolfAssist.Core.Data;
using GolfAssist.Core.Events;

namespace GolfAssist.Providers;

/// <summary>
/// Azure Event Hubs sink for anonymised activity events. Config-only in Phase 0 (needs Events:Enabled = true,
/// Events:Provider = AzureEventHubs and AllowAzure = true). Intended for demos only, then switched off.
/// </summary>
public sealed class EventHubsEventStream(EventHubProducerClient producer) : IEventStream, IAsyncDisposable
{
    public bool Enabled => true;

    public async Task PublishAsync(ActivityEvent e, CancellationToken ct = default)
    {
        using var batch = await producer.CreateBatchAsync(ct);
        batch.TryAdd(new EventData(JsonSerializer.SerializeToUtf8Bytes(e, Json.Options)) { ContentType = "application/json" });
        await producer.SendAsync(batch, ct);
    }

    public ValueTask DisposeAsync() => producer.DisposeAsync();
}
