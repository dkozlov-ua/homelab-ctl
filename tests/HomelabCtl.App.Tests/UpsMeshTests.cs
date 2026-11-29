using System.Net;
using HomelabCtl.App.Services;
using HomelabCtl.App.Tests.Support;
using Microsoft.Extensions.Time.Testing;
using UpsTools.Core;
using UpsTools.Core.Sharing;

namespace HomelabCtl.App.Tests;

/// <summary>The app as a listening member of a UPS Tools mesh, against UPS Tools' own sharing server.</summary>
public sealed class UpsMeshTests : IAsyncDisposable
{
    private const string Code = Scene.UpsCode;
    private static readonly PairedUps Desk = Scene.DeskUps;
    private static readonly string Key = SharingHub.KeyOf(Desk);

    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly FakeUpsTransport _transport = new();
    private readonly SharingHub _hub = new() { Pc = "DESKTOP-UPS" };
    private readonly SharingServer _server;
    private readonly UpsMesh _mesh;
    private int _changes;

    public UpsMeshTests()
    {
        _server = new SharingServer(_hub, Code, 0, loopbackOnly: true);
        _server.Start();
        _hub.Share(Desk, "Desk", TimeSpan.FromSeconds(1));
        _mesh = new UpsMesh(Code, _transport, _time, from: "TEST-PC");
        _mesh.Changed += () => Interlocked.Increment(ref _changes);
        _mesh.Start();
    }

    public async ValueTask DisposeAsync()
    {
        await _mesh.DisposeAsync();
        _server.Dispose();
    }

    private void Announce(UpsRole role, string title = "Desk", bool bye = false, string instance = "one", int? port = null, IPAddress? from = null,
        string code = Code) =>
        _transport.Inject(new Announcement(instance, _hub.Pc, port ?? _server.Port, [new AnnouncedUps(Key, title, Desk, role)], Bye: bye)
            .Seal(SharingCode.DiscoveryKey(code), SharingCode.Fingerprint(code), _time.GetUtcNow()), from ?? IPAddress.Loopback);

