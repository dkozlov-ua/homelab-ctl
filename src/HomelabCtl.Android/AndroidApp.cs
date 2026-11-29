using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace HomelabCtl.Droid;

/// <summary>The process: tells the app it runs on Android, then Avalonia starts it.</summary>
[Application]
public sealed class AndroidApp : AvaloniaAndroidApplication<App.App>
{
    private AndroidApp(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        App.App.Platform = new AndroidPlatform(this);
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
