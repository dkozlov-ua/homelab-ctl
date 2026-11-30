using HomelabCtl.App.Services;
using HomelabCtl.App.Tests.Support;
using HomelabCtl.App.ViewModels;
using HomelabCtl.Monitoring;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;
using HomelabCtl.Tests.Support;
using UpsTools.Core;
using UpsTools.Core.Sharing;
using PowerAction = HomelabCtl.Protocol.PowerAction;

namespace HomelabCtl.App.Tests;

/// <summary>The devices as the widgets show them, and what their buttons do: over real agents on loopback.</summary>
public sealed class DeviceViewModelTests : IAsyncLifetime
{
    private readonly Scene _scene = new();
    private FakeHost _nas = null!;
    private FakeHost _pc = null!;

    public async ValueTask InitializeAsync()
    {
        await _scene.StartAsync();
        _nas = _scene.Agent("nas", "NAS61BEFB", DeviceKind.Nas);
        _pc = _scene.Agent("pc", "DESKTOP", DeviceKind.Pc, [PowerAction.Shutdown, PowerAction.Restart, PowerAction.Sleep, PowerAction.Hibernate]);
    }

    public ValueTask DisposeAsync() => _scene.DisposeAsync();

    private MainViewModel Main => _scene.ViewModel;

    [Fact]
    public async Task An_online_device_shows_its_vitals()
    {
        _nas.Vitals = () => new Vitals
        {
            Timestamp = DateTimeOffset.Now,
            Uptime = TimeSpan.FromHours(30),
            CpuPercent = 96,
            MemoryTotalBytes = 4_000_000_000,
            MemoryUsedBytes = 3_500_000_000,
            Volumes = [new VolumeUsage("Volume 1", 1000, 50), new VolumeUsage("Volume 2", 1000, 500)],
            Temperatures = [new Temperature("CPU", 45.4)],
            Fans = [new FanSpeed("Fan", 1460)],
            Networks = [new NetworkTraffic("eth0", 39_000_000, 512_500)],
        };
        var device = await _scene.RegisterAsync(_nas);

        Assert.Equal(("Online", Tone.Good, true, false), (device.StateText, device.StateTone, device.IsOn, device.IsBusy));
        Assert.Equal("QTS 5.2.11 · up 1 d 6 h", device.Detail);
        Assert.Equal(("96 %", Tone.Bad, true, true), (device.Cpu.Value, device.Cpu.Tone, device.Cpu.IsReported, device.Cpu.HasBar));
        Assert.Equal(("88 %", Tone.Warning, 87.5), (device.Memory.Value, device.Memory.Tone, device.Memory.Percent));
        Assert.EndsWith("of 3.7 GB", device.Memory.Detail);
        Assert.Equal([("Volume 1", "95 %", Tone.Bad), ("Volume 2", "50 %", Tone.Good)],
            new[] { device.Volume("Volume 1"), device.Volume("Volume 2") }.Select(v => (v.Name, v.Value, v.Tone)));
        Assert.Equal("500 B free of 1000 B", device.Volume("Volume 2").Detail);
        Assert.Same(device.Volume("Volume 1"), device.Volume("Volume 1"));
        Assert.Equal(("45 °C", false, Tone.Neutral), (device.Temperature("CPU").Value, device.Temperature("CPU").HasBar, device.Temperature("CPU").Tone));
        Assert.Equal("1460 RPM", device.Fan("Fan").Value);
        var eth0 = device.Network("eth0");
        Assert.Equal(("↓ 312", "Mbit/s", "↑ 4.1", "Mbit/s", "", false, true),
            (eth0.Value, eth0.Unit, eth0.SecondValue, eth0.SecondUnit, eth0.Detail, eth0.HasBar, eth0.IsRate));
        Assert.False(device.Cpu.IsRate);
        Assert.Equal(("—", "Not reported", false), (device.Volume("Volume 9").Value, device.Volume("Volume 9").Detail, device.Volume("Volume 9").IsReported));
        Assert.Equal(("NAS", true), (device.KindText, device.IsNas));
        Assert.Equal("24:5E:BE:61:BE:FB", device.MacText);
        Assert.Equal("127.0.0.1", device.AddressText);
        Assert.False(device.CanWake);

        // Fewer volumes, no CPU, no memory, no temperatures: what isn't reported says so.
        _nas.Vitals = () => new Vitals { Timestamp = DateTimeOffset.Now, Volumes = [new VolumeUsage("Volume 1", 1000, 900)] };
        await _scene.Homelab.Monitor("nas")!.PollAsync();
        Assert.Equal((false, false, false, false), (device.Cpu.IsReported, device.Memory.IsReported, device.Temperature("CPU").IsReported, device.Fan("Fan").IsReported));
        Assert.Equal(("—", "", "", "", "Not reported"), (eth0.Value, eth0.Unit, eth0.SecondValue, eth0.SecondUnit, eth0.Detail));
        Assert.Equal((true, false), (device.Volume("Volume 1").IsReported, device.Volume("Volume 2").IsReported));
        Assert.Equal(("—", "Not reported", 0, Tone.Neutral), (device.Cpu.Value, device.Cpu.Detail, device.Cpu.Percent, device.Cpu.Tone));
        Assert.Equal("QTS 5.2.11 · up 0 m", device.Detail);

        // Off: nothing is reported, and why is said.
        device.Update(new DeviceSnapshot(DeviceState.Offline));
        Assert.Equal(("—", "Off"), (device.Volume("Volume 1").Value, device.Volume("Volume 1").Detail));
    }

    [Fact]
    public async Task Each_state_has_its_words_and_tone()
    {
        var device = await _scene.RegisterAsync(_pc);
        (string, Tone) Show(DeviceState state)
        {
            device.Update(new DeviceSnapshot(state));
            return (device.StateText, device.StateTone);
        }
        Assert.Equal(("Off", Tone.Neutral), Show(DeviceState.Offline));
        Assert.Equal(("On, agent not running", Tone.Warning), Show(DeviceState.NoAgent));
        Assert.Equal(("Wrong homelab code", Tone.Bad), Show(DeviceState.WrongCode));
        Assert.Equal(("Waking up…", Tone.Warning), Show(DeviceState.Waking));
        Assert.Equal(("Shutting down…", Tone.Warning), Show(DeviceState.ShuttingDown));
        Assert.Equal(("Going to sleep…", Tone.Warning), Show(DeviceState.Sleeping));
        Assert.Equal(("Restarting…", Tone.Warning), Show(DeviceState.Restarting));
        Assert.Equal(("Checking…", Tone.Neutral), Show(DeviceState.Checking));

        device.Update(new DeviceSnapshot(DeviceState.Offline, LastSeen: new DateTimeOffset(2026, 11, 29, 12, 40, 0, TimeSpan.Zero)));
        Assert.StartsWith("Last seen ", device.Detail);
        device.Update(new DeviceSnapshot(DeviceState.Offline));
        Assert.Equal("Not seen yet", device.Detail);
        Assert.True(device.CanWake);
        device.Update(new DeviceSnapshot(DeviceState.Online, new Vitals { Timestamp = default }));
        Assert.Equal($"{device.Os} · up 0 m", device.Detail);

        device.Update(device.Settings with { Os = null, Mac = null, Address = null });
        device.Update(new DeviceSnapshot(DeviceState.Online, new Vitals { Timestamp = default }));
        Assert.Equal(("up 0 m", "MAC address not known yet", "Not heard yet"), (device.Detail, device.MacText, device.AddressText));
        device.Update(new DeviceSnapshot(DeviceState.Offline));
        Assert.False(device.CanWake); // no MAC

        device.Fail("Couldn't");
        Assert.Equal("Couldn't", device.Error);
    }

    [Fact]
    public async Task Shutting_a_pc_down_asks_first_with_the_option_to_close_apps()
    {
        var device = await _scene.RegisterAsync(_pc);
        Assert.Equal(["Shut down", "Restart", "Sleep", "Hibernate"], device.Settings.PowerActions.Select(a => device.Button(a).Label));
        Assert.Same(device.Button(PowerAction.Sleep), device.Button(PowerAction.Sleep));

        var shutdown = device.Button(PowerAction.Shutdown).Command.ExecuteAsync();
        var question = Main.Confirmation!;
        Assert.Equal(("Shut down DESKTOP?", "Shut down", true), (question.Title, question.ConfirmLabel, question.HasOption));
        Assert.Contains("Wake it from here again", question.Message);
        question.OptionChecked = true;
        question.ConfirmCommand.Execute(null);
        await shutdown;
        await _pc.Powered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal((PowerAction.Shutdown, true), Assert.Single(_pc.PowerCalls));
        Assert.Null(Main.Confirmation);
        Assert.Equal("Shutting down…", device.StateText);
        Assert.False(device.Button(PowerAction.Shutdown).Command.CanExecute(null)); // no longer on
    }

