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
using Avalonia.Interactivity;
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

        // Pressed elsewhere on a widget than its handle, and moved before let go (a finger's scroll, here sideways first,
        // whichever column the widget it ends on is in): neither picked nor moved.
        var shutdown = nas.Widgets.Single(w => w is CommandWidget { Button: "Shut down" });
        Drag(Center(Card(shutdown)), Center(Card(shutdown)) + new Point(DashboardView.TapSlop + 1, 5), Center(Card(nas.Widgets[2])));
        Assert.Null(dashboard.Selected);
        Assert.Equal(nas.Widgets.Count - 2, nas.Widgets.IndexOf(shutdown));

        // Tapped (it may move a little): picked, its button doesn't run; tapped again: let go.
        Drag(Center(Card(shutdown)), Center(Card(shutdown)) + new Point(DashboardView.TapSlop, -DashboardView.TapSlop));
        Assert.Same(shutdown, dashboard.Selected);
        Assert.Null(scene.ViewModel.Confirmation);
        Render();
        Drag(Center(Card(shutdown)), Center(Card(shutdown)));
        Assert.Null(dashboard.Selected);

        // Let go far from where it went down, with no move between (no tap); let go on a widget it didn't go down on.
        window.MouseDown(Center(Card(shutdown)), MouseButton.Left);
        window.MouseUp(Center(Card(nas.Widgets[2])), MouseButton.Left);
        Assert.Null(dashboard.Selected);
        window.MouseDown(new Point(600, 5), MouseButton.Left);
        window.MouseUp(Center(Card(shutdown)), MouseButton.Left);
        Assert.Null(dashboard.Selected);

        // By the handle: it follows the pointer, between widgets it stays, and it is saved where it is dropped, picked.
        window.MouseDown(Center(Part(first, "handle")), MouseButton.Left);
        var card = Card(first);
        Assert.Contains("dragging", card.Classes);
        Assert.Null(dashboard.Selected); // not yet: its bar would take room from under the pointer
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
        Assert.Same(first, dashboard.Selected);

        // By its corner: as many cells as reach the pointer; saved when let go.
        Render();
        var cpu = nas.Widgets.Single(w => w.Settings.Kind == HomelabCtl.Settings.WidgetKind.Cpu);
        var grip = Center(Part(cpu, "grip"));
        var panel = Card(cpu).FindAncestorOfType<TilePanel>()!;
        window.MouseDown(grip, MouseButton.Left);
        window.MouseMove(grip + new Point(panel.CellWidth, TilePanel.RowHeight));
        Assert.Equal((2, 2), (cpu.Width, cpu.Height));
        Assert.Equal(1, HomelabCtl.Settings.Dashboard.Find(scene.Homelab.Settings.Widgets, cpu.Id)!.Width); // not saved yet
        window.MouseUp(grip + new Point(panel.CellWidth, TilePanel.RowHeight), MouseButton.Left);
        Assert.Same(cpu, dashboard.Selected);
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
    public async Task On_a_phone_a_finger_scrolls_past_widgets_and_drags_one_by_its_handle_up_or_down()
    {
        await using var scene = await ScreenshotTests.HomelabAsync();
        var window = ScreenshotTests.Phone(scene);
        var view = window.GetVisualDescendants().OfType<DashboardView>().Single();
        var scroller = view.FindControl<ScrollViewer>("Scroller")!;
        var dashboard = scene.ViewModel.Dashboard;
        dashboard.IsEditing = true;
        Render();
        var nas = dashboard.Sections[0];

        // By its handle, down onto a widget below it: it goes there, the scroller doesn't take the drag.
        var first = nas.Widgets[0];
        var start = Center(Part(window, first, "handle"));
        var end = Center(Card(window, nas.Widgets[2]));
        var finger = window.TouchBegin(start);
        Assert.Contains("dragging", Card(window, first).Classes);
        for (var i = 1; i <= 10; i++) window.TouchMove(finger, start + (end - start) * (i / 10.0));
        window.TouchEnd(finger, end);
        Render();
        Assert.Same(first, nas.Widgets[2]);
        Assert.Equal(0, scroller.Offset.Y);
        Assert.Same(first, dashboard.Selected); // dropped: picked

        // Held near the dashboard's bottom, the drag scrolls it down; near its top, up again.
        var bottom = scroller.TranslatePoint(new Point(scroller.Bounds.Width / 2, scroller.Bounds.Height - 10), window)!.Value;
        var top = scroller.TranslatePoint(new Point(scroller.Bounds.Width / 2, 10), window)!.Value;
        start = Center(Part(window, first, "handle"));
        finger = window.TouchBegin(start);
        for (var i = 0; i < 5; i++) window.TouchMove(finger, bottom + new Point(0, i % 2));
        Render();
        var scrolled = scroller.Offset.Y;
        Assert.True(scrolled > 0);
        for (var i = 0; i < 2; i++) window.TouchMove(finger, top + new Point(0, i % 2));
        window.TouchEnd(finger, top);
        Render();
        Assert.True(scroller.Offset.Y < scrolled);
        scroller.Offset = default;
        Render();

        // A tap picks a widget: its bar comes under the dashboard, small, and the widget stays in sight above it.
        var bar = view.FindControl<Border>("SelectedBar")!;
        dashboard.Select(null);
        Render();
        scroller.Offset = scroller.Offset.WithY(scroller.Extent.Height); // the last widgets in sight, at the bottom
        Render();
        var scrollerBottom = scroller.TranslatePoint(new Point(0, scroller.Bounds.Height), window)!.Value.Y;
        var volume = dashboard.Sections.SelectMany(s => s.Widgets).Where(w => !w.IsSpacer && Center(Card(window, w)).Y < scrollerBottom)
            .MaxBy(w => Center(Card(window, w)).Y)!; // the lowest in sight: the bar will cover it
        var tap = Center(Card(window, volume));
        finger = window.TouchBegin(tap);
        window.TouchEnd(finger, tap + new Point(3, 3));
        Render();
        Assert.Same(volume, dashboard.Selected);
        Assert.True(bar.IsVisible);
        Assert.True(bar.Bounds.Height < 780 * 0.25, $"the bar is {bar.Bounds.Height} high");
        bool AboveBar() =>
            Card(window, volume).TranslatePoint(new Point(0, Card(window, volume).Bounds.Height), window)!.Value.Y
            <= bar.TranslatePoint(default, window)!.Value.Y + 1;
        Assert.True(AboveBar());

        // More: the bar grows, and the widget stays above it.
        dashboard.ShowsMore = true;
        Render();
        Assert.True(AboveBar());
        dashboard.ShowsMore = false;
        Render();

        // Its close button lets go of it.
        view.FindControl<Button>("CloseSelectedButton")!.Command!.Execute(null);
        Render();
        Assert.False(bar.IsVisible);

        // A finger that scrolls from a widget picks none (last: the dashboard glides on a while).
        scroller.Offset = default;
        Render();
        var from = Center(Card(window, nas.Widgets[0])) + new Point(0, 40);
        finger = window.TouchBegin(from);
        for (var y = 0; y <= 200; y += 20) window.TouchMove(finger, from - new Point(0, y));
        window.TouchEnd(finger, from - new Point(0, 200));
        Render();
        Assert.Null(dashboard.Selected);
        Assert.True(scroller.Offset.Y > 0);
        window.Close();
    }

    [AvaloniaFact]
    public async Task On_a_phone_what_is_added_is_shown_picked_and_Back_steps_out()
    {
        await using var scene = await ScreenshotTests.HomelabAsync();
        var window = ScreenshotTests.Phone(scene);
        var view = window.GetVisualDescendants().OfType<DashboardView>().Single();
        var scroller = view.FindControl<ScrollViewer>("Scroller")!;
        var dashboard = scene.ViewModel.Dashboard;
        dashboard.IsEditing = true;
        Render();
        bool Back()
        {
            var back = new RoutedEventArgs(TopLevel.BackRequestedEvent);
            window.RaiseEvent(back);
            Render();
            return back.Handled;
        }
        bool InSight(Control control)
        {
            var at = control.TranslatePoint(default, scroller)!.Value.Y;
            return at >= -1 && at + control.Bounds.Height <= scroller.Bounds.Height + 1;
        }

        // A widget added to a collapsed group, which is far down: the group opens, the widget is picked, in sight.
        var nas = dashboard.Sections[0];
        nas.ToggleCommand.Execute(null);
        Render();
        Assert.True(nas.IsCollapsed);
        dashboard.OpenAddWidgetCommand.Execute(null);
        Render();
        Assert.True(view.FindControl<Grid>("AddOverlay")!.IsVisible);
        dashboard.SelectedSource = dashboard.Sources.First(s => s.Label == "NAS61BEFB");
        dashboard.SelectedItem = dashboard.Items.First(i => i.Label == "Fan speed");
        dashboard.SelectedGroup = dashboard.Groups.First(g => g.Label == "NAS61BEFB");
        dashboard.AddCommand.Execute(null);
        Render();
        Assert.False(dashboard.IsAdding);
        Assert.False(nas.IsCollapsed);
        var fan = nas.Widgets[^1];
        Assert.Same(fan, dashboard.Selected);
        Assert.True(InSight(Card(window, fan)), $"at {Card(window, fan).TranslatePoint(default, scroller)}");

        // A widget in no group, to a group that is open: no group to open.
        dashboard.OpenAddWidgetCommand.Execute(null);
        dashboard.SelectedSource = dashboard.Sources.First(s => s.Label == "Spacer");
        dashboard.SelectedGroup = dashboard.Groups[0];
        dashboard.AddCommand.Execute(null);
        Render();
        Assert.True(dashboard.Selected!.IsSpacer);

        // A group: its dialog; added, it is in sight, and where widgets are added next.
        scroller.Offset = default;
        dashboard.OpenAddGroupCommand.Execute(null);
        Render();
        Assert.True(view.FindControl<StackPanel>("AddGroupDialog")!.IsVisible);
        dashboard.NewGroupName = "Office";
        dashboard.AddGroupCommand.Execute(null);
        Render();
        var office = dashboard.Sections.Single(s => s.Name == "Office");
        Assert.Equal("Office", dashboard.SelectedGroup!.Label);
        Assert.True(InSight(window.GetVisualDescendants().OfType<Grid>().Single(g => g.Classes.Contains("drop") && g.DataContext == office)));

        // Something not shown (its group collapsed) can't be scrolled to: nothing happens.
        nas.ToggleCommand.Execute(null);
        Render();
        view.Reveal(fan);

        // Back: the dialog closes; then the widget is let go; then editing ends; then it is Android's (the app leaves).
        dashboard.OpenAddWidgetCommand.Execute(null);
        Render();
        Assert.True(Back());
        Assert.False(dashboard.IsAdding);
        Assert.True(dashboard.HasSelected);
        Assert.True(Back());
        Assert.False(dashboard.HasSelected);
        Assert.True(Back());
        Assert.False(dashboard.IsEditing);
        Assert.False(Back());

        // The view lets go of a view model it no longer shows: no widget of it is kept in sight any more.
        view.DataContext = null;
        window.Height = 700;
        Render();
        window.Close();
    }

    [AvaloniaFact]
    public async Task On_a_phone_the_keyboard_leaves_the_box_being_typed_in_in_sight()
    {
        await using var scene = await ScreenshotTests.HomelabAsync();
        var window = ScreenshotTests.Phone(scene);
        var main = (MainView)window.Content!;
        var view = window.GetVisualDescendants().OfType<DashboardView>().Single();
        var dashboard = scene.ViewModel.Dashboard;
        dashboard.IsEditing = true;
        dashboard.Pick(dashboard.Sections[0].Widgets[1]);
        dashboard.ShowsMore = true;
        Render();

        // The system bars' room, as Avalonia pads the view with it on Android: the view's, kept as it is.
        var bars = new Thickness(0, 24, 0, 16);
        main.Padding = bars;
        var root = main.FindControl<Grid>("Root")!;
        Render();

        // Nothing typed in yet: the content ends above the keyboard (the bottom bar's room is the view's already), and
        // there is no box to show. Told again, it stays so.
        Assert.Null(TopLevel.GetTopLevel(main)!.InputPane); // headless has no on-screen keyboard: it is told where one is
        var keyboard = new Rect(0, 480, 360, 300);
        main.Keep(keyboard);
        Render();
        Assert.Equal(300 - 16, root.Margin.Bottom);
        main.Keep(keyboard);
        Render();
        Assert.Equal(300 - 16, root.Margin.Bottom);
        Assert.Equal(bars, main.Padding);

        // The title's box, focused: above the keyboard.
        var title = view.FindControl<TextBox>("TitleBox")!;
        title.Focus();
        main.Keep(keyboard);
        Render();
        Assert.True(title.TranslatePoint(new Point(0, title.Bounds.Height), window)!.Value.Y <= keyboard.Top);

        // A keyboard that covers none of the content (the system bars' room took it in), or none at all: no room taken.
        main.Keep(new Rect(0, 780 - 16, 360, 16));
        Assert.Equal(0, root.Margin.Bottom);
        main.Keep(default);
        Assert.Equal(0, root.Margin.Bottom);
        Assert.Equal(bars, main.Padding);
        window.Close();
    }

    private static void Render()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static Point Center(Visual visual) =>
        visual.TranslatePoint(new Point(visual.Bounds.Width / 2, visual.Bounds.Height / 2), TopLevel.GetTopLevel(visual)!)!.Value;

    private static Border Card(Window window, WidgetViewModel widget) =>
        window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("tile") && b.DataContext == widget);

    private static Border Part(Window window, WidgetViewModel widget, string part) =>
        Card(window, widget).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains(part));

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
        dashboard.ShowsMore = true; // its heading's boxes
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
