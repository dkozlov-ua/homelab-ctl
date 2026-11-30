using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HomelabCtl.App.ViewModels;

namespace HomelabCtl.App.Views;

/// <summary>
/// The app's view, in a window (Windows) or as the activity's (Android). On Android, Back steps out of what is open
/// (<see cref="MainViewModel.Back"/>) before it leaves the app, and the on-screen keyboard doesn't cover the box being
/// typed in: the view leaves the keyboard its room, and the box is scrolled into sight.
/// </summary>
public partial class MainView : UserControl
{
    private TopLevel? _top;

    public MainView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this)!;
        _top.BackRequested += OnBackRequested;
        Watch(_top.InputPane, true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _top!.BackRequested -= OnBackRequested;
        Watch(_top.InputPane, false);
        _top = null;
    }

    private void OnBackRequested(object? sender, RoutedEventArgs e) => e.Handled = ((MainViewModel)DataContext!).Back();

    // Only a phone has an on-screen keyboard (the headless platform has none): Keep, which it calls, is tested.
    [ExcludeFromCodeCoverage]
    private void Watch(IInputPane? keyboard, bool watch)
    {
        if (keyboard is null) return;
        if (watch) keyboard.StateChanged += OnKeyboard;
        else keyboard.StateChanged -= OnKeyboard;
    }

    [ExcludeFromCodeCoverage]
    private void OnKeyboard(object? sender, InputPaneStateEventArgs e) => Keep(e.NewState == InputPaneState.Open ? e.EndRect : default);

    /// <summary>
    /// The on-screen keyboard is where it says (in the top level's room; empty: closed): the view's content ends above
    /// as much of it as covers the content (none, if the system bars' room, which Avalonia pads the view with, takes
    /// it in already), so that what scrolls ends above it, and the box with the focus is scrolled into sight there.
    /// The view's own padding is left to Avalonia.
    /// </summary>
    internal void Keep(Rect keyboard)
    {
        // Where the content ends without the room it leaves the keyboard.
        var bottom = Root.TranslatePoint(new Point(0, Root.Bounds.Height), _top!)!.Value.Y + Root.Margin.Bottom;
        var covered = keyboard.Height > 0 ? Math.Max(0, bottom - keyboard.Top) : 0;
        Root.Margin = new Thickness(0, 0, 0, covered);
        if (covered > 0 && _top!.FocusManager!.GetFocusedElement() is Control focused)
            Dispatcher.UIThread.Post(() => focused.BringIntoView(), DispatcherPriority.Background);
    }
}
