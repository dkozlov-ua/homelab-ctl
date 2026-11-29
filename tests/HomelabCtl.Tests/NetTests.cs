using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using HomelabCtl.Net;
using HomelabCtl.Tests.Support;

namespace HomelabCtl.Tests;

public sealed class HomelabCodeTests
{
    [Fact]
    public void A_new_code_is_four_groups_of_four()
    {
        var code = HomelabCode.New();
        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$", code);
        Assert.NotEqual(code, HomelabCode.New());
    }

    [Theory]
    [InlineData("7kq2 m9xd 4ftb r1we", "7KQ2M9XD4FTBR1WE")]
    [InlineData("7KQ2-M9XD-4FTB-RIWE", "7KQ2M9XD4FTBR1WE")] // I reads as 1
    [InlineData("OKQ2-M9XD-4FTB-RLWE", "0KQ2M9XD4FTBR1WE")] // O as 0, L as 1
    public void Typed_codes_are_made_canonical(string typed, string canonical) => Assert.Equal(canonical, HomelabCode.Normalize(typed));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("7KQ2-M9XD-4FTB")]
    [InlineData("7KQ2-M9XD-4FTB-R1WEX")]
    [InlineData("7KQ2-M9XD-4FTB-R1W!")]
    [InlineData("7KQ2-M9XD-4FTB-R1WU")] // U isn't in Crockford's alphabet
    public void Anything_else_is_not_a_code(string? text)
    {
        Assert.Null(HomelabCode.Normalize(text));
        Assert.Null(HomelabCode.Format(text));
    }

    [Fact]
    public void Keys_depend_on_the_code_only_as_canonical()
    {
        Assert.Equal(HomelabCode.Key("7kq2m9xd4ftbr1we"), HomelabCode.Key(Sample.Code));
        Assert.NotEqual(HomelabCode.Key(Sample.Code), HomelabCode.Key(Sample.OtherCode));
        Assert.Equal(32, HomelabCode.DiscoveryKey(Sample.Code).Length);
        Assert.NotEqual(HomelabCode.Key(Sample.Code), HomelabCode.DiscoveryKey(Sample.Code));
        Assert.Equal(8, HomelabCode.Fingerprint(Sample.Code).Length);
        Assert.Throws<ArgumentException>(() => HomelabCode.Key("nope"));
    }
}

public sealed class SecureChannelTests
{
    private static async Task<(SecureChannel Client, SecureChannel Server)> PairAsync(string clientCode, string serverCode)
    {
        var (a, b) = Pipes();
        var server = SecureChannel.AcceptAsync(b, HomelabCode.Key(serverCode), TestContext.Current.CancellationToken);
        var client = await SecureChannel.ConnectAsync(a, HomelabCode.Key(clientCode), TestContext.Current.CancellationToken);
        return (client, await server);
    }

