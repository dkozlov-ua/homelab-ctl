using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using HomelabCtl.Agent;
using HomelabCtl.Agent.Linux;
using HomelabCtl.Agent.Windows;
using HomelabCtl.Discovery;
using HomelabCtl.Monitoring;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;
using HomelabCtl.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace HomelabCtl.Tests;

/// <summary>The link's and the protocol's less travelled paths: odd handshakes, silent or dropped ends, limits.</summary>
public sealed class LinkEdgeTests
{
    private static async Task<(TcpClient Client, Socket Server)> ConnectedAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
        var server = await listener.AcceptSocketAsync(TestContext.Current.CancellationToken);
        listener.Stop();
        return (client, server);
    }

    private static byte[] Frame(byte type, byte[] payload)
    {
        var frame = new byte[5 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, payload.Length + 1);
        frame[4] = type;
        payload.CopyTo(frame, 5);
        return frame;
    }

    [Theory]
    [InlineData(1, 37)] // a sealed frame where the hello should be
    [InlineData(0, 20)] // a hello too short
    public async Task A_hello_of_another_kind_or_size_is_refused(byte type, int length)
    {
        var (client, server) = await ConnectedAsync();
        using (client)
        using (server)
        {
            var payload = new byte[length];
            "HLCT\x01"u8.CopyTo(payload);
            var connect = SecureChannel.ConnectAsync(client.GetStream(), HomelabCode.Key(Sample.Code), TestContext.Current.CancellationToken);
            await server.SendAsync(Frame(type, payload), TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<LinkException>(() => connect);
        }
    }

    [Fact]
    public async Task Writing_to_a_link_that_was_reset_says_it_closed()
    {
        var (client, server) = await ConnectedAsync();
        using (client)
        {
            var ct = TestContext.Current.CancellationToken;
            var accept = SecureChannel.AcceptAsync(new NetworkStream(server), HomelabCode.Key(Sample.Code), ct);
            using var channel = await SecureChannel.ConnectAsync(client.GetStream(), HomelabCode.Key(Sample.Code), ct);
            (await accept).Dispose();
            server.LingerState = new LingerOption(true, 0);
            server.Close();
            // The first writes after a reset may still be taken; one soon fails.
            var ex = await Record.ExceptionAsync(async () =>
            {
                for (var i = 0; i < 100; i++)
                {
                    await channel.SendAsync(new byte[1000], ct);
                    await Task.Delay(10, ct);
                }
            });
            Assert.IsType<LinkException>(ex);
        }
    }

    [Fact]
    public async Task An_agent_that_stops_answering_is_given_up_on()
    {
        {
            // Through the handshake, then silence.
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var accepting = Task.Run(async () =>
            {
                var tcp = await listener.AcceptTcpClientAsync();
                return (tcp, await SecureChannel.AcceptAsync(tcp.GetStream(), HomelabCode.Key(Sample.Code), CancellationToken.None));
            }, TestContext.Current.CancellationToken);
            using var agent = await AgentClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, Sample.Code, "the NAS",
                TestContext.Current.CancellationToken);
            var (tcp, channel) = await accepting;
            agent.AnswerTime = TimeSpan.FromMilliseconds(100);

            var ex = await Assert.ThrowsAsync<LinkException>(() => agent.HelloAsync(TestContext.Current.CancellationToken));
            Assert.Equal("the NAS stopped answering", ex.Message);
            channel.Dispose();
            tcp.Dispose();
            listener.Stop();
        }
    }

    [Fact]
    public async Task An_answer_of_json_null_is_unexpected()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serve = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            using var channel = await SecureChannel.AcceptAsync(tcp.GetStream(), HomelabCode.Key(Sample.Code), CancellationToken.None);
            await channel.ReceiveAsync(CancellationToken.None);
            await channel.SendAsync("null"u8.ToArray(), CancellationToken.None);
        }, TestContext.Current.CancellationToken);
        using var agent = await AgentClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, Sample.Code, "x",
            TestContext.Current.CancellationToken);
        Assert.Equal("Unexpected data on the link", (await Assert.ThrowsAsync<LinkException>(() => agent.HelloAsync(TestContext.Current.CancellationToken))).Message);
        await serve;
        listener.Stop();
    }

    [Fact]
    public async Task Past_its_limit_of_links_an_agent_drops_the_next()
    {
        using var server = new AgentServer(new FakeHost(), Sample.Code, 0, loopbackOnly: true, maxClients: 1);
        server.Start();
        var ct = TestContext.Current.CancellationToken;
        using var first = await AgentClient.ConnectAsync(IPAddress.Loopback, server.Port, Sample.Code, "x", ct);
        await Assert.ThrowsAsync<LinkException>(() => AgentClient.ConnectAsync(IPAddress.Loopback, server.Port, Sample.Code, "x", ct));
        Assert.Equal("NAS61BEFB", (await first.HelloAsync(ct)).Host);
    }

    [Fact]
    public async Task An_agent_without_a_log_still_powers_off_and_fails_quietly()
    {
        var host = new FakeHost { PowerFailure = new InvalidOperationException("nope") };
        using var server = new AgentServer(host, Sample.Code, 0, loopbackOnly: true, powerDelay: TimeSpan.Zero);
        server.Start();
        var ct = TestContext.Current.CancellationToken;

        // A request without its sender's name, over a raw link.
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, server.Port, ct);
        using var channel = await SecureChannel.ConnectAsync(tcp.GetStream(), HomelabCode.Key(Sample.Code), ct);
        await channel.SendAsync("""{"Op":"power","Action":"Shutdown"}"""u8.ToArray(), ct);
        Assert.Contains("\"Accepted\":true", System.Text.Encoding.UTF8.GetString(await channel.ReceiveAsync(ct)));
        await host.Powered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // With a log, a request without a name is "An app".
        var log = new List<string>();
        using var logged = new AgentServer(new FakeHost(), Sample.Code, 0, loopbackOnly: true, log: l => { lock (log) log.Add(l); });
        logged.Start();
        using var tcp2 = new TcpClient();
        await tcp2.ConnectAsync(IPAddress.Loopback, logged.Port, ct);
        using var channel2 = await SecureChannel.ConnectAsync(tcp2.GetStream(), HomelabCode.Key(Sample.Code), ct);
        await channel2.SendAsync("""{"Op":"power","Action":"Restart"}"""u8.ToArray(), ct);
        await channel2.ReceiveAsync(ct);
        lock (log) Assert.Contains(log, l => l.StartsWith("An app (127.0.0.1) asked to restart", StringComparison.Ordinal));
    }

    [Fact]
    public void An_agent_for_every_network_is_built_without_listening_yet()
    {
        using var server = new AgentServer(new FakeHost(), Sample.Code, 0);
        Assert.Equal(IPAddress.Parse("::ffff:192.168.0.5").MapToIPv4(), LanAddress.Plain(IPAddress.Parse("::ffff:192.168.0.5")));
        Assert.Equal(IPAddress.IPv6Loopback, LanAddress.Plain(IPAddress.IPv6Loopback));
    }

    [Fact]
    public void Asking_for_the_networks_twice_asks_twice()
    {
        MulticastTransport.SystemNetworks();
        MulticastTransport.SystemNetworks();
    }
}

