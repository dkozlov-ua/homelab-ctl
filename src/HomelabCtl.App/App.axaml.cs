using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using HomelabCtl.App.Services;
using HomelabCtl.App.ViewModels;
using HomelabCtl.App.Views;
using HomelabCtl.Monitoring;
using HomelabCtl.Settings;
using HomelabCtl.Updates;

namespace HomelabCtl.App;

/// <summary>
/// The app, the same on Windows and Android: the head (src/HomelabCtl.Desktop, src/HomelabCtl.Android) sets
/// <see cref="Platform"/> and starts it; it makes the controller and the view models, and shows them in a window
/// (Windows) or in the activity's view (Android).
/// </summary>
public partial class App : Application
{
    /// <summary>The device the app runs on; set by the head before Avalonia starts.</summary>
    public static IPlatform? Platform { get; set; }

    public MainViewModel? ViewModel { get; private set; }

    private MainView? _view;
    private MainWindow? _window;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Show(Platform ?? throw new InvalidOperationException("App.Platform must be set before the app starts"), ApplicationLifetime);
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Makes the view models, shows them as the lifetime wants (a window, or the activity's view), and starts.</summary>
    internal void Show(IPlatform platform, IApplicationLifetime? lifetime)
    {
        var viewModel = Create(platform, new TopLevelClipboard(() => _window ?? TopLevel.GetTopLevel(_view)), action => Dispatcher.UIThread.Post(action));
        ViewModel = viewModel;

        if (lifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _window = new MainWindow { DataContext = viewModel };
            desktop.MainWindow = _window;
            desktop.ShutdownRequested += (_, _) => Stop(viewModel);
        }
        else if (lifetime is IActivityApplicationLifetime activity)
        {
            activity.MainViewFactory = () => _view = new MainView { DataContext = viewModel };
        }

        _ = viewModel.StartAsync();
    }

    /// <summary>
    /// Stops the controller and the UPS mesh as the app closes, waiting up to 5 s (false: they took longer). It is
    /// called on the UI thread, which waits for it, so they stop on the thread pool: each await of theirs would
    /// otherwise wait for the UI thread, until the 5 s ran out. Windows' setup gives up on an app that takes as long to
    /// close, and an update rolls back.
    /// </summary>
    internal static bool Stop(MainViewModel viewModel) => Task.Run(() => viewModel.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(5));

    /// <summary>The view models over a controller for this device.</summary>
    internal static MainViewModel Create(IPlatform platform, IClipboardText clipboard, Action<Action> post)
    {
        var homelab = new Homelab(new SettingsStore(platform.SettingsFolder), platform.AgentTransport, platform.WakeSender, from: platform.DeviceName);
        var releases = new Releases(product: "HomelabCtl", version: UpdateViewModel.CurrentVersion.ToString(3));
        return new MainViewModel(homelab, new UpsService(platform), clipboard, new UpdateViewModel(releases, platform), post);
    }
}
