using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HomelabCtl.App.ViewModels;
using HomelabCtl.Settings;

namespace HomelabCtl.App.Views;

/// <summary>
/// The dashboard: its groups, each a grid of widgets (<see cref="TilePanel"/>). While editing, a tap on a widget picks
/// it (another tap lets go of it); a pointer that moves before it is let go scrolls, as a finger does, and picks
/// nothing. A widget dragged by its handle moves to where the pointer (mouse, pen or finger, in any direction: the
/// scroller doesn't take the drag for a scroll) is (onto a widget: to its place; onto a group's heading: to the end of
/// the group), and stays where it is dropped; dragged by its corner, it takes as many cells as reach the pointer from
/// where its cells were when the drag began (a button: half a row, if the pointer is within that), so that a widget
/// that moves as it is resized (a button half a row high goes under another) doesn't change size under a pointer that
/// stays. Dragged near the top or the bottom of the dashboard, it scrolls; dropped, the widget is picked.
/// </summary>
public partial class DashboardView : UserControl
{
    /// <summary>How far a pointer may move between down and up and still tap (a finger is never quite still).</summary>
    internal const double TapSlop = 10;

    /// <summary>A drag this near the top or the bottom of the dashboard scrolls it, by as much as it is into it.</summary>
    internal const double EdgeZone = 48;

    private WidgetViewModel? _dragged;
    private bool _resizing;
    private Border? _draggedCard;

    /// <summary>While resizing: the grid the widget is in, and where its cells began (in it) when the drag began.</summary>
    private (TilePanel Panel, Point Origin) _resized;

    /// <summary>A widget pressed elsewhere than its handle and corner, and where: a tap, if let go there.</summary>
    private (WidgetViewModel Widget, Point At)? _pressed;

    private DashboardViewModel? _viewModel;