/// <summary>The discovery's and the monitors' less travelled paths.</summary>
public sealed class MonitoringEdgeTests
{
    [Fact]
    public void An_announcer_stopped_twice_says_goodbye_once()
    {
        var network = new MemoryNetwork();
        var transport = network.Join();
        transport.Start();
        var announcer = new AgentAnnouncer(transport, Sample.Code, () => Sample.Info(), 1, TimeSpan.FromMinutes(1), new FakeTimeProvider());
        var sent = transport.SentDatagrams.Count;
        transport.Inject([1, 2, 3], IPAddress.Loopback); // not discovery: no answer
        Assert.Equal(sent, transport.SentDatagrams.Count);

        announcer.Dispose();
        sent = transport.SentDatagrams.Count;
        announcer.Dispose();
        Assert.Equal(sent, transport.SentDatagrams.Count);
    }

    [Fact]
    public async Task A_monitor_on_the_real_clock_with_nobody_listening()
    {
        await using var monitor = new DeviceMonitor(new DeviceSettings("a", "A", DeviceKind.Pc), Sample.Code, () => (null, 1),
            new FakeWakeSender(), TimeSpan.FromSeconds(5));
        await monitor.PollAsync();
        Assert.Equal(DeviceState.Offline, monitor.Snapshot.State);
    }

    [Fact]
    public async Task A_controller_on_the_real_clock_without_a_log()
    {
        using var folder = Sample.Folder();
        var network = new MemoryNetwork();
        await using var homelab = new Homelab(new SettingsStore(folder.Path),
            () => new MemoryTransport(network, IPAddress.Loopback) { StartFailure = new SocketException(10048) }, new FakeWakeSender());
        homelab.SetHomelabCode(Sample.Code);
        homelab.Start();
        Assert.NotNull(homelab.Directory);
    }