    [Fact]
    public async Task Cancelling_does_nothing_and_each_action_says_what_it_does()
    {
        var pc = await _scene.RegisterAsync(_pc);
        var nas = await _scene.RegisterAsync(_nas);

        async Task<ConfirmationViewModel> Ask(DeviceViewModel device, PowerAction action)
        {
            var asking = device.Button(action).Command.ExecuteAsync();
            var question = Main.Confirmation!;
            question.CancelCommand.Execute(null);
            await asking;
            return question;
        }

        var restart = await Ask(pc, PowerAction.Restart);
        Assert.Contains("back in a minute or two", restart.Message);
        var sleep = await Ask(pc, PowerAction.Sleep);
        Assert.Contains("goes to sleep", sleep.Message);
        Assert.False(sleep.HasOption); // sleep closes nothing
        var hibernate = await Ask(pc, PowerAction.Hibernate);
        Assert.Contains("goes to hibernation", hibernate.Message);
        Assert.True(hibernate.HasOption);
        var nasShutdown = await Ask(nas, PowerAction.Shutdown);
        Assert.Contains("its shares and services stop", nasShutdown.Message);
        Assert.False(nasShutdown.HasOption);
        Assert.Empty(_pc.PowerCalls);
        Assert.Empty(_nas.PowerCalls);

        // What the NAS doesn't offer, its button doesn't do, on or not.
        Assert.False(nas.Button(PowerAction.Hibernate).Command.CanExecute(null));
    }

    [Fact]
    public async Task What_the_agent_refuses_is_said()
    {
        var device = await _scene.RegisterAsync(_nas);
        // The agent says it can't (its actions changed since): the app says so.
        _nas.Info = _nas.Info with { Actions = [PowerAction.Restart] };
        var shutdown = device.Button(PowerAction.Shutdown).Command.ExecuteAsync();
        Main.Confirmation!.ConfirmCommand.Execute(null);
        await shutdown;
        Assert.Equal("Couldn't shut down NAS61BEFB: This device can't shut down", Main.Notice);
        Assert.Equal("This device can't shut down", device.Error);
        Main.DismissNoticeCommand.Execute(null);
        Assert.Null(Main.Notice);
    }

    [Fact]
    public async Task Waking_sends_the_packet_or_says_why_not()
    {
        var device = await _scene.RegisterAsync(_pc);
        _scene.Stop(_pc);
        await _scene.Homelab.Monitor("pc")!.PollAsync(); // its link breaks
        device.Update(new DeviceSnapshot(DeviceState.Offline));
        Assert.True(device.WakeCommand.CanExecute(null));

        await device.WakeCommand.ExecuteAsync();
        Assert.Single(_scene.Platform.Wake.Sent);
        Assert.Equal("Waking up…", device.StateText);

        _scene.Platform.Wake.Failure = new LinkException("no network");
        device.Update(new DeviceSnapshot(DeviceState.Offline));
        await device.WakeCommand.ExecuteAsync();
        Assert.Equal("Couldn't wake DESKTOP: no network", Main.Notice);
    }

    [Fact]
    public async Task Without_a_code_there_is_nothing_to_command()
    {
        await using var scene = new Scene();
        scene.Homelab.AddDevice(new Discovery.HeardAgent(Sample.Info(), System.Net.IPAddress.Loopback, 1, default));
        await scene.StartAsync(withCode: false);
        var device = scene.Device("agent-1");
        device.Update(new DeviceSnapshot(DeviceState.Offline));
        await device.WakeCommand.ExecuteAsync();
        Assert.Equal("Couldn't wake NAS61BEFB: set the homelab code in Settings first", scene.ViewModel.Notice);
        Assert.Equal(2, scene.ViewModel.SelectedTab); // Settings first
    }
}

/// <summary>The dashboard: its groups and widgets, and adding, picking, moving, resizing and removing them.</summary>
public sealed class DashboardViewModelTests : IAsyncLifetime
{
    private readonly Scene _scene = new();

    public async ValueTask InitializeAsync() => await _scene.StartAsync();

    public ValueTask DisposeAsync() => _scene.DisposeAsync();

    private DashboardViewModel Dashboard => _scene.ViewModel.Dashboard;

    /// <summary>"2 × 1": the picked widget's columns by rows, as its bar shows them ("" with none picked).</summary>
    private string SizeText => Dashboard.HasSelected ? $"{Dashboard.WidthText} × {Dashboard.HeightText}" : "";

    private WidgetSettings Find(string id) => HomelabCtl.Settings.Dashboard.Find(_scene.Homelab.Settings.Widgets, id)!;

    private static Vitals Full(params string[] volumes) => new()
    {
        Timestamp = DateTimeOffset.Now,
        CpuPercent = 12,
        MemoryTotalBytes = 4_000_000_000,
        MemoryUsedBytes = 1_000_000_000,
        Volumes = [.. volumes.Select(v => new VolumeUsage(v, 1000, 500))],
        Temperatures = [new Temperature("CPU", 45)],
        Fans = [new FanSpeed("Fan", 1460)],
        Networks = [new NetworkTraffic("eth0", 0, 0)],
    };

    [Fact]
    public async Task A_registered_device_brings_a_group_of_its_widgets_and_what_it_reports_joins_them_once_read()
    {
        Assert.True(Dashboard.IsEmpty);
        var agent = _scene.Agent("nas", "NAS", DeviceKind.Nas);
        agent.Vitals = () => Full("Volume 1");
        var device = await _scene.RegisterAsync(agent);

        Assert.False(Dashboard.IsEmpty);
        var group = Assert.Single(Dashboard.Sections);
        Assert.Equal(("NAS", true, false, true), (group.Name, group.IsGroup, group.IsEmpty, group.IsExpanded));
        Assert.Equal(["NAS", "CPU", "Memory", "Volume 1", "CPU", "Fan", "eth0", "NAS", "NAS", "NAS"], group.Widgets.Select(w => w.Title));
        Assert.Equal(["Online", "NAS", "NAS", "NAS", "NAS · temperature", "NAS · fan", "NAS · network", "Online"], group.Widgets.Take(8).Select(w => w.Subtitle));
        Assert.Equal(
            ["NAS · State", "NAS · CPU", "NAS · Memory", "NAS · Volume 1", "NAS · CPU temperature", "NAS · Fan speed", "NAS · eth0 traffic", "NAS · Wake up button"],
            group.Widgets.Take(8).Select(w => w.Label));
        Assert.All(group.Widgets, w => Assert.Equal((w.Title, w.Subtitle, true, true), (w.ShownTitle, w.ShownSubtitle, w.ShowsTitle, w.ShowsSubtitle)));
        Assert.Equal([2, 1, 1, 1, 1, 1, 1, 1, 1, 1], group.Widgets.Select(w => w.Width));

        var state = Assert.IsType<DeviceStateWidget>(group.Widgets[0]);
        Assert.Same(device, state.Device);
        Assert.Same(device.Cpu, Assert.IsType<MeterWidget>(group.Widgets[1]).Meter);
        Assert.Same(device.Memory, ((MeterWidget)group.Widgets[2]).Meter);
        Assert.Same(device.Volume("Volume 1"), ((MeterWidget)group.Widgets[3]).Meter);
        Assert.Same(device.Temperature("CPU"), ((MeterWidget)group.Widgets[4]).Meter);
        Assert.Same(device.Fan("Fan"), ((MeterWidget)group.Widgets[5]).Meter);
        Assert.Same(device.Network("eth0"), ((MeterWidget)group.Widgets[6]).Meter);
        var wake = Assert.IsType<CommandWidget>(group.Widgets[7]);
        Assert.Equal((true, "Wake up"), (wake.IsAccent, wake.Button));
        Assert.Same(device.WakeCommand, wake.Command);
        var shutdown = (CommandWidget)group.Widgets[8];
        Assert.False(shutdown.IsAccent);
        Assert.Same(device.Button(PowerAction.Shutdown).Command, shutdown.Command);
        Assert.False(state.IsSpacer);

        // Read again with another volume: its name is kept (to add it), but no widget comes by itself.
        agent.Vitals = () => Full("Volume 1", "Volume 2");
        await _scene.Homelab.Monitor("nas")!.PollAsync();
        Assert.Equal(["Volume 1", "Volume 2"], _scene.Homelab.Device("nas")!.Sensors!.Volumes);
        Assert.Equal(10, group.Widgets.Count);

        // Renamed: its widgets say so; the group keeps its own name.
        _scene.Homelab.RenameDevice("nas", "Storage");
        Assert.Equal("Storage · CPU", group.Widgets[1].Label);
        Assert.Equal("NAS", group.Name);
    }

