using HomelabCtl.Protocol;

namespace HomelabCtl.Agent;

/// <summary>A network card's counters of bytes received and sent since it came up.</summary>
public readonly record struct TrafficCounters(string Name, ulong Received, ulong Sent);

/// <summary>
/// How fast each network card receives and sends, from the system's byte counters: what they moved between two
/// readings, per second. As with <see cref="CpuMeter"/>, the first reading needs an interval of its own, and within
/// half a second of the last measure that one stands. A card whose counters went back (it was reset) keeps its last
/// rate until the next reading; a card that just appeared is reported from the next reading on.
/// </summary>
public sealed class TrafficMeter(Func<IReadOnlyList<TrafficCounters>> sample, TimeProvider? time = null, TimeSpan? firstInterval = null)
{
    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(500);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _firstInterval = firstInterval ?? TimeSpan.FromMilliseconds(250);
    private readonly SemaphoreSlim _one = new(1, 1);
    private Dictionary<string, TrafficCounters>? _previous;
    private DateTimeOffset _previousAt;
    private IReadOnlyList<NetworkTraffic>? _rates;

    public async Task<IReadOnlyList<NetworkTraffic>> ReadAsync(CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken);
        try
        {
            if (_previous is null)
            {
                _previous = sample().DistinctBy(c => c.Name).ToDictionary(c => c.Name);
                _previousAt = _time.GetUtcNow();
                await Task.Delay(_firstInterval, _time, cancellationToken);
            }

            var now = _time.GetUtcNow();
            if (_rates is not null && now - _previousAt < MinInterval) return _rates;

            var seconds = Math.Max((now - _previousAt).TotalSeconds, 0.001);
            var last = (_rates ?? []).ToDictionary(r => r.Name);
            var current = sample().DistinctBy(c => c.Name).ToList(); // a name twice counts once: the first
            var rates = new List<NetworkTraffic>();
            foreach (var card in current)
            {
                if (!_previous.TryGetValue(card.Name, out var before)) continue;
                if (card.Received >= before.Received && card.Sent >= before.Sent)
                    rates.Add(new NetworkTraffic(card.Name, (card.Received - before.Received) / seconds, (card.Sent - before.Sent) / seconds));
                else if (last.TryGetValue(card.Name, out var kept))
                    rates.Add(kept);
            }
            (_previous, _previousAt, _rates) = (current.ToDictionary(c => c.Name), now, rates);
            return rates;
        }
        finally
        {
            _one.Release();
        }
    }
}