    public DashboardView()
    {
        InitializeComponent();
        SectionList.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        SectionList.AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        SectionList.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        SectionList.AddHandler(PointerCaptureLostEvent, OnCaptureLost);
        // The room for the dashboard changed (the picked widget's bar grew with More, the keyboard came or went):
        // the picked widget is kept in sight.
        Scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty && _viewModel?.Selected is { } picked) OnRevealRequested(picked);
        };
        // A group's name is saved as its box is left, as with Enter.
        // A widget's heading too, as its boxes are left.
        HeadingEditor.AddHandler(LostFocusEvent, (_, _) => ViewModel.ApplyHeadingCommand.Execute(null));
        SectionList.AddHandler(LostFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox box) ((SectionViewModel)box.DataContext!).RenameCommand.Execute(null);
        });
    }

    private DashboardViewModel ViewModel => (DashboardViewModel)DataContext!;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null) _viewModel.RevealRequested -= OnRevealRequested;
        _viewModel = DataContext as DashboardViewModel;
        if (_viewModel is not null) _viewModel.RevealRequested += OnRevealRequested;
    }

    /// <summary>Once laid out anew (the picked widget's bar may have just come, a widget just grown), in sight.</summary>
    private void OnRevealRequested(object shown) => Dispatcher.UIThread.Post(() => Reveal(shown), DispatcherPriority.Background);

    /// <summary>Scrolls a widget's card, or a group's heading, into sight; nothing, if it isn't shown (its group is collapsed).</summary>
    internal void Reveal(object shown)
    {
        // A collapsed group's cards are there, hidden.
        Control? control = shown is WidgetViewModel
            ? SectionList.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("tile") && b.DataContext == shown && b.IsEffectivelyVisible)
            : SectionList.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.Classes.Contains("drop") && g.DataContext == shown);
        control?.BringIntoView();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ViewModel.IsEditing || Tile((Visual)e.Source!) is not { } card) return;
        var widget = (WidgetViewModel)card.DataContext!;
        var part = Part((Visual)e.Source!, card);
        if (part is null)
        {
            _pressed = (widget, e.GetPosition(this));
            return;
        }
        (_dragged, _resizing, _draggedCard) = (widget, part == "grip", card);
        // The card sits inside its cells by its margin.
        var panel = card.FindAncestorOfType<TilePanel>()!;
        _resized = (panel, card.TranslatePoint(new Point(-card.Margin.Left, -card.Margin.Top), panel)!.Value);
        card.Classes.Add("dragging");
        e.PreventGestureRecognition(); // a finger's drag isn't the scroller's to scroll
        e.Pointer.Capture(SectionList);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_dragged is not { } widget)
        {
            if (_pressed is { } pressed && Far(e.GetPosition(this), pressed.At)) _pressed = null; // a scroll, not a tap
            return;
        }
        Scroll(e.GetPosition(Scroller).Y);
        if (_resizing)
        {
            // Cells from where the widget's began to the pointer; within half a row, half a row (which only a button keeps).
            var (panel, origin) = _resized;
            var point = e.GetPosition(panel) - origin;
            var rows = point.Y / TilePanel.RowHeight;
            ViewModel.ResizeTo(widget, (int)Math.Ceiling(point.X / panel.CellWidth),
                rows <= 0.5 ? WidgetSettings.HalfHeight : (int)Math.Ceiling(rows));
            return;
        }
        if (Target(e.GetPosition(this)) is not { } target) return;
        if (target.DataContext is WidgetViewModel other)
        {
            var section = ViewModel.Sections.First(s => s.Widgets.Contains(other));
            ViewModel.MoveTo(widget, section, section.Widgets.IndexOf(other));
        }
        else
        {
            var group = (SectionViewModel)target.DataContext!;
            if (!group.Widgets.Contains(widget)) ViewModel.MoveTo(widget, group, int.MaxValue);
        }
    }

    /// <summary>A drag near the dashboard's top or bottom (or past it) scrolls it that way.</summary>
    private void Scroll(double y)
    {
        var bottom = Scroller.Viewport.Height - EdgeZone;
        var by = y < EdgeZone ? y - EdgeZone : y > bottom ? y - bottom : 0;
        if (by != 0) Scroller.Offset = Scroller.Offset.WithY(Math.Max(0, Scroller.Offset.Y + Math.Clamp(by, -EdgeZone, EdgeZone)));
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragged is null)
        {
            if (_pressed is { } pressed && !Far(e.GetPosition(this), pressed.At)) ViewModel.Tap(pressed.Widget);
            _pressed = null;
            return;
        }
        e.Pointer.Capture(null); // ends the drag (OnCaptureLost)
        e.Handled = true;
    }

    private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_dragged is not { } widget) return;
        _draggedCard!.Classes.Remove("dragging");
        if (_resizing) ViewModel.CommitSize(widget);
        else ViewModel.Commit(widget);
        (_dragged, _draggedCard) = (null, null);
        ViewModel.Pick(widget);
    }

    private static bool Far(Point a, Point b) => Math.Abs(a.X - b.X) > TapSlop || Math.Abs(a.Y - b.Y) > TapSlop;

    /// <summary>The widget's card the pointer went down on, if it did on one.</summary>
    private Border? Tile(Visual source) => Up(source, SectionList).OfType<Border>().FirstOrDefault(b => b.Classes.Contains("tile"));

    /// <summary>"handle" or "grip": the part of the card the pointer went down on to drag it; null: elsewhere.</summary>
    private static string? Part(Visual source, Border card) =>
        Up(source, card).OfType<Border>().SelectMany(b => b.Classes).FirstOrDefault(c => c is "handle" or "grip");

    /// <summary>What a widget dragged onto a point goes to: another widget's card, or a group's heading (or its empty place).</summary>
    private Control? Target(Point point) =>
        this.InputHitTest(point) is Visual hit
            ? Up(hit, this).OfType<Control>().FirstOrDefault(c => c.Classes.Contains("tile") || c.Classes.Contains("drop"))
            : null;

    /// <summary>A visual and those it is in, up to (not including) another.</summary>
    private static IEnumerable<Visual> Up(Visual from, Visual to)
    {
        for (var visual = from; visual != to; visual = visual.GetVisualParent()!)
            yield return visual;
    }
}