    [Fact]
    public async Task A_nas_that_tells_how_its_disks_are_gets_a_widget_for_them()
    {
        var agent = _scene.Agent("nas", "NAS", DeviceKind.Nas);
        var healthy = Full("Volume 1") with
        {
            Disks = [new DiskHealth("Disk 1", "GOOD", true), new DiskHealth("Disk 2", "GOOD", true)],
            Arrays = [new RaidArray("md1", "Volume 1", "raid1", 2, 0, "idle", null)],
        };
        agent.Vitals = () => healthy;
        var device = await _scene.RegisterAsync(agent);

        var group = Assert.Single(Dashboard.Sections);
        var disks = Assert.IsType<MeterWidget>(group.Widgets.Single(w => w.Settings.Kind == WidgetKind.Disks));
        Assert.Equal(("Disks", "NAS", "NAS · Disks", 2), (disks.Title, disks.Subtitle, disks.Label, disks.Width)); // words, as a state's
        Assert.Same(device.Disks, disks.Meter);
        Assert.Equal(("Healthy", "2 disks, SMART good", Tone.Good, false), (device.Disks.Value, device.Disks.Detail, device.Disks.Tone, device.Disks.HasBar));
        Assert.Equal(WidgetKind.Wake, group.Widgets[group.Widgets.IndexOf(disks) + 1].Settings.Kind); // after the other stats

        // A disk gone from the array: the next reading says so.
        agent.Vitals = () => healthy with { Arrays = [new RaidArray("md1", "Volume 1", "raid1", 2, 1, "idle", null)] };
        await _scene.Homelab.Monitor("nas")!.PollAsync();
        Assert.Equal(("Degraded", "Volume 1: 1 of 2 disks", Tone.Bad), (device.Disks.Value, device.Disks.Detail, device.Disks.Tone));

        // It can be added again from Edit; a device that doesn't tell (an older agent, a PC) doesn't offer it.
        Dashboard.IsEditing = true;
        Dashboard.SelectedSource = Dashboard.Sources[0];
        Assert.Contains("Disks", Dashboard.Items.Select(i => i.Label));
        agent.Vitals = () => Full("Volume 1");
        await _scene.Homelab.Monitor("nas")!.PollAsync();
        Assert.Equal(("—", "Not reported"), (device.Disks.Value, device.Disks.Detail));
        Dashboard.RefreshSources();
        Assert.DoesNotContain("Disks", Dashboard.Items.Select(i => i.Label));
    }

    [Fact]
    public async Task Adding_picks_whose_widget_which_and_into_what_group()
    {
        Dashboard.IsEditing = true;
        Assert.Equal(["Spacer"], Dashboard.Sources.Select(s => s.Label));
        Assert.Contains("Devices tab", Dashboard.Hint);
        Assert.Equal(["Spacer"], Dashboard.Items.Select(i => i.Label));
        Assert.Equal(["No group"], Dashboard.Groups.Select(g => g.Label));
        Dashboard.AddCommand.Execute(null);
        var spacer = Assert.IsType<SpacerWidget>(Assert.Single(Assert.Single(Dashboard.Sections).Widgets));
        Assert.Equal((true, "Spacer", "Spacer", "", false), (spacer.IsSpacer, spacer.Label, spacer.Title, spacer.Subtitle, Dashboard.Sections[0].IsGroup));

        var pc = _scene.Agent("pc", "PC", DeviceKind.Pc, [PowerAction.Shutdown, PowerAction.Restart, PowerAction.Sleep, PowerAction.Hibernate]);
        pc.Vitals = () => Full("C:");
        await _scene.RegisterAsync(pc);
        Assert.Equal(["PC", "Spacer"], Dashboard.Sources.Select(s => s.Label));
        Assert.Equal("", Dashboard.Hint);
        Assert.Equal("Spacer", Dashboard.SelectedSource!.Label); // the choice stays
        Dashboard.SelectedSource = Dashboard.Sources[0];
        Assert.Equal(
            ["State", "CPU", "Memory", "C:", "CPU temperature", "Fan speed", "eth0 traffic", "Wake up button", "Shut down button", "Restart button", "Sleep button",
                "Hibernate button"],
            Dashboard.Items.Select(i => i.Label));
        Assert.Equal(["No group", "PC"], Dashboard.Groups.Select(g => g.Label));

        // A device's widget goes to its group, unless told otherwise.
        Assert.Equal("PC", Dashboard.SelectedGroup!.Label);
        Dashboard.SelectedItem = Dashboard.Items.Single(i => i.Label == "Sleep button");
        Dashboard.AddCommand.Execute(null);
        Assert.Equal("PC · Sleep button", Dashboard.Sections[1].Widgets[^1].Label);
        Dashboard.SelectedItem = Dashboard.Items.Single(i => i.Label == "CPU temperature");
        Dashboard.SelectedGroup = Dashboard.Groups[0];
        Dashboard.AddCommand.Execute(null);
        Assert.Equal([false, true, false], Dashboard.Sections.Select(s => s.IsGroup));
        Assert.Equal("PC · CPU temperature", Assert.Single(Dashboard.Sections[2].Widgets).Label);

        // A UPS's, from the mesh (which changed while editing: the list follows), into a new group.
        _scene.ViewModel.Settings.UpsCode = Scene.UpsCode;
        await _scene.ViewModel.Settings.ApplyUpsCodeCommand.ExecuteAsync();
        _scene.ShareUps(Scene.Status());
        Assert.Equal(["PC", "Desk", "Spacer"], Dashboard.Sources.Select(s => s.Label));
        // Its first reading in (heard before it is read, it would be shown unreachable).
        await HomelabCtl.Tests.Support.Wait.UntilAsync(() => _scene.Ups.Find(SharingHub.KeyOf(Scene.DeskUps))?.Status is not null, "the UPS's reading");
        // From here, the mesh tells of each reading: not while the test works the dashboard.
        _scene.Ui(() =>
        {
            Dashboard.SelectedSource = Dashboard.Sources[1];
            Assert.Equal(["State", "Battery", "Load", "Grid"], Dashboard.Items.Select(i => i.Label));
            Dashboard.NewGroupName = " UPS ";
            Dashboard.AddGroupCommand.Execute(null);
            Assert.Equal("", Dashboard.NewGroupName);
            Dashboard.SelectedGroup = Dashboard.Groups.Single(g => g.Label == "UPS");
            foreach (var item in Dashboard.Items.ToList())
            {
                Dashboard.SelectedItem = item;
                Dashboard.AddCommand.Execute(null);
            }
            var ups = Dashboard.Sections.Single(s => s.Name == "UPS").Widgets;
            Assert.Equal(["Desk · State", "Desk · Battery", "Desk · Load", "Desk · Grid"], ups.Select(w => w.Label));
            Assert.Equal([("Desk", "On grid"), ("Battery", "Desk"), ("Load", "Desk"), ("Grid", "Desk")], ups.Select(w => (w.Title, w.Subtitle)));
            Assert.IsType<UpsStateWidget>(ups[0]);
            Assert.Equal("Desk", Assert.IsType<UpsBatteryWidget>(ups[1]).Ups.Title);
            Assert.Same(((UpsBatteryWidget)ups[1]).Ups, Assert.IsType<UpsLoadWidget>(ups[2]).Ups);
            Assert.Same(((UpsBatteryWidget)ups[1]).Ups, Assert.IsType<UpsGridWidget>(ups[3]).Ups);
            Assert.Equal(2, ups[0].Width);

            // The choices stay while the lists are refreshed.
            Dashboard.RefreshSources();
            Assert.Equal(("Desk", "Grid", "UPS"), (Dashboard.SelectedSource!.Label, Dashboard.SelectedItem!.Label, Dashboard.SelectedGroup!.Label));

            // The group picked removed: none picked. No group picked (a list that let go of it): at the end of the dashboard.
            _scene.Homelab.RemoveWidget(Dashboard.Sections.Single(s => s.Name == "UPS").Id!);
            Assert.Equal("No group", Dashboard.SelectedGroup!.Label);
            Dashboard.SelectedGroup = null;
            Dashboard.AddCommand.Execute(null);
            Assert.IsType<UpsGridWidget>(Dashboard.Sections[^1].Widgets[^1]);
            Assert.Equal("No group", Dashboard.SelectedGroup!.Label);

            // Nothing picked, or a device gone meanwhile: nothing to add.
            Dashboard.SelectedSource = null;
            Assert.Empty(Dashboard.Items);
            Assert.False(Dashboard.AddCommand.CanExecute(null));
            Dashboard.SelectedSource = new SourceChoice("gone", "Gone");
            Assert.Empty(Dashboard.Items);

            // A group needs no name.
            Dashboard.AddGroupCommand.Execute(null);
            Assert.Equal("Group", Dashboard.Sections[^1].Name);

            Dashboard.EditCommand.Execute(null);
            Assert.False(Dashboard.IsEditing);
            Dashboard.IsEditing = false;
        });
    }

