using System.Collections.Concurrent;

namespace GolfAssist.Core.Messaging;

public static class QueueNames
{
    public const string Reindex = "course-reindex";
    public const string ReportChange = "report-change";
    public static readonly string[] All = [Reindex, ReportChange];
}

/// <summary>A received message. DeliveryCount starts at 1 on the first receive (as in Azure Service Bus).</summary>
public sealed record QueueMessage(string Id, string Queue, string Body, int DeliveryCount, DateTimeOffset EnqueuedAt, string? LastError = null, string? LockToken = null);

public sealed class QueueOptions
{
    /// <summary>After this many failed deliveries the message is dead-lettered (Service Bus default is 10; we use 5).</summary>
    public int MaxDeliveryCount { get; set; } = 5;
    public TimeSpan BaseBackoff { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Exponential backoff: base x 2^(attempt-1), capped.</summary>
    public TimeSpan Backoff(int attempt) =>
        TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, BaseBackoff.Ticks * (1L << Math.Clamp(attempt - 1, 0, 20))));
}

/// <summary>Queue abstraction modelled on Azure Service Bus peek-lock semantics, with a dead-letter sub-queue.</summary>
public interface IMessageQueue
{
    /// <summary>Send a message. A message with the same id that is still pending is ignored (duplicate detection).</summary>
    Task SendAsync(string queue, string body, string? messageId = null, CancellationToken ct = default);
    Task<QueueMessage?> ReceiveAsync(string queue, CancellationToken ct = default);
    Task CompleteAsync(QueueMessage message, CancellationToken ct = default);
    /// <summary>Failed: retry later with backoff, or dead-letter once MaxDeliveryCount is reached.</summary>
    Task AbandonAsync(QueueMessage message, string error, CancellationToken ct = default);
    Task<IReadOnlyList<QueueMessage>> PeekDeadLettersAsync(string queue, CancellationToken ct = default);
    /// <summary>Move dead letters back to the main queue (all, or one id) with a fresh delivery count.</summary>
    Task<int> ReplayDeadLettersAsync(string queue, string? messageId = null, CancellationToken ct = default);
    Task<int> PendingCountAsync(string queue, CancellationToken ct = default);
}

/// <summary>In-process queue for laptops, tests and CI. Uses TimeProvider so backoff is testable without waiting.</summary>
public sealed class InMemoryMessageQueue(QueueOptions options, TimeProvider? time = null) : IMessageQueue
{
    private sealed record Entry(string Id, string Body, int Deliveries, DateTimeOffset EnqueuedAt, DateTimeOffset VisibleAt, string? LastError);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, List<Entry>> _main = new();
    private readonly ConcurrentDictionary<string, List<Entry>> _dead = new();
    private readonly ConcurrentDictionary<string, (string Queue, Entry Entry)> _locked = new();

    public QueueOptions Options => options;

    private List<Entry> Main(string q) => _main.GetOrAdd(q, _ => []);
    private List<Entry> Dead(string q) => _dead.GetOrAdd(q, _ => []);

    public Task SendAsync(string queue, string body, string? messageId = null, CancellationToken ct = default)
    {
        var id = messageId ?? Guid.NewGuid().ToString("n");
        var list = Main(queue);
        lock (list)
        {
            var dup = list.Any(e => e.Id == id) || _locked.Values.Any(l => l.Queue == queue && l.Entry.Id == id);
            if (!dup) list.Add(new Entry(id, body, 0, _time.GetUtcNow(), _time.GetUtcNow(), null));
        }
        return Task.CompletedTask;
    }

    public Task<QueueMessage?> ReceiveAsync(string queue, CancellationToken ct = default)
    {
        var list = Main(queue);
        lock (list)
        {
            var now = _time.GetUtcNow();
            var e = list.Where(x => x.VisibleAt <= now).OrderBy(x => x.VisibleAt).ThenBy(x => x.EnqueuedAt).FirstOrDefault();
            if (e == null) return Task.FromResult<QueueMessage?>(null);
            list.Remove(e);
            var locked = e with { Deliveries = e.Deliveries + 1 };
            var token = Guid.NewGuid().ToString("n");
            _locked[token] = (queue, locked);
            return Task.FromResult<QueueMessage?>(new QueueMessage(e.Id, queue, e.Body, locked.Deliveries, e.EnqueuedAt, e.LastError, token));
        }
    }

    public Task CompleteAsync(QueueMessage m, CancellationToken ct = default)
    {
        _locked.TryRemove(m.LockToken ?? "", out _);
        return Task.CompletedTask;
    }

    public Task AbandonAsync(QueueMessage m, string error, CancellationToken ct = default)
    {
        if (!_locked.TryRemove(m.LockToken ?? "", out var l)) return Task.CompletedTask;
        var e = l.Entry with { LastError = error };
        if (e.Deliveries >= options.MaxDeliveryCount)
        {
            var dead = Dead(l.Queue);
            lock (dead) dead.Add(e);
        }
        else
        {
            var list = Main(l.Queue);
            lock (list) list.Add(e with { VisibleAt = _time.GetUtcNow() + options.Backoff(e.Deliveries) });
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<QueueMessage>> PeekDeadLettersAsync(string queue, CancellationToken ct = default)
    {
        var dead = Dead(queue);
        lock (dead)
            return Task.FromResult<IReadOnlyList<QueueMessage>>(dead.Select(e => new QueueMessage(e.Id, queue, e.Body, e.Deliveries, e.EnqueuedAt, e.LastError)).ToList());
    }

    public Task<int> ReplayDeadLettersAsync(string queue, string? messageId = null, CancellationToken ct = default)
    {
        var dead = Dead(queue);
        List<Entry> moved;
        lock (dead)
        {
            moved = dead.Where(e => messageId == null || e.Id == messageId).ToList();
            foreach (var e in moved) dead.Remove(e);
        }
        var list = Main(queue);
        lock (list)
            foreach (var e in moved) list.Add(e with { Deliveries = 0, VisibleAt = _time.GetUtcNow() });
        return Task.FromResult(moved.Count);
    }

    public Task<int> PendingCountAsync(string queue, CancellationToken ct = default)
    {
        var list = Main(queue);
        lock (list) return Task.FromResult(list.Count);
    }
}

public interface IMessageHandler
{
    string Queue { get; }
    Task HandleAsync(QueueMessage message, CancellationToken ct);
}

public sealed record DrainResult(int Completed, int Failed);

/// <summary>Receives and handles messages; failures go back with backoff, and to the dead-letter queue at the limit.</summary>
public sealed class QueueProcessor(IMessageQueue queue, IEnumerable<IMessageHandler> handlers)
{
    public async Task<DrainResult> DrainOnceAsync(string queueName, int max = 100, CancellationToken ct = default)
    {
        var handler = handlers.First(h => h.Queue == queueName);
        int ok = 0, failed = 0;
        for (var i = 0; i < max; i++)
        {
            var m = await queue.ReceiveAsync(queueName, ct);
            if (m == null) break;
            try
            {
                await handler.HandleAsync(m, ct);
                await queue.CompleteAsync(m, ct);
                ok++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                await queue.AbandonAsync(m, ex.GetType().Name + ": " + ex.Message, ct);
                failed++;
            }
        }
        return new DrainResult(ok, failed);
    }
}
