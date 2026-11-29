using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HomelabCtl.App.ViewModels;

namespace HomelabCtl.App.Views;

/// <summary>
/// The dashboard: its groups, each a grid of widgets (<see cref="TilePanel"/>). While editing, a tap on a widget picks
/// it; a widget dragged by its handle moves to where the pointer (mouse, pen or finger) is (onto a widget: to its
/// place; onto a group's heading: to the end of the group), and stays where it is dropped; dragged by its corner, it
/// takes as many cells as reach the pointer.
/// </summary>
public partial class DashboardView : UserControl
{
    private WidgetViewModel? _dragged;
    private bool _resizing;
    private Border? _draggedCard;

    public DashboardView()
    {
        InitializeComponent();
        SectionList.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        SectionList.AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        SectionList.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        SectionList.AddHandler(PointerCaptureLostEvent, OnCaptureLost);
        // A group's name is saved as its box is left, as with Enter.
        // A widget's heading too, as its boxes are left.
        HeadingEditor.AddHandler(LostFocusEvent, (_, _) => ViewModel.ApplyHeadingCommand.Execute(null));
        SectionList.AddHandler(LostFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox box) ((SectionViewModel)box.DataContext!).RenameCommand.Execute(null);
        });
    }

    private DashboardViewModel ViewModel => (DashboardViewModel)DataContext!;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ViewModel.IsEditing || Tile((Visual)e.Source!) is not { } card) return;
        var widget = (WidgetViewModel)card.DataContext!;
        ViewModel.Select(widget);
        var part = Part((Visual)e.Source!, card);
        if (part is null) return;
        (_dragged, _resizing, _draggedCard) = (widget, part == "grip", card);
        card.Classes.Add("dragging");
        e.Pointer.Capture(SectionList);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_dragged is not { } widget) return;
        if (_resizing)
        {
            // Cells from the card's cell to the pointer (the card sits inside its cells by its margin).
            var point = e.GetPosition(_draggedCard);
            var margin = _draggedCard!.Margin;
            var panel = _draggedCard.FindAncestorOfType<TilePanel>()!;
            ViewModel.ResizeTo(widget, (int)Math.Ceiling((point.X + margin.Left) / panel.CellWidth),
                (int)Math.Ceiling((point.Y + margin.Top) / TilePanel.RowHeight));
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

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragged is null) return;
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
    }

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