    [Fact]
    public async Task A_device_never_read_offers_its_stats_and_buttons()
    {
        await using var scene = new Scene();
        scene.Homelab.AddDevice(new Discovery.HeardAgent(Sample.Info(), System.Net.IPAddress.Loopback, 1, default));
        await scene.StartAsync(withCode: false);
        var dashboard = scene.ViewModel.Dashboard;
        dashboard.IsEditing = true;
        Assert.Equal(["State", "CPU", "Memory", "Wake up button", "Shut down button", "Restart button"], dashboard.Items.Select(i => i.Label));
        var cpu = (MeterWidget)dashboard.Sections[0].Widgets[1];
        Assert.Equal(("—", "Checking…"), (cpu.Meter.Value, cpu.Meter.Detail));
    }

    [Fact]
    public async Task A_widget_is_picked_to_move_group_resize_or_remove_it()
    {
        await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        await _scene.RegisterAsync(_scene.Agent("pc", "PC", DeviceKind.Pc));
        Dashboard.IsEditing = true;
        var (nas, pc) = (Dashboard.Sections[0], Dashboard.Sections[1]);

        // To add: another device, the same widget of it.
        Dashboard.SelectedItem = Dashboard.Items.Single(i => i.Label == "CPU");
        Dashboard.SelectedSource = Dashboard.Sources.Single(s => s.Label == "PC");
        Assert.Equal(("CPU", "pc"), (Dashboard.SelectedItem!.Label, Dashboard.SelectedItem.Widget.Target));
        var (state, cpu) = (nas.Widgets[0], nas.Widgets[1]);
        Command[] commands = [Dashboard.MoveEarlierCommand, Dashboard.MoveLaterCommand, Dashboard.WiderCommand, Dashboard.NarrowerCommand,
            Dashboard.TallerCommand, Dashboard.ShorterCommand, Dashboard.RemoveSelectedCommand];
        Assert.False(Dashboard.HasSelected);
        Assert.All(commands, c => Assert.False(c.CanExecute(null)));
        Assert.Equal(("", null), (SizeText, Dashboard.SelectedInto));
        Dashboard.SelectedInto = Dashboard.Groups[0]; // nothing picked: nothing to move
        Assert.Equal(2, Dashboard.Sections.Count);

        Dashboard.Select(cpu);
        Assert.True(cpu.IsSelected);
        Assert.Equal((true, "1 × 1", "NAS"), (Dashboard.HasSelected, SizeText, Dashboard.SelectedInto!.Label));
        Dashboard.MoveEarlierCommand.Execute(null);
        Assert.Equal([cpu, state], nas.Widgets.Take(2));
        Assert.False(Dashboard.MoveEarlierCommand.CanExecute(null));
        while (Dashboard.MoveLaterCommand.CanExecute(null)) Dashboard.MoveLaterCommand.Execute(null);
        Assert.Same(cpu, nas.Widgets[^1]);

        // Its size: within bounds, saved.
        while (Dashboard.WiderCommand.CanExecute(null)) Dashboard.WiderCommand.Execute(null);
        while (Dashboard.TallerCommand.CanExecute(null)) Dashboard.TallerCommand.Execute(null);
        Assert.Equal(("4 × 3", 4, 3), (SizeText, cpu.Width, cpu.Height));
        Assert.Equal((4, 3), (Find(cpu.Id).Width, Find(cpu.Id).Height));
        Dashboard.NarrowerCommand.Execute(null);
        Dashboard.ShorterCommand.Execute(null);
        Assert.Equal("3 × 2", SizeText);
        while (Dashboard.NarrowerCommand.CanExecute(null)) Dashboard.NarrowerCommand.Execute(null);
        while (Dashboard.ShorterCommand.CanExecute(null)) Dashboard.ShorterCommand.Execute(null);
        Assert.Equal("1 × 1", SizeText);

        // A button is as short as half a row: then it has no heading to retitle.
        var wake = nas.Widgets.Single(w => w is CommandWidget { Button: "Wake up" });
        Dashboard.Select(wake);
        Assert.True(Dashboard.HasHeading);
        Dashboard.ShorterCommand.Execute(null);
        Assert.Equal(("1 × ½", true, false, false), (SizeText, wake.IsHalf, Dashboard.HasHeading, Dashboard.ShorterCommand.CanExecute(null)));
        Assert.True(Find(wake.Id).IsHalf);
        Dashboard.TallerCommand.Execute(null);
        Assert.Equal(("1 × 1", false, true), (SizeText, wake.IsHalf, Dashboard.HasHeading));
        Dashboard.ResizeTo(wake, 1, -5);
        Assert.Equal("1 × ½", SizeText);
        Dashboard.ResizeTo(cpu, 1, -5);
        Assert.Equal(1, cpu.Height);
        Dashboard.Select(cpu);

        // Into another group (at its end), into none (at the end of the dashboard); the same view model throughout.
        Dashboard.SelectedInto = Dashboard.Groups.Single(g => g.Label == "PC");
        Assert.Same(cpu, pc.Widgets[^1]);
        Assert.Equal("PC", Dashboard.SelectedInto!.Label);
        Dashboard.SelectedInto = Dashboard.SelectedInto;
        Dashboard.SelectedInto = null;
        Assert.Same(cpu, pc.Widgets[^1]);
        Dashboard.SelectedInto = Dashboard.Groups[0];
        Assert.Same(cpu, Assert.Single(Dashboard.Sections[2].Widgets));
        Assert.Equal("No group", Dashboard.SelectedInto!.Label);
        Assert.True(Dashboard.MoveEarlierCommand.CanExecute(null)); // past the groups
        Dashboard.MoveEarlierCommand.Execute(null);
        Assert.Same(cpu, Dashboard.Sections[1].Widgets[0]);

        // Another picked; the one picked removed.
        Dashboard.Select(state);
        Assert.False(cpu.IsSelected);
        Dashboard.RemoveSelectedCommand.Execute(null);
        Assert.Null(Dashboard.Selected);
        Assert.DoesNotContain(state, nas.Widgets);
        Dashboard.Select(cpu);
        Dashboard.IsEditing = false;
        Assert.Null(Dashboard.Selected);
    }

