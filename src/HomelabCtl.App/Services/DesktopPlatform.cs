using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using HomelabCtl.Net;
using HomelabCtl.Updates;
using UpsTools.Core.Sharing;

namespace HomelabCtl.App.Services;

/// <summary>
/// Windows: settings in %APPDATA%\HomelabCtl, multicast on every network. <c>HomelabCtl.exe --profile name</c> (or
/// HOMELABCTL_PROFILE=name) runs a separate copy with its own settings (%APPDATA%\HomelabCtl-name), as UPS Tools'
/// profiles do: the tests run as one. Updates are the app's setup, run silently.
/// </summary>
/// <param name="start">Starts a process: <see cref="Process.Start(ProcessStartInfo)"/> unless a test says otherwise.</param>
/// <param name="quit">Closes the app: its window's lifetime unless a test says otherwise.</param>
public sealed class DesktopPlatform(string settingsFolder, Action<ProcessStartInfo>? start = null, Action? quit = null) : IPlatform
{
    public const string ProfileVariable = "HOMELABCTL_PROFILE";

    private readonly Action<ProcessStartInfo> _start = start ?? Start;
    private readonly Action _quit = quit ?? Quit;

    public string SettingsFolder { get; } = settingsFolder;

    public string DeviceName => Environment.MachineName;

    public IWakeSender WakeSender { get; } = new UdpWakeSender();

    public IDatagramTransport AgentTransport() => HomelabCtl.Net.MulticastTransport.ForLan();

    public IDiscoveryTransport UpsTransport() =>
        new UpsTools.Core.Sharing.MulticastTransport(SharingServer.DefaultPort, SharingServer.LoopbackFromEnvironment);

    public string UpdateFile(Version version) => Releases.AppSetup(version);

    /// <summary>E.g. %TEMP%\HomelabCtl-update (a profile's: HomelabCtl-name-update).</summary>
    public string UpdateFolder => Path.Combine(Path.GetTempPath(), Path.GetFileName(SettingsFolder) + "-update");

    /// <summary>
    /// Runs the setup silently, then closes the app: the setup updates it and opens it again (/RESTARTAPP=yes,
    /// installer\HomelabCtl.iss). Its log goes next to it, as setup.log.
    /// </summary>
    public Task<UpdateStart> InstallUpdateAsync(string file)
    {
        var log = Path.Combine(Path.GetDirectoryName(file)!, "setup.log");
        _start(new ProcessStartInfo(file)
        {
            Arguments = $"/SILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTAPP=yes \"/LOG={log}\"",
            UseShellExecute = false,
        });
        _quit();
        return Task.FromResult(new UpdateStart(true, "The setup updates Homelab Control and opens it again."));
    }

    [ExcludeFromCodeCoverage(Justification = "Runs the real setup")]
    private static void Start(ProcessStartInfo info) => Process.Start(info)?.Dispose();

    [ExcludeFromCodeCoverage(Justification = "Closes the real app")]
    private static void Quit() => Dispatcher.UIThread.Post(() => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown());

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
