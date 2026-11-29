using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net.Wifi;
using Avalonia.Android;

namespace HomelabCtl.Droid;

/// <summary>
/// The app's screen. While it is in front, it holds a multicast lock: Android drops multicast on Wi-Fi otherwise, to
/// save battery, and the app would hear neither the agents nor UPS Tools. In the background it lets go.
/// </summary>
[Activity(
    Label = "Homelab Control",
    Theme = "@style/HomelabTheme",
    Icon = "@drawable/icon",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public sealed class MainActivity : AvaloniaMainActivity
{
    private WifiManager.MulticastLock? _multicast;

    protected override void OnResume()
    {
        base.OnResume();
        if (_multicast is null && GetSystemService(WifiService) is WifiManager wifi)
        {
            _multicast = wifi.CreateMulticastLock("HomelabCtl:announcements");
            _multicast?.SetReferenceCounted(false);
            _multicast?.Acquire();
        }
    }

    protected override void OnPause()
    {
        _multicast?.Release();
        _multicast = null;
        base.OnPause();
    }
}