    /// <summary>Two ends of a duplex stream, over a loopback socket pair.</summary>
    private static (Stream, Stream) Pipes()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new TcpClient();
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        var server = listener.AcceptTcpClient();
        listener.Stop();
        return (client.GetStream(), server.GetStream());
    }

    [Fact]
    public async Task Messages_go_both_ways()
    {
        var (client, server) = await PairAsync(Sample.Code, Sample.Code);
        using (client)
        using (server)
        {
            var ct = TestContext.Current.CancellationToken;
            await client.SendAsync("ping"u8.ToArray(), ct);
            Assert.Equal("ping"u8.ToArray(), await server.ReceiveAsync(ct));
            await server.SendAsync("pong"u8.ToArray(), ct);
            await server.SendAsync([], ct);
            Assert.Equal("pong"u8.ToArray(), await client.ReceiveAsync(ct));
            Assert.Empty(await client.ReceiveAsync(ct));
        }
    }

    [Fact]
    public async Task Another_code_fails_to_open_and_is_told_so()
    {
        var (client, server) = await PairAsync(Sample.Code, Sample.OtherCode);
        using (client)
        using (server)
        {
            var ct = TestContext.Current.CancellationToken;
            await client.SendAsync("hello"u8.ToArray(), ct);
            await Assert.ThrowsAsync<WrongCodeException>(() => server.ReceiveAsync(ct));
            await server.RefuseAsync(ct);
            await Assert.ThrowsAsync<WrongCodeException>(() => client.ReceiveAsync(ct));
        }
    }

    [Fact]
    public async Task Something_other_than_an_agent_is_told_apart()
    {
        var (a, b) = Pipes();
        using (a)
        using (b)
        {
            var ct = TestContext.Current.CancellationToken;
            var connect = SecureChannel.ConnectAsync(a, HomelabCode.Key(Sample.Code), ct);
            // Answers with a frame of the right type but someone else's magic.
            await WriteFrameAsync(b, 0, [.. "UPST\x01"u8.ToArray(), .. new byte[32]]);
            var ex = await Assert.ThrowsAsync<LinkException>(() => connect);
            Assert.Contains("isn't a Homelab Control agent", ex.Message);
        }
    }

    [Theory]
    [InlineData(0)]          // empty frame
    [InlineData(300 * 1024)] // too long
    public async Task Bad_frame_lengths_are_refused(int length)
    {
        var (a, b) = Pipes();
        using (a)
        using (b)
        {
            var connect = SecureChannel.ConnectAsync(a, HomelabCode.Key(Sample.Code), TestContext.Current.CancellationToken);
            var header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, length);
            await b.WriteAsync(header, TestContext.Current.CancellationToken);
            var ex = await Assert.ThrowsAsync<LinkException>(() => connect);
            Assert.Equal("Unexpected data on the link", ex.Message);
        }
    }

    [Theory]
    [InlineData(true)]  // closed properly: the stream ends
    [InlineData(false)] // dropped: the connection is reset
    public async Task A_closed_link_says_so(bool graceful)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
        var server = await listener.AcceptSocketAsync(TestContext.Current.CancellationToken);
        listener.Stop();

        var connect = SecureChannel.ConnectAsync(client.GetStream(), HomelabCode.Key(Sample.Code), TestContext.Current.CancellationToken);
        if (graceful)
        {
            server.Shutdown(SocketShutdown.Send);
        }
        else
        {
            server.LingerState = new LingerOption(true, 0);
            server.Close();
        }
        var ex = await Assert.ThrowsAsync<LinkException>(() => connect);
        Assert.Equal("The other end closed the link", ex.Message);
        server.Dispose();
    }

    [Fact]
    public async Task Unsealed_or_short_frames_after_the_handshake_are_refused()
    {
        var (a, b) = Pipes();
        var ct = TestContext.Current.CancellationToken;
        var server = SecureChannel.AcceptAsync(b, HomelabCode.Key(Sample.Code), ct);
        using var client = await SecureChannel.ConnectAsync(a, HomelabCode.Key(Sample.Code), ct);
        using var _ = await server;

        await WriteFrameAsync(b, 7, [1, 2, 3]); // unknown type
        Assert.Equal("Unexpected data on the link", (await Assert.ThrowsAsync<LinkException>(() => client.ReceiveAsync(ct))).Message);
        await WriteFrameAsync(b, 1, [1, 2, 3]); // shorter than a tag
        Assert.Equal("Unexpected data on the link", (await Assert.ThrowsAsync<LinkException>(() => client.ReceiveAsync(ct))).Message);
    }

    [Fact]
    public async Task Too_long_a_message_isnt_sent()
    {
        var (client, server) = await PairAsync(Sample.Code, Sample.Code);
        using (client)
        using (server)
        {
            var ex = await Assert.ThrowsAsync<LinkException>(() => client.SendAsync(new byte[SecureChannel.MaxFrame], TestContext.Current.CancellationToken));
            Assert.Equal("Message too long", ex.Message);
        }
    }

    private static async Task WriteFrameAsync(Stream stream, byte type, byte[] payload)
    {
        var frame = new byte[5 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, payload.Length + 1);
        frame[4] = type;
        payload.CopyTo(frame, 5);
        await stream.WriteAsync(frame);
        await stream.FlushAsync();
    }
}

