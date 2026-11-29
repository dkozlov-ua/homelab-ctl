using System.Buffers.Binary;
using System.Net;
using HomelabCtl.Discovery;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace HomelabCtl.Tests;

public sealed class DiscoveryMessageTests
{
    private static readonly byte[] Key = HomelabCode.DiscoveryKey(Sample.Code);
    private static readonly byte[] Fingerprint = HomelabCode.Fingerprint(Sample.Code);
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_announcement_opens_with_the_same_code()
    {
        var info = Sample.Info();
        var sealedMessage = DiscoveryMessage.Announce(info, 47872).Seal(Key, Fingerprint, Now);

        var opened = DiscoveryMessage.Open(sealedMessage, Key, Fingerprint, Now.AddSeconds(3), out var foreign);

        Assert.Null(foreign);
        Assert.NotNull(opened);
        Assert.Equal(DiscoveryKind.Announce, opened.Kind);
        Assert.Equal(47872, opened.Port);
        Assert.False(opened.Bye);
        Assert.True(AgentDirectory.Same(info, opened.Info!));
    }

    [Fact]
    public void A_probe_and_a_goodbye_open_too()
    {
        Assert.Equal(DiscoveryKind.Probe, DiscoveryMessage.Open(DiscoveryMessage.Probe().Seal(Key, Fingerprint, Now), Key, Fingerprint, Now, out _)!.Kind);
        Assert.True(DiscoveryMessage.Open(DiscoveryMessage.Announce(Sample.Info(), 1, bye: true).Seal(Key, Fingerprint, Now), Key, Fingerprint, Now, out _)!.Bye);
    }

    [Fact]
    public void Another_code_tells_who_sent_it_but_nothing_else()
    {
        var other = DiscoveryMessage.Announce(Sample.Info(), 1)
            .Seal(HomelabCode.DiscoveryKey(Sample.OtherCode), HomelabCode.Fingerprint(Sample.OtherCode), Now);

        Assert.Null(DiscoveryMessage.Open(other, Key, Fingerprint, Now, out var foreign));
        Assert.Equal(("agent-1", "NAS61BEFB"), foreign);

        // A probe with another code has nobody to tell about.
        var probe = DiscoveryMessage.Probe().Seal(HomelabCode.DiscoveryKey(Sample.OtherCode), HomelabCode.Fingerprint(Sample.OtherCode), Now);
        Assert.Null(DiscoveryMessage.Open(probe, Key, Fingerprint, Now, out foreign));
        Assert.Null(foreign);
    }

    [Fact]
    public void Played_back_changed_or_foreign_datagrams_are_ignored()
    {
        var datagram = DiscoveryMessage.Announce(Sample.Info(), 1).Seal(Key, Fingerprint, Now);

        Assert.Null(DiscoveryMessage.Open(datagram, Key, Fingerprint, Now.AddMinutes(11), out _)); // too old
        Assert.Null(DiscoveryMessage.Open(datagram, Key, Fingerprint, Now.AddMinutes(-11), out _)); // from the future

        var changed = datagram.ToArray();
        changed[^1] ^= 1;
        Assert.Null(DiscoveryMessage.Open(changed, Key, Fingerprint, Now, out _));

        Assert.Null(DiscoveryMessage.Open("UPSD\x01 something else"u8.ToArray(), Key, Fingerprint, Now, out _));
        Assert.Null(DiscoveryMessage.Open([1, 2], Key, Fingerprint, Now, out _));
        Assert.Null(DiscoveryMessage.Open(datagram[..30], Key, Fingerprint, Now, out _)); // cut short
    }

    [Fact]
    public void Sealed_nonsense_is_ignored()
    {
        // The right magic and fingerprint, a header that isn't JSON.
        var header = "not json"u8.ToArray();
        var datagram = new byte[5 + 8 + 2 + header.Length + 12 + 16];
        "HLCD\x01"u8.CopyTo(datagram);
        Fingerprint.CopyTo(datagram, 5);
        BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(13), (ushort)header.Length);
        header.CopyTo(datagram, 15);
        Assert.Null(DiscoveryMessage.Open(datagram, Key, Fingerprint, Now, out _));