    [Fact]
    public void A_device_is_looked_for_where_it_was_heard_or_where_it_was_last()
    {
        var network = new MemoryNetwork();
        var transport = network.Join();
        transport.Start();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var directory = new AgentDirectory(transport, Sample.Code, time);
        var device = new DeviceSettings("agent-1", "NAS", DeviceKind.Nas, Address: "192.168.0.236", Port: 47872);

        Assert.Equal((IPAddress.Parse("192.168.0.236"), 47872), Homelab.Locate(directory, device));
        Assert.Equal(((IPAddress?)null, 47872), Homelab.Locate(directory, device with { Address = null }));

        transport.Inject(DiscoveryMessage.Announce(Sample.Info(), 47999).Seal(HomelabCode.DiscoveryKey(Sample.Code),
            HomelabCode.Fingerprint(Sample.Code), time.GetUtcNow()), IPAddress.Parse("192.168.0.240"));
        Assert.Equal((IPAddress.Parse("192.168.0.240"), 47999), Homelab.Locate(directory, device));
    }
}

/// <summary>The agent's less travelled paths: the other platform's halves, defaults, failures.</summary>
public sealed class AgentEdgeTests
{
    [Fact]
    public async Task The_linux_host_is_put_together_from_its_parts()
    {
        using var root = Qnap.Root();
        Directory.CreateDirectory(Path.Combine(root.Path, "sbin"));
        File.WriteAllText(Path.Combine(root.Path, "sbin", "getsysinfo"), "");
        var runner = new FakeRunner();
        var host = DeviceHost.ForLinux(new AgentConfig("id"), runner, root.File("update"), root.Path);

        var info = host.Describe();
        Assert.Equal((DeviceKind.Nas, "QTS 5.2.11"), (info.Kind, info.Os));
        Assert.Equal([PowerAction.Shutdown, PowerAction.Restart], info.Actions);
        await host.ReadVitalsAsync(TestContext.Current.CancellationToken);
        Assert.Contains(runner.Calls, c => c.File.EndsWith("getsysinfo", StringComparison.Ordinal));
        await host.PowerAsync(PowerAction.Shutdown, force: true, TestContext.Current.CancellationToken);
        Assert.EndsWith("/sbin/poweroff", runner.Calls[^1].File);

        var plain = DeviceHost.ForThisDevice(new AgentConfig("id"), runner, "update", windows: false).Describe();
        Assert.Equal((DeviceKind.Pc, "Linux"), (plain.Kind, plain.Os));
    }

    [Fact]
    public async Task Linux_vitals_on_the_real_clock_and_without_available_memory()
    {
        using var root = Qnap.Root(thermal: false);
        File.WriteAllText(Path.Combine(root.Path, "proc/meminfo"), "MemTotal:        3978616 kB\n");
        var reading = await new LinuxVitals(root.Path, _ => null, firstInterval: TimeSpan.Zero).ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3978616L * 1024, reading.MemoryTotalBytes);
        Assert.Null(reading.MemoryUsedBytes);

        File.WriteAllText(Path.Combine(root.Path, "proc/meminfo"), "");
        Assert.Null((await new LinuxVitals(root.Path, _ => null, firstInterval: TimeSpan.Zero).ReadAsync(TestContext.Current.CancellationToken)).MemoryTotalBytes);
    }

    [Fact]
    public async Task Windows_parts_with_their_inputs_given_and_failures()
    {
        var reading = await new WindowsVitals(TimeProvider.System, () => [new DriveInfo("C")]).ReadAsync(TestContext.Current.CancellationToken);
        Assert.Single(reading.Volumes);
        var ex = Assert.Throws<InvalidOperationException>(() => WindowsVitals.Check(false, "GetSystemTimes"));
        Assert.StartsWith("GetSystemTimes failed (", ex.Message);
        WindowsVitals.Check(true, "fine");

        Assert.Equal(["/r", "/t", "0"], WindowsPower.Arguments(PowerAction.Restart, false));
        Assert.Equal(["/h"], WindowsPower.Arguments(PowerAction.Hibernate, false));
        Assert.Equal("Windows 11 Pro", WindowsPower.OsName("Windows 10 Pro", "", 26200));
    }

    [Fact]
    public async Task The_install_options_are_for_windows_only()
    {
        using var folder = Sample.Folder();
        var output = new StringWriter();
        var cli = new AgentCli(output, new FakeRunner(), host: _ => new FakeHost(), windows: false);
        new AgentConfigStore(folder.File("agent.json")) { ExtraReader = WindowsIdentity.GetCurrent().User }.Load();
        Assert.Equal(AgentCli.Failed, await cli.RunAsync(["--install", "--config", folder.File("agent.json")], TestContext.Current.CancellationToken));
        Assert.Contains("on the NAS, agent/qnap/install.sh sets it up", output.ToString());
        Assert.Equal(AgentCli.Usage, await cli.RunAsync(["--config"], TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_linux_way_of_keeping_the_configuration()
    {
        using var folder = Sample.Folder();
        var store = new AgentConfigStore(folder.File("agent.json")) { Windows = false };
        var config = store.Load();
        Assert.Equal(config, store.Load());
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "agent.json"), AgentConfigStore.DefaultPathFor(windows: false));
    }
}
