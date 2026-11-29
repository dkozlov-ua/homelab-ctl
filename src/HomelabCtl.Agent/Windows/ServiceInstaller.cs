using HomelabCtl.Net;

namespace HomelabCtl.Agent.Windows;

/// <summary>
/// Registers the agent as the Windows service <c>HomelabCtlAgent</c> (automatic start, as LocalSystem, restarted when
/// it fails) and lets the apps reach it through Windows Firewall, on private and domain networks only. The setup runs
/// <c>--install</c> after copying the files and <c>--uninstall</c> before removing them; both can run again.
/// </summary>
public sealed class ServiceInstaller(ICommandRunner runner, Action<string> log)
{
    public const string ServiceName = "HomelabCtlAgent";
    public const string DisplayName = "Homelab Control agent";
    private const string FirewallRule = "Homelab Control agent";

    /// <summary>sc.exe's code for a service that doesn't exist.</summary>
    private const int NoSuchService = 1060;

    private static string System32(string file) => Path.Combine(Environment.SystemDirectory, file);

    public async Task InstallAsync(string exe, int port, CancellationToken cancellationToken)
    {
        var binPath = $"\"{exe}\" --service";
        var query = await RunAsync("sc.exe", ["query", ServiceName], cancellationToken, allowed: [NoSuchService]);
        if (query.ExitCode == NoSuchService)
            await RunAsync("sc.exe", ["create", ServiceName, "binPath=", binPath, "start=", "auto", "DisplayName=", DisplayName], cancellationToken);
        else
            await RunAsync("sc.exe", ["config", ServiceName, "binPath=", binPath, "start=", "auto", "DisplayName=", DisplayName], cancellationToken);
        await RunAsync("sc.exe", ["description", ServiceName, "Lets the Homelab Control apps on your network see this PC's vitals and turn it off."], cancellationToken);
        await RunAsync("sc.exe", ["failure", ServiceName, "reset=", "86400", "actions=", "restart/5000/restart/5000/restart/60000"], cancellationToken);

        await RemoveFirewallRulesAsync(cancellationToken);
        await RunAsync("netsh.exe", ["advfirewall", "firewall", "add", "rule", $"name={FirewallRule}", "dir=in", "action=allow",
            $"program={exe}", "protocol=TCP", $"localport={port}", "profile=private,domain"], cancellationToken);
        await RunAsync("netsh.exe", ["advfirewall", "firewall", "add", "rule", $"name={FirewallRule}", "dir=in", "action=allow",
            $"program={exe}", "protocol=UDP", $"localport={MulticastTransport.DefaultPort}", "profile=private,domain"], cancellationToken);

        // 1056: already running (an update restarts it below instead).
        await RunAsync("sc.exe", ["stop", ServiceName], cancellationToken, allowed: [1062, 1060]);
        await RunAsync("sc.exe", ["start", ServiceName], cancellationToken, allowed: [1056]);
        log($"Installed the {ServiceName} service and its firewall rules");
    }

    public async Task UninstallAsync(CancellationToken cancellationToken)
    {
        // 1060: not installed; 1062: not running.
        await RunAsync("sc.exe", ["stop", ServiceName], cancellationToken, allowed: [NoSuchService, 1062]);
        await RunAsync("sc.exe", ["delete", ServiceName], cancellationToken, allowed: [NoSuchService]);
        await RemoveFirewallRulesAsync(cancellationToken);
        log($"Removed the {ServiceName} service and its firewall rules");
    }

    private Task RemoveFirewallRulesAsync(CancellationToken cancellationToken) =>
        // 1: there was none.
        RunAsync("netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={FirewallRule}"], cancellationToken, allowed: [1]);

    private async Task<CommandResult> RunAsync(string tool, string[] arguments, CancellationToken cancellationToken, int[]? allowed = null)
    {
        var result = await runner.RunAsync(System32(tool), arguments, cancellationToken);
        if (!result.Succeeded && !(allowed ?? []).Contains(result.ExitCode))
            throw new InvalidOperationException($"{tool} {arguments[0]} failed ({result.ExitCode}): {result.Output}");
        return result;
    }
}
