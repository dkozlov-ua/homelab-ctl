using HomelabCtl.Agent.Linux;
using HomelabCtl.Agent.Windows;
using HomelabCtl.Protocol;

namespace HomelabCtl.Agent;

/// <summary>The agent's device: who it is (from the configuration), how it reads its vitals and how it turns off.</summary>
public sealed class DeviceHost(
    AgentConfig config,
    DeviceKind kind,
    string os,
    Func<IReadOnlyList<PowerAction>> actions,
    Func<CancellationToken, Task<Vitals>> vitals,
    Func<PowerAction, bool, CancellationToken, Task> power,
    Func<IReadOnlyList<NetworkCard>>? cards = null) : IAgentHost
{
    private readonly Func<IReadOnlyList<NetworkCard>> _cards = cards ?? NetworkCards.Read;

    /// <summary>The agent's version, X.Y.Z (VERSION, through the build).</summary>
    public static string Version { get; } = typeof(DeviceHost).Assembly.GetName().Version!.ToString(3);

    public AgentInfo Describe() => new(config.AgentId, string.IsNullOrWhiteSpace(config.Name) ? Environment.MachineName : config.Name,
        kind, os, Version, actions(), _cards());

    public Task<Vitals> ReadVitalsAsync(CancellationToken cancellationToken) => vitals(cancellationToken);

    public Task PowerAsync(PowerAction action, bool force, CancellationToken cancellationToken) => power(action, force, cancellationToken);

    /// <summary>The host for the device this runs on: Windows, a QNAP NAS, or another Linux.</summary>
    /// <param name="windows">Whether this is Windows: a test says otherwise.</param>
    public static DeviceHost ForThisDevice(AgentConfig config, ICommandRunner runner, bool? windows = null)
    {
#pragma warning disable CA1416 // windows is OperatingSystem.IsWindows(), unless a test says otherwise
        return windows ?? OperatingSystem.IsWindows() ? ForWindows(config, runner) : ForLinux(config, runner);
#pragma warning restore CA1416
    }

    /// <param name="root">Where /proc, /sys and /sbin are: elsewhere in the tests.</param>
    internal static DeviceHost ForLinux(AgentConfig config, ICommandRunner runner, string root = "/")
    {
        var qnap = QnapSysInfo.IsQnap(root) ? new QnapSysInfo(runner, Path.Combine(root, "sbin", "getsysinfo")) : null;
        var linux = new LinuxVitals(root, qnap: qnap);
        var linuxPower = new LinuxPower(runner, Path.Combine(root, "sbin"));
        return new DeviceHost(config, qnap is null ? DeviceKind.Pc : DeviceKind.Nas, LinuxSystem.OsName(root), () => LinuxPower.Actions,
            linux.ReadAsync, (action, _, ct) => linuxPower.PowerAsync(action, ct));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static DeviceHost ForWindows(AgentConfig config, ICommandRunner runner)
    {
        var windows = new WindowsVitals();
        var power = new WindowsPower(runner);
        return new DeviceHost(config, DeviceKind.Pc, WindowsPower.OsName(), () => power.Actions, windows.ReadAsync, power.PowerAsync);
    }
}
