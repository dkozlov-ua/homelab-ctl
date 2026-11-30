using System.Net;
using HomelabCtl.Monitoring;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;
using HomelabCtl.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace HomelabCtl.Tests;

public sealed class DeviceMonitorTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeHost _host = new();
    private readonly FakeWakeSender _wake = new();
    private readonly DeviceMonitor.Timings _timings = new(Wake: TimeSpan.FromMinutes(5), Down: TimeSpan.FromMinutes(3), Restart: TimeSpan.FromMinutes(10),
        Update: TimeSpan.FromMinutes(3));
    private AgentServer? _server;
    private int _port;
    private IPAddress? _address = IPAddress.Loopback;
    private readonly DeviceMonitor _monitor;
    private readonly List<DeviceSnapshot> _changes = [];

    public DeviceMonitorTests()
    {
        StartAgent();
        var device = new DeviceSettings("agent-1", "NAS", DeviceKind.Nas, "24:5E:BE:61:BE:FB", "192.0.2.236", 24);
        _monitor = new DeviceMonitor(device, Sample.Code, () => (_address, _port), _wake, TimeSpan.FromSeconds(5), _time, _timings);
        _monitor.Changed += s =>
        {
            lock (_changes) _changes.Add(s);
        };
    }

    private void StartAgent()
    {
        _server = new AgentServer(_host, Sample.Code, _port, loopbackOnly: true, powerDelay: TimeSpan.FromMilliseconds(1));
        _server.Start();
        _port = _server.Port;
    }

    private void StopAgent()
    {
        _server?.Dispose();
        _server = null;
    }

    public async ValueTask DisposeAsync()
    {
        await _monitor.DisposeAsync();
        StopAgent();
    }

    private Task Poll() => _monitor.PollAsync();

    [Fact]
    public async Task A_device_that_answers_is_online_with_its_vitals()
    {
        Assert.Equal(DeviceState.Checking, _monitor.Snapshot.State);
        await Poll();
        var snapshot = _monitor.Snapshot;
        Assert.Equal(DeviceState.Online, snapshot.State);
        Assert.True(snapshot.IsOn);
        Assert.Equal(12.5, snapshot.Vitals!.CpuPercent);
        Assert.Equal(_time.GetUtcNow(), snapshot.LastSeen);
        Assert.Null(snapshot.Error);
    }

    [Fact]
    public async Task One_failed_read_isnt_an_outage_but_two_are()
    {
        await Poll();
        StopAgent(); // its link breaks: one failure
        _address = null; // and it is gone from the network: no answer at all
        await Poll();
        Assert.Equal(DeviceState.Online, _monitor.Snapshot.State);
        await Poll();
        Assert.Equal(DeviceState.Offline, _monitor.Snapshot.State);
        Assert.Null(_monitor.Snapshot.Error); // being off is no error
        Assert.False(_monitor.Snapshot.IsOn);
        Assert.NotNull(_monitor.Snapshot.Vitals); // the last reading stays

        // Back: online again at once.
        _address = IPAddress.Loopback;
        StartAgent();
        await Poll();
        Assert.Equal(DeviceState.Online, _monitor.Snapshot.State);
    }

    [Fact]
    public async Task A_device_not_heard_yet_is_offline_from_the_first_read()
    {
        _address = null;
        await Poll();
        Assert.Equal(DeviceState.Offline, _monitor.Snapshot.State);
        Assert.Null(_monitor.Snapshot.Error);
    }

    [Fact]
    public async Task The_agent_logs_this_device_by_the_name_it_was_given()
    {
        var log = new List<string>();
        using var server = new AgentServer(_host, Sample.Code, 0, loopbackOnly: true, log: l => { lock (log) log.Add(l); });
        server.Start();
        await using var named = new DeviceMonitor(_monitor.Device, Sample.Code, () => (IPAddress.Loopback, server.Port), _wake,
            TimeSpan.FromSeconds(5), _time, _timings, from: "Galaxy S22");
        await named.PollAsync();
        lock (log) Assert.Contains(log, l => l.StartsWith("Galaxy S22 (127.0.0.1) connected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_device_that_refuses_is_on_without_its_agent()
    {
        await Poll();
        StopAgent(); // the device still answers: nothing listens on the port
        await Poll(); // the link it had breaks
        await Poll(); // connecting again is refused
        Assert.Equal(DeviceState.NoAgent, _monitor.Snapshot.State);
        Assert.False(_monitor.Snapshot.IsOn);
        Assert.Null(_monitor.Snapshot.Error);
    }

    [Fact]
    public async Task An_agent_with_another_code_is_told_apart()
    {
        StopAgent();
        _server = new AgentServer(_host, Sample.OtherCode, _port, loopbackOnly: true);
        _server.Start();
        await Poll();
        Assert.Equal(DeviceState.WrongCode, _monitor.Snapshot.State);
        Assert.Equal("The homelab code is wrong", _monitor.Snapshot.Error);
    }

    [Fact]
    public async Task Waking_lasts_until_it_answers()
    {
        StopAgent();
        _address = null; // off: nothing answers
        await Poll();
        Assert.Equal(DeviceState.Offline, _monitor.Snapshot.State);

        await _monitor.WakeAsync(TestContext.Current.CancellationToken);
        var (packet, targets) = Assert.Single(_wake.Sent);
        Assert.Equal(WakeOnLan.MagicPacket(WakeOnLan.ParseMac("24:5E:BE:61:BE:FB")!), packet);
        Assert.Contains(new IPEndPoint(IPAddress.Parse("192.0.2.255"), 9), targets);
        Assert.Equal(DeviceState.Waking, _monitor.Snapshot.State);

        await Poll();
        Assert.Equal(DeviceState.Waking, _monitor.Snapshot.State);
        _address = IPAddress.Loopback;
        await Poll(); // the network is up, the agent not yet: still waking
        Assert.Equal(DeviceState.Waking, _monitor.Snapshot.State);
        StartAgent();
        await Poll();
        Assert.Equal(DeviceState.Online, _monitor.Snapshot.State);
    }

    [Fact]
    public async Task Waking_gives_up_after_a_while()
    {
        StopAgent();
        await _monitor.WakeAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(6));
        await Poll();
        Assert.Equal(DeviceState.Offline, _monitor.Snapshot.State);
        Assert.StartsWith("Didn't wake up within 5 m", _monitor.Snapshot.Error);
    }

    [Fact]
    public async Task Waking_needs_a_mac_and_a_working_network()
    {
        _monitor.Device = _monitor.Device with { Mac = null, Address = null };
        await Assert.ThrowsAsync<InvalidOperationException>(() => _monitor.WakeAsync(TestContext.Current.CancellationToken));

        _monitor.Device = _monitor.Device with { Mac = "24:5E:BE:61:BE:FB" };
        await _monitor.WakeAsync(TestContext.Current.CancellationToken);
        Assert.Equal([new IPEndPoint(IPAddress.Broadcast, 9)], _wake.Sent[0].Targets);

        _wake.Failure = new LinkException("no network");
        await Assert.ThrowsAsync<LinkException>(() => _monitor.WakeAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Shutting_down_lasts_until_it_stops_answering()
    {
        await Poll();
        await _monitor.PowerAsync(PowerAction.Shutdown, false, TestContext.Current.CancellationToken);
        Assert.Equal(DeviceState.ShuttingDown, _monitor.Snapshot.State);
        Assert.True(_monitor.Snapshot.IsOn);

        await Poll(); // still answering
        Assert.Equal(DeviceState.ShuttingDown, _monitor.Snapshot.State);
        StopAgent();
        await Poll();
        Assert.Equal(DeviceState.Offline, _monitor.Snapshot.State);
        Assert.Null(_monitor.Snapshot.Error);
    }

    [Fact]
    public async Task A_device_that_doesnt_go_down_is_back_to_online_with_a_word()
    {
        _host.Info = Sample.Info(actions: [PowerAction.Shutdown, PowerAction.Sleep, PowerAction.Hibernate]);
        await _monitor.PowerAsync(PowerAction.Sleep, false, TestContext.Current.CancellationToken);
        Assert.Equal(DeviceState.Sleeping, _monitor.Snapshot.State);
        _time.Advance(TimeSpan.FromMinutes(4));
        await Poll();
        Assert.Equal(DeviceState.Online, _monitor.Snapshot.State);
        Assert.Equal("Still on 3 m after it agreed to sleep", _monitor.Snapshot.Error);

        await _monitor.PowerAsync(PowerAction.Shutdown, false, TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(4));
        await Poll();
        Assert.Equal("Still on 3 m after it agreed to shut down", _monitor.Snapshot.Error);

        await _monitor.PowerAsync(PowerAction.Hibernate, true, TestContext.Current.CancellationToken);
        Assert.Equal(DeviceState.Sleeping, _monitor.Snapshot.State);
    }

    [Fact]
    public async Task Restarting_lasts_until_it_has_gone_and_come_back()
    {
        await Poll();
        await _monitor.PowerAsync(PowerAction.Restart, false, TestContext.Current.CancellationToken);
        Assert.Equal(DeviceState.Restarting, _monitor.Snapshot.State);
        Assert.False(_monitor.Snapshot.IsOn);

        await Poll(); // still answering, not gone yet
        Assert.Equal(DeviceState.Restarting, _monitor.Snapshot.State);
        StopAgent();
        await Poll(); // gone
        Assert.Equal(DeviceState.Restarting, _monitor.Snapshot.State);
        StartAgent();
        await Poll(); // back
        Assert.Equal(DeviceState.Online, _monitor.Snapshot.State);
    }

    [Fact]
    public async Task A_restart_that_never_happens_or_never_comes_back_ends()
    {
        await _monitor.PowerAsync(PowerAction.Restart, false, TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(11));
        await Poll(); // answered all along: online
        Assert.Equal(DeviceState.Online, _monitor.Snapshot.State);

        await _monitor.PowerAsync(PowerAction.Restart, false, TestContext.Current.CancellationToken);
        StopAgent();
        _time.Advance(TimeSpan.FromMinutes(11));
        await Poll();
        Assert.Equal(DeviceState.Offline, _monitor.Snapshot.State);
        Assert.StartsWith("Didn't come back within 10 m", _monitor.Snapshot.Error);
    }

    [Fact]
    public async Task A_power_request_the_agent_refuses_keeps_the_state_and_the_link()
    {
        await Poll();
        await Assert.ThrowsAsync<AgentRefusedException>(() => _monitor.PowerAsync(PowerAction.Sleep, false, TestContext.Current.CancellationToken));
        Assert.Equal(DeviceState.Online, _monitor.Snapshot.State);
        await Poll();
        Assert.Equal(DeviceState.Online, _monitor.Snapshot.State);
    }

    [Fact]
    public async Task The_loop_reads_every_period_and_when_poked()
    {
        _monitor.Start();
        _monitor.Start(); // once is enough
        await Wait.UntilAsync(() => _monitor.Snapshot.State == DeviceState.Online, "the first read");
        var before = _changes.Count;
        _host.Vitals = () => new Vitals { Timestamp = DateTimeOffset.Now, CpuPercent = 99 };

        _monitor.Poke();
        await Wait.UntilAsync(() => _monitor.Snapshot.Vitals?.CpuPercent == 99, "a read on the poke");
        _host.Vitals = () => new Vitals { Timestamp = DateTimeOffset.Now, CpuPercent = 50 };
        await Wait.UntilAsync(() =>
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            return _monitor.Snapshot.Vitals?.CpuPercent == 50;
        }, "a read after the period");
        Assert.True(_changes.Count > before);
        _monitor.Period = TimeSpan.FromSeconds(1);
        Assert.Equal(TimeSpan.FromSeconds(1), _monitor.Period);
    }

    [Fact]
    public async Task Disposing_stops_it_even_mid_read()
    {
        _monitor.Start();
        await _monitor.DisposeAsync();
        await Poll(); // after stopping: nothing happens
        await _monitor.DisposeAsync();
    }
}

public sealed class HomelabTests : IAsyncDisposable
{
    private readonly TempFolder _folder = Sample.Folder();
    private readonly MemoryNetwork _network = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeWakeSender _wake = new();
    private readonly List<string> _log = [];
    private readonly Homelab _homelab;
    private MemoryTransport? _transport;

    public HomelabTests()
    {
        _homelab = New();
    }

    private Homelab New(Exception? startFailure = null) =>
        new(new SettingsStore(_folder.Path), () => _transport = new MemoryTransport(_network, IPAddress.Loopback) { StartFailure = startFailure }, _wake, _time,
            log: _log.Add);

    public async ValueTask DisposeAsync()
    {
        await _homelab.DisposeAsync();
        _folder.Dispose();
    }

    private void Announce(AgentInfo info, string from = "192.0.2.236", int port = 47872) =>
        _transport!.Inject(DiscoveryOf(info, port), IPAddress.Parse(from));

    private byte[] DiscoveryOf(AgentInfo info, int port) =>
        Discovery.DiscoveryMessage.Announce(info, port).Seal(HomelabCode.DiscoveryKey(Sample.Code), HomelabCode.Fingerprint(Sample.Code), _time.GetUtcNow());

    [Fact]
    public void Without_a_code_it_listens_to_nobody()
    {
        _homelab.Start();
        Assert.Null(_homelab.Directory);
        Assert.Null(_transport);
    }

    [Fact]
    public void With_a_code_it_listens_and_probes()
    {
        _homelab.SetHomelabCode("7kq2m9xd4ftbr1we");
        _homelab.Start();
        Assert.Equal(Sample.Code, _homelab.Settings.HomelabCode);
        Assert.NotNull(_homelab.Directory);
        Assert.True(_transport!.Started);
        Assert.Single(_transport.SentDatagrams); // the probe

        _homelab.SetHomelabCode(Sample.Code); // the same: nothing restarts
        Assert.Single(_transport.SentDatagrams);
        Assert.Throws<ArgumentException>(() => _homelab.SetHomelabCode("nope"));

        var first = _transport;
        _homelab.SetHomelabCode(Sample.OtherCode);
        Assert.True(first.Disposed);
        Assert.NotSame(first, _transport);

        _homelab.SetHomelabCode(null);
        Assert.Null(_homelab.Directory);
    }

    [Fact]
    public async Task A_transport_that_cant_listen_is_logged()
    {
        await using var homelab = New(new System.Net.Sockets.SocketException(10048));
        homelab.SetHomelabCode(Sample.Code);
        homelab.Start();
        Assert.Contains(_log, l => l.StartsWith("Can't listen for the agents", StringComparison.Ordinal));
    }

    [Fact]
    public void Adding_a_heard_agent_registers_it_with_a_group_of_its_widgets_and_saves()
    {
        _homelab.SetHomelabCode(Sample.Code);
        _homelab.Start();
        var settingsChanges = 0;
        _homelab.SettingsChanged += () => settingsChanges++;
        Announce(Sample.Info(address: "192.0.2.236"));
        var heard = Assert.Single(_homelab.Directory!.Agents);

        var device = _homelab.AddDevice(heard);

        Assert.Equal("NAS61BEFB", device.Name);
        Assert.Equal("24:5E:BE:61:BE:FB", device.Mac);
        Assert.Equal("192.0.2.236", device.Address);
        Assert.Equal(24, device.PrefixLength);
        var group = Assert.Single(_homelab.Settings.Widgets);
        Assert.Equal((WidgetKind.Group, "NAS61BEFB"), (group.Kind, group.Title));
        Assert.Equal([WidgetKind.State, WidgetKind.Cpu, WidgetKind.Memory, WidgetKind.Wake, WidgetKind.Power, WidgetKind.Power],
            group.Widgets!.Select(w => w.Kind));
        Assert.Equal([PowerAction.Shutdown, PowerAction.Restart], group.Widgets!.Where(w => w.Kind == WidgetKind.Power).Select(w => w.Action!.Value));
        Assert.All(group.Widgets!, w => Assert.Equal(device.Id, w.Target));
        Assert.Equal([2, 1, 1, 1, 1, 1], group.Widgets!.Select(w => w.Width));
        Assert.NotNull(_homelab.Monitor(device.Id));
        Assert.Same(device, _homelab.Device(device.Id));
        Assert.Equal(1, settingsChanges);

        // Saved: a new controller has it.
        var reloaded = new SettingsStore(_folder.Path).Load();
        Assert.Equal("NAS61BEFB", Assert.Single(reloaded.Devices).Name);

        // Adding it again only updates it.
        _homelab.RenameDevice(device.Id, "  Storage  ");
        var again = _homelab.AddDevice(heard);
        Assert.Equal("Storage", again.Name);
        Assert.Single(_homelab.Settings.Devices);
        Assert.Single(_homelab.Settings.Widgets);
    }

    [Fact]
    public void A_device_added_before_it_starts_is_monitored_once_it_does()
    {
        var heard = new Discovery.HeardAgent(Sample.Info(), IPAddress.Parse("192.0.2.236"), 47872, _time.GetUtcNow());
        var device = _homelab.AddDevice(heard);
        Assert.Null(_homelab.Monitor(device.Id));
        _homelab.RenameDevice(device.Id, "Storage"); // no monitor to tell yet
        _homelab.SetHomelabCode(Sample.Code);
        _homelab.Start();
        Assert.NotNull(_homelab.Monitor(device.Id));
    }

    [Fact]
    public void The_mac_is_the_cards_the_agent_was_heard_through_or_its_first()
    {
        AgentInfo Two(string address) => Sample.Info() with
        {
            Cards = [new NetworkCard("eth0", "24:5E:BE:61:BE:FB", "10.0.0.2", 8), new NetworkCard("eth1", "24-5e-be-61-be-fc", address, 24)],
        };
        var throughSecond = Homelab.Describe(new(Two("192.0.2.236"), IPAddress.Parse("192.0.2.236"), 1, default), "x");
        Assert.Equal(("24:5E:BE:61:BE:FC", 24), (throughSecond.Mac, throughSecond.PrefixLength));
        var neither = Homelab.Describe(new(Two("192.0.2.9"), IPAddress.Parse("192.0.2.236"), 1, default), "x");
        Assert.Equal("24:5E:BE:61:BE:FB", neither.Mac);
        var none = Homelab.Describe(new(Sample.Info() with { Cards = [] }, IPAddress.Parse("192.0.2.236"), 1, default), "x");
        Assert.Null(none.Mac);
        Assert.Null(none.PrefixLength);
    }

    [Fact]
    public async Task What_a_registered_agent_says_later_updates_its_device()
    {
        _homelab.SetHomelabCode(Sample.Code);
        _homelab.Start();
        Announce(Sample.Info());
        var device = _homelab.AddDevice(_homelab.Directory!.Agents[0]);
        var agentsChanged = 0;
        _homelab.AgentsChanged += () => agentsChanged++;

        Announce(Sample.Info(address: "192.0.2.240"), from: "192.0.2.240");
        Assert.Equal("192.0.2.240", _homelab.Device(device.Id)!.Address);
        Assert.Equal("192.0.2.240", _homelab.Monitor(device.Id)!.Device.Address);
        Announce(Sample.Info(address: "192.0.2.240", actions: [PowerAction.Shutdown]), from: "192.0.2.240");
        Assert.Equal([PowerAction.Shutdown], _homelab.Device(device.Id)!.PowerActions);
        // An agent that isn't registered changes nothing but the list.
        Announce(Sample.Info("agent-2", "PC"), from: "192.0.2.5");
        Assert.Single(_homelab.Settings.Devices);
        Assert.Equal(3, agentsChanged);

        // The monitor reads where it was heard.
        var changed = new TaskCompletionSource<DeviceSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        _homelab.DeviceChanged += (id, s) =>
        {
            if (id == device.Id) changed.TrySetResult(s);
        };
        _homelab.Monitor(device.Id)!.Poke();
        // (Nothing is at that documentation address: it times out.)
        Assert.Equal(DeviceState.Offline, (await changed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    public void A_device_not_heard_is_looked_for_where_it_was_last()
    {
        var device = _homelab.AddDevice(new(Sample.Info(), IPAddress.Parse("192.0.2.236"), 47999, default));
        _homelab.SetHomelabCode(Sample.Code);
        _homelab.Start();
        // The monitor's first read goes to the last address; nothing's there, so it ends offline, which is all this checks.
        Assert.Equal(47999, _homelab.Device(device.Id)!.Port);
    }

    [Fact]
    public void Renaming_and_forgetting()
    {
        _homelab.SetHomelabCode(Sample.Code);
        _homelab.Start();
        var a = _homelab.AddDevice(new(Sample.Info("a", "A"), IPAddress.Loopback, 1, default));
        var b = _homelab.AddDevice(new(Sample.Info("b", "B"), IPAddress.Loopback, 1, default));
        _homelab.AddWidget(new WidgetSettings("", WidgetKind.UpsState, "bluetti-ble/AA", "Desk UPS"));
        var mixed = _homelab.AddGroup("Mixed");
        _homelab.AddWidget(new WidgetSettings("", WidgetKind.Cpu, a.Id), mixed.Id);
        _homelab.AddWidget(new WidgetSettings("", WidgetKind.Cpu, b.Id), mixed.Id);
        var empty = _homelab.AddGroup("Empty");
        var changes = 0;
        _homelab.SettingsChanged += () => changes++;

        _homelab.RenameDevice(a.Id, "   ");
        _homelab.RenameDevice(a.Id, "A");
        _homelab.RenameDevice("nobody", "X");
        Assert.Equal(0, changes);
        _homelab.RenameDevice(a.Id, "Alpha");
        Assert.Equal("Alpha", _homelab.Device(a.Id)!.Name);

        _homelab.ForgetDevice(a.Id);
        _homelab.ForgetDevice("nobody");
        Assert.Equal([b.Id], _homelab.Settings.Devices.Select(d => d.Id));
        Assert.Null(_homelab.Monitor(a.Id));
        // A's group went, as did its widget in Mixed; B's, the UPS's, Mixed and the empty group stay.
        Assert.Equal(["B", null, "Mixed", "Empty"], _homelab.Settings.Widgets.Select(w => w.Title == "Desk UPS" ? null : w.Title));
        Assert.Equal([b.Id], _homelab.Settings.Widgets[2].Widgets!.Select(w => w.Target));
        Assert.Equal(empty.Id, _homelab.Settings.Widgets[3].Id);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void The_dashboard_adds_groups_and_widgets_and_moves_resizes_and_removes_them()
    {
        var device = _homelab.AddDevice(new(Sample.Info(), IPAddress.Loopback, 1, default));
        var nas = _homelab.Settings.Widgets[0];
        var ups = _homelab.AddWidget(new WidgetSettings("", WidgetKind.UpsBattery, "bluetti-ble/AA", "Desk UPS"));
        var spacer = _homelab.AddWidget(new WidgetSettings("", WidgetKind.Spacer), nas.Id);
        var extra = _homelab.AddWidget(new WidgetSettings("", WidgetKind.Cpu, device.Id), "no such group");
        Assert.Throws<ArgumentException>(() => _homelab.AddWidget(new WidgetSettings("", WidgetKind.Wake, "nobody")));
        Assert.Equal(12, ups.Id.Length);
        string[] Top() => [.. _homelab.Settings.Widgets.Select(w => w.Id)];
        string[] Nas() => [.. _homelab.Settings.Widgets.Single(w => w.Id == nas.Id).Widgets!.Select(w => w.Id)];
        Assert.Equal([nas.Id, ups.Id, extra.Id], Top());
        Assert.Equal(spacer.Id, Nas()[^1]);

        // At the top: before, after, clamped; where it is changes nothing.
        var changes = 0;
        _homelab.SettingsChanged += () => changes++;
        _homelab.MoveWidget(ups.Id, null, 0);
        Assert.Equal([ups.Id, nas.Id, extra.Id], Top());
        _homelab.MoveWidget(ups.Id, null, 99);
        Assert.Equal([nas.Id, extra.Id, ups.Id], Top());
        _homelab.MoveWidget(ups.Id, null, -5);
        Assert.Equal(ups.Id, Top()[0]);
        _homelab.MoveWidget(ups.Id, null, 0);
        _homelab.MoveWidget("nobody", null, 1);
        _homelab.MoveWidget(spacer.Id, nas.Id, Nas().Length - 1); // where it is, in its group
        Assert.Equal(3, changes);

        // Into a group, out of it; a group stays at the top.
        _homelab.MoveWidget(ups.Id, nas.Id, 1);
        Assert.Equal(ups.Id, Nas()[1]);
        Assert.Equal([nas.Id, extra.Id], Top());
        _homelab.MoveWidget(spacer.Id, null, 1); // just after the group: the same order, but out of it
        Assert.Equal([nas.Id, spacer.Id, extra.Id], Top());
        _homelab.MoveWidget(nas.Id, nas.Id, 2);
        Assert.Equal([spacer.Id, extra.Id, nas.Id], Top());

        // Sizes, within bounds.
        _homelab.ResizeWidget(extra.Id, 9, 0);
        Assert.Equal((4, 1), (Dashboard.Find(_homelab.Settings.Widgets, extra.Id)!.Width, Dashboard.Find(_homelab.Settings.Widgets, extra.Id)!.Height));
        _homelab.ResizeWidget(ups.Id, 2, 3);
        Assert.Equal((2, 3), (Dashboard.Find(_homelab.Settings.Widgets, ups.Id)!.Width, Dashboard.Find(_homelab.Settings.Widgets, ups.Id)!.Height));
        changes = 0;
        _homelab.ResizeWidget(ups.Id, 2, 3);
        _homelab.ResizeWidget("nobody", 2, 2);
        // Half a row: a button's, nobody else's.
        var wake = Dashboard.All(_homelab.Settings.Widgets).Single(w => w.Kind == WidgetKind.Wake);
        _homelab.ResizeWidget(wake.Id, 1, -2);
        Assert.True(Dashboard.Find(_homelab.Settings.Widgets, wake.Id)!.IsHalf);
        _homelab.ResizeWidget(wake.Id, 1, 1);
        Assert.Equal(1, Dashboard.Find(_homelab.Settings.Widgets, wake.Id)!.Height);
        Assert.Equal(2, changes);
        changes = 0;

        // Groups: renamed (not to nothing), collapsed; a widget is neither.
        _homelab.RenameGroup(nas.Id, "  Storage ");
        _homelab.RenameGroup(nas.Id, "Storage");
        _homelab.RenameGroup(nas.Id, " ");
        _homelab.RenameGroup(extra.Id, "Not a group");
        _homelab.RenameGroup("nobody", "X");
        _homelab.CollapseGroup(nas.Id, true);
        _homelab.CollapseGroup(nas.Id, true);
        _homelab.CollapseGroup(extra.Id, true);
        _homelab.CollapseGroup("nobody", true);
        var group = Dashboard.Find(_homelab.Settings.Widgets, nas.Id)!;
        Assert.Equal(("Storage", true), (group.Title, group.Collapsed));
        Assert.Equal(2, changes);
        Assert.Equal("Group", _homelab.AddGroup("  ").Title);

        // Headings: their own text (trimmed; empty: none), or hidden; a group's stay as they are.
        changes = 0;
        _homelab.RetitleWidget(extra.Id, " Processor ", false, "", true);
        var retitled = Dashboard.Find(_homelab.Settings.Widgets, extra.Id)!;
        Assert.Equal(("Processor", false, null, true), (retitled.TitleText, retitled.HideTitle, retitled.SubtitleText, retitled.HideSubtitle));
        _homelab.RetitleWidget(extra.Id, "Processor", false, null, true);
        _homelab.RetitleWidget(nas.Id, "Not a widget", true, null, false);
        _homelab.RetitleWidget("nobody", "X", false, null, false);
        Assert.Equal(1, changes);
        Assert.False(Dashboard.Find(_homelab.Settings.Widgets, nas.Id)!.HideTitle);

        // Removed: a widget, wherever it is; a group, with its widgets.
        _homelab.RemoveWidget(ups.Id);
        _homelab.RemoveWidget("nobody");
        Assert.Null(Dashboard.Find(_homelab.Settings.Widgets, ups.Id));
        _homelab.RemoveWidget(nas.Id);
        Assert.Equal(3, _homelab.Settings.Widgets.Count);
        Assert.DoesNotContain(_homelab.Settings.Widgets, w => w.Kind == WidgetKind.State);
    }

    [Fact]
    public void What_a_device_reports_is_kept_and_the_first_time_gets_its_widgets_after_its_other_stats()
    {
        var device = _homelab.AddDevice(new(Sample.Info(), IPAddress.Loopback, 1, default));
        var vitals = new Vitals
        {
            Timestamp = DateTimeOffset.Now,
            Volumes = [new VolumeUsage("Volume 1", 1, 1)],
            Temperatures = [new Temperature("CPU", 40)],
            Fans = [new FanSpeed("Fan", 1000)],
            Networks = [new NetworkTraffic("eth0", 0, 0)],
        };
        Assert.Null(device.Sensors);
        _homelab.NoteSensors(device.Id, vitals);
        var group = _homelab.Settings.Widgets[0].Widgets!;
        Assert.Equal(
            [WidgetKind.State, WidgetKind.Cpu, WidgetKind.Memory, WidgetKind.Volume, WidgetKind.Temperature, WidgetKind.Fan, WidgetKind.Network, WidgetKind.Wake],
            group.Take(8).Select(w => w.Kind));
        Assert.Equal(["Volume 1", "CPU", "Fan", "eth0"], group.Skip(3).Take(4).Select(w => w.Name));
        Assert.Equal(["Volume 1"], _homelab.Device(device.Id)!.Sensors!.Volumes);

        // The same again: nothing saved. Another volume: kept, no widget by itself.
        var changes = 0;
        _homelab.SettingsChanged += () => changes++;
        _homelab.NoteSensors(device.Id, vitals);
        _homelab.NoteSensors("nobody", vitals);
        Assert.Equal(0, changes);
        _homelab.NoteSensors(device.Id, vitals with { Volumes = [.. vitals.Volumes, new VolumeUsage("Volume 2", 1, 1)] });
        Assert.Equal(["Volume 1", "Volume 2"], _homelab.Device(device.Id)!.Sensors!.Volumes);
        Assert.Equal(group.Count, _homelab.Settings.Widgets[0].Widgets!.Count);

        // Kept as the agent says more (a new address), and as it is added again.
        Assert.NotNull(_homelab.AddDevice(new(Sample.Info(), IPAddress.Loopback, 2, default)).Sensors);

        // A device whose stats were all removed gets no widgets at all.
        var pc = _homelab.AddDevice(new(Sample.Info("pc", "PC", DeviceKind.Pc), IPAddress.Loopback, 1, default));
        foreach (var w in _homelab.Settings.Widgets[1].Widgets!.Where(w => w.Kind is WidgetKind.State or WidgetKind.Cpu or WidgetKind.Memory))
            _homelab.RemoveWidget(w.Id);
        var before = _homelab.Settings.Widgets[1].Widgets!.Count;
        _homelab.NoteSensors(pc.Id, vitals);
        Assert.Equal(before, _homelab.Settings.Widgets[1].Widgets!.Count);
        Assert.NotNull(_homelab.Device(pc.Id)!.Sensors);

        // One whose memory is in no group: they go after it there.
        var other = _homelab.AddDevice(new(Sample.Info("other", "OTHER", DeviceKind.Pc), IPAddress.Loopback, 1, default));
        var memory = _homelab.Settings.Widgets[2].Widgets!.Single(w => w.Kind == WidgetKind.Memory);
        _homelab.MoveWidget(memory.Id, null, int.MaxValue); // the last of its stats
        _homelab.NoteSensors(other.Id, vitals);
        Assert.Equal([memory.Id, "Volume 1", "CPU", "Fan", "eth0"], _homelab.Settings.Widgets.TakeLast(5).Select(w => w.Name ?? w.Id));
    }

    [Fact]
    public void Network_cards_get_their_widgets_once_the_agent_reports_them()
    {
        // Read by an agent of before 0.2: no cards. Then by one of 0.2: its cards join the other stats, once.
        var device = _homelab.AddDevice(new(Sample.Info(), IPAddress.Loopback, 1, default));
        var old = new Vitals { Timestamp = DateTimeOffset.Now, Volumes = [new VolumeUsage("Volume 1", 1, 1)] };
        _homelab.NoteSensors(device.Id, old);
        Assert.Empty(_homelab.Device(device.Id)!.Sensors!.Networks!);
        var changes = 0;
        _homelab.SettingsChanged += () => changes++;
        _homelab.NoteSensors(device.Id, old with { Networks = [] });
        Assert.Equal(0, changes);

        var updated = old with { Networks = [new NetworkTraffic("eth0", 0, 0), new NetworkTraffic("eth1", 0, 0)] };
        _homelab.NoteSensors(device.Id, updated);
        var group = _homelab.Settings.Widgets[0].Widgets!;
        Assert.Equal([WidgetKind.Volume, WidgetKind.Network, WidgetKind.Network, WidgetKind.Wake], group.Skip(3).Take(4).Select(w => w.Kind));
        Assert.Equal(["eth0", "eth1"], _homelab.Device(device.Id)!.Sensors!.Networks);

        // Removed, they don't come back as the cards change.
        foreach (var w in group.Where(w => w.Kind == WidgetKind.Network)) _homelab.RemoveWidget(w.Id);
        _homelab.NoteSensors(device.Id, old with { Networks = [new NetworkTraffic("eth0", 0, 0)] });
        Assert.DoesNotContain(_homelab.Settings.Widgets[0].Widgets!, w => w.Kind == WidgetKind.Network);
        Assert.Equal(["eth0"], _homelab.Device(device.Id)!.Sensors!.Networks);

        // Settings of before 0.2 have no cards at all; a card's widget needs its name.
        Assert.False(new SensorNames([], [], []).HasNetworks);
        Assert.Empty(Dashboard.NetworkWidgets(device.Id, new SensorNames([], [], []), () => "id"));
    }

    [Fact]
    public void Disks_get_their_widget_once_the_agent_tells_how_they_are()
    {
        // Read by an agent of before 0.4: no disks. Then by one of 0.4: one Disks widget joins the other stats, once.
        var device = _homelab.AddDevice(new(Sample.Info(), IPAddress.Loopback, 1, default));
        var old = new Vitals { Timestamp = DateTimeOffset.Now, Volumes = [new VolumeUsage("Volume 1", 1, 1)], Networks = [new NetworkTraffic("eth0", 0, 0)] };
        _homelab.NoteSensors(device.Id, old);
        Assert.Empty(_homelab.Device(device.Id)!.Sensors!.Disks!);

        var updated = old with
        {
            Disks = [new DiskHealth("Disk 1", "GOOD", true), new DiskHealth("Disk 2", "GOOD", true)],
            Arrays = [new RaidArray("md1", "Volume 1", "raid1", 2, 0, "idle", null)],
        };
        _homelab.NoteSensors(device.Id, updated);
        var group = _homelab.Settings.Widgets[0].Widgets!;
        Assert.Equal([WidgetKind.Volume, WidgetKind.Network, WidgetKind.Disks, WidgetKind.Wake], group.Skip(3).Take(4).Select(w => w.Kind));
        Assert.Equal(["Disk 1", "Disk 2", "md1"], _homelab.Device(device.Id)!.Sensors!.Disks);

        // Removed, it doesn't come back as the disks change.
        _homelab.RemoveWidget(group.Single(w => w.Kind == WidgetKind.Disks).Id);
        _homelab.NoteSensors(device.Id, updated with { Disks = [updated.Disks[0]] });
        Assert.DoesNotContain(_homelab.Settings.Widgets[0].Widgets!, w => w.Kind == WidgetKind.Disks);
        Assert.Equal(["Disk 1", "md1"], _homelab.Device(device.Id)!.Sensors!.Disks);

        // A device read the first time with them gets it with its other stats.
        var nas = _homelab.AddDevice(new(Sample.Info("nas2", "NAS2", DeviceKind.Nas), IPAddress.Loopback, 1, default));
        _homelab.NoteSensors(nas.Id, updated);
        Assert.Equal([WidgetKind.Volume, WidgetKind.Network, WidgetKind.Disks, WidgetKind.Wake],
            _homelab.Settings.Widgets[1].Widgets!.Skip(3).Take(4).Select(w => w.Kind));
        Assert.False(new SensorNames([], [], []).HasDisks);
    }

    [Fact]
    public void Codes_and_the_period_are_kept_in_bounds()
    {
        _homelab.SetUpsSharingCode("abcd efgh jkmn pqrs");
        Assert.Equal("ABCD-EFGH-JKMN-PQRS", _homelab.Settings.UpsSharingCode);
        _homelab.SetUpsSharingCode("ABCD-EFGH-JKMN-PQRS");
        Assert.Throws<ArgumentException>(() => _homelab.SetUpsSharingCode("short"));
        _homelab.SetUpsSharingCode(null);
        Assert.Null(_homelab.Settings.UpsSharingCode);

        _homelab.SetHomelabCode(Sample.Code);
        _homelab.AddDevice(new(Sample.Info(), IPAddress.Loopback, 1, default));
        _homelab.Start();
        _homelab.SetPollSeconds(1);
        Assert.Equal(2, _homelab.Settings.PollSeconds);
        _homelab.SetPollSeconds(1000);
        Assert.Equal(300, _homelab.Settings.PollSeconds);
        Assert.Equal(TimeSpan.FromSeconds(300), _homelab.Monitor("agent-1")!.Period);
        _homelab.SetPollSeconds(300);
    }

    [Fact]
    public void Settings_move_between_devices_as_text()
    {
        _homelab.SetHomelabCode(Sample.Code);
        _homelab.AddDevice(new(Sample.Info(), IPAddress.Loopback, 1, default));
        var text = _homelab.Export();

        using var otherFolder = Sample.Folder();
        var other = new Homelab(new SettingsStore(otherFolder.Path), () => new MemoryTransport(_network, IPAddress.Loopback), _wake, _time);
        other.Start();
        other.Import(text);
        Assert.Equal(Sample.Code, other.Settings.HomelabCode);
        Assert.Single(other.Settings.Devices);
        Assert.NotNull(other.Monitor("agent-1"));
        Assert.Throws<FormatException>(() => other.Import("{ not settings"));
        _ = other.DisposeAsync();
    }
}

public sealed class SettingsStoreTests
{
    [Fact]
    public void No_file_is_the_defaults_and_a_save_is_read_back()
    {
        using var folder = Sample.Folder();
        var store = new SettingsStore(Path.Combine(folder.Path, "sub"));
        Assert.Equal(5, store.Load().PollSeconds);

        var settings = new AppSettings
        {
            HomelabCode = Sample.Code,
            PollSeconds = 10,
            Devices = [new DeviceSettings("a", "A", DeviceKind.Pc, Actions: [PowerAction.Sleep])],
            Widgets = [new WidgetSettings("w", WidgetKind.DeviceControls, "a")],
        };
        store.Save(settings);
        var read = store.Load();
        Assert.Equal(10, read.PollSeconds);
        Assert.Equal([PowerAction.Sleep], read.Devices[0].PowerActions);
        Assert.Contains("\"DeviceControls\"", File.ReadAllText(store.FilePath)); // enums as words
        Assert.Equal(Path.Combine(folder.Path, "sub"), store.Folder);
    }

    [Fact]
    public void A_bad_file_is_kept_aside_and_the_defaults_used()
    {
        using var folder = Sample.Folder();
        var store = new SettingsStore(folder.Path);
        File.WriteAllText(store.FilePath, "{ broken");
        Assert.Empty(store.Load().Devices);
        Assert.Equal("{ broken", File.ReadAllText(store.FilePath + ".bad"));
        File.WriteAllText(store.FilePath, "null");
        Assert.Empty(store.Load().Devices);
    }

    [Fact]
    public void What_is_read_is_made_consistent()
    {
        var text = """
            {
              "HomelabCode": "7kq2m9xd4ftbr1we",
              "UpsSharingCode": "not a code",
              "PollSeconds": 0,
              "Devices": [
                { "Id": "a", "Name": "A", "Kind": "Pc" },
                { "Id": "a", "Name": "Duplicate", "Kind": "Pc" },
                { "Id": "b", "Kind": "Nas" }
              ],
              "Widgets": [
                { "Id": "1", "Kind": "DeviceStatus", "Target": "a" },
                { "Id": "1", "Kind": "DeviceControls", "Target": "a" },
                { "Id": "2", "Kind": "DeviceStatus", "Target": "gone" },
                { "Id": "3", "Kind": "Ups", "Target": "bluetti-ble/AA" },
                { "Id": "4", "Kind": "Ups" }
              ]
            }
            """;
        var settings = SettingsStore.Import(text);
        Assert.Equal(Sample.Code, settings.HomelabCode);
        Assert.Null(settings.UpsSharingCode);
        Assert.Equal(2, settings.PollSeconds);
        Assert.Equal(["a"], settings.Devices.Select(d => d.Id));
        Assert.Equal(["1-group", "3-group"], settings.Widgets.Select(w => w.Id));
        Assert.Empty(settings.Devices[0].PowerActions);

        var nulls = SettingsStore.Import("""{ "Devices": null, "Widgets": null }""");
        Assert.Null(nulls.HomelabCode);
        Assert.Empty(nulls.Devices);
        Assert.Empty(nulls.Widgets);
        Assert.Throws<FormatException>(() => SettingsStore.Import("null"));
    }

    [Fact]
    public void The_widgets_of_before_0_2_become_groups_of_todays()
    {
        var text = """
            {
              "Devices": [
                { "Id": "nas", "Name": "NAS", "Kind": "Nas", "Actions": [ "Shutdown", "Restart" ] },
                { "Id": "pc", "Name": "PC", "Kind": "Pc" }
              ],
              "Widgets": [
                { "Id": "a", "Kind": "DeviceStatus", "Target": "nas" },
                { "Id": "b", "Kind": "Ups", "Target": "bluetti-ble/AA", "Title": "Desk" },
                { "Id": "c", "Kind": "DeviceStatus", "Target": "pc" },
                { "Id": "d", "Kind": "DeviceControls", "Target": "nas" },
                { "Id": "e", "Kind": "Ups", "Target": "ecoflow-ble/BB" }
              ]
            }
            """;
        var widgets = SettingsStore.Import(text).Widgets;
        Assert.Equal([("a-group", "NAS"), ("b-group", "UPS"), ("c-group", "PC")], widgets.Select(w => (w.Id, w.Title)));
        Assert.All(widgets, w => Assert.Equal(WidgetKind.Group, w.Kind));
        Assert.Equal([WidgetKind.State, WidgetKind.Cpu, WidgetKind.Memory, WidgetKind.Wake, WidgetKind.Power, WidgetKind.Power],
            widgets[0].Widgets!.Select(w => w.Kind));
        Assert.Equal(["a-1", "a-2", "a-3", "d-1", "d-2", "d-3"], widgets[0].Widgets!.Select(w => w.Id));
        Assert.Equal([("bluetti-ble/AA", "Desk"), ("bluetti-ble/AA", "Desk"), ("bluetti-ble/AA", "Desk"), ("ecoflow-ble/BB", null), ("ecoflow-ble/BB", null), ("ecoflow-ble/BB", null)],
            widgets[1].Widgets!.Select(w => (w.Target!, w.Title)));
        Assert.Equal([WidgetKind.UpsState, WidgetKind.UpsBattery, WidgetKind.UpsLoad], widgets[1].Widgets!.Take(3).Select(w => w.Kind));
        Assert.Equal(3, widgets[2].Widgets!.Count);

        // Read again, the same: the IDs don't change between starts until saved.
        Assert.Equal(widgets[0].Widgets!.Select(w => w.Id), SettingsStore.Import(text).Widgets[0].Widgets!.Select(w => w.Id));
    }

    [Fact]
    public void Todays_widgets_are_read_back_and_made_consistent()
    {
        var text = """
            {
              "Devices": [
                { "Id": "nas", "Name": "NAS", "Kind": "Nas", "Sensors": { "Volumes": [ "Volume 1" ], "Temperatures": [], "Fans": [] } },
                { "Id": "pc", "Name": "PC", "Kind": "Pc", "Sensors": { "Volumes": null } }
              ],
              "Widgets": [
                { "Id": "g", "Kind": "Group", "Collapsed": true, "Widgets": [
                    { "Id": "cpu", "Kind": "Cpu", "Target": "nas", "Width": 9, "Height": 0, "TitleText": " Processor ", "SubtitleText": "  ", "HideSubtitle": true },
                    { "Id": "v", "Kind": "Volume", "Target": "nas", "Name": "Volume 1" },
                    { "Id": "v-nameless", "Kind": "Volume", "Target": "nas" },
                    { "Id": "t-nameless", "Kind": "Temperature", "Target": "nas" },
                    { "Id": "f-nameless", "Kind": "Fan", "Target": "nas" },
                    { "Id": "n-nameless", "Kind": "Network", "Target": "nas" },
                    { "Id": "p", "Kind": "Power", "Target": "nas", "Action": "Restart", "Height": -1 },
                    { "Id": "p-actionless", "Kind": "Power", "Target": "nas" },
                    { "Id": "nested", "Kind": "Group", "Widgets": [] },
                    { "Id": "old", "Kind": "DeviceStatus", "Target": "nas" },
                    { "Id": "gone", "Kind": "Wake", "Target": "nobody" },
                    { "Id": "cpu", "Kind": "Memory", "Target": "nas" },
                    null
                ] },
                { "Id": "s", "Kind": "Spacer", "Width": 2, "Widgets": [ { "Id": "x", "Kind": "Spacer" } ] },
                { "Id": "u", "Kind": "UpsLoad", "Target": "bluetti-ble/AA", "Title": "Desk" },
                { "Id": "u-targetless", "Kind": "UpsLoad" },
                { "Id": "g2", "Kind": "Group", "Title": "Named" }
              ]
            }
            """;
        var settings = SettingsStore.Import(text);
        Assert.Equal(["Volume 1"], settings.Devices[0].Sensors!.Volumes);
        Assert.Null(settings.Devices[1].Sensors);
        var widgets = settings.Widgets;
        Assert.Equal(["g", "s", "u", "g2"], widgets.Select(w => w.Id));
        Assert.Equal(("Group", true), (widgets[0].Title, widgets[0].Collapsed));
        Assert.Equal(["cpu", "v", "p"], widgets[0].Widgets!.Select(w => w.Id));
        Assert.Equal((4, 1), (widgets[0].Widgets![0].Width, widgets[0].Widgets![0].Height));
        Assert.Equal(WidgetSettings.HalfHeight, widgets[0].Widgets![2].Height); // a button: half a row, no less
        Assert.Equal(("Processor", null, true), (widgets[0].Widgets![0].TitleText, widgets[0].Widgets![0].SubtitleText, widgets[0].Widgets![0].HideSubtitle));
        Assert.Equal((2, null), (widgets[1].Width, widgets[1].Widgets));
        Assert.Equal(("Named", 0), (widgets[3].Title, widgets[3].Widgets!.Count));

        // Written back as read.
        using var folder = Sample.Folder();
        var store = new SettingsStore(folder.Path);
        store.Save(settings);
        Assert.Equal((PowerAction.Restart, true), (Dashboard.Find(store.Load().Widgets, "p")!.Action, Dashboard.Find(store.Load().Widgets, "p")!.IsHalf));
        Assert.Equal(widgets[0].Widgets!.Select(w => w.Id), store.Load().Widgets[0].Widgets!.Select(w => w.Id));
    }

    [Fact]
    public void Sensor_names_match_only_the_same_names_in_the_same_order()
    {
        var names = new SensorNames(["A", "B"], ["T"], ["F"]);
        Assert.True(names.Matches(new SensorNames(["A", "B"], ["T"], ["F"])));
        Assert.False(names.Matches(null));
        Assert.False(names.Matches(new SensorNames(["B", "A"], ["T"], ["F"])));
        Assert.False(names.Matches(new SensorNames(["A", "B"], [], ["F"])));
        Assert.False(names.Matches(new SensorNames(["A", "B"], ["T"], [])));
        Assert.True(names.Matches(new SensorNames(["A", "B"], ["T"], ["F"], []))); // none, as before 0.2
        Assert.False(names.Matches(new SensorNames(["A", "B"], ["T"], ["F"], ["eth0"])));
        Assert.True((names with { Networks = ["eth0"] }).Matches(new SensorNames(["A", "B"], ["T"], ["F"], ["eth0"])));
        Assert.True(names.Matches(new SensorNames(["A", "B"], ["T"], ["F"], Disks: []))); // none, as before 0.4
        Assert.False(names.Matches(new SensorNames(["A", "B"], ["T"], ["F"], Disks: ["Disk 1"])));
        Assert.True((names with { Disks = ["Disk 1"] }).Matches(new SensorNames(["A", "B"], ["T"], ["F"], Disks: ["Disk 1"])));
    }
}
