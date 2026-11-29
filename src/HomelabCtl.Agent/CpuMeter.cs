namespace HomelabCtl.Agent;

/// <summary>
/// The CPU load from the system's counters of time spent idle and in total (all cores): the share of the time between
/// two readings that wasn't idle. Several apps reading at once don't make the interval tiny: within half a second of
/// the last measure, that one stands.
/// </summary>
public sealed class CpuMeter(Func<(ulong Idle, ulong Total)> sample, TimeProvider? time = null, TimeSpan? firstInterval = null)
{
    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(500);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _firstInterval = firstInterval ?? TimeSpan.FromMilliseconds(250);
    private readonly SemaphoreSlim _one = new(1, 1);
    private (ulong Idle, ulong Total, DateTimeOffset At)? _previous;
    private double? _percent;

    /// <summary>The load (0–100); null when the counters didn't move.</summary>
    public async Task<double?> ReadAsync(CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken);
        try
        {
            if (_previous is null)
            {
                // The first reading needs an interval of its own.
                var (idle, total) = sample();
                _previous = (idle, total, _time.GetUtcNow());
                await Task.Delay(_firstInterval, _time, cancellationToken);
            }

            var now = _time.GetUtcNow();
            var before = _previous.Value;
            if (_percent is not null && now - before.At < MinInterval) return _percent;

            var (idleNow, totalNow) = sample();
            var totalDelta = totalNow - before.Total;
            var idleDelta = idleNow - before.Idle;
            if (totalNow > before.Total && idleNow >= before.Idle)
                _percent = Math.Clamp(100.0 * (totalDelta - Math.Min(idleDelta, totalDelta)) / totalDelta, 0, 100);
            _previous = (idleNow, totalNow, now);
            return _percent;
        }
        finally
        {
            _one.Release();
        }
    }
}
