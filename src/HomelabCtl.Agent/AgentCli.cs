using System.Runtime.InteropServices;
using HomelabCtl.Agent.Windows;
using HomelabCtl.Net;
using HomelabCtl.Protocol;

namespace HomelabCtl.Agent;

/// <summary>
/// The agent's command line:
/// <code>
///   HomelabCtl.Agent                       run in the foreground (Ctrl+C stops it)
///   HomelabCtl.Agent --service             run as the Windows service (the service's own command)
///   HomelabCtl.Agent --set-code CODE       set the homelab code (--set-code-file FILE: from a file's first line)
///   HomelabCtl.Agent --set-name NAME       what the apps call the device at first (--set-name "": its host name)
///   HomelabCtl.Agent --show                the configuration (not the code) and what the agent would report
///   HomelabCtl.Agent --update              update to the latest release, as an app's "Update agent" does
///   HomelabCtl.Agent --install             Windows: register the service and its firewall rules, and start it
///   HomelabCtl.Agent --uninstall           Windows: stop and remove them
///   ... --config PATH                      another agent.json than the default
/// </code>
/// </summary>
public sealed class AgentCli(
    TextWriter output,
    ICommandRunner runner,
    Func<AgentConfig, IAgentHost>? host = null,
    Func<AgentConfig, IAgentHost, AgentLog, AgentRuntime>? runtime = null,
    Action<Func<CancellationToken, Task>>? service = null,
    string? exePath = null,
    bool? windows = null)
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Usage = 2;


    private readonly Func<AgentConfig, IAgentHost, AgentLog, AgentRuntime> _runtime = runtime ?? LanRuntime;
    private Func<AgentConfig, IAgentHost> _host = null!;
    private readonly Action<Func<CancellationToken, Task>> _service = service ?? RunAsService;
    private readonly string _exe = exePath ?? Environment.ProcessPath!;
    private readonly bool _windows = windows ?? OperatingSystem.IsWindows();

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        var configPath = AgentConfigStore.DefaultPath;
        string? command = null;
        string? value = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--config" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
                case "--set-code" or "--set-code-file" or "--set-name" when i + 1 < args.Length && command is null:
                    command = args[i];
                    value = args[++i];
                    break;
                case "--service" or "--show" or "--update" or "--install" or "--uninstall" or "--version" or "--help" when command is null:
                    command = args[i];
                    break;
                default:
                    output.WriteLine($"Unknown or incomplete option: {args[i]}");
                    output.WriteLine("Options: --set-code CODE | --set-code-file FILE | --set-name NAME | --show | --update | --install | --uninstall | --service | --version, and --config PATH");
                    return Usage;
            }
        }

        var store = new AgentConfigStore(configPath);
        var updates = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "update");
        _host = host ?? (config => DeviceHost.ForThisDevice(config, runner, updates));
        var log = new AgentLog(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "agent.log"), command is null ? output : null);
        try
        {
            switch (command)
            {
                case null:
                    return await RunAgentAsync(store, log, cancellationToken);

                case "--service":
                    _service(ct => RunServiceAsync(store, log, ct));
                    return Ok;

                case "--set-code":
                    store.SetCode(value!);
                    output.WriteLine($"Homelab code set in {store.Path}; restart the agent for it to take effect");
                    return Ok;

                case "--set-code-file":
                    store.SetCode(File.ReadLines(value!).FirstOrDefault() ?? "");
                    output.WriteLine($"Homelab code set in {store.Path}");
                    return Ok;

                case "--set-name":
                    var named = store.Load() with { Name = string.IsNullOrWhiteSpace(value) ? null : value.Trim() };
                    store.Save(named);
                    output.WriteLine($"Name set in {store.Path}");
                    return Ok;

                case "--show":
                    Show(store);
                    return Ok;

                case "--update":
                    var device = _host(store.Load());
                    output.WriteLine("Looking for a newer agent...");
                    var version = await device.PrepareUpdateAsync(cancellationToken);
                    device.InstallUpdate();
                    output.WriteLine($"Updating to {version}: the installer stops this agent and starts the new one (its log: {updates})");
                    return Ok;

                case "--install":
                    RequireWindows();
                    await new ServiceInstaller(runner, output.WriteLine).InstallAsync(_exe, store.Load().Port, cancellationToken);
                    return Ok;

                case "--uninstall":
                    RequireWindows();
                    await new ServiceInstaller(runner, output.WriteLine).UninstallAsync(cancellationToken);
                    return Ok;

                case "--version":
                    output.WriteLine($"Homelab Control agent {DeviceHost.Version}");
                    return Ok;

                default: // --help
                    output.WriteLine("Homelab Control agent: lets the Homelab Control apps on the local network read this device and turn it off.");
                    output.WriteLine("Options: --set-code CODE | --set-code-file FILE | --set-name NAME | --show | --update | --install | --uninstall | --service | --version, and --config PATH");
                    return Ok;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or IOException
            or UnauthorizedAccessException or System.Net.Sockets.SocketException or PlatformNotSupportedException)
        {
            output.WriteLine(ex.Message);
            if (command is null or "--service") log.Info($"Couldn't start: {ex.Message}");
            return Failed;
        }
    }

    private void RequireWindows()
    {
        if (!_windows)
            throw new PlatformNotSupportedException("--install and --uninstall are for Windows; on the NAS, agent/qnap/install.sh sets it up");
    }

    private async Task<int> RunAgentAsync(AgentConfigStore store, AgentLog log, CancellationToken cancellationToken)
    {
        var config = store.Load();
        using var runtime = _runtime(config, _host(config), log);
        await runtime.RunAsync(cancellationToken);
        return Ok;
    }

    /// <summary>As the service: what stops it from starting goes to the log (nobody sees a service's console), and stops the service.</summary>
    private async Task RunServiceAsync(AgentConfigStore store, AgentLog log, CancellationToken cancellationToken)
    {
        try
        {
            await RunAgentAsync(store, log, cancellationToken);
        }
        catch (Exception ex)
        {
            log.Info($"Couldn't start: {ex.Message}");
            throw;
        }
    }

    private void Show(AgentConfigStore store)
    {
        var config = store.Load();
        var info = _host(config).Describe();
        output.WriteLine($"Configuration  {store.Path}");
        output.WriteLine($"Agent ID       {config.AgentId}");
        output.WriteLine($"Homelab code   {(config.Code is null ? "not set (--set-code)" : "set")}");
        output.WriteLine($"Port           {config.Port}");
        output.WriteLine($"Device         {info.Host} ({Words.Kind(info.Kind)}, {info.Os})");
        output.WriteLine($"Can            {string.Join(", ", info.Actions.Select(Words.Verb))}");
        foreach (var card in info.Cards) output.WriteLine($"Network card   {card.Name}: {card.Mac}, {card.Address}/{card.PrefixLength}");
    }

    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Only the Service Control Manager can start a service.")]
    private static void RunAsService(Func<CancellationToken, Task> run)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("--service is for Windows");
        AgentService.Run(run);
    }

    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Listens on every network, which Windows Firewall asks about: the tests run AgentRuntime on loopback.")]
    private static AgentRuntime LanRuntime(AgentConfig config, IAgentHost host, AgentLog log) =>
        new(config, host, log, MulticastTransport.ForLan());
}

/// <summary>The process: the command line, with Ctrl+C and SIGTERM (QTS's poweroff, systemd) stopping the agent cleanly.</summary>
public static class Program
{
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "The process's entry point: AgentCli is what it runs.")]
    public static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            stop.Cancel();
        });
        // Started from an SSH session (QTS has no nohup), it keeps running once that closes.
        using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, context => context.Cancel = true);
        return await new AgentCli(Console.Out, new ProcessRunner()).RunAsync(args, stop.Token);
    }
}