    [Fact]
    public async Task A_widgets_title_and_second_line_are_its_own_or_hidden()
    {
        var device = await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        Dashboard.IsEditing = true;
        var (state, cpu) = (Dashboard.Sections[0].Widgets[0], Dashboard.Sections[0].Widgets[1]);
        Assert.False(Dashboard.HasHeading);
        Dashboard.EditedTitle = "typed with nothing picked";
        Dashboard.ApplyHeadingCommand.Execute(null);

        Dashboard.Select(cpu);
        Assert.Equal((true, "", "", true, true), (Dashboard.HasHeading, Dashboard.EditedTitle, Dashboard.EditedSubtitle, Dashboard.TitleShown, Dashboard.SubtitleShown));

        // Typed: saved as the box is left (or Enter), trimmed.
        Dashboard.EditedTitle = "  Processor ";
        Assert.Equal("CPU", cpu.ShownTitle); // not yet
        Dashboard.ApplyHeadingCommand.Execute(null);
        Assert.Equal(("Processor", "NAS", "CPU"), (cpu.ShownTitle, cpu.ShownSubtitle, cpu.Title));
        Assert.Equal("NAS · CPU", cpu.Label); // the edit bar still says what it is
        Assert.Equal("Processor", Find(cpu.Id).TitleText);

        // Hidden: saved at once, with what is typed.
        Dashboard.EditedSubtitle = "Storage box";
        Dashboard.SubtitleShown = false;
        Assert.Equal(("Storage box", false, true), (cpu.ShownSubtitle, cpu.ShowsSubtitle, cpu.ShowsTitle));
        Dashboard.TitleShown = false;
        Assert.False(cpu.ShowsTitle);
        Assert.True(Find(cpu.Id).HideTitle);

        // Another picked: what was typed for this one is kept; the boxes say what the other's heading is.
        Dashboard.EditedTitle = "Load";
        Dashboard.Select(state);
        Assert.Equal("Load", cpu.ShownTitle);
        Assert.Equal(("", true, false), (Dashboard.EditedTitle, Dashboard.TitleShown, Find(state.Id).HideTitle));
        Dashboard.Select(cpu);
        Assert.Equal(("Load", "Storage box", false, false), (Dashboard.EditedTitle, Dashboard.EditedSubtitle, Dashboard.TitleShown, Dashboard.SubtitleShown));

        // Emptied and shown again: what it shows by itself. Done editing: what was typed is kept.
        Dashboard.EditedTitle = " ";
        Dashboard.TitleShown = true;
        Dashboard.EditedSubtitle = "";
        Dashboard.SubtitleShown = true;
        Assert.Equal(("CPU", "NAS", null, null), (cpu.ShownTitle, cpu.ShownSubtitle, Find(cpu.Id).TitleText, Find(cpu.Id).SubtitleText));
        Dashboard.Select(state);
        Dashboard.EditedSubtitle = "Up";
        Dashboard.IsEditing = false;
        Assert.Equal("Up", state.ShownSubtitle);

        // What a heading says by itself follows the device.
        Assert.Equal("Online", state.Subtitle);
        var changes = 0;
        state.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(WidgetViewModel.Subtitle) ? 1 : 0;
        device.Update(new DeviceSnapshot(DeviceState.Offline));
        _scene.ViewModel.OnDeviceChanged("nas", new DeviceSnapshot(DeviceState.Offline));
        Assert.Equal(("Off", 1), (state.Subtitle, changes));

        // A spacer has no heading to retitle.
        _scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.Spacer));
        Dashboard.IsEditing = true;
        Dashboard.Select(Dashboard.Sections[^1].Widgets[0]);
        Assert.False(Dashboard.HasHeading);
    }

    [Fact]
    public async Task Groups_collapse_and_while_editing_are_renamed_moved_and_removed()
    {
        await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        _scene.Homelab.AddGroup("Empty");
        var (nas, empty) = (Dashboard.Sections[0], Dashboard.Sections[1]);
        Assert.True(empty.IsEmpty);

        nas.ToggleCommand.Execute(null);
        Assert.Equal((true, false), (nas.IsCollapsed, nas.IsExpanded));
        Assert.True(Find(nas.Id!).Collapsed);
        nas.ToggleCommand.Execute(null);
        Assert.False(nas.IsCollapsed);

        Assert.Equal("NAS", nas.EditedName);
        nas.EditedName = "Storage";
        nas.RenameCommand.Execute(null);
        Assert.Equal("Storage", nas.Name);
        Assert.Equal(["No group", "Storage", "Empty"], Dashboard.Groups.Select(g => g.Label));
        nas.EditedName = " ";
        nas.RenameCommand.Execute(null);
        Assert.Equal(("Storage", "Storage"), (nas.Name, nas.EditedName));

        Assert.False(nas.MoveUpCommand.CanExecute(null));
        nas.MoveDownCommand.Execute(null);
        Assert.Equal([empty, nas], Dashboard.Sections);
        Assert.False(nas.MoveDownCommand.CanExecute(null));
        nas.MoveUpCommand.Execute(null);
        Assert.Equal([nas, empty], Dashboard.Sections);

        // An empty group goes at once; one with widgets, once confirmed.
        await empty.RemoveCommand.ExecuteAsync();
        Assert.Null(_scene.ViewModel.Confirmation);
        var removing = nas.RemoveCommand.ExecuteAsync();
        Assert.Equal(("Remove Storage?", "Its 6 widgets go too."), (_scene.ViewModel.Confirmation!.Title, _scene.ViewModel.Confirmation.Message));
        _scene.ViewModel.Confirmation.CancelCommand.Execute(null);
        await removing;
        Assert.Single(Dashboard.Sections);
        _scene.Homelab.Settings.Widgets[0].Widgets!.Skip(1).ToList().ForEach(w => _scene.Homelab.RemoveWidget(w.Id));
        removing = nas.RemoveCommand.ExecuteAsync();
        Assert.Equal("Its widget goes too.", _scene.ViewModel.Confirmation!.Message);
        _scene.ViewModel.Confirmation.ConfirmCommand.Execute(null);
        await removing;
        Assert.True(Dashboard.IsEmpty);
        Assert.Empty(Dashboard.Sections);
    }

    [Fact]
    public async Task Dragged_a_widget_is_shown_where_it_goes_and_saved_where_it_is_dropped()
    {
        await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        await _scene.RegisterAsync(_scene.Agent("pc", "PC", DeviceKind.Pc));
        _scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.Spacer));
        var (nas, pc, loose) = (Dashboard.Sections[0], Dashboard.Sections[1], Dashboard.Sections[2]);
        var cpu = nas.Widgets[1];

        Dashboard.MoveTo(cpu, pc, 0);
        Assert.Same(cpu, pc.Widgets[0]);
        Assert.Equal(5, nas.Widgets.Count);
        Assert.Equal(cpu.Id, _scene.Homelab.Settings.Widgets[0].Widgets![1].Id); // not saved yet
        Dashboard.MoveTo(cpu, pc, 0); // where it is
        Dashboard.MoveTo(cpu, pc, 99);
        Assert.Same(cpu, pc.Widgets[^1]);
        Dashboard.MoveTo(cpu, loose, 0);
        Assert.Equal([cpu.Id, loose.Widgets[1].Id], loose.Widgets.Select(w => w.Id));

        Dashboard.Commit(cpu);
        Assert.Equal(cpu.Id, _scene.Homelab.Settings.Widgets[2].Id); // after the two groups, before the spacer
        Assert.Same(cpu, Dashboard.Sections[2].Widgets[0]);

        // Not on the dashboard: nothing happens.
        var gone = new SpacerWidget(new WidgetSettings("gone", WidgetKind.Spacer), Dashboard);
        Dashboard.MoveTo(gone, pc, 0);
        Dashboard.Commit(gone);
        Assert.DoesNotContain(gone, pc.Widgets);

        // Resized: shown at once (within bounds), saved when let go.
        Dashboard.Select(cpu);
        Dashboard.ResizeTo(cpu, 9, 0);
        Assert.Equal(("4 × 1", 1), (SizeText, Find(cpu.Id).Width));
        Dashboard.CommitSize(cpu);
        Assert.Equal(4, Find(cpu.Id).Width);
        Dashboard.ResizeTo(nas.Widgets[0], 3, 3); // not the one picked
        Assert.Equal("4 × 1", SizeText);
    }

    [Fact]
    public async Task A_forgotten_device_takes_its_widgets_and_the_groups_only_they_were_in()
    {
        var device = await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        var mixed = _scene.Homelab.AddGroup("Mixed");
        _scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.Cpu, "nas"), mixed.Id);
        _scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.Spacer), mixed.Id);
        _scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.UpsState, "bluetti-ble/AA", "Old UPS"));
        var ups = Assert.IsType<UpsStateWidget>(Dashboard.Sections[^1].Widgets[0]);
        Assert.Equal(("Old UPS", "Not heard"), (ups.Ups.Title, ups.Ups.StateText));

        var forget = _scene.ViewModel.Devices.Registered[0].ForgetCommand.ExecuteAsync();
        _scene.ViewModel.Confirmation!.ConfirmCommand.Execute(null);
        await forget;
        Assert.Equal(["Mixed", ""], Dashboard.Sections.Select(s => s.Name));
        Assert.IsType<SpacerWidget>(Assert.Single(Dashboard.Sections[0].Widgets));
        Assert.Same(ups, Assert.Single(Dashboard.Sections[1].Widgets));
        Assert.Null(device.Error);

        // A reading that comes after (its monitor was busy reading when it was forgotten) goes nowhere.
        _scene.ViewModel.OnDeviceChanged("nas", new DeviceSnapshot(DeviceState.Online, new Vitals { Timestamp = DateTimeOffset.Now }));
        Assert.Null(_scene.Homelab.Device("nas"));
    }
}

/// <summary>The Devices and Settings tabs.</summary>
public sealed class TabViewModelTests : IAsyncLifetime
{
    private readonly Scene _scene = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _scene.DisposeAsync();

    private SettingsViewModel Settings => _scene.ViewModel.Settings;
    private DevicesViewModel Devices => _scene.ViewModel.Devices;

    [Fact]
    public async Task The_devices_tab_lists_what_is_registered_and_what_is_heard()
    {
        await _scene.StartAsync(withCode: false);
        Assert.False(Devices.HasCode);
        _scene.Homelab.SetHomelabCode(Sample.Code);
        Assert.True(Devices.HasCode);

        var nas = _scene.Agent("nas", "NAS61BEFB", DeviceKind.Nas);
        var heard = Assert.Single(Devices.Heard);
        Assert.Equal(("NAS61BEFB", "NAS · QTS 5.2.11 · 127.0.0.1"), (heard.Title, heard.Detail));
        Assert.True(Devices.HasHeard);
        heard.AddCommand.Execute(null);
        Assert.Empty(Devices.Heard);
        var row = Assert.Single(Devices.Registered);
        Assert.True(Devices.HasRegistered);

        row.EditedName = "Storage";
        row.RenameCommand.Execute(null);
        Assert.Equal("Storage", row.Device.Name);
        row.EditedName = "  ";
        row.RenameCommand.Execute(null);
        Assert.Equal("Storage", row.EditedName); // an empty name stays the old one

        // An agent with another code is named, so that its code can be fixed.
        _scene.Platform.AgentTransports[^1].Inject(Discovery.DiscoveryMessage.Announce(Sample.Info("old", "OLD-PC"), 1)
            .Seal(HomelabCode.DiscoveryKey(Sample.OtherCode), HomelabCode.Fingerprint(Sample.OtherCode), DateTimeOffset.UtcNow), System.Net.IPAddress.Loopback);
        Assert.Equal(("Heard with another homelab code: OLD-PC", true), (Devices.Foreign, Devices.HasForeign));

        // Forget, cancelled: it stays.
        var forget = row.ForgetCommand.ExecuteAsync();
        _scene.ViewModel.Confirmation!.CancelCommand.Execute(null);
        await forget;
        Assert.Single(Devices.Registered);
        _ = nas;
    }

