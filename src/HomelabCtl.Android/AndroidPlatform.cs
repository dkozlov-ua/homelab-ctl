using System.Net;
using Android.Content;
using Android.OS;
using HomelabCtl.App.Services;
using HomelabCtl.Net;
using UpsTools.Core.Sharing;

namespace HomelabCtl.Droid;

/// <summary>
/// Android: settings in the app's own storage, multicast on the phone's Wi-Fi (and Ethernet, and its own hotspot),
/// never the mobile network, where none of the homelab is.
/// </summary>
public sealed class AndroidPlatform(Context context) : IPlatform
{
    public string SettingsFolder { get; } = context.FilesDir!.AbsolutePath;

    /// <summary>The phone's name in Android's settings (About phone → Device name), or its model.</summary>
    public string DeviceName
    {
        get
        {
            string? name = null;
            try
            {
                name = Android.Provider.Settings.Global.GetString(context.ContentResolver, "device_name");
            }
            catch (Java.Lang.SecurityException)
            {
                // Not readable on this phone.
            }
            return string.IsNullOrWhiteSpace(name) ? $"{Build.Manufacturer} {Build.Model}".Trim() : name.Trim();
        }
    }

    public IWakeSender WakeSender { get; } = new UdpWakeSender();

    public IDatagramTransport AgentTransport() => HomelabCtl.Net.MulticastTransport.ForLan(networks: Networks);

    public IDiscoveryTransport UpsTransport() =>
        new UpsTools.Core.Sharing.MulticastTransport(SharingServer.DefaultPort, loopbackOnly: false, Networks);

    /// <summary>The IPv4 addresses of the networks that can carry the announcements (as UPS Tools' Android app finds them).</summary>
    private static IReadOnlyList<IPAddress> Networks()
    {
        var addresses = new List<IPAddress>();
        var interfaces = Java.Net.NetworkInterface.NetworkInterfaces;
        while (interfaces?.HasMoreElements == true)
        {
            if (interfaces.NextElement() is not Java.Net.NetworkInterface n) continue;
            try
            {
                if (!n.IsUp || n.IsLoopback || n.IsVirtual || !n.SupportsMulticast()) continue;
                var name = n.Name ?? "";
                if (name.StartsWith("rmnet") || name.StartsWith("ccmni") || name.StartsWith("pdp") || name.StartsWith("dummy")) continue;
                var inet = n.InetAddresses;
                while (inet?.HasMoreElements == true)
                    if (inet.NextElement() is Java.Net.Inet4Address v4 && v4.GetAddress() is { } bytes)
                        addresses.Add(new IPAddress(bytes));
            }
            catch (Java.Net.SocketException)
            {
                // Went away while being looked at.
            }
        }
        return addresses;
    }
}
