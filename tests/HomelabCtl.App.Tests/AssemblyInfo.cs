using Avalonia;
using Avalonia.Headless;
using HomelabCtl.App.Tests.Support;

[assembly: AvaloniaTestApplication(typeof(TestApp))]
// The tests run on the Windows PC that builds the releases.
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace HomelabCtl.App.Tests.Support;

/// <summary>The app on Avalonia's headless platform, drawn with Skia so that frames can be captured.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp()
    {
        App.Platform = new FakePlatform(Path.Combine(Path.GetTempPath(), "hlc-app-tests", "app"));
        return AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}
