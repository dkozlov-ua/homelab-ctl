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
        };
        var device = await _scene.RegisterAsync(_nas);

        Assert.Equal(("Online", Tone.Good, true, false), (device.StateText, device.StateTone, device.IsOn, device.IsBusy));
        Assert.Equal("QTS 5.2.11 · up 1 d 6 h", device.Detail);
        Assert.True(device.HasCpu);
        Assert.Equal(("96 %", Tone.Bad), (device.Cpu.Text, device.Cpu.Tone));
        Assert.True(device.HasMemory);
        Assert.Equal(Tone.Warning, device.Memory.Tone);
        Assert.Contains("of 3.7 GB", device.Memory.Text);
        Assert.Equal([("Volume 1", Tone.Bad), ("Volume 2", Tone.Good)], device.Volumes.Select(v => (v.Name, v.Tone)));
        Assert.Equal(("CPU 45 °C", true), (device.Temperatures, device.HasTemperatures));
        Assert.Equal(("Fan 1460 RPM", true), (device.Fans, device.HasFans));
        Assert.Equal(("NAS", true), (device.KindText, device.IsNas));
        Assert.Equal("24:5E:BE:61:BE:FB", device.MacText);
        Assert.Equal("127.0.0.1", device.AddressText);
        Assert.False(device.CanWake);

        // Fewer volumes, no CPU, no memory, no temperatures: what isn't reported isn't shown.
        _nas.Vitals = () => new Vitals { Timestamp = DateTimeOffset.Now, Volumes = [new VolumeUsage("Volume 1", 1000, 900)] };
        await _scene.Homelab.Monitor("nas")!.PollAsync();
        Assert.Equal((false, false, false, false), (device.HasCpu, device.HasMemory, device.HasTemperatures, device.HasFans));
        Assert.Single(device.Volumes);
        Assert.Equal("QTS 5.2.11 · up 0 m", device.Detail);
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
        Assert.Equal(["Shut down", "Restart", "Sleep", "Hibernate"], device.PowerButtons.Select(b => b.Label));

        var shutdown = device.PowerButtons[0].Command.ExecuteAsync();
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
        Assert.False(device.PowerButtons[0].Command.CanExecute(null)); // no longer on
    }

    [Fact]
    public async Task Cancelling_does_nothing_and_each_action_says_what_it_does()
    {
        var pc = await _scene.RegisterAsync(_pc);
        var nas = await _scene.RegisterAsync(_nas);

        async Task<ConfirmationViewModel> Ask(DeviceViewModel device, int button)
        {
            var asking = device.PowerButtons[button].Command.ExecuteAsync();
            var question = Main.Confirmation!;
            question.CancelCommand.Execute(null);
            await asking;
            return question;
        }

        var restart = await Ask(pc, 1);
        Assert.Contains("back in a minute or two", restart.Message);
        var sleep = await Ask(pc, 2);
        Assert.Contains("goes to sleep", sleep.Message);
        Assert.False(sleep.HasOption); // sleep closes nothing
        var hibernate = await Ask(pc, 3);
        Assert.Contains("goes to hibernation", hibernate.Message);
        Assert.True(hibernate.HasOption);
        var nasShutdown = await Ask(nas, 0);
        Assert.Contains("its shares and services stop", nasShutdown.Message);
        Assert.False(nasShutdown.HasOption);
        Assert.Empty(_pc.PowerCalls);
        Assert.Empty(_nas.PowerCalls);
    }

    [Fact]
    public async Task What_the_agent_refuses_is_said()
    {
        var device = await _scene.RegisterAsync(_nas);
        // The agent says it can't (its actions changed since): the app says so.
        _nas.Info = _nas.Info with { Actions = [PowerAction.Restart] };
        var shutdown = device.PowerButtons[0].Command.ExecuteAsync();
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

/// <summary>The dashboard: its widgets, and adding, removing and moving them.</summary>
public sealed class DashboardViewModelTests : IAsyncLifetime
{
    private readonly Scene _scene = new();

    public async ValueTask InitializeAsync() => await _scene.StartAsync();

    public ValueTask DisposeAsync() => _scene.DisposeAsync();

    private DashboardViewModel Dashboard => _scene.ViewModel.Dashboard;

    [Fact]
    public async Task A_registered_device_brings_its_two_widgets()
    {
        Assert.True(Dashboard.IsEmpty);
        await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        Assert.False(Dashboard.IsEmpty);
        Assert.Equal(["Status", "Controls"], Dashboard.Widgets.Select(w => w.KindText));
        Assert.IsType<DeviceStatusWidget>(Dashboard.Widgets[0]);
        Assert.Same(((DeviceStatusWidget)Dashboard.Widgets[0]).Device, ((DeviceControlsWidget)Dashboard.Widgets[1]).Device);
    }

    [Fact]
    public async Task Adding_picks_a_kind_and_what_it_is_about()
    {
        Dashboard.IsEditing = true;
        Assert.Empty(Dashboard.Targets);
        Assert.Equal("No device yet: add one on the Devices tab", Dashboard.TargetsHint);
        Assert.False(Dashboard.AddCommand.CanExecute(null));

        await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        Assert.Equal("NAS", Dashboard.SelectedTarget!.Label);
        Assert.Equal("", Dashboard.TargetsHint);
        Dashboard.AddCommand.Execute(null);
        Assert.Equal(3, Dashboard.Widgets.Count);

        Dashboard.SelectedKind = Dashboard.Kinds[2]; // UPS
        Assert.Equal("No UPS heard: set the UPS Tools sharing code in Settings", Dashboard.TargetsHint);

        _scene.ViewModel.Settings.UpsCode = Scene.UpsCode;
        await _scene.ViewModel.Settings.ApplyUpsCodeCommand.ExecuteAsync();
        _scene.ShareUps(Scene.Status());
        Assert.Equal("Desk", Dashboard.SelectedTarget!.Label); // the mesh changed while editing: the list follows
        Dashboard.AddCommand.Execute(null);
        var ups = Assert.IsType<UpsWidget>(Dashboard.Widgets[^1]);
        Assert.Equal(("UPS", "Desk"), (ups.KindText, ups.Ups.Title));

        // The choice stays while the list is refreshed.
        Dashboard.RefreshTargets();
        Assert.Equal("Desk", Dashboard.SelectedTarget!.Label);
        Dashboard.EditCommand.Execute(null);
        Assert.False(Dashboard.IsEditing);
        Dashboard.IsEditing = false;
    }

    [Fact]
    public async Task Widgets_move_and_go()
    {
        await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        await _scene.RegisterAsync(_scene.Agent("pc", "PC", DeviceKind.Pc));
        static string Name(WidgetViewModel w) => w is DeviceStatusWidget s ? s.Device.Name : ((DeviceControlsWidget)w).Device.Name;
        string[] Order() => [.. Dashboard.Widgets.Select(w => $"{Name(w)} {w.KindText}")];
        Assert.Equal(["NAS Status", "NAS Controls", "PC Status", "PC Controls"], Order());

        var first = Dashboard.Widgets[0];
        Assert.False(first.MoveUpCommand.CanExecute(null));
        Assert.True(first.MoveDownCommand.CanExecute(null));
        first.MoveDownCommand.Execute(null);
        Assert.Equal(["NAS Controls", "NAS Status", "PC Status", "PC Controls"], Order());
        Assert.False(Dashboard.Widgets[^1].MoveDownCommand.CanExecute(null));
        first.MoveUpCommand.Execute(null);
        Assert.Equal("NAS Status", Order()[0]);

        // Dragged: shown at once, saved when dropped.
        Dashboard.MoveTo(first, 99);
        Assert.Equal("NAS Status", Order()[^1]);
        Assert.Equal(first.Id, _scene.Homelab.Settings.Widgets[0].Id); // not saved yet
        Dashboard.MoveTo(first, 3); // where it is
        Dashboard.Commit(first);
        Assert.Equal(first.Id, _scene.Homelab.Settings.Widgets[^1].Id);
        Dashboard.MoveTo(new UpsWidget("gone", new UpsViewModel("k", "t"), Dashboard), 0); // not on the dashboard

        first.RemoveCommand.Execute(null);
        Assert.Equal(3, Dashboard.Widgets.Count);
        Assert.DoesNotContain(first, Dashboard.Widgets);
    }

    [Fact]
    public async Task A_forgotten_device_takes_its_widgets_and_a_ups_widget_outlives_its_ups()
    {
        var device = await _scene.RegisterAsync(_scene.Agent("nas", "NAS", DeviceKind.Nas));
        _scene.Homelab.AddWidget(WidgetKind.Ups, "bluetti-ble/AA", "Old UPS");
        var ups = Assert.IsType<UpsWidget>(Dashboard.Widgets[^1]);
        Assert.Equal(("Old UPS", "Not heard"), (ups.Ups.Title, ups.Ups.StateText));

        var forget = _scene.ViewModel.Devices.Registered[0].ForgetCommand.ExecuteAsync();
        _scene.ViewModel.Confirmation!.ConfirmCommand.Execute(null);
        await forget;
        Assert.Same(ups, Assert.Single(Dashboard.Widgets));

        // A widget whose device isn't registered (e.g. pasted settings, hand-edited) is left out, not shown broken.
        var settings = SettingsStore.Export(_scene.Homelab.Settings with
        {
            Widgets = [.. _scene.Homelab.Settings.Widgets, new WidgetSettings("ghost", WidgetKind.DeviceStatus, "nobody")],
        });
        Assert.Single(SettingsStore.Import(settings).Widgets);
        Assert.Null(device.Error);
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
        Assert.Contains("1 device and 2 widgets", phone.ViewModel.Confirmation!.Message);
        phone.ViewModel.Confirmation.CancelCommand.Execute(null);
        await paste;
        Assert.Empty(phone.Homelab.Settings.Devices);

        paste = settings.PasteSettingsCommand.ExecuteAsync();
        phone.ViewModel.Confirmation!.ConfirmCommand.Execute(null);
        await paste;
        Assert.Equal("Settings replaced", settings.TransferMessage);
        Assert.Single(phone.ViewModel.Devices.Registered);
        Assert.Equal(2, phone.ViewModel.Dashboard.Widgets.Count);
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
    public async Task A_ups_widget_follows_the_mesh()
    {
        await using var scene = new Scene();
        await scene.StartAsync();
        scene.Homelab.SetUpsSharingCode(Scene.UpsCode);
        await scene.Ups.ApplyAsync(Scene.UpsCode);
        scene.ShareUps(Scene.Status(grid: false, battery: 15, load: 200));
        scene.Homelab.AddWidget(WidgetKind.Ups, SharingHub.KeyOf(Scene.DeskUps), "Desk");
        var ups = ((UpsWidget)scene.ViewModel.Dashboard.Widgets[0]).Ups;
        await HomelabCtl.Tests.Support.Wait.UntilAsync(() => ups.HasReading, "the reading");
        Assert.Equal(("On battery", Tone.Warning, "15 %", Tone.Bad), (ups.StateText, ups.StateTone, ups.BatteryText, ups.BatteryTone));
        Assert.Contains("left", ups.Detail);

        // The device holding it stops: still mentioned, not read.
        scene.AnnounceUps(UpsRole.Holding, bye: true);
        Assert.Equal("Unreachable", ups.StateText);
        Assert.Equal("Its device stopped sharing it", ups.Source);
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
        Assert.Equal("Load 100 W · charging 60 W", ups.Detail);
        Assert.StartsWith("Read through DESKTOP-UPS at ", ups.Source);
    }

    [Fact]
    public void On_battery_idle_or_loaded()
    {
        Assert.Equal("Load 120 W · about 7 h 25 m left", Show(Scene.Status(grid: false, battery: 87, load: 120)).Detail);
        Assert.Equal("Load 2 W", Show(Scene.Status(grid: false, battery: 87, load: 2)).Detail); // idle: no estimate
        Assert.Equal(Tone.Warning, Show(Scene.Status(grid: false, battery: 50)).BatteryTone);
        Assert.Equal("Read through DESKTOP-UPS", Show(Scene.Status()).Source);
    }

    [Fact]
    public void Without_a_grid_reading_or_a_charge_or_a_load()
    {
        var ups = Show(new UpsStatus { Timestamp = default });
        Assert.Equal(("Online", Tone.Good, "—", Tone.Neutral, ""), (ups.StateText, ups.StateTone, ups.BatteryText, ups.BatteryTone, ups.Detail));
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
        scene.Homelab.AddWidget(WidgetKind.Ups, "bluetti-ble/AA", "Desk");
        scene.Homelab.AddWidget(WidgetKind.Ups, "bluetti-ble/AA", "Desk");
        var widgets = scene.ViewModel.Dashboard.Widgets.Cast<UpsWidget>().ToList();
        Assert.Same(widgets[0].Ups, widgets[1].Ups);

        scene.Homelab.AddWidget(WidgetKind.Ups, "ecoflow-ble/BB");
        Assert.Equal("ecoflow-ble/BB", ((UpsWidget)scene.ViewModel.Dashboard.Widgets[^1]).Ups.Title);

        // The mesh says something, but not about these: they show as not heard.
        await scene.Ups.ApplyAsync(Scene.UpsCode);
        scene.ShareUps(Scene.Status());
        Assert.Equal("Not heard", widgets[0].Ups.StateText);

        // Picking the kind already picked changes nothing.
        var dashboard = scene.ViewModel.Dashboard;
        dashboard.SelectedKind = dashboard.Kinds[0];
        Assert.Same(dashboard.Kinds[0], dashboard.SelectedKind);
    }

    [Fact]
    public void A_ups_on_the_grid_that_reports_no_power_says_none()
    {
        var ups = new UpsViewModel("k", "Desk");
        ups.Update(new UpsReading("k", "Desk", "PC", new UpsStatus { Timestamp = default, GridPresent = true }, null, null));
        Assert.Equal(("On grid", ""), (ups.StateText, ups.Detail));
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