    private async Task<UpsReading> UntilAsync(Func<UpsReading, bool> condition)
    {
        var deadline = Environment.TickCount64 + 10_000;
        while (true)
        {
            if (_mesh.Find(Key) is { } reading && condition(reading)) return reading;
            if (Environment.TickCount64 > deadline) throw new TimeoutException($"Waited for the reading; it is {_mesh.Find(Key)}");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_ups_held_by_a_device_is_read_through_it()
    {
        Assert.True(_transport.Started);
        _hub.Publish(Desk, Scene.Status(grid: false, battery: 64));
        Announce(UpsRole.Holding);

        var reading = await UntilAsync(r => r.Status is not null);
        Assert.Equal(("Desk", "DESKTOP-UPS", 64, (string?)null), (reading.Title, reading.Holder, reading.Status!.BatteryPercent, reading.Error));
        Assert.NotNull(reading.ReadAt);
        Assert.Single(_mesh.Upses);
        Assert.True(_changes > 0);

        // The next reading, as soon as the device has it.
        _hub.Publish(Desk, Scene.Status(grid: true, battery: 65));
        await UntilAsync(r => r.Status!.BatteryPercent == 65);

        // The device's read failed: so does the app's, the link stays.
        _hub.PublishFailure(Desk, "UPS unreachable");
        Assert.Equal("On DESKTOP-UPS: UPS unreachable", (await UntilAsync(r => r.Error is not null)).Error);
        Assert.Equal(65, _mesh.Find(Key)!.Status!.BatteryPercent); // the last reading stays
    }

    [Fact]
    public void A_ups_nobody_holds_is_known_but_not_read()
    {
        Announce(UpsRole.Wanting);
        var reading = Assert.Single(_mesh.Upses);
        Assert.Equal(("Desk", (string?)null, "No device is connected to it"), (reading.Title, reading.Holder, reading.Error));

        // Heard again: no change.
        var changes = _changes;
        Announce(UpsRole.Watching);
        Assert.Equal(changes, _changes);
        Assert.Null(_mesh.Find("someone/else"));
    }

    [Fact]
    public async Task A_new_title_or_a_new_holder_is_followed()
    {
        _hub.Publish(Desk, Scene.Status());
        Announce(UpsRole.Holding);
        await UntilAsync(r => r.Status is not null);
        var changes = _changes;

        Announce(UpsRole.Holding); // the same: nothing changes
        Assert.Equal(changes, _changes);
        Announce(UpsRole.Holding, title: "Desk UPS");
        Assert.Equal("Desk UPS", _mesh.Find(Key)!.Title);

        // Another device holds it now (here: the same server, under another instance): read through that one.
        Announce(UpsRole.Holding, title: "Desk UPS", instance: "two", from: IPAddress.Parse("::ffff:127.0.0.1"));
        _hub.Publish(Desk, Scene.Status(battery: 50));
        await UntilAsync(r => r.Status!.BatteryPercent == 50);
    }

    [Fact]
    public async Task A_device_that_says_goodbye_or_goes_silent_lets_go_of_it()
    {
        _hub.Publish(Desk, Scene.Status());
        Announce(UpsRole.Holding);
        await UntilAsync(r => r.Status is not null);

        Announce(UpsRole.Holding, bye: true);
        Assert.Equal(((string?)null, "Its device stopped sharing it"), (_mesh.Find(Key)!.Holder, _mesh.Find(Key)!.Error));
        Announce(UpsRole.Holding, bye: true); // again: nothing more to let go of

        // Held again, then nobody announces it as held while it is still mentioned: released.
        Announce(UpsRole.Holding);
        for (var i = 0; i < 4; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            Announce(UpsRole.Watching, instance: "watcher");
        }
        Assert.Equal("Its device isn't heard any more", _mesh.Find(Key)!.Error);
        _time.Advance(TimeSpan.FromSeconds(1)); // released already: nothing more
        Assert.Null(_mesh.Find(Key)!.Holder);

        // Nobody mentions it at all: forgotten.
        Announce(UpsRole.Holding);
        _time.Advance(TimeSpan.FromSeconds(18));
        Assert.Empty(_mesh.Upses);
    }

    [Fact]
    public void Datagrams_that_arent_the_meshs_are_ignored()
    {
        _transport.Inject([1, 2, 3], IPAddress.Loopback);
        Announce(UpsRole.Holding, code: "0000-1111-2222-3333");
        Assert.Empty(_mesh.Upses);
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task A_device_that_cant_be_reached_says_so_and_is_tried_again()
    {
        int closed;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            closed = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        Announce(UpsRole.Holding, port: closed);
        Assert.Contains("isn't sharing", (await UntilAsync(r => r.Error is not null)).Error);
    }

    [Fact]
    public async Task Other_failures_of_a_connection_are_shown_and_it_carries_on()
    {
        var connection = new ScriptedConnection();
        var transport = new FakeUpsTransport();
        await using var listening = new UpsMesh(Code, transport, _time, (_, _, _, _) => connection);
        transport.Inject(new Announcement("x", "PC", 1, [new AnnouncedUps(Key, "Desk", Desk, UpsRole.Holding)])
            .Seal(SharingCode.DiscoveryKey(Code), SharingCode.Fingerprint(Code), _time.GetUtcNow()), IPAddress.Loopback);

        var deadline = Environment.TickCount64 + 10_000;
        while (listening.Find(Key)?.Error != "slow" && Environment.TickCount64 < deadline) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Equal("slow", listening.Find(Key)!.Error);
        Assert.True(connection.Reads > 1);
    }

    [Fact]
    public async Task The_default_connection_names_this_device()
    {
        // Built without a test's connection: UPS Tools' own, named after this PC.
        await using var mesh = new UpsMesh(Code, new FakeUpsTransport());
        Assert.Empty(mesh.Upses);
    }

    /// <summary>A connection that times out, slowly enough not to spin.</summary>
    private sealed class ScriptedConnection : IUpsConnection
    {
        public int Reads;

        public async Task<UpsStatus> ReadAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Reads);
            await Task.Delay(5, cancellationToken);
            throw new TimeoutException("slow");
        }

        public Task ResetAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class UpsServiceTests
{
    [Fact]
    public async Task It_listens_with_a_code_and_again_with_another_one()
    {
        var platform = new FakePlatform(Path.GetTempPath());
        var log = new List<string>();
        await using var service = new UpsService(platform, log.Add);
        var changes = 0;
        service.Changed += () => changes++;
        Assert.False(service.IsListening);
        Assert.Empty(service.Upses);
        Assert.Null(service.Find("x"));

        await service.ApplyAsync(null); // the same as before: nothing
        Assert.Equal(0, changes);

        await service.ApplyAsync(Scene.UpsCode);
        Assert.True(service.IsListening);
        var first = Assert.Single(platform.UpsTransports);
        Assert.True(first.Started);
        Assert.Equal(1, changes);
        await service.ApplyAsync(Scene.UpsCode);
        Assert.Single(platform.UpsTransports);

        // The mesh tells: the service tells.
        first.Inject(new Announcement("x", "PC", 1, [new AnnouncedUps("k", "Desk", Scene.DeskUps, UpsRole.Wanting)])
            .Seal(SharingCode.DiscoveryKey(Scene.UpsCode), SharingCode.Fingerprint(Scene.UpsCode), DateTimeOffset.UtcNow), IPAddress.Loopback);
        Assert.Equal(2, changes);
        Assert.Single(service.Upses);
        Assert.NotNull(service.Find("k"));

        await service.ApplyAsync("0000-1111-2222-3333");
        Assert.True(first.Disposed);
        Assert.Equal(2, platform.UpsTransports.Count);

        await service.ApplyAsync(null);
        Assert.False(service.IsListening);
        Assert.Empty(log);
    }

    [Fact]
    public async Task A_transport_that_cant_listen_is_logged()
    {
        var platform = new FakePlatform(Path.GetTempPath()) { UpsStartFailure = new System.Net.Sockets.SocketException(10048) };
        var log = new List<string>();
        await using var service = new UpsService(platform, log.Add);
        await service.ApplyAsync(Scene.UpsCode);
        Assert.StartsWith("Can't listen for UPS Tools", Assert.Single(log));

        await using var quiet = new UpsService(platform);
        await quiet.ApplyAsync(Scene.UpsCode);
    }
}
