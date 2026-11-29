using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    public async Task Closing_stops_the_controller_and_the_UPS_mesh_at_once_though_they_were_started_on_the_UI_thread()
    {
        // A device polled and a UPS read through the mesh, all started here, on the UI thread, as the app starts them.
        await using var scene = await ScreenshotTests.HomelabAsync();
        await ScreenshotTests.UntilAsync(() => scene.ViewModel.Dashboard.Sections.SelectMany(s => s.Widgets).OfType<UpsBatteryWidget>().Single().Ups.HasReading);

        // The UI thread waits for them (as when the window closes): they don't wait for it.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(App.Stop(scene.ViewModel));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"stopping took {clock.Elapsed}");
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

/// <summary>The dashboard as a user works it: a grid of columns that fit, and widgets picked, dragged and resized.</summary>
public sealed class DashboardViewTests
{
    [AvaloniaFact]
    public void As_many_columns_as_fit_and_each_widget_at_the_first_place_after_the_previous_where_it_fits()
    {
        Assert.Equal((1, 1, 2, 6), (TilePanel.ColumnsIn(100), TilePanel.ColumnsIn(170), TilePanel.ColumnsIn(400), TilePanel.ColumnsIn(1180)));
        Assert.Equal([(0, 0, 2, 1), (2, 0, 1, 1), (3, 0, 1, 1), (0, 1, 4, 1), (0, 2, 1, 2), (1, 2, 1, 1), (0, 4, 4, 0.5)],
            TilePanel.Place(4, [(2, 1), (1, 1), (1, 1), (4, 1), (1, 2), (1, 1), (5, 0)]));
        // Half a row high (0): two in a row, as wide, share a cell; one alone, or after one as wide as it isn't, takes the top of its own.
        Assert.Equal([(0, 0, 1, 0.5), (0, 0.5, 1, 0.5), (1, 0, 1, 0.5), (0, 1, 2, 0.5), (2, 1, 1, 1), (0, 2, 1, 0.5), (0, 2.5, 1, 0.5)],
            TilePanel.Place(3, [(1, 0), (1, 0), (1, 0), (2, 0), (1, 1), (1, 0), (1, 0)]));
        // Not back into a gap behind: the order stays the order.
        Assert.Equal([(0, 0, 1, 2), (1, 0, 2, 1), (1, 1, 1, 1), (2, 1, 1, 1)], TilePanel.Place(3, [(1, 2), (2, 1), (1, 1), (1, 1)]));

        // With no width to share (a scroller sideways): one column.
        var panel = new TilePanel { Children = { new Border(), new Border() } };
        TilePanel.SetColumnSpan(panel.Children[0], 3);
        TilePanel.SetRowSpan(panel.Children[1], 2);
        Assert.Equal((3, 2), (TilePanel.GetColumnSpan(panel.Children[0]), TilePanel.GetRowSpan(panel.Children[1])));
        panel.Measure(Size.Infinity);
        Assert.Equal(new Size(TilePanel.MinCellWidth, 3 * TilePanel.RowHeight), panel.DesiredSize);
        Assert.Equal(new Size(400, 0), new TilePanel().MeasureAndReturn());
    }

    [AvaloniaFact]
    public async Task A_widget_is_picked_dragged_by_its_handle_to_move_it_and_by_its_corner_to_resize_it()
    {
        await using var scene = await ScreenshotTests.HomelabAsync();
        var window = new MainWindow { DataContext = scene.ViewModel, Width = 1180, Height = 1500 }; // the groups' headings in sight
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var dashboard = scene.ViewModel.Dashboard;
        var (nas, pc) = (dashboard.Sections[0], dashboard.Sections[1]);
        var first = nas.Widgets[0];

        void Render()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        Point Center(Visual visual) => visual.TranslatePoint(new Point(visual.Bounds.Width / 2, visual.Bounds.Height / 2), window)!.Value;
        Border Card(WidgetViewModel widget) =>
            window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("tile") && b.DataContext == widget);
        Border Part(WidgetViewModel widget, string part) => Card(widget).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains(part));
        Control Heading(SectionViewModel group) =>
            window.GetVisualDescendants().OfType<Grid>().Single(g => g.Classes.Contains("drop") && g.DataContext == group);
        void Drag(Point from, params Point[] to)
        {
            window.MouseDown(from, MouseButton.Left);
            foreach (var point in to) window.MouseMove(point);
            window.MouseUp(to[^1], MouseButton.Left);
        }

        // Not editing: no handles, pressing does nothing.
        Drag(Center(Card(first)), Center(Card(nas.Widgets[2])));
        Assert.Same(first, nas.Widgets[0]);
        Assert.Null(dashboard.Selected);

        dashboard.IsEditing = true;
        Render();

        // Tapped elsewhere on a widget than its handle: picked, not moved; its button doesn't run.
        var shutdown = nas.Widgets.Single(w => w is CommandWidget { Button: "Shut down" });
        Drag(Center(Card(shutdown)), Center(Card(nas.Widgets[2])));
        Assert.Same(shutdown, dashboard.Selected);
        Assert.Null(scene.ViewModel.Confirmation);
        Assert.Equal(nas.Widgets.Count - 2, nas.Widgets.IndexOf(shutdown));

        // By the handle: it follows the pointer, between widgets it stays, and it is saved where it is dropped.
        window.MouseDown(Center(Part(first, "handle")), MouseButton.Left);
        var card = Card(first);
        Assert.Contains("dragging", card.Classes);
        Assert.Same(first, dashboard.Selected);
        window.MouseMove(Center(Card(nas.Widgets[2])));
        Assert.Same(first, nas.Widgets[2]);
        Assert.Equal(first.Id, scene.Homelab.Settings.Widgets[0].Widgets![0].Id); // not saved while dragging
        window.MouseMove(Center(Heading(nas))); // its own group's heading: it is in it already
        Assert.Same(first, nas.Widgets[2]);
        window.MouseMove(Center(Heading(pc))); // another's: to its end
        Assert.Same(first, pc.Widgets[^1]);
        window.MouseMove(new Point(1170, 1490)); // nowhere near a widget
        window.MouseMove(new Point(600, 5)); // off the dashboard
        Assert.Same(first, pc.Widgets[^1]);
        window.MouseUp(new Point(600, 5), MouseButton.Left);
        Assert.DoesNotContain("dragging", card.Classes);
        Assert.Equal(first.Id, scene.Homelab.Settings.Widgets[1].Widgets![^1].Id);

        // By its corner: as many cells as reach the pointer; saved when let go.
        Render();
        var cpu = nas.Widgets.Single(w => w.Settings.Kind == HomelabCtl.Settings.WidgetKind.Cpu);
        var grip = Center(Part(cpu, "grip"));
        var panel = Card(cpu).FindAncestorOfType<TilePanel>()!;
        window.MouseDown(grip, MouseButton.Left);
        Assert.Same(cpu, dashboard.Selected);
        window.MouseMove(grip + new Point(panel.CellWidth, TilePanel.RowHeight));
        Assert.Equal((2, 2), (cpu.Width, cpu.Height));
        Assert.Equal(1, HomelabCtl.Settings.Dashboard.Find(scene.Homelab.Settings.Widgets, cpu.Id)!.Width); // not saved yet
        window.MouseUp(grip + new Point(panel.CellWidth, TilePanel.RowHeight), MouseButton.Left);
        Assert.Equal((2, 2), (HomelabCtl.Settings.Dashboard.Find(scene.Homelab.Settings.Widgets, cpu.Id)!.Width,
            HomelabCtl.Settings.Dashboard.Find(scene.Homelab.Settings.Widgets, cpu.Id)!.Height));
        Point At(WidgetViewModel widget) => Card(widget).TranslatePoint(default, window)!.Value;
        Point Top(WidgetViewModel widget) => At(widget) + new Point(4, 4);
        Render();
        Drag(Center(Part(cpu, "grip")), Top(cpu)); // within half a row: a row, as short as all but a button can be
        Assert.Equal((1, 1), (cpu.Width, cpu.Height));

        // A button, to within half a row: half a row high, the button only; the next button, as short, under it.
        Render();
        var restart = nas.Widgets.Single(w => w is CommandWidget { Button: "Restart" });
        Drag(Center(Part(shutdown, "grip")), Top(shutdown));
        Assert.True(HomelabCtl.Settings.Dashboard.Find(scene.Homelab.Settings.Widgets, shutdown.Id)!.IsHalf);
        dashboard.ResizeTo(restart, 1, 0);
        dashboard.CommitSize(restart);
        Render();
        Assert.Equal(TilePanel.RowHeight / 2 - 12, Card(shutdown).Bounds.Height); // the cell's top half, inside its margin
        Assert.Equal(At(shutdown) + new Point(0, TilePanel.RowHeight / 2), At(restart));
        Assert.DoesNotContain(Card(shutdown).GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "NAS61BEFB");

        // A button next to one half a row high, resized to half a row, goes under it; the pointer, held where it is,
        // keeps it there (measured from where its cells were, not from where it went). And back to a row of its own.
        void Hold(Point point, int moves)
        {
            for (var i = 0; i < moves; i++)
            {
                window.MouseMove(point);
                Render();
            }
        }
        dashboard.ResizeTo(restart, 1, 1);
        dashboard.CommitSize(restart);
        Render();
        var (cell, below) = (At(restart), At(shutdown) + new Point(0, TilePanel.RowHeight / 2));
        window.MouseDown(Center(Part(restart, "grip")), MouseButton.Left);
        Hold(cell + new Point(20, 20), 4);
        Assert.Equal((1, HomelabCtl.Settings.WidgetSettings.HalfHeight, below), (restart.Width, restart.Height, At(restart)));
        window.MouseUp(cell + new Point(20, 20), MouseButton.Left);
        Render();
        window.MouseDown(Center(Part(restart, "grip")), MouseButton.Left);
        Hold(below + new Point(20, TilePanel.RowHeight * 0.9), 4);
        Assert.Equal((1, 1), (restart.Width, restart.Height));
        Assert.NotEqual(below, At(restart));
        window.MouseUp(below + new Point(20, TilePanel.RowHeight * 0.9), MouseButton.Left);
        Assert.Equal(1, HomelabCtl.Settings.Dashboard.Find(scene.Homelab.Settings.Widgets, restart.Id)!.Height);

        // A group's buttons work while editing; a pointer that moves and lets go without a drag changes nothing.
        Render();
        var toggle = Heading(nas).GetVisualDescendants().OfType<Button>().First();
        window.MouseDown(Center(toggle), MouseButton.Left);
        window.MouseUp(Center(toggle), MouseButton.Left);
        Assert.True(nas.IsCollapsed);
        window.MouseMove(Center(Heading(pc)));
        window.MouseUp(Center(Heading(pc)), MouseButton.Left);
        Assert.Same(first, pc.Widgets[^1]);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_group_is_renamed_as_its_box_is_left()
    {
        await using var scene = await ScreenshotTests.HomelabAsync();
        var window = new MainWindow { DataContext = scene.ViewModel, Width = 1180, Height = 860 };
        window.Show();
        scene.ViewModel.Dashboard.IsEditing = true;
        Dispatcher.UIThread.RunJobs();
        var nas = scene.ViewModel.Dashboard.Sections[0];
        var heading = window.GetVisualDescendants().OfType<Grid>().Single(g => g.Classes.Contains("drop") && g.DataContext == nas);
        var box = heading.GetVisualDescendants().OfType<TextBox>().Single();
        var up = heading.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) == "Move group down");

        box.Focus();
        box.Text = "Storage";
        up.Focus(); // the box is left
        Assert.Equal("Storage", nas.Name);
        window.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Name == "EditButton").Focus(); // a button left: nothing to rename
        Assert.Equal("Storage", nas.Name);
        window.Close();
    }

    [AvaloniaFact]
    public async Task What_is_picked_to_add_stays_picked_as_the_lists_are_refreshed()
    {
        await using var scene = await ScreenshotTests.HomelabAsync();
        var window = new MainWindow { DataContext = scene.ViewModel, Width = 1180, Height = 860 };
        window.Show();
        var dashboard = scene.ViewModel.Dashboard;
        dashboard.IsEditing = true;
        Dispatcher.UIThread.RunJobs();
        dashboard.SelectedSource = dashboard.Sources[1];
        var (source, item) = (dashboard.SelectedSource, dashboard.Items[3]);
        dashboard.SelectedItem = item;
        dashboard.SelectedGroup = dashboard.Groups[^1];
        Dispatcher.UIThread.RunJobs();

        // As the mesh says something new, and as the settings change.
        dashboard.RefreshSources();
        scene.Homelab.AddGroup("Another");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((source, item, "UPS"), (dashboard.SelectedSource, dashboard.SelectedItem, dashboard.SelectedGroup!.Label));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_widgets_heading_is_saved_as_its_box_is_left_and_shown_as_saved()
    {
        await using var scene = await ScreenshotTests.HomelabAsync();
        var window = new MainWindow { DataContext = scene.ViewModel, Width = 1180, Height = 860 };
        window.Show();
        var dashboard = scene.ViewModel.Dashboard;
        dashboard.IsEditing = true;
        var cpu = dashboard.Sections[0].Widgets[1];
        dashboard.Select(cpu);
        Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<DashboardView>().Single();
        var (title, subtitle) = (view.FindControl<TextBox>("TitleBox")!, view.FindControl<TextBox>("SubtitleBox")!);
        Assert.Equal(("CPU", "NAS61BEFB"), (title.PlaceholderText, subtitle.PlaceholderText));

        title.Focus();
        title.Text = "Processor";
        subtitle.Focus(); // the title's box is left
        Assert.Equal("Processor", cpu.ShownTitle);
        view.FindControl<CheckBox>("SubtitleShownBox")!.IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.False(cpu.ShowsSubtitle);

        // On its card: the title it was given, no second line.
        var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("tile") && b.DataContext == cpu);
        var texts = card.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("Processor", texts);
        Assert.DoesNotContain("NAS61BEFB", texts);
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

internal static class PanelTestExtensions
{
    public static Size MeasureAndReturn(this TilePanel panel)
    {
        panel.Measure(new Size(400, 400));
        return panel.DesiredSize;
    }
}
