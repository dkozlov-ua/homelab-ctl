using HomelabCtl.Agent.Linux;
using HomelabCtl.Agent.Windows;
using HomelabCtl.Protocol;
using HomelabCtl.Updates;

namespace HomelabCtl.Agent;

/// <summary>
/// The agent's device: who it is (from the configuration), how it reads its vitals, how it turns off, and how the
/// agent updates itself there.
/// </summary>
public sealed class DeviceHost(
    AgentConfig config,
    DeviceKind kind,
    string os,
    Func<IReadOnlyList<PowerAction>> actions,
    Func<CancellationToken, Task<Vitals>> vitals,
    Func<PowerAction, bool, CancellationToken, Task> power,
    Func<IReadOnlyList<NetworkCard>>? cards = null,
    AgentUpdater? updater = null) : IAgentHost
{
    private readonly Func<IReadOnlyList<NetworkCard>> _cards = cards ?? NetworkCards.Read;

    public AgentUpdater? Updater => updater;

    /// <summary>The agent's version, X.Y.Z (VERSION, through the build).</summary>
    public static string Version { get; } = typeof(DeviceHost).Assembly.GetName().Version!.ToString(3);

    public AgentInfo Describe() => new(config.AgentId, string.IsNullOrWhiteSpace(config.Name) ? Environment.MachineName : config.Name,
        kind, os, Version, actions(), _cards());

    public Task<Vitals> ReadVitalsAsync(CancellationToken cancellationToken) => vitals(cancellationToken);

    public Task PowerAsync(PowerAction action, bool force, CancellationToken cancellationToken) => power(action, force, cancellationToken);

    public Task<string> PrepareUpdateAsync(CancellationToken cancellationToken) =>
        updater?.PrepareAsync(cancellationToken) ?? throw new InvalidOperationException("This agent can't update itself");

    public void InstallUpdate() => (updater ?? throw new InvalidOperationException("This agent can't update itself")).Install();

    /// <summary>The updater for a device, its updates in a folder (next to the configuration).</summary>
    internal static AgentUpdater UpdaterFor(UpdateKind kind, ICommandRunner runner, string folder, HttpMessageHandler? github = null) =>
        new(new Releases(github, "HomelabCtl-Agent", Version), runner, folder, kind, Releases.Parse(Version));

    /// <summary>The host for the device this runs on: Windows, a QNAP NAS, or another Linux.</summary>
    /// <param name="updates">Where its updates go: a folder next to its configuration.</param>
    /// <param name="windows">Whether this is Windows: a test says otherwise.</param>
    public static DeviceHost ForThisDevice(AgentConfig config, ICommandRunner runner, string updates, bool? windows = null)
    {
#pragma warning disable CA1416 // windows is OperatingSystem.IsWindows(), unless a test says otherwise
        return windows ?? OperatingSystem.IsWindows() ? ForWindows(config, runner, updates) : ForLinux(config, runner, updates);
#pragma warning restore CA1416
    }

    /// <param name="root">Where /proc, /sys and /sbin are: elsewhere in the tests.</param>
    internal static DeviceHost ForLinux(AgentConfig config, ICommandRunner runner, string updates, string root = "/")
    {
        var qnap = QnapSysInfo.IsQnap(root) ? new QnapSysInfo(runner, Path.Combine(root, "sbin", "getsysinfo")) : null;
        var linux = new LinuxVitals(root, qnap: qnap);
        var linuxPower = new LinuxPower(runner, Path.Combine(root, "sbin"));
        return new DeviceHost(config, qnap is null ? DeviceKind.Pc : DeviceKind.Nas, LinuxSystem.OsName(root), () => LinuxPower.Actions,
            linux.ReadAsync, (action, _, ct) => linuxPower.PowerAsync(action, ct),
            updater: UpdaterFor(qnap is null ? UpdateKind.None : UpdateKind.Qnap, runner, updates));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static DeviceHost ForWindows(AgentConfig config, ICommandRunner runner, string updates)
    {
        var windows = new WindowsVitals();
        var power = new WindowsPower(runner);
        return new DeviceHost(config, DeviceKind.Pc, WindowsPower.OsName(), () => power.Actions, windows.ReadAsync, power.PowerAsync,
            updater: UpdaterFor(UpdateKind.Windows, runner, updates));
    }
}
