using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HomelabCtl.App.ViewModels;

namespace HomelabCtl.App.Views;

/// <summary>
/// The dashboard: as many columns of widgets as fit (one on a phone held upright), and, while editing, a widget
/// dragged by its handle moves to where the pointer (mouse, pen or finger) is, and stays where it is dropped.
/// </summary>
public partial class DashboardView : UserControl
{
    /// <summary>A widget is at least this wide: narrower, its bars and buttons would wrap.</summary>
    public const double MinWidgetWidth = 320;

    private WidgetViewModel? _dragged;
    private Border? _draggedCard;

    public DashboardView()
    {
        InitializeComponent();
        WidgetList.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        WidgetList.AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        WidgetList.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        WidgetList.AddHandler(PointerCaptureLostEvent, OnCaptureLost);
        Scroller.SizeChanged += (_, e) => Fit(e.NewSize.Width);
    }

    private DashboardViewModel ViewModel => (DashboardViewModel)DataContext!;

    /// <summary>How wide each widget is in a row this wide: the columns that fit, sharing it.</summary>
    internal static double ItemWidth(double available)
    {
        var columns = Math.Max(1, (int)(available / MinWidgetWidth));
        return Math.Floor(available / columns);
    }

    internal void Fit(double width)
    {
        if (WidgetList.ItemsPanelRoot is WrapPanel panel) panel.ItemWidth = ItemWidth(width);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ViewModel.IsEditing || Handle((Visual)e.Source!) is not { DataContext: WidgetViewModel widget } handle) return;
        _dragged = widget;
        _draggedCard = handle.FindAncestorOfType<Border>()!; // the widget's card
        _draggedCard.Classes.Add("dragging");
        e.Pointer.Capture(WidgetList);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_dragged is null) return;
        if (IndexAt(e.GetPosition(WidgetList)) is { } index) ViewModel.MoveTo(_dragged, index);
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragged is null) return;
        e.Pointer.Capture(null); // ends the drag (OnCaptureLost)
        e.Handled = true;
    }

    private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_dragged is not { } widget) return;
        _dragged = null;
        _draggedCard!.Classes.Remove("dragging");
        _draggedCard = null;
        ViewModel.Commit(widget);
    }

    /// <summary>The drag handle the pointer went down on, if it did on one.</summary>
    private Border? Handle(Visual source)
    {
        // The list handles the events of what it shows: going up from where one happened ends at the list.
        for (var visual = source; visual != WidgetList; visual = visual.GetVisualParent()!)
            if (visual is Border border && border.Classes.Contains("handle")) return border;
        return null;
    }

    /// <summary>The place of the widget under a point of the list; null between widgets.</summary>
    private int? IndexAt(Point point)
    {
        for (var i = 0; i < ViewModel.Widgets.Count; i++)
        {
            var container = WidgetList.ContainerFromIndex(i)!; // a wrap panel makes one for every widget
            var origin = container.TranslatePoint(default, WidgetList)!.Value;
            if (new Rect(origin, container.Bounds.Size).Contains(point)) return i;
        }
        return null;
    }
}
