using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HomelabCtl.App.Services;
using HomelabCtl.App.Tests.Support;
using HomelabCtl.App.ViewModels;
using HomelabCtl.App.Views;
using HomelabCtl.Protocol;

namespace HomelabCtl.App.Tests;

/// <summary>
/// An application lifetime faked for any interface (they differ between platforms): property sets and event
/// handlers are recorded, the rest answers default.
/// </summary>
public class LifetimeProxy : DispatchProxy
{
    public Dictionary<string, object?> Set { get; } = [];
    public Dictionary<string, Delegate> Handlers { get; } = [];

    public static (T Lifetime, LifetimeProxy Proxy) Create<T>() where T : class
    {
        var lifetime = Create<T, LifetimeProxy>();
        return (lifetime, (LifetimeProxy)(object)lifetime);
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var name = method!.Name;
        if (name.StartsWith("set_", StringComparison.Ordinal)) Set[name[4..]] = args![0];
        else if (name.StartsWith("add_", StringComparison.Ordinal)) Handlers[name[4..]] = (Delegate)args![0]!;
        else if (name.StartsWith("get_", StringComparison.Ordinal)) return Set.GetValueOrDefault(name[4..]);
        return method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
    }
}

public sealed class AppTests
{
    [AvaloniaFact]
    public void On_windows_the_app_opens_a_window_and_stops_cleanly()
    {
        var app = (App)Application.Current!;
        var (lifetime, proxy) = LifetimeProxy.Create<IClassicDesktopStyleApplicationLifetime>();
        app.Show(new FakePlatform(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hlc-app-tests", "desktop")), lifetime);

        var window = Assert.IsType<MainWindow>(proxy.Set["MainWindow"]);
        Assert.Same(app.ViewModel, window.DataContext);
        ((EventHandler<ShutdownRequestedEventArgs>)proxy.Handlers["ShutdownRequested"]).Invoke(lifetime, new ShutdownRequestedEventArgs());
    }

    [AvaloniaFact]
    public async Task On_android_the_activity_asks_for_the_view_and_its_clipboard_is_the_views()
    {
        var app = (App)Application.Current!;
        var lifetime = (IApplicationLifetime)typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), 2, Type.EmptyTypes)!
            .MakeGenericMethod(typeof(IApplicationLifetime).Assembly.GetType("Avalonia.Controls.ApplicationLifetimes.IActivityApplicationLifetime")
                ?? typeof(Control).Assembly.GetTypes().Single(t => t.Name == "IActivityApplicationLifetime"), typeof(LifetimeProxy))
            .Invoke(null, null)!;
        app.Show(new FakePlatform(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hlc-app-tests", "android")), lifetime);

        var factory = (Func<Control>)((LifetimeProxy)(object)lifetime).Set["MainViewFactory"]!;
        var view = Assert.IsType<MainView>(factory());
        var window = new Window { Content = view };
        window.Show();
        await app.ViewModel!.Settings.CopySettingsCommand.ExecuteAsync();
        Assert.StartsWith("Copied", app.ViewModel.Settings.TransferMessage);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_a_platform_it_says_so()
    {
        var app = (App)Application.Current!;
        var platform = App.Platform;
        App.Platform = null;
        try
        {
            Assert.Throws<InvalidOperationException>(app.OnFrameworkInitializationCompleted);
        }
        finally
        {
            App.Platform = platform;
        }
    }

    [AvaloniaFact]
    public async Task The_clipboard_is_the_windows_or_none()
    {
        var window = new Window();
        window.Show();
        var clipboard = new TopLevelClipboard(() => window);
        await clipboard.SetTextAsync("7KQ2-M9XD-4FTB-R1WE");
        Assert.Equal("7KQ2-M9XD-4FTB-R1WE", await clipboard.GetTextAsync());

        var none = new TopLevelClipboard(() => null);
        await none.SetTextAsync("lost");
        Assert.Null(await none.GetTextAsync());
        window.Close();
    }

    [AvaloniaFact]
    public void Tones_become_style_classes()
    {
        var dot = new Ellipse();
        Toned.SetTone(dot, Tone.Bad);
        Assert.Equal(Tone.Bad, Toned.GetTone(dot));
        Assert.Contains("bad", dot.Classes);
        Toned.SetTone(dot, Tone.Good);
        Assert.Contains("good", dot.Classes);
        Assert.DoesNotContain("bad", dot.Classes);
    }
}

/// <summary>The dashboard as a user works it: columns that fit, and widgets dragged by their handle.</summary>
public sealed class DashboardViewTests
{
    [AvaloniaFact]
    public void As_many_columns_as_fit()
    {
        Assert.Equal(400, DashboardView.ItemWidth(400));
        Assert.Equal(350, DashboardView.ItemWidth(700));
        Assert.Equal(333, DashboardView.ItemWidth(1000));
        Assert.Equal(200, DashboardView.ItemWidth(200)); // narrower than a widget: one, as wide as there is
        new DashboardView().Fit(800); // not shown yet: no panel to fit
    }

    [AvaloniaFact]
    public async Task A_widget_dragged_by_its_handle_moves_and_stays_where_it_is_dropped()
    {
        await using var scene = await ScreenshotTests.HomelabAsync();
        var window = new MainWindow { DataContext = scene.ViewModel, Width = 1180, Height = 860 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var dashboard = scene.ViewModel.Dashboard;
        var view = window.GetVisualDescendants().OfType<DashboardView>().Single();
        var list = view.FindControl<ItemsControl>("WidgetList")!;
        var first = dashboard.Widgets[0];

        Point Center(Visual visual) => visual.TranslatePoint(new Point(visual.Bounds.Width / 2, visual.Bounds.Height / 2), window)!.Value;
        Border Handle(int index) => list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("handle"));

        // Not editing: no handles, pressing does nothing.
        window.MouseDown(Center(list.ContainerFromIndex(0)!), MouseButton.Left);
        window.MouseMove(Center(list.ContainerFromIndex(2)!));
        window.MouseUp(Center(list.ContainerFromIndex(2)!), MouseButton.Left);
        Assert.Same(first, dashboard.Widgets[0]);

        dashboard.IsEditing = true;
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        // Pressed elsewhere on a widget than its handle: no drag.
        window.MouseDown(Center(list.ContainerFromIndex(0)!) + new Point(0, 60), MouseButton.Left);
        window.MouseUp(Center(list.ContainerFromIndex(0)!) + new Point(0, 60), MouseButton.Left);
        Assert.Same(first, dashboard.Widgets[0]);

        // By the handle: it follows the pointer, between widgets it stays, and it is saved where it is dropped.
        window.MouseDown(Center(Handle(0)), MouseButton.Left);
        var card = list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("card"));
        Assert.Contains("dragging", card.Classes);
        window.MouseMove(Center(list.ContainerFromIndex(2)!));
        Assert.Same(first, dashboard.Widgets[2]);
        window.MouseMove(new Point(1170, 850)); // nowhere near a widget
        Assert.Same(first, dashboard.Widgets[2]);
        Assert.NotEqual(first.Id, scene.Homelab.Settings.Widgets[2].Id); // not saved while dragging
        window.MouseUp(new Point(1170, 850), MouseButton.Left);
        Assert.DoesNotContain("dragging", card.Classes);
        Assert.Equal(first.Id, scene.Homelab.Settings.Widgets[2].Id);

        // Moving and releasing without a drag change nothing.
        window.MouseMove(Center(list.ContainerFromIndex(0)!));
        window.MouseUp(Center(list.ContainerFromIndex(0)!), MouseButton.Left);
        Assert.Same(first, dashboard.Widgets[2]);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_window_follows_the_view_model()
    {
        await using var scene = await ScreenshotTests.HomelabAsync();
        var window = new MainWindow { DataContext = scene.ViewModel, Width = 900, Height = 700 };
        window.Show();
        var overlay = window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "ConfirmationOverlay");
        Assert.False(overlay.IsVisible);
        var asking = scene.ViewModel.ConfirmAsync("Sure?", "Really.", "Yes");
        Dispatcher.UIThread.RunJobs();
        Assert.True(overlay.IsVisible);
        scene.ViewModel.Confirmation!.ConfirmCommand.Execute(null);
        Assert.True(await asking);
        Dispatcher.UIThread.RunJobs();
        Assert.False(overlay.IsVisible);
        window.Close();
        _ = (INotifyPropertyChanged)scene.ViewModel;
        _ = PowerAction.Shutdown;
    }
}
