using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using HomelabCtl.App.Tests.Support;
using HomelabCtl.App.Views;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;
using HomelabCtl.Tests.Support;
using UpsTools.Core.Sharing;

namespace HomelabCtl.App.Tests;

/// <summary>
/// The screens as they look, drawn headless into TestResults\screens: to look at after a change to the views (and
/// where the README's screenshots come from). They check only that each screen draws.
/// </summary>
public sealed class ScreenshotTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "TestResults", "screens");

    internal static async Task<Scene> HomelabAsync()
    {
        var scene = new Scene(action => Dispatcher.UIThread.Post(action));
        await scene.StartAsync();
        var nas = scene.Agent("nas", "NAS61BEFB", DeviceKind.Nas);
        nas.Vitals = () => new Vitals
        {
            Timestamp = DateTimeOffset.Now,
            Uptime = TimeSpan.FromHours(77.5),
            CpuPercent = 34,
            MemoryTotalBytes = 4_073_000_000,
            MemoryUsedBytes = 2_077_000_000,
            Volumes = [new VolumeUsage("Volume 1", 1_600_000_000_000, 438_000_000_000), new VolumeUsage("Volume 2", 9_700_000_000_000, 850_000_000_000)],
            Temperatures = [new Temperature("CPU", 45), new Temperature("GPU", 40.6), new Temperature("Disk 1", 35)],
            Fans = [new FanSpeed("Fan", 1460)],
            Networks = [new NetworkTraffic("eth0", 39_000_000, 512_500)],
            Disks = [new DiskHealth("Disk 1", "GOOD", true), new DiskHealth("Disk 2", "GOOD", true), new DiskHealth("Disk 3", "GOOD", true)],
            Arrays = [new RaidArray("md1", "Volume 1", "raid1", 2, 0, "idle", null), new RaidArray("md2", "Volume 2", "raid1", 1, 0, "idle", null)],
        };
        await scene.RegisterAsync(nas);

        // A PC that is off: registered earlier (here: its settings pasted, with the widgets of before 0.2), not heard since.
        var settings = scene.Homelab.Settings;
        scene.Homelab.Import(SettingsStore.Export(settings with
        {
            Devices = [.. settings.Devices, new DeviceSettings("pc", "DESKTOP-0MK07NF", DeviceKind.Pc, "BC:FC:E7:62:D6:E3", Os: "Windows 11 Pro 25H2",
                Actions: [PowerAction.Shutdown, PowerAction.Restart, PowerAction.Sleep, PowerAction.Hibernate])],
            Widgets = [.. settings.Widgets, new WidgetSettings("pc-status", WidgetKind.DeviceStatus, "pc"), new WidgetSettings("pc-controls", WidgetKind.DeviceControls, "pc")],
        }));
        await scene.Homelab.Monitor("nas")!.PollAsync();
        await scene.Homelab.Monitor("pc")!.PollAsync();

        scene.ViewModel.Settings.UpsCode = Scene.UpsCode;
        await scene.ViewModel.Settings.ApplyUpsCodeCommand.ExecuteAsync();
        scene.ShareUps(Scene.Status(grid: false, battery: 64, load: 180));
        await UntilAsync(() => scene.Ups.Find(SharingHub.KeyOf(Scene.DeskUps))?.Status is not null);
        var ups = scene.Homelab.AddGroup("UPS");
        foreach (var widget in Dashboard.UpsWidgets(SharingHub.KeyOf(Scene.DeskUps), "Desk", () => "")) scene.Homelab.AddWidget(widget, ups.Id);
        scene.Homelab.AddWidget(new WidgetSettings("", WidgetKind.UpsGrid, SharingHub.KeyOf(Scene.DeskUps), "Desk"), ups.Id);
        scene.Agent("new", "MEDIA-PC", DeviceKind.Pc);
        Dispatcher.UIThread.RunJobs();
        return scene;
    }

    /// <summary>
    /// The app as Android shows it, on a Galaxy S22 held upright (360 × 780): its view, in no window of the app's
    /// own (whose least width is a PC's).
    /// </summary>
    internal static Window Phone(Scene scene)
    {
        var window = new Window { Content = new MainView { DataContext = scene.ViewModel }, Width = 360, Height = 780 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return window;
    }

    /// <summary>Waits for something another thread does, letting the dispatcher run meanwhile.</summary>
    internal static async Task UntilAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Timed out");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    internal static string Capture(Window window, string name)
    {
        Directory.CreateDirectory(Folder);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing drawn");
        var path = Path.GetFullPath(Path.Combine(Folder, $"{name}.png"));
        frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        return path;
    }

    [AvaloniaFact]
    public async Task Every_screen_draws()
    {
        await using var scene = await HomelabAsync();
        var window = new MainWindow { DataContext = scene.ViewModel, Width = 1180, Height = 860 };
        window.Show();
        Assert.True(File.Exists(Capture(window, "dashboard")));
        window.Height = 1500; // all of it, unscrolled
        Assert.True(File.Exists(Capture(window, "dashboard-full")));
        window.Width = 1070; // the narrowest cells: six columns just fit
        Assert.True(File.Exists(Capture(window, "dashboard-narrow")));
        (window.Width, window.Height) = (1180, 860);

        scene.ViewModel.Dashboard.IsEditing = true;
        scene.ViewModel.Dashboard.Select(scene.ViewModel.Dashboard.Sections[0].Widgets[1]);
        scene.ViewModel.Dashboard.SubtitleShown = false; // its second line hidden
        Assert.True(File.Exists(Capture(window, "dashboard-editing")));
        scene.ViewModel.Dashboard.IsEditing = false;

        scene.ViewModel.SelectedTab = 1;
        Assert.True(File.Exists(Capture(window, "devices")));
        scene.ViewModel.SelectedTab = 2;
        Assert.True(File.Exists(Capture(window, "settings")));

        scene.ViewModel.SelectedTab = 0;
        var confirm = scene.Device("nas").Button(PowerAction.Shutdown).Command.ExecuteAsync();
        Assert.True(File.Exists(Capture(window, "confirmation")));
        scene.ViewModel.Confirmation!.CancelCommand.Execute(null);
        await confirm;

        // The PC's buttons half a row high: two in each cell.
        (window.Width, window.Height, scene.ViewModel.SelectedTab) = (1180, 1500, 0);
        foreach (var button in Dashboard.All(scene.Homelab.Settings.Widgets).Where(w => w is { Target: "pc", IsButton: true }).ToList())
            scene.Homelab.ResizeWidget(button.Id, 1, WidgetSettings.HalfHeight);
        Assert.True(File.Exists(Capture(window, "dashboard-half-buttons")));
        scene.ViewModel.Dashboard.IsEditing = true;
        scene.ViewModel.Dashboard.Select(scene.ViewModel.Dashboard.Sections[1].Widgets.First(w => w.IsHalf));
        Assert.True(File.Exists(Capture(window, "dashboard-half-buttons-editing")));
        scene.ViewModel.Dashboard.IsEditing = false;
        window.Close();

        // A Galaxy S22 held upright: two columns; while editing, the dashboard keeps the screen, the picked widget's
        // bar is small under it, and adding is a dialog.
        var phone = Phone(scene);
        var dashboard = scene.ViewModel.Dashboard;
        Assert.True(File.Exists(Capture(phone, "phone")));
        dashboard.IsEditing = true;
        Assert.True(File.Exists(Capture(phone, "phone-editing")));
        dashboard.Pick(dashboard.Sections[0].Widgets[1]);
        Assert.True(File.Exists(Capture(phone, "phone-editing-picked")));
        dashboard.ShowsMore = true;
        Assert.True(File.Exists(Capture(phone, "phone-editing-more")));
        dashboard.OpenAddWidgetCommand.Execute(null);
        Assert.True(File.Exists(Capture(phone, "phone-adding")));
        dashboard.IsEditing = false;
        scene.ViewModel.SelectedTab = 1;
        Assert.True(File.Exists(Capture(phone, "phone-devices")));
        scene.ViewModel.SelectedTab = 2;
        Assert.True(File.Exists(Capture(phone, "phone-settings")));
        phone.Height = 1500; // all of it, unscrolled
        Assert.True(File.Exists(Capture(phone, "phone-settings-full")));
        (phone.Height, scene.ViewModel.SelectedTab) = (780, 0);
        var asking = scene.Device("nas").Button(PowerAction.Shutdown).Command.ExecuteAsync();
        Assert.True(File.Exists(Capture(phone, "phone-confirmation")));
        scene.ViewModel.Confirmation!.CancelCommand.Execute(null);
        await asking;
        phone.Close();
    }
}
