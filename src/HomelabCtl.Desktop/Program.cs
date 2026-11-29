using Avalonia;
using HomelabCtl.App.Services;

namespace HomelabCtl.Desktop;

/// <summary>HomelabCtl.exe: the app in a window. <c>--profile name</c> runs a separate copy (<see cref="DesktopPlatform"/>).</summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        App.App.Platform = DesktopPlatform.FromArgs(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also what the IDE's previewer starts.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App.App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
