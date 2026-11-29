using System.Net;
using HomelabCtl.Net;
using HomelabCtl.Protocol;

namespace HomelabCtl.Discovery;

/// <summary>An agent an app has heard on the network: where to reach it, and what it said about its device.</summary>
public sealed record HeardAgent(AgentInfo Info, IPAddress Address, int Port, DateTimeOffset LastSeen);

/// <summary>
/// The apps' half of discovery: listens to the agents' announcements and keeps who was heard lately. An app never
/// announces itself, so the agents (and UPS Tools) don't know it is there.
/// </summary>
public sealed class AgentDirectory : IDisposable
{
    /// <summary>An agent not heard for this long (3 announcements missed) is gone, unless a test says otherwise.</summary>
    public static readonly TimeSpan DefaultExpiry = TimeSpan.FromSeconds(17);

    private readonly IDatagramTransport _transport;
    private readonly byte[] _key;
    private readonly byte[] _fingerprint;
    private readonly TimeProvider _time;
    private readonly TimeSpan _expiry;
    private readonly ITimer _timer;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, HeardAgent> _agents = [];
    private readonly Dictionary<string, (string Host, DateTimeOffset LastSeen)> _foreign = [];

    public AgentDirectory(IDatagramTransport transport, string code, TimeProvider? time = null, TimeSpan? expiry = null)
    {
        _transport = transport;
        _key = HomelabCode.DiscoveryKey(code);
        _fingerprint = HomelabCode.Fingerprint(code);
        _time = time ?? TimeProvider.System;
        _expiry = expiry ?? DefaultExpiry;
        _transport.Received += OnReceived;
        _timer = _time.CreateTimer(_ => Expire(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    /// <summary>The agents heard, or forgotten; raised on a background thread.</summary>
    public event Action? Changed;

    /// <summary>Asks the agents to announce themselves now rather than within 5 s (e.g. just started, or the network came back).</summary>
    public void Probe() => _transport.Send(DiscoveryMessage.Probe().Seal(_key, _fingerprint, _time.GetUtcNow()));

    public IReadOnlyList<HeardAgent> Agents
    {
        get
        {
            lock (_lock) return [.. _agents.Values.OrderBy(a => a.Info.Host, StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>The hosts heard announcing with another homelab code: neither side can talk to the other.</summary>
    public IReadOnlyList<string> Foreign
    {
        get
        {
            lock (_lock) return [.. _foreign.Values.Select(f => f.Host).Order(StringComparer.OrdinalIgnoreCase)];
        }
    }

    public HeardAgent? Find(string agentId)
    {
        lock (_lock) return _agents.GetValueOrDefault(agentId);
    }

    private void OnReceived(byte[] datagram, IPAddress from)
    {
        var now = _time.GetUtcNow();
        var message = DiscoveryMessage.Open(datagram, _key, _fingerprint, now, out var foreign);
        bool changed;
        lock (_lock)
        {
            if (foreign is { } f)
            {
                changed = !_foreign.ContainsKey(f.AgentId);
                _foreign[f.AgentId] = (f.Host, now);
            }
            else if (message is { Kind: DiscoveryKind.Announce, Info: { } info })
            {
                if (message.Bye)
                {
                    changed = _agents.Remove(info.AgentId);
                }
                else
                {
                    var heard = new HeardAgent(info, LanAddress.Plain(from), message.Port, now);
                    changed = !_agents.TryGetValue(info.AgentId, out var before) || !Same(before, heard);
                    _agents[info.AgentId] = heard;
                }
                _foreign.Remove(info.AgentId);
            }
            else
            {
                return;
            }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Says the same (when it was heard aside): the lists compare by their items, not as records do.</summary>
    internal static bool Same(HeardAgent a, HeardAgent b) =>
        a.Address.Equals(b.Address) && a.Port == b.Port && Same(a.Info, b.Info);

    internal static bool Same(AgentInfo a, AgentInfo b) =>
        (a.AgentId, a.Host, a.Kind, a.Os, a.Version) == (b.AgentId, b.Host, b.Kind, b.Os, b.Version)
        && a.Actions.SequenceEqual(b.Actions) && a.Cards.SequenceEqual(b.Cards);

    private void Expire()
    {
        var now = _time.GetUtcNow();
        var changed = false;
        lock (_lock)
        {
            foreach (var (id, agent) in _agents.ToList())
                if (now - agent.LastSeen > _expiry) changed |= _agents.Remove(id);
            foreach (var (id, foreign) in _foreign.ToList())
                if (now - foreign.LastSeen > _expiry) changed |= _foreign.Remove(id);
        }
        if (changed) Changed?.Invoke();
    }

    public void Dispose()
    {
        _timer.Dispose();
        _transport.Received -= OnReceived;
    }
}
