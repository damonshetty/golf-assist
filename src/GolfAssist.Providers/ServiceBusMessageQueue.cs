using System.Collections.Concurrent;
using Azure.Messaging.ServiceBus;
using GolfAssist.Core.Messaging;

namespace GolfAssist.Providers;

/// <summary>
/// Azure Service Bus implementation of <see cref="IMessageQueue"/> (Basic tier: queues + built-in dead-letter queue).
/// Config-only in Phase 0: it is only constructed when Messaging:Provider = AzureServiceBus AND AllowAzure = true.
/// Retries: the failed message is completed and re-sent as a scheduled message (exponential backoff) carrying an
/// "attempt" property; at MaxDeliveryCount it is dead-lettered. Auth is keyless (DefaultAzureCredential).
/// </summary>
public sealed class ServiceBusMessageQueue(ServiceBusClient client, QueueOptions options) : IMessageQueue, IAsyncDisposable
{
    private const string Attempt = "attempt";
    private readonly ConcurrentDictionary<string, ServiceBusSender> _senders = new();
    private readonly ConcurrentDictionary<string, ServiceBusReceiver> _receivers = new();
    private readonly ConcurrentDictionary<string, (ServiceBusReceiver R, ServiceBusReceivedMessage M)> _locked = new();

    private ServiceBusSender Sender(string q) => _senders.GetOrAdd(q, client.CreateSender);
    private ServiceBusReceiver Receiver(string q) => _receivers.GetOrAdd(q, x => client.CreateReceiver(x));

    public Task SendAsync(string queue, string body, string? messageId = null, CancellationToken ct = default) =>
        Sender(queue).SendMessageAsync(new ServiceBusMessage(body) { MessageId = messageId ?? Guid.NewGuid().ToString("n"), ContentType = "application/json" }, ct);

    public async Task<QueueMessage?> ReceiveAsync(string queue, CancellationToken ct = default)
    {
        var r = Receiver(queue);
        var m = await r.ReceiveMessageAsync(TimeSpan.FromSeconds(1), ct);
        if (m == null) return null;
        var attempt = (m.ApplicationProperties.TryGetValue(Attempt, out var a) ? Convert.ToInt32(a) : 0) + m.DeliveryCount;
        _locked[m.LockToken] = (r, m);
        return new QueueMessage(m.MessageId, queue, m.Body.ToString(), attempt, m.EnqueuedTime, null, m.LockToken);
    }

    public async Task CompleteAsync(QueueMessage message, CancellationToken ct = default)
    {
        if (_locked.TryRemove(message.LockToken ?? "", out var l)) await l.R.CompleteMessageAsync(l.M, ct);
    }

    public async Task AbandonAsync(QueueMessage message, string error, CancellationToken ct = default)
    {
        if (!_locked.TryRemove(message.LockToken ?? "", out var l)) return;
        var reason = error.Length > 1000 ? error[..1000] : error;
        if (message.DeliveryCount >= options.MaxDeliveryCount)
        {
            await l.R.DeadLetterMessageAsync(l.M, "MaxDeliveryCountExceeded", reason, ct);
            return;
        }
        var retry = new ServiceBusMessage(l.M) { MessageId = l.M.MessageId };
        retry.ApplicationProperties[Attempt] = message.DeliveryCount;
        retry.ApplicationProperties["lastError"] = reason;
        await Sender(message.Queue).ScheduleMessageAsync(retry, DateTimeOffset.UtcNow + options.Backoff(message.DeliveryCount), ct);
        await l.R.CompleteMessageAsync(l.M, ct);
    }

    public async Task<IReadOnlyList<QueueMessage>> PeekDeadLettersAsync(string queue, CancellationToken ct = default)
    {
        await using var r = client.CreateReceiver(queue, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var ms = await r.PeekMessagesAsync(100, cancellationToken: ct);
        return ms.Select(m => new QueueMessage(m.MessageId, queue, m.Body.ToString(), m.DeliveryCount, m.EnqueuedTime, m.DeadLetterErrorDescription)).ToList();
    }

    public async Task<int> ReplayDeadLettersAsync(string queue, string? messageId = null, CancellationToken ct = default)
    {
        await using var r = client.CreateReceiver(queue, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var n = 0;
        foreach (var m in await r.ReceiveMessagesAsync(100, TimeSpan.FromSeconds(2), ct))
        {
            if (messageId != null && m.MessageId != messageId) { await r.AbandonMessageAsync(m, cancellationToken: ct); continue; }
            await Sender(queue).SendMessageAsync(new ServiceBusMessage(m.Body) { MessageId = m.MessageId, ContentType = m.ContentType }, ct);
            await r.CompleteMessageAsync(m, ct);
            n++;
        }
        return n;
    }

    public Task<int> PendingCountAsync(string queue, CancellationToken ct = default) => Task.FromResult(-1); // needs the admin client; not used in Phase 0

    public async ValueTask DisposeAsync()
    {
        foreach (var s in _senders.Values) await s.DisposeAsync();
        foreach (var r in _receivers.Values) await r.DisposeAsync();
        await client.DisposeAsync();
    }
}