public sealed class LanAddressTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("172.15.0.1", false)]
    [InlineData("192.168.0.236", true)]
    [InlineData("192.169.0.1", false)]
    [InlineData("169.254.10.10", true)]
    [InlineData("100.64.0.1", false)] // carrier-grade NAT, e.g. a VPN: not the local network
    [InlineData("8.8.8.8", false)]
    [InlineData("::ffff:192.168.0.10", true)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("fd12:3456::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fec0::1", false)]
    [InlineData("2001:db8::1", false)]
    public void Only_the_local_network_is_local(string address, bool local) => Assert.Equal(local, LanAddress.IsLocal(IPAddress.Parse(address)));

    [Fact]
    public void Multicast_is_not_local() => Assert.False(LanAddress.IsLocal(IPAddress.Parse("224.0.0.1")));

    [Theory]
    [InlineData("192.168.0.236", 24, "192.168.0.255")]
    [InlineData("10.1.2.3", 8, "10.255.255.255")]
    [InlineData("::ffff:192.168.5.1", 16, "192.168.255.255")]
    [InlineData("172.20.10.5", 28, "172.20.10.15")]
    public void Broadcasts(string address, int prefix, string broadcast) =>
        Assert.Equal(IPAddress.Parse(broadcast), LanAddress.Broadcast(IPAddress.Parse(address), prefix));

    [Theory]
    [InlineData("192.168.0.1", 0)]
    [InlineData("192.168.0.1", 31)]
    [InlineData("fe80::1", 64)]
    public void No_broadcast_where_there_is_none(string address, int prefix) => Assert.Null(LanAddress.Broadcast(IPAddress.Parse(address), prefix));
}

