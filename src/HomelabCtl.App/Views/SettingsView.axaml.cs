using Avalonia.Controls;
using Avalonia.Interactivity;
using HomelabCtl.App.ViewModels;

namespace HomelabCtl.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    /// <summary>Opens the newer release's page, with its notes, in the browser.</summary>
    private void OnWhatsNew(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel settings && settings.Update.ReleasePage is { } page && TopLevel.GetTopLevel(this) is { } top)
            _ = top.Launcher.LaunchUriAsync(new Uri(page));
    }
}
