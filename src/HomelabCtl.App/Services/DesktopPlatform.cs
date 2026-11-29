using HomelabCtl.Net;
using UpsTools.Core.Sharing;

namespace HomelabCtl.App.Services;

/// <summary>
/// Windows: settings in %APPDATA%\HomelabCtl, multicast on every network. <c>HomelabCtl.exe --profile name</c> (or
/// HOMELABCTL_PROFILE=name) runs a separate copy with its own settings (%APPDATA%\HomelabCtl-name), as UPS Tools'
/// profiles do: the tests run as one.
/// </summary>
public sealed class DesktopPlatform(string settingsFolder) : IPlatform
{
    public const string ProfileVariable = "HOMELABCTL_PROFILE";

    public string SettingsFolder { get; } = settingsFolder;

    public string DeviceName => Environment.MachineName;

    public IWakeSender WakeSender { get; } = new UdpWakeSender();

    public IDatagramTransport AgentTransport() => HomelabCtl.Net.MulticastTransport.ForLan();

    public IDiscoveryTransport UpsTransport() =>
        new UpsTools.Core.Sharing.MulticastTransport(SharingServer.DefaultPort, SharingServer.LoopbackFromEnvironment);

    /// <summary>The profile the command line (<c>--profile name</c>) or the environment asks for; the default one otherwise.</summary>
    public static DesktopPlatform FromArgs(string[] args, string? appData = null)
    {
        var profile = Environment.GetEnvironmentVariable(ProfileVariable);
        var at = Array.IndexOf(args, "--profile");
        if (at >= 0 && at + 1 < args.Length) profile = args[at + 1];
        var folder = string.IsNullOrWhiteSpace(profile) ? "HomelabCtl" : $"HomelabCtl-{profile.Trim()}";
        return new DesktopPlatform(Path.Combine(appData ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), folder));
    }
}