        // A sealed body of JSON null, and an announcement without its agent.
        Assert.Null(DiscoveryMessage.Open(SealRaw("null"u8.ToArray()), Key, Fingerprint, Now, out _));
        var noInfo = System.Text.Encoding.UTF8.GetBytes($$"""{"Kind":"Announce","SentMs":{{Now.ToUnixTimeMilliseconds()}}}""");
        Assert.Null(DiscoveryMessage.Open(SealRaw(noInfo), Key, Fingerprint, Now, out _));
    }

    /// <summary>A datagram sealed like the real ones, around a body of the test's choosing.</summary>
    private static byte[] SealRaw(byte[] body)
    {
        var header = "{}"u8.ToArray();
        var clear = new byte[5 + 8 + 2 + header.Length];
        "HLCD\x01"u8.CopyTo(clear);
        Fingerprint.CopyTo(clear, 5);
        BinaryPrimitives.WriteUInt16BigEndian(clear.AsSpan(13), (ushort)header.Length);
        header.CopyTo(clear, 15);
        var nonce = new byte[12];
        var sealedBody = new byte[body.Length + 16];
        using (var aes = new System.Security.Cryptography.AesGcm(Key, 16))
            aes.Encrypt(nonce, body, sealedBody.AsSpan(0, body.Length), sealedBody.AsSpan(body.Length), clear);
        return [.. clear, .. nonce, .. sealedBody];
    }

    [Fact]
    public void A_header_without_who_sent_it_tells_nobody()
    {
        var foreignKey = HomelabCode.DiscoveryKey(Sample.OtherCode);
        var probe = DiscoveryMessage.Probe().Seal(foreignKey, HomelabCode.Fingerprint(Sample.OtherCode), Now);
        Assert.Null(DiscoveryMessage.Open(probe, Key, Fingerprint, Now, out var foreign));
        Assert.Null(foreign);
    }
}

public sealed class AnnouncerAndDirectoryTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly MemoryNetwork _network = new();

    [Fact]
    public void An_app_hears_an_agent_as_it_starts_and_every_period()
    {
        var app = _network.Join();
        app.Start();
        using var directory = new AgentDirectory(app, Sample.Code, _time);
        var changes = 0;
        directory.Changed += () => changes++;

        var agentSide = _network.Join(IPAddress.Parse("192.168.0.236"));
        agentSide.Start();
        using var announcer = new AgentAnnouncer(agentSide, Sample.Code, () => Sample.Info(), 47872, TimeSpan.FromSeconds(5), _time);

        var heard = Assert.Single(directory.Agents);
        Assert.Equal("NAS61BEFB", heard.Info.Host);
        Assert.Equal(47872, heard.Port);
        Assert.Equal(1, changes);
        Assert.Same(heard, directory.Find("agent-1"));
        Assert.Null(directory.Find("nobody"));

        // The same again isn't a change, but keeps it from expiring.
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, changes);
        _time.Advance(TimeSpan.FromSeconds(15));
        Assert.Single(directory.Agents);
    }

    [Fact]
    public void An_agent_not_heard_for_a_while_is_forgotten_and_one_saying_goodbye_at_once()
    {
        var app = _network.Join();
        app.Start();
        using var directory = new AgentDirectory(app, Sample.Code, _time, TimeSpan.FromSeconds(17));
        var agentSide = _network.Join();
        agentSide.Start();
        var announcer = new AgentAnnouncer(agentSide, Sample.Code, () => Sample.Info(), 1, TimeSpan.FromSeconds(5), _time);
        Assert.Single(directory.Agents);

        announcer.Dispose(); // goodbye
        Assert.Empty(directory.Agents);
        var sent = _network.Sent;
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(sent, _network.Sent); // nothing more from it

        // Heard once (without a goodbye), then silent.
        app.Inject(DiscoveryMessage.Announce(Sample.Info("agent-2", "PC"), 2).Seal(
            HomelabCode.DiscoveryKey(Sample.Code), HomelabCode.Fingerprint(Sample.Code), _time.GetUtcNow()), IPAddress.Parse("::ffff:192.168.0.5"));
        Assert.Equal(IPAddress.Parse("192.168.0.5"), Assert.Single(directory.Agents).Address);
        _time.Advance(TimeSpan.FromSeconds(18));
        Assert.Empty(directory.Agents);

        // A goodbye from one it doesn't know changes nothing.
        var changes = 0;
        directory.Changed += () => changes++;
        app.Inject(DiscoveryMessage.Announce(Sample.Info("agent-3"), 2, bye: true).Seal(
            HomelabCode.DiscoveryKey(Sample.Code), HomelabCode.Fingerprint(Sample.Code), _time.GetUtcNow()), IPAddress.Loopback);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void What_an_agent_says_changing_is_a_change()
    {
        var app = _network.Join();
        app.Start();
        using var directory = new AgentDirectory(app, Sample.Code, _time);
        var changes = 0;
        directory.Changed += () => changes++;
        var key = HomelabCode.DiscoveryKey(Sample.Code);
        var fingerprint = HomelabCode.Fingerprint(Sample.Code);
        void Hear(AgentInfo info, int port = 1, string from = "192.168.0.2") =>
            app.Inject(DiscoveryMessage.Announce(info, port).Seal(key, fingerprint, _time.GetUtcNow()), IPAddress.Parse(from));

        Hear(Sample.Info());
        Hear(Sample.Info());
        Assert.Equal(1, changes);
        Hear(Sample.Info(), port: 2);
        Assert.Equal(2, changes);
        Hear(Sample.Info(), port: 2, from: "192.168.0.3");
        Assert.Equal(3, changes);
        Hear(Sample.Info(actions: [PowerAction.Shutdown]), port: 2, from: "192.168.0.3");
        Assert.Equal(4, changes);
        Hear(Sample.Info(actions: [PowerAction.Shutdown], address: "192.168.0.3"), port: 2, from: "192.168.0.3");
        Assert.Equal(5, changes);
        Hear(Sample.Info(host: "Renamed", actions: [PowerAction.Shutdown], address: "192.168.0.3"), port: 2, from: "192.168.0.3");
        Assert.Equal(6, changes);

        // Not a discovery datagram at all, and a probe: no change, nothing kept.
        app.Inject([1, 2, 3], IPAddress.Loopback);
        app.Inject(DiscoveryMessage.Probe().Seal(key, fingerprint, _time.GetUtcNow()), IPAddress.Loopback);
        Assert.Equal(6, changes);
    }

    [Fact]
    public void Agents_with_another_code_are_listed_apart_until_they_have_this_one()
    {
        var app = _network.Join();
        app.Start();
        using var directory = new AgentDirectory(app, Sample.Code, _time);
        var changes = 0;
        directory.Changed += () => changes++;
        var other = DiscoveryMessage.Announce(Sample.Info("agent-9", "OLD-PC"), 1)
            .Seal(HomelabCode.DiscoveryKey(Sample.OtherCode), HomelabCode.Fingerprint(Sample.OtherCode), _time.GetUtcNow());

        app.Inject(other, IPAddress.Loopback);
        app.Inject(other, IPAddress.Loopback);
        Assert.Equal(["OLD-PC"], directory.Foreign);
        Assert.Empty(directory.Agents);
        Assert.Equal(1, changes);

        // Its code fixed: one of this homelab's.
        app.Inject(DiscoveryMessage.Announce(Sample.Info("agent-9", "OLD-PC"), 1)
            .Seal(HomelabCode.DiscoveryKey(Sample.Code), HomelabCode.Fingerprint(Sample.Code), _time.GetUtcNow()), IPAddress.Loopback);
        Assert.Empty(directory.Foreign);
        Assert.Single(directory.Agents);

        // Silent with another code: forgotten too.
        app.Inject(DiscoveryMessage.Announce(Sample.Info("agent-8", "GONE"), 1)
            .Seal(HomelabCode.DiscoveryKey(Sample.OtherCode), HomelabCode.Fingerprint(Sample.OtherCode), _time.GetUtcNow()), IPAddress.Loopback);
        Assert.Single(directory.Foreign);
        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.Empty(directory.Foreign);
    }

    [Fact]
    public void A_probe_gets_an_announcement_at_once_but_a_flood_of_them_only_one_a_second()
    {
        var app = _network.Join();
        app.Start();
        using var directory = new AgentDirectory(app, Sample.Code, _time);
        var agentSide = _network.Join();
        agentSide.Start();
        using var announcer = new AgentAnnouncer(agentSide, Sample.Code, () => Sample.Info(), 1, TimeSpan.FromSeconds(5), _time);
        var announcements = agentSide.SentDatagrams.Count;

        directory.Probe();
        Assert.Equal(announcements + 1, agentSide.SentDatagrams.Count);
        directory.Probe();
        directory.Probe();
        Assert.Equal(announcements + 1, agentSide.SentDatagrams.Count);
        _time.Advance(TimeSpan.FromMilliseconds(1100));
        directory.Probe();
        Assert.Equal(announcements + 2, agentSide.SentDatagrams.Count);

        // Its own announcements (multicast hears itself) aren't probes.
        Assert.Equal(announcements + 2, agentSide.SentDatagrams.Count);
    }

    [Fact]
    public void Stopped_parts_hear_nothing_more()
    {
        var app = _network.Join();
        app.Start();
        var directory = new AgentDirectory(app, Sample.Code, _time);
        directory.Dispose();
        var agentSide = _network.Join();
        agentSide.Start();
        using var announcer = new AgentAnnouncer(agentSide, Sample.Code, () => Sample.Info(), 1, null, _time);
        Assert.Empty(directory.Agents);
    }
}
