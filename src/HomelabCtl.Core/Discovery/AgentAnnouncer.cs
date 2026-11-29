using HomelabCtl.Net;
using HomelabCtl.Protocol;

namespace HomelabCtl.Discovery;

/// <summary>
/// The agent's half of discovery: announces the agent every few seconds, and at once when an app that just started
/// asks (<see cref="DiscoveryKind.Probe"/>); says goodbye when it stops.
/// </summary>
public sealed class AgentAnnouncer : IDisposable
{
    /// <summary>How often, unless a test says otherwise.</summary>
    public static readonly TimeSpan DefaultPeriod = TimeSpan.FromSeconds(5);

    /// <summary>Answers to probes at most this often: a flood of probes doesn't become a flood of announcements.</summary>
    private static readonly TimeSpan ProbeAnswerInterval = TimeSpan.FromSeconds(1);

    private readonly IDatagramTransport _transport;
    private readonly Func<AgentInfo> _describe;
    private readonly int _port;
    private readonly byte[] _key;
    private readonly byte[] _fingerprint;
    private readonly TimeProvider _time;
    private readonly ITimer _timer;
    private readonly Lock _lock = new();
    private DateTimeOffset _lastProbeAnswer = DateTimeOffset.MinValue;
    private bool _stopped;

    public AgentAnnouncer(IDatagramTransport transport, string code, Func<AgentInfo> describe, int port, TimeSpan? period = null,
        TimeProvider? time = null)
    {
        _transport = transport;
        _describe = describe;
        _port = port;
        _key = HomelabCode.DiscoveryKey(code);
        _fingerprint = HomelabCode.Fingerprint(code);
        _time = time ?? TimeProvider.System;
        _transport.Received += OnReceived;
        var every = period ?? DefaultPeriod;
        _timer = _time.CreateTimer(_ => Announce(), null, Timeout.InfiniteTimeSpan, every);
        Announce(); // at once: the apps listening hear it start
        _timer.Change(every, every);
    }

    private void OnReceived(byte[] datagram, System.Net.IPAddress from)
    {
        var now = _time.GetUtcNow();
        if (DiscoveryMessage.Open(datagram, _key, _fingerprint, now, out _)?.Kind != DiscoveryKind.Probe) return;
        lock (_lock)
        {
            if (now - _lastProbeAnswer < ProbeAnswerInterval) return;
            _lastProbeAnswer = now;
        }
        Announce();
    }

    private void Announce(bool bye = false)
    {
        lock (_lock)
        {
            if (_stopped) return;
            if (bye) _stopped = true;
        }
        _transport.Send(DiscoveryMessage.Announce(_describe(), _port, bye).Seal(_key, _fingerprint, _time.GetUtcNow()));
    }

    /// <summary>Says goodbye: the apps forget the agent at once instead of after a few missed announcements.</summary>
    public void Dispose()
    {
        _timer.Dispose();
        _transport.Received -= OnReceived;
        Announce(bye: true);
    }
}