public sealed class WakeOnLanTests
{
    [Theory]
    [InlineData("24:5E:BE:61:BE:FB")]
    [InlineData("24-5e-be-61-be-fb")]
    [InlineData("245EBE61BEFB")]
    [InlineData(" 245e.be61.befb ")]
    public void Macs_parse_in_any_usual_form(string text)
    {
        Assert.Equal(new byte[] { 0x24, 0x5E, 0xBE, 0x61, 0xBE, 0xFB }, WakeOnLan.ParseMac(text));
        Assert.Equal("24:5E:BE:61:BE:FB", WakeOnLan.FormatMac(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("24:5E:BE:61:BE")]
    [InlineData("24:5E:BE:61:BE:FG")]
    public void Anything_else_is_not_a_mac(string? text)
    {
        Assert.Null(WakeOnLan.ParseMac(text));
        Assert.Null(WakeOnLan.FormatMac(text));
    }

    [Fact]
    public void The_magic_packet_is_six_FFs_and_the_mac_sixteen_times()
    {
        var mac = WakeOnLan.ParseMac("24:5E:BE:61:BE:FB")!;
        var packet = WakeOnLan.MagicPacket(mac);
        Assert.Equal(102, packet.Length);
        Assert.All(packet[..6], b => Assert.Equal(0xFF, b));
        for (var i = 0; i < 16; i++) Assert.Equal(mac, packet[(6 + i * 6)..(12 + i * 6)]);
        Assert.Throws<ArgumentException>(() => WakeOnLan.MagicPacket([1, 2, 3]));
    }

    [Fact]
    public void It_goes_to_the_local_broadcast_and_the_devices_network()
    {
        Assert.Equal([new IPEndPoint(IPAddress.Broadcast, 9)], WakeOnLan.Targets(null, null));
        Assert.Equal([new IPEndPoint(IPAddress.Broadcast, 9)], WakeOnLan.Targets(IPAddress.Parse("192.168.0.236"), null));
        Assert.Equal([new IPEndPoint(IPAddress.Broadcast, 9), new IPEndPoint(IPAddress.Parse("192.168.0.255"), 9)],
            WakeOnLan.Targets(IPAddress.Parse("192.168.0.236"), 24));
        // A broadcast that is the local one anyway isn't sent twice.
        Assert.Single(WakeOnLan.Targets(IPAddress.Parse("255.255.255.254"), 30));
        // Last heard over IPv6: no network broadcast to add.
        Assert.Single(WakeOnLan.Targets(IPAddress.Parse("fe80::1"), 64));
    }

    [Fact]
    public async Task The_sender_sends_three_times_to_each_target()
    {
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var target = (IPEndPoint)listener.Client.LocalEndPoint!;
        var packet = WakeOnLan.MagicPacket(WakeOnLan.ParseMac("24:5E:BE:61:BE:FB")!);

        await new UdpWakeSender(TimeSpan.FromMilliseconds(1)).SendAsync(packet, [target], TestContext.Current.CancellationToken);

        for (var i = 0; i < 3; i++)
            Assert.Equal(packet, (await listener.ReceiveAsync(TestContext.Current.CancellationToken)).Buffer);
    }

    [Fact]
    public async Task The_sender_fails_only_when_nothing_went_out()
    {
        // An IPv6 target on an IPv4 socket always fails to send.
        var nowhere = new IPEndPoint(IPAddress.IPv6Loopback, 9);
        var ex = await Assert.ThrowsAsync<LinkException>(() =>
            new UdpWakeSender(TimeSpan.Zero).SendAsync(new byte[102], [nowhere], TestContext.Current.CancellationToken));
        Assert.StartsWith("Couldn't send the wake-up packet", ex.Message);

        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await new UdpWakeSender().SendAsync(new byte[102], [nowhere, (IPEndPoint)listener.Client.LocalEndPoint!], TestContext.Current.CancellationToken);
        Assert.Equal(102, (await listener.ReceiveAsync(TestContext.Current.CancellationToken)).Buffer.Length);
    }
}

public sealed class MulticastTransportTests
{
    private static int FreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    [Fact]
    public async Task Two_transports_on_this_device_hear_each_other()
    {
        var port = FreeUdpPort();
        using var a = MulticastTransport.ForLoopback(port);
        using var b = MulticastTransport.ForLoopback(port);
        var heard = new TaskCompletionSource<(byte[], IPAddress)>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Received += (datagram, from) => heard.TrySetResult((datagram, from));
        a.Start();
        b.Start();

        a.Send([1, 2, 3]);

        var (data, sender) = await heard.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal([1, 2, 3], data);
        Assert.Equal(IPAddress.Loopback, sender);
    }

    [Fact]
    public void Networks_that_fail_to_join_or_send_are_skipped_and_tried_again_later()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var asked = 0;
        // Not this device's address: joining and sending on it fail.
        using var transport = new MulticastTransport(FreeUdpPort(), IPAddress.Loopback, () =>
        {
            asked++;
            return [IPAddress.Parse("203.0.113.7"), IPAddress.Loopback, IPAddress.Loopback];
        }, time);
        transport.Start();
        transport.Send([1]);
        Assert.Equal(2, asked); // joined once, sent once

        time.Advance(TimeSpan.FromSeconds(31));
        transport.Send([1]);
        Assert.Equal(4, asked); // joined again, then sent
    }

    [Fact]
    public void Sending_after_it_is_disposed_does_nothing()
    {
        var transport = MulticastTransport.ForLoopback(FreeUdpPort());
        transport.Start();
        transport.Dispose();
        transport.Send([1]);
    }

    [Fact]
    public void The_lan_transport_lists_this_devices_networks()
    {
        Assert.All(MulticastTransport.SystemNetworks(), a => Assert.Equal(AddressFamily.InterNetwork, a.AddressFamily));
        using var transport = MulticastTransport.ForLan(FreeUdpPort(), () => []);
        using var defaults = MulticastTransport.ForLan();
        Assert.Equal(IPAddress.Parse("239.255.47.71"), MulticastTransport.Group);
    }

    [Fact]
    public async Task A_datagram_too_big_for_the_buffer_doesnt_stop_it()
    {
        var port = FreeUdpPort();
        using var receiver = new MulticastTransport(port, IPAddress.Loopback, () => [IPAddress.Loopback], null, bufferSize: 16);
        var heard = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.Received += (datagram, _) => heard.TrySetResult(datagram);
        receiver.Start();

        using var sender = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        // Windows reports a datagram larger than the buffer as an error (WSAEMSGSIZE): the loop carries on.
        await sender.SendAsync(new byte[100], new IPEndPoint(IPAddress.Loopback, port), TestContext.Current.CancellationToken);
        await sender.SendAsync(new byte[] { 9 }, new IPEndPoint(IPAddress.Loopback, port), TestContext.Current.CancellationToken);
        Assert.Equal([9], await heard.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Networks_that_cant_be_listed_are_none() =>
        Assert.Empty(MulticastTransport.SystemNetworks(() => throw new System.Net.NetworkInformation.NetworkInformationException(5)));
}