    [Fact]
    public async Task The_homelab_code_is_checked_saved_made_and_copied()
    {
        await _scene.StartAsync(withCode: false);
        Assert.False(Settings.CopyCodeCommand.CanExecute(null));
        Settings.HomelabCode = "nope";
        Settings.ApplyCodeCommand.Execute(null);
        Assert.StartsWith("That isn't a code", Settings.CodeMessage);

        // A new code, the first one: no question.
        await Settings.NewCodeCommand.ExecuteAsync();
        Assert.NotNull(_scene.Homelab.Settings.HomelabCode);
        Assert.StartsWith("New code", Settings.CodeMessage);
        Assert.Equal(_scene.Homelab.Settings.HomelabCode, Settings.HomelabCode);
        await Settings.CopyCodeCommand.ExecuteAsync();
        Assert.Equal(Settings.HomelabCode, _scene.Clipboard.Text);

        // Another: asked, since the agents have the old one.
        var before = Settings.HomelabCode;
        var renew = Settings.NewCodeCommand.ExecuteAsync();
        Assert.Equal("New homelab code", _scene.ViewModel.Confirmation!.Title);
        _scene.ViewModel.Confirmation.CancelCommand.Execute(null);
        await renew;
        Assert.Equal(before, Settings.HomelabCode);
        renew = Settings.NewCodeCommand.ExecuteAsync();
        _scene.ViewModel.Confirmation!.ConfirmCommand.Execute(null);
        await renew;
        Assert.NotEqual(before, Settings.HomelabCode);

        Settings.HomelabCode = Sample.Code.ToLowerInvariant();
        Settings.ApplyCodeCommand.Execute(null);
        Assert.Equal(Sample.Code, Settings.HomelabCode); // shown as saved
        Assert.StartsWith("Saved", Settings.CodeMessage);
        Assert.Matches(@"^Version \d+\.\d+\.\d+$", Settings.Version);
    }

    [Fact]
    public async Task The_ups_tools_code_turns_the_mesh_on_and_off()
    {
        await _scene.StartAsync();
        Assert.Equal("Off: no sharing code", Settings.UpsStatus);
        Assert.False(Settings.ClearUpsCodeCommand.CanExecute(null));

        Settings.UpsCode = "short";
        await Settings.ApplyUpsCodeCommand.ExecuteAsync();
        Assert.StartsWith("That isn't a sharing code", Settings.UpsMessage);

        Settings.UpsCode = Scene.UpsCode;
        await Settings.ApplyUpsCodeCommand.ExecuteAsync();
        Assert.Equal("Saved", Settings.UpsMessage);
        Assert.StartsWith("Listening; no UPS heard yet", Settings.UpsStatus);
        _scene.ShareUps(Scene.Status());
        Assert.Equal("Hearing 1 UPS: Desk", Settings.UpsStatus);
        _scene.Platform.UpsTransports[^1].Inject(new Announcement("other", "PC2", 1,
                [new AnnouncedUps("ecoflow-ble/BB", "Rack", new PairedUps("ecoflow-ble", "BB", "R3P", "River 3 Plus"), UpsRole.Wanting)])
            .Seal(SharingCode.DiscoveryKey(Scene.UpsCode), SharingCode.Fingerprint(Scene.UpsCode), DateTimeOffset.UtcNow), System.Net.IPAddress.Loopback);
        Assert.Equal("Hearing 2 UPSes: Desk, Rack", Settings.UpsStatus);

        await Settings.ClearUpsCodeCommand.ExecuteAsync();
        Assert.Equal(("UPS Tools is off", "Off: no sharing code"), (Settings.UpsMessage, Settings.UpsStatus));
        Assert.Null(_scene.Homelab.Settings.UpsSharingCode);
    }

    [Fact]
    public async Task The_period_is_kept_in_bounds()
    {
        await _scene.StartAsync();
        Settings.PollSeconds = 10;
        Assert.Equal(10, _scene.Homelab.Settings.PollSeconds);
        Settings.PollSeconds = 1;
        Assert.Equal(2, Settings.PollSeconds);
        Settings.PollSeconds = 1000;
        Assert.Equal(300, Settings.PollSeconds);
    }

    [Fact]
    public async Task Settings_go_to_another_device_through_the_clipboard()
    {
        await _scene.StartAsync();
        await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        _scene.Homelab.SetUpsSharingCode(Scene.UpsCode);
        await Settings.CopySettingsCommand.ExecuteAsync();
        Assert.StartsWith("Copied", Settings.TransferMessage);
        var copied = _scene.Clipboard.Text!;

        await using var phone = new Scene();
        await phone.StartAsync(withCode: false);
        var settings = phone.ViewModel.Settings;
        phone.Clipboard.Text = "not settings";
        await settings.PasteSettingsCommand.ExecuteAsync();
        Assert.StartsWith("The clipboard has no Homelab Control settings", settings.TransferMessage);
        phone.Clipboard.Text = null;
        await settings.PasteSettingsCommand.ExecuteAsync();
        Assert.StartsWith("The clipboard has no", settings.TransferMessage);

        phone.Clipboard.Text = copied;
        var paste = settings.PasteSettingsCommand.ExecuteAsync();
        Assert.Contains("1 device and 6 widgets", phone.ViewModel.Confirmation!.Message);
        phone.ViewModel.Confirmation.CancelCommand.Execute(null);
        await paste;
        Assert.Empty(phone.Homelab.Settings.Devices);

        paste = settings.PasteSettingsCommand.ExecuteAsync();
        phone.ViewModel.Confirmation!.ConfirmCommand.Execute(null);
        await paste;
        Assert.Equal("Settings replaced", settings.TransferMessage);
        Assert.Single(phone.ViewModel.Devices.Registered);
        Assert.Equal(6, Assert.Single(phone.ViewModel.Dashboard.Sections).Widgets.Count);
        Assert.Equal(Sample.Code, settings.HomelabCode);
        Assert.True(phone.Ups.IsListening);

        // Two devices: the plural.
        var two = SettingsStore.Export(phone.Homelab.Settings with
        {
            Devices = [.. phone.Homelab.Settings.Devices, new DeviceSettings("b", "B", DeviceKind.Pc)],
        });
        phone.Clipboard.Text = two;
        paste = settings.PasteSettingsCommand.ExecuteAsync();
        Assert.Contains("2 devices", phone.ViewModel.Confirmation!.Message);
        phone.ViewModel.Confirmation.CancelCommand.Execute(null);
        await paste;
    }
}

/// <summary>The main view model's own parts: questions, notices, the mesh's news.</summary>
public sealed class MainViewModelTests
{
    [Fact]
    public async Task A_new_question_cancels_the_one_still_open()
    {
        await using var scene = new Scene();
        await scene.StartAsync();
        var first = scene.ViewModel.ConfirmAsync("First", "?", "Yes");
        var second = scene.ViewModel.ConfirmAsync("Second", "?", "Yes");
        Assert.False(await first);
        Assert.Equal("Second", scene.ViewModel.Confirmation!.Title);
        scene.ViewModel.Confirmation.ConfirmCommand.Execute(null);
        Assert.True(await second);
        Assert.Null(scene.ViewModel.Confirmation);
    }

    [Fact]
    public async Task Back_cancels_the_question_then_steps_out_of_editing_on_the_dashboard_only()
    {
        await using var scene = new Scene();
        await scene.StartAsync();
        var main = scene.ViewModel;

        // A question open: Back is its Cancel.
        var asking = main.ConfirmAsync("Sure?", "Really.", "Yes");
        Assert.True(main.Back());
        Assert.False(await asking);
        Assert.Null(main.Confirmation);

        // Editing the dashboard, but on another tab: it isn't the dashboard's to step out of.
        main.Dashboard.IsEditing = true;
        main.SelectedTab = 2;
        Assert.False(main.Back());
        Assert.True(main.Dashboard.IsEditing);
        main.SelectedTab = 0;
        Assert.True(main.Back());
        Assert.False(main.Dashboard.IsEditing);
        Assert.False(main.Back());
    }

