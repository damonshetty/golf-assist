using Microsoft.Extensions.AI;

namespace GolfAssist.Providers;

/// <summary>Thrown instead of calling the model while the breaker is open (fail fast).</summary>
public sealed class ModelCircuitOpenException(TimeSpan retryIn) : Exception($"Model circuit open; retry in {retryIn.TotalSeconds:0} s");

/// <summary>
/// Drill 2 action item: a hung model made every llm ask wait for the full timeout. After <see cref="FailureThreshold"/>
/// consecutive failures (errors or timeouts) the breaker opens for <see cref="OpenFor"/>: calls fail at once and the
/// answer service serves the grounded answer. After the break one trial call is let through (half-open); success closes it.
/// </summary>
public sealed class CircuitBreakerChatClient(IChatClient inner, int failureThreshold = 3, TimeSpan? openFor = null, TimeProvider? time = null)
    : DelegatingChatClient(inner)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private int _failures;
    private DateTimeOffset _openUntil = DateTimeOffset.MinValue;
    private bool _trialInFlight;

    public int FailureThreshold => failureThreshold;
    public TimeSpan OpenFor => openFor ?? TimeSpan.FromSeconds(30);
    public string State { get { lock (_gate) return _time.GetUtcNow() < _openUntil ? "open" : _failures >= failureThreshold ? "half-open" : "closed"; } }

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (now < _openUntil) throw new ModelCircuitOpenException(_openUntil - now);
            if (_failures >= failureThreshold)
            {
                if (_trialInFlight) throw new ModelCircuitOpenException(TimeSpan.Zero);
                _trialInFlight = true; // half-open: one trial call
            }
        }
        try
        {
            var r = await base.GetResponseAsync(messages, options, cancellationToken);
            lock (_gate) { _failures = 0; _trialInFlight = false; }
            return r;
        }
        catch (Exception)
        {
            lock (_gate)
            {
                _failures++;
                _trialInFlight = false;
                if (_failures >= failureThreshold) _openUntil = _time.GetUtcNow() + OpenFor;
            }
            throw;
        }
    }
}
