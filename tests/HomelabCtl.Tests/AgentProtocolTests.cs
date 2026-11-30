using System.Net;
using System.Net.Sockets;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Tests.Support;

namespace HomelabCtl.Tests;

public sealed class AgentProtocolTests : IDisposable
{
    private readonly FakeHost _host = new();
    private readonly List<string> _log = [];
    private readonly AgentServer _server;

    public AgentProtocolTests()
    {
        _server = new AgentServer(_host, Sample.Code, 0, loopbackOnly: true, log: Log, powerDelay: TimeSpan.FromMilliseconds(1));
        _server.Start();
    }

    private void Log(string line)
    {
        lock (_log) _log.Add(line);
    }

    private string[] Logged()
    {
        lock (_log) return [.. _log];
    }

    public void Dispose() => _server.Dispose();

    private Task<AgentClient> ConnectAsync(string code = Sample.Code) =>
        AgentClient.ConnectAsync(IPAddress.Loopback, _server.Port, code, "the NAS", TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_app_reads_what_the_agent_is_and_its_vitals()
    {
        using var client = await ConnectAsync();
        client.From = "PHONE";
        var ct = TestContext.Current.CancellationToken;

        var info = await client.HelloAsync(ct);
        Assert.Equal("NAS61BEFB", info.Host);
        Assert.Equal([PowerAction.Shutdown, PowerAction.Restart], info.Actions);
        Assert.Equal("24:5E:BE:61:BE:FB", Assert.Single(info.Cards).Mac);

        _host.Vitals = () => new Vitals
        {
            Timestamp = DateTimeOffset.Now,
            Uptime = TimeSpan.FromHours(30),
            CpuPercent = 7,
            MemoryTotalBytes = 4_000_000_000,
            MemoryUsedBytes = 1_000_000_000,
            Volumes = [new VolumeUsage("Volume 1", 1000, 250)],
            Temperatures = [new Temperature("CPU", 43.1)],
            Fans = [new FanSpeed("Fan", 1460)],
            Networks = [new NetworkTraffic("eth0", 1_250_000, 62_500)],
            Disks = [new DiskHealth("Disk 1", "GOOD", true)],
            Arrays = [new RaidArray("md1", "Volume 1", "raid1", 2, 1, "recover", 42.5)],
        };
        var vitals = await client.StatusAsync(ct);
        Assert.Equal(TimeSpan.FromHours(30), vitals.Uptime);
        Assert.Equal(25, vitals.MemoryPercent);
        Assert.Equal(75, Assert.Single(vitals.Volumes).UsedPercent);
        Assert.Equal(43.1, Assert.Single(vitals.Temperatures).Celsius);
        Assert.Equal(1460, Assert.Single(vitals.Fans).Rpm);
        Assert.Equal(new NetworkTraffic("eth0", 1_250_000, 62_500), Assert.Single(vitals.Networks));
        Assert.Equal(new DiskHealth("Disk 1", "GOOD", true), Assert.Single(vitals.Disks));
        Assert.Equal(new RaidArray("md1", "Volume 1", "raid1", 2, 1, "recover", 42.5), Assert.Single(vitals.Arrays));

        Assert.Contains(Logged(), l => l.StartsWith("PHONE (127.0.0.1) connected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_power_request_is_answered_first_and_then_done()
    {
        using var client = await ConnectAsync();
        var ct = TestContext.Current.CancellationToken;

        await client.PowerAsync(PowerAction.Restart, force: true, ct);
        await _host.Powered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal((PowerAction.Restart, true), Assert.Single(_host.PowerCalls));
        Assert.Contains(Logged(), l => l.Contains("asked to restart, closing apps"));
    }

    [Fact]
    public async Task A_power_action_the_device_cant_do_is_refused_and_the_link_stays()
    {
        using var client = await ConnectAsync();
        var ct = TestContext.Current.CancellationToken;

        var ex = await Assert.ThrowsAsync<AgentRefusedException>(() => client.PowerAsync(PowerAction.Sleep, false, ct));
        Assert.Equal("This device can't sleep", ex.Message);
        Assert.Empty(_host.PowerCalls);
        Assert.Equal("NAS61BEFB", (await client.HelloAsync(ct)).Host);
    }

    [Fact]
    public async Task A_power_action_that_fails_is_logged()
    {
        _host.PowerFailure = new InvalidOperationException("poweroff failed (1)");
        using var client = await ConnectAsync();
        await client.PowerAsync(PowerAction.Shutdown, false, TestContext.Current.CancellationToken);
        await Wait.UntilAsync(() => Logged().Any(l => l == "Couldn't shut down: poweroff failed (1)"), "the failure to be logged");
    }

    [Fact]
    public async Task A_vitals_read_that_fails_says_why()
    {
        _host.Vitals = () => throw new IOException("/proc/stat is gone");
        using var client = await ConnectAsync();
        var ex = await Assert.ThrowsAsync<AgentRefusedException>(() => client.StatusAsync(TestContext.Current.CancellationToken));
        Assert.Equal("/proc/stat is gone", ex.Message);
    }

    [Fact]
    public async Task Another_code_is_refused_and_logged_once_a_minute()
    {
        using (var client = await ConnectAsync(Sample.OtherCode))
            await Assert.ThrowsAsync<WrongCodeException>(() => client.HelloAsync(TestContext.Current.CancellationToken));
        using (var again = await ConnectAsync(Sample.OtherCode))
            await Assert.ThrowsAsync<WrongCodeException>(() => again.HelloAsync(TestContext.Current.CancellationToken));

        Assert.Single(Logged(), l => l == "Refused 127.0.0.1: wrong homelab code");
    }

    [Fact]
    public async Task Someone_off_the_local_network_is_dropped_before_the_handshake()
    {
        using var server = new AgentServer(_host, Sample.Code, 0, loopbackOnly: true, allowed: _ => false);
        server.Start();
        await Assert.ThrowsAsync<LinkException>(() =>
            AgentClient.ConnectAsync(IPAddress.Loopback, server.Port, Sample.Code, "the NAS", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Answers_that_arent_what_was_asked_for_fail()
    {
        // A server that answers every request with an empty response.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serve = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync();
            using var channel = await SecureChannel.AcceptAsync(tcp.GetStream(), HomelabCode.Key(Sample.Code), CancellationToken.None);
            for (var i = 0; i < 4; i++)
            {
                await channel.ReceiveAsync(CancellationToken.None);
                await channel.SendAsync("{}"u8.ToArray(), CancellationToken.None);
            }
            await channel.ReceiveAsync(CancellationToken.None);
            await channel.SendAsync("not json"u8.ToArray(), CancellationToken.None);
        }, TestContext.Current.CancellationToken);
        var ct = TestContext.Current.CancellationToken;
        using var client = await AgentClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, Sample.Code, "odd", ct);

        Assert.Equal("Unexpected answer", (await Assert.ThrowsAsync<LinkException>(() => client.HelloAsync(ct))).Message);
        Assert.Equal("Unexpected answer", (await Assert.ThrowsAsync<LinkException>(() => client.StatusAsync(ct))).Message);
        Assert.Equal("Unexpected answer", (await Assert.ThrowsAsync<LinkException>(() => client.PowerAsync(PowerAction.Shutdown, false, ct))).Message);
        Assert.Equal("Unexpected answer", (await Assert.ThrowsAsync<LinkException>(() => client.UpdateAgentAsync(ct))).Message);
        Assert.Equal("Unexpected data on the link", (await Assert.ThrowsAsync<LinkException>(() => client.HelloAsync(ct))).Message);
        await serve;
    }

    [Fact]
    public async Task An_unknown_request_is_answered_with_an_error()
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, _server.Port, TestContext.Current.CancellationToken);
        var ct = TestContext.Current.CancellationToken;
        using var channel = await SecureChannel.ConnectAsync(tcp.GetStream(), HomelabCode.Key(Sample.Code), ct);
        await channel.SendAsync("""{"Op":"dance"}"""u8.ToArray(), ct);
        using var answer = System.Text.Json.JsonDocument.Parse(await channel.ReceiveAsync(ct));
        Assert.Equal("Unknown request 'dance'", answer.RootElement.GetProperty("Error").GetString());

        // Then nonsense: the agent drops the link.
        await channel.SendAsync("nonsense"u8.ToArray(), ct);
        await Assert.ThrowsAsync<LinkException>(() => channel.ReceiveAsync(ct));
    }

    [Fact]
    public async Task Nobody_listening_or_a_silent_listener_says_so()
    {
        var ct = TestContext.Current.CancellationToken;
        int closedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        var refused = await Assert.ThrowsAsync<AgentNotRunningException>(() => AgentClient.ConnectAsync(IPAddress.Loopback, closedPort, Sample.Code, "the PC", ct));
        Assert.Equal("the PC is on, but its agent isn't running", refused.Message);

        // Accepts, never answers the handshake.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var mute = await Assert.ThrowsAsync<LinkException>(() =>
            AgentClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)silent.LocalEndpoint).Port, Sample.Code, "the PC", ct));
        Assert.Equal("the PC didn't answer", mute.Message);

        // An address family the socket can't reach.
        var unreachable = await Assert.ThrowsAsync<LinkException>(() =>
            AgentClient.ConnectAsync(IPAddress.Parse("0.0.0.0"), 1, Sample.Code, "the PC", ct));
        Assert.StartsWith("Can't reach the PC", unreachable.Message);
    }

    [Fact]
    public async Task A_link_the_agent_drops_says_so()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = await ConnectAsync();
        await client.HelloAsync(ct);
        _server.Dispose();
        var ex = await Assert.ThrowsAsync<LinkException>(() => client.HelloAsync(ct));
        Assert.True(ex.Message is "The other end closed the link" || ex.Message.StartsWith("Lost the link to the NAS", StringComparison.Ordinal), ex.Message);
        _server.Dispose(); // twice is fine
    }

    [Fact]
    public async Task Cancelling_a_request_cancels_it()
    {
        using var client = await ConnectAsync();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.HelloAsync(cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AgentClient.ConnectAsync(IPAddress.Loopback, _server.Port, Sample.Code, "x", cancelled.Token));
    }

    [Fact]
    public void Words_say_things_the_same_way_everywhere()
    {
        Assert.Equal("shut down", Words.Verb(PowerAction.Shutdown));
        Assert.Equal("hibernate", Words.Verb(PowerAction.Hibernate));
        Assert.Equal("99", Words.Verb((PowerAction)99));
        Assert.Equal("Shut down", Words.Button(PowerAction.Shutdown));
        Assert.Equal("Sleep", Words.Button(PowerAction.Sleep));
        Assert.Equal("NAS", Words.Kind(DeviceKind.Nas));
        Assert.Equal("PC", Words.Kind(DeviceKind.Pc));
        Assert.Equal("3 d 4 h", Words.Duration(TimeSpan.FromHours(76)));
        Assert.Equal("5 h 12 m", Words.Duration(new TimeSpan(5, 12, 0)));
        Assert.Equal("7 m", Words.Duration(TimeSpan.FromMinutes(7.5)));
        Assert.Equal("0 m", Words.Duration(TimeSpan.FromMinutes(-1)));
        Assert.Equal("512 B", Words.Bytes(512));
        Assert.Equal("1.5 KB", Words.Bytes(1536));
        Assert.Equal("3.6 GB", Words.Bytes(3_865_470_566));
        Assert.Equal("409 GB", Words.Bytes(438_847_078_400));
        Assert.Equal("8.9 TB", Words.Bytes(9_785_653_985_280));
        Assert.Equal("2048 PB", Words.Bytes(long.MaxValue / 4));
        Assert.Equal("0 bit/s", Words.BitRate(-1));
        Assert.Equal("800 bit/s", Words.BitRate(100));
        Assert.Equal("1 kbit/s", Words.BitRate(124.99)); // 999.9 bit/s
        Assert.Equal("12.4 Mbit/s", Words.BitRate(1_550_000));
        Assert.Equal("100 Mbit/s", Words.BitRate(12_496_000)); // 99.97
        Assert.Equal("312 Mbit/s", Words.BitRate(39_000_000));
        Assert.Equal("1 Gbit/s", Words.BitRate(125_000_000));
        Assert.Equal("8000 Tbit/s", Words.BitRate(1e15));
        Assert.Equal(("12.4", "Mbit/s"), Words.BitRateParts(1_550_000));
    }

    [Fact]
    public void Vitals_work_out_their_shares()
    {
        Assert.Null(new Vitals { Timestamp = default }.MemoryPercent);
        Assert.Null(new Vitals { Timestamp = default, MemoryTotalBytes = 0, MemoryUsedBytes = 0 }.MemoryPercent);
        Assert.Null(new Vitals { Timestamp = default, MemoryTotalBytes = 10 }.MemoryPercent);
        Assert.Equal(0, new VolumeUsage("empty", 0, 0).UsedPercent);
        Assert.Equal(750, new VolumeUsage("v", 1000, 250).UsedBytes);
    }
}