    [Fact]
    public async Task An_empty_dashboard_says_where_its_widgets_come_from()
    {
        await using var scene = new Scene();
        await scene.StartAsync();
        var dashboard = scene.ViewModel.Dashboard;
        Assert.StartsWith("No widgets yet. Add your devices on the Devices tab", dashboard.EmptyText);

        // A device registered, its widgets removed: Edit adds them.
        await scene.RegisterAsync(scene.Agent("nas", "NAS61BEFB", DeviceKind.Nas));
        foreach (var widget in scene.Homelab.Settings.Widgets.ToList()) scene.Homelab.RemoveWidget(widget.Id);
        Assert.True(dashboard.IsEmpty);
        Assert.Equal("No widgets yet. Edit adds them: your devices' and your UPSes'.", dashboard.EmptyText);
        Assert.Equal(("", ""), (dashboard.WidthText, dashboard.HeightText));
    }

    [Fact]
    public async Task A_ups_widget_follows_the_mesh()
    {
        await using var scene = new Scene();
        await scene.StartAsync();
        scene.Homelab.SetUpsSharingCode(Scene.UpsCode);
        await scene.Ups.ApplyAsync(Scene.UpsCode);
        scene.ShareUps(Scene.Status(grid: false, battery: 15, load: 200));
        scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.UpsBattery, SharingHub.KeyOf(Scene.DeskUps), "Desk"));
        var ups = ((UpsBatteryWidget)scene.ViewModel.Dashboard.Sections[0].Widgets[0]).Ups;
        await HomelabCtl.Tests.Support.Wait.UntilAsync(() => ups.HasReading, "the reading");
        Assert.Equal(("On battery", Tone.Warning, "15 %", Tone.Bad), (ups.StateText, ups.StateTone, ups.BatteryText, ups.BatteryTone));
        Assert.Equal("200 W", ups.LoadText);
        Assert.EndsWith("left", ups.LoadDetail);

        // The device holding it stops: still mentioned, not read.
        scene.AnnounceUps(UpsRole.Holding, bye: true);
        Assert.Equal("Unreachable", ups.StateText);
        Assert.Equal("Its device stopped sharing it", ups.Source);
    }
}

/// <summary>What the Disks widget says, the worst first.</summary>
public sealed class DiskHealthTests
{
    private static readonly DiskHealth Good1 = new("Disk 1", "GOOD", true);
    private static readonly DiskHealth Good2 = new("Disk 2", "GOOD", true);

    private static RaidArray Array(string volume, int missing = 0, string action = "idle", double? progress = null) =>
        new("md1", volume, "raid1", 2, missing, action, progress);

    [Fact]
    public void Healthy_says_how_many_disks_were_checked()
    {
        Assert.Equal(("Healthy", "2 disks, SMART good", Tone.Good), DeviceViewModel.DiskHealthOf([Good1, Good2], [Array("Volume 1")]));
        Assert.Equal(("Healthy", "1 disk, SMART good", Tone.Good), DeviceViewModel.DiskHealthOf([Good1], []));
        Assert.Equal(("Healthy", "RAID in sync", Tone.Good), DeviceViewModel.DiskHealthOf([], [Array("/")])); // a Linux PC: arrays only
        // A check of an array (a scrub) is no problem.
        Assert.Equal(("Healthy", "Volume 1: checking 12 %", Tone.Good), DeviceViewModel.DiskHealthOf([Good1], [Array("Volume 1", action: "check", progress: 12.3)]));
    }

    [Fact]
    public void Problems_come_worst_first_and_each_is_told()
    {
        Assert.Equal(("Rebuilding", "Volume 1: rebuilding 42 %", Tone.Warning),
            DeviceViewModel.DiskHealthOf([Good1], [Array("Volume 1", missing: 1, action: "recover", progress: 42)]));
        Assert.Equal(("Syncing", "Volume 2: syncing", Tone.Warning), DeviceViewModel.DiskHealthOf([Good1], [Array("Volume 2", action: "resync")]));
        Assert.Equal(("Unhealthy", "Disk 2: SMART Abnormal · Volume 1: rebuilding", Tone.Bad),
            DeviceViewModel.DiskHealthOf([Good1, new("Disk 2", "Abnormal", false)], [Array("Volume 1", missing: 1, action: "recover")]));
        Assert.Equal(("Degraded", "Volume 1: 1 of 2 disks · Disk 2: SMART Warning", Tone.Bad),
            DeviceViewModel.DiskHealthOf([new("Disk 2", "Warning", false)], [Array("Volume 1", missing: 1)]));
    }
}

/// <summary>What a UPS widget says for each reading.</summary>
public sealed class UpsViewModelTests
{
    private static UpsViewModel Show(UpsStatus? status, string? error = null, string? holder = "DESKTOP-UPS", DateTimeOffset? at = null)
    {
        var ups = new UpsViewModel("k", "Desk");
        ups.Update(new UpsReading("k", "Desk", holder, status, error, at));
        return ups;
    }

    [Fact]
    public void On_the_grid_charging()
    {
        var ups = Show(Scene.Status(grid: true, battery: 80, load: 100, input: 160), at: new DateTimeOffset(2026, 11, 29, 12, 40, 0, TimeSpan.Zero));
        Assert.Equal(("On grid", Tone.Good, "80 %", Tone.Good), (ups.StateText, ups.StateTone, ups.BatteryText, ups.BatteryTone));
        Assert.Equal(("100 W", "Charging 60 W"), (ups.LoadText, ups.LoadDetail));
        Assert.StartsWith("Read through DESKTOP-UPS at ", ups.Source);
    }

    [Fact]
    public void On_battery_idle_or_loaded()
    {
        Assert.Equal("About 7 h 25 m left", Show(Scene.Status(grid: false, battery: 87, load: 120)).LoadDetail);
        var idle = Show(Scene.Status(grid: false, battery: 87, load: 2));
        Assert.Equal(("2 W", ""), (idle.LoadText, idle.LoadDetail)); // idle: no estimate
        Assert.Equal(Tone.Warning, Show(Scene.Status(grid: false, battery: 50)).BatteryTone);
        Assert.Equal("Read through DESKTOP-UPS", Show(Scene.Status()).Source);
    }

    [Fact]
    public void Without_a_grid_reading_or_a_charge_or_a_load()
    {
        var ups = Show(new UpsStatus { Timestamp = default });
        Assert.Equal(("Online", Tone.Good, "—", Tone.Neutral, "—", ""), (ups.StateText, ups.StateTone, ups.BatteryText, ups.BatteryTone, ups.LoadText, ups.LoadDetail));
        var onBattery = Show(new UpsStatus { Timestamp = default, GridPresent = false });
        Assert.Equal(("On battery", ""), (onBattery.StateText, onBattery.LoadDetail)); // no estimate of the time left
    }

    [Fact]
    public void The_grid_its_voltage_and_what_is_drawn()
    {
        var ups = Show(Scene.Status(grid: true, input: 160, volts: 231.4));
        Assert.Equal(("231 V", Tone.Good, "Drawing 160 W"), (ups.GridText, ups.GridTone, ups.GridDetail));
        Assert.Equal(("195 V", Tone.Warning, "Low voltage · drawing 160 W"), Grid(Scene.Status(input: 160, volts: 195)));
        Assert.Equal(("256 V", Tone.Warning, "High voltage"), Grid(Scene.Status(volts: 256) with { AcInputW = null }));
        Assert.Equal(("121 V", Tone.Good, ""), Grid(Scene.Status(volts: 121) with { AcInputW = null })); // a 120 V grid
        Assert.Equal(("105 V", Tone.Warning, "Low voltage · drawing 0 W"), Grid(Scene.Status(volts: 105)));
        // Off the grid; a UPS that doesn't tell the voltage (or says 0 V); no reading.
        Assert.Equal(("Off", Tone.Warning, "On battery"), Grid(Scene.Status(grid: false, volts: 0)));
        Assert.Equal(("160 W", Tone.Good, "Drawn from the grid"), Grid(Scene.Status(input: 160)));
        Assert.Equal(("160 W", Tone.Good, "Drawn from the grid"), Grid(Scene.Status(input: 160, volts: 0)));
        Assert.Equal(("—", Tone.Neutral, ""), Grid(new UpsStatus { Timestamp = default }));
        Assert.Equal(("—", Tone.Neutral, ""), Grid(null));

        static (string, Tone, string) Grid(UpsStatus? status)
        {
            var ups = Show(status, error: status is null ? "No device is connected to it" : null);
            return (ups.GridText, ups.GridTone, ups.GridDetail);
        }
    }

