using System.Text.RegularExpressions;
using HomelabCtl.Protocol;

namespace HomelabCtl.Agent.Linux;

/// <summary>What a Linux device is (its OS's name) and how it turns off.</summary>
public static partial class LinuxSystem
{
    /// <summary>"QTS 5.2.11" from QTS's uLinux.conf; else os-release's PRETTY_NAME; else "Linux".</summary>
    public static string OsName(string root = "/")
    {
        var ulinux = Path.Combine(root, "etc", "config", "uLinux.conf");
        if (File.Exists(ulinux))
        {
            var qts = QtsVersion().Match(File.ReadAllText(ulinux));
            if (qts.Success) return $"QTS {qts.Groups[1].Value.Trim()}";
        }

        var osRelease = Path.Combine(root, "etc", "os-release");
        if (File.Exists(osRelease))
        {
            var pretty = PrettyName().Match(File.ReadAllText(osRelease));
            if (pretty.Success) return pretty.Groups[1].Value.Trim().Trim('"');
        }

        return "Linux";
    }

    // The first Version under [System]: the later sections have versions of their own (e.g. Samba's).
    [GeneratedRegex(@"\[System\][^\[]*?^Version\s*=\s*(.+)$", RegexOptions.Multiline)]
    private static partial Regex QtsVersion();

    [GeneratedRegex(@"^PRETTY_NAME=(.+)$", RegexOptions.Multiline)]
    private static partial Regex PrettyName();
}

/// <summary>Shutdown and restart as root: poweroff and reboot, which on QTS also stop its services and the disks properly.</summary>
public sealed class LinuxPower(ICommandRunner runner, string sbin = "/sbin")
{
    public static IReadOnlyList<PowerAction> Actions { get; } = [PowerAction.Shutdown, PowerAction.Restart];

    public async Task PowerAsync(PowerAction action, CancellationToken cancellationToken)
    {
        var command = action switch
        {
            PowerAction.Shutdown => "poweroff",
            PowerAction.Restart => "reboot",
            _ => throw new NotSupportedException($"A Linux device can't {Words.Verb(action)} here"),
        };
        var result = await runner.RunAsync(Path.Combine(sbin, command).Replace('\\', '/'), [], cancellationToken);
        if (!result.Succeeded) throw new InvalidOperationException($"{command} failed ({result.ExitCode}): {result.Output}");
    }
}