    [Fact]
    public void Unreachable_says_why()
    {
        var failed = Show(Scene.Status(), error: "On DESKTOP-UPS: UPS unreachable");
        Assert.Equal(("Unreachable", Tone.Neutral, true), (failed.StateText, failed.StateTone, failed.HasReading));
        Assert.Equal("Through DESKTOP-UPS: On DESKTOP-UPS: UPS unreachable", failed.Source);

        var nobody = Show(null, error: "No device is connected to it", holder: null);
        Assert.Equal(("Unreachable", false, "No device is connected to it"), (nobody.StateText, nobody.HasReading, nobody.Source));
        nobody.NotHeard();
        Assert.Equal("Not heard", nobody.StateText);
    }
}

public sealed class CommandTests
{
    [Fact]
    public async Task A_command_runs_once_at_a_time_and_only_when_it_can()
    {
        var gate = new TaskCompletionSource();
        var runs = 0;
        var changed = 0;
        var command = Command.Async(async () =>
        {
            runs++;
            await gate.Task;
        });
        command.CanExecuteChanged += (_, _) => changed++;
        var first = command.ExecuteAsync();
        Assert.False(command.CanExecute(null));
        await command.ExecuteAsync(); // ignored while the first runs
        gate.SetResult();
        await first;
        Assert.Equal(1, runs);
        Assert.True(command.CanExecute(null));
        Assert.Equal(2, changed);

        var allowed = false;
        var guarded = new Command(() => runs++, () => allowed);
        guarded.Execute(null);
        Assert.Equal(1, runs);
        allowed = true;
        guarded.Execute(null);
        Assert.Equal(2, runs);
        Assert.True(new Command(() => { }).CanExecute(null));
        Assert.True(Command.Async(() => Task.CompletedTask).CanExecute(null));
    }

    [Fact]
    public void Meters_tone_by_how_full_they_are()
    {
        Assert.Equal(Tone.Good, MeterViewModel.ToneOf(79));
        Assert.Equal(Tone.Warning, MeterViewModel.ToneOf(80));
        Assert.Equal(Tone.Bad, MeterViewModel.ToneOf(90));
    }
}

public sealed class DesktopPlatformTests
{
    [Fact]
    public void Profiles_keep_their_own_settings()
    {
        Assert.Equal(Path.Combine("C:\\data", "HomelabCtl"), DesktopPlatform.FromArgs([], "C:\\data").SettingsFolder);
        Assert.Equal(Path.Combine("C:\\data", "HomelabCtl-test"), DesktopPlatform.FromArgs(["--profile", "test"], "C:\\data").SettingsFolder);
        Assert.Equal(Path.Combine("C:\\data", "HomelabCtl"), DesktopPlatform.FromArgs(["--profile"], "C:\\data").SettingsFolder);

        Environment.SetEnvironmentVariable(DesktopPlatform.ProfileVariable, "env");
        try
        {
            Assert.Equal(Path.Combine("C:\\data", "HomelabCtl-env"), DesktopPlatform.FromArgs([], "C:\\data").SettingsFolder);
        }
        finally
        {
            Environment.SetEnvironmentVariable(DesktopPlatform.ProfileVariable, null);
        }
        Assert.EndsWith("HomelabCtl", DesktopPlatform.FromArgs([]).SettingsFolder);
    }

    [Fact]
    public void Its_parts_are_this_pcs()
    {
        var platform = new DesktopPlatform("x");
        Assert.Equal(Environment.MachineName, platform.DeviceName);
        Assert.IsType<UdpWakeSender>(platform.WakeSender);
        using var agents = platform.AgentTransport();
        using var upses = platform.UpsTransport();
        Assert.IsType<HomelabCtl.Net.MulticastTransport>(agents);
        Assert.IsType<UpsTools.Core.Sharing.MulticastTransport>(upses);
    }
}

/// <summary>The paths the other tests don't take: nobody listening, the same UPS twice, widgets of what isn't heard.</summary>
public sealed class LessTravelledTests
{
    [Fact]
    public async Task A_mesh_and_a_service_nobody_listens_to_still_follow_the_mesh()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        var transport = new FakeUpsTransport();
        await using var mesh = new UpsMesh(Scene.UpsCode, transport, time);
        transport.Inject(new Announcement("x", "PC", 1, [new AnnouncedUps("k", "Desk", Scene.DeskUps, UpsRole.Wanting)])
            .Seal(SharingCode.DiscoveryKey(Scene.UpsCode), SharingCode.Fingerprint(Scene.UpsCode), time.GetUtcNow()), System.Net.IPAddress.Loopback);
        Assert.Single(mesh.Upses);
        time.Advance(TimeSpan.FromSeconds(18)); // never held, now not mentioned: forgotten
        Assert.Empty(mesh.Upses);

        var platform = new FakePlatform(Path.GetTempPath());
        await using var service = new UpsService(platform);
        await service.ApplyAsync(Scene.UpsCode);
        platform.UpsTransports[^1].Inject(new Announcement("x", "PC", 1, [new AnnouncedUps("k", "Desk", Scene.DeskUps, UpsRole.Wanting)])
            .Seal(SharingCode.DiscoveryKey(Scene.UpsCode), SharingCode.Fingerprint(Scene.UpsCode), DateTimeOffset.UtcNow), System.Net.IPAddress.Loopback);
        Assert.Single(service.Upses);
    }

    [Fact]
    public async Task The_same_ups_twice_shares_its_view_model_and_one_without_a_title_is_named_by_its_key()
    {
        await using var scene = new Scene();
        await scene.StartAsync();
        scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.UpsState, "bluetti-ble/AA", "Desk"));
        scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.UpsState, "bluetti-ble/AA", "Desk"));
        var widgets = scene.ViewModel.Dashboard.Sections[0].Widgets.Cast<UpsStateWidget>().ToList();
        Assert.Same(widgets[0].Ups, widgets[1].Ups);

        scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.UpsState, "ecoflow-ble/BB"));
        Assert.Equal("ecoflow-ble/BB", ((UpsStateWidget)scene.ViewModel.Dashboard.Sections[0].Widgets[^1]).Ups.Title);

        // The mesh says something, but not about these: they show as not heard.
        await scene.Ups.ApplyAsync(Scene.UpsCode);
        scene.ShareUps(Scene.Status());
        Assert.Equal("Not heard", widgets[0].Ups.StateText);
    }

    [Fact]
    public void A_ups_on_the_grid_that_reports_no_power_says_none()
    {
        var ups = new UpsViewModel("k", "Desk");
        ups.Update(new UpsReading("k", "Desk", "PC", new UpsStatus { Timestamp = default, GridPresent = true }, null, null));
        Assert.Equal(("On grid", "—", ""), (ups.StateText, ups.LoadText, ups.LoadDetail));
    }
}

/// <summary>What only a precise order of events reaches, made to happen in that order.</summary>
public sealed class OrderedEventTests
{
    [Fact]
    public async Task A_reading_that_comes_after_its_device_let_go_is_dropped()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        var transport = new FakeUpsTransport();
        var connection = new LateConnection();
        await using var mesh = new UpsMesh(Scene.UpsCode, transport, time, (_, _, _, _) => connection);
        byte[] Announce(bool bye) => new Announcement("x", "PC", 1, [new AnnouncedUps("k", "Desk", Scene.DeskUps, UpsRole.Holding)], Bye: bye)
            .Seal(SharingCode.DiscoveryKey(Scene.UpsCode), SharingCode.Fingerprint(Scene.UpsCode), time.GetUtcNow());

        transport.Inject(Announce(bye: false), System.Net.IPAddress.Loopback);
        await connection.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        transport.Inject(Announce(bye: true), System.Net.IPAddress.Loopback); // lets go: the loop is cancelled mid-read
        connection.Gate.SetResult(); // the read it was in comes back anyway
        await connection.Done.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var reading = mesh.Find("k")!;
        Assert.Null(reading.Status); // not taken: nobody holds it now
        Assert.Equal("Its device stopped sharing it", reading.Error);
    }

    [Fact]
    public async Task Waking_is_offered_only_to_a_device_that_is_off()
    {
        await using var scene = new Scene();
        await scene.StartAsync();
        var device = await scene.RegisterAsync(scene.Agent("pc", "PC", DeviceKind.Pc));
        var offered = new Dictionary<DeviceState, bool>();
        foreach (var state in Enum.GetValues<DeviceState>())
        {
            device.Update(new DeviceSnapshot(state));
            offered[state] = device.CanWake;
        }
        Assert.Equal([DeviceState.Offline], offered.Where(o => o.Value).Select(o => o.Key));
    }

    /// <summary>A connection whose first read comes back only when the test says, whatever its cancellation says.</summary>
    private sealed class LateConnection : IUpsConnection
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _reads;

        public async Task<UpsStatus> ReadAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _reads) == 1)
            {
                Reading.SetResult();
                await Gate.Task;
                return Scene.Status();
            }
            Done.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }

        public Task ResetAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
