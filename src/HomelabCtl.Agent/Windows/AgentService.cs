using System.Diagnostics.CodeAnalysis;
using System.Runtime.Versioning;
using System.ServiceProcess;

namespace HomelabCtl.Agent.Windows;

/// <summary>The agent as a Windows service: started by Windows at boot (before anyone logs on, e.g. after a wake-up), stopped at shutdown.</summary>
[SupportedOSPlatform("windows")]
[ExcludeFromCodeCoverage(Justification = "Only the Service Control Manager can run it; the agent it runs is tested as AgentRuntime.")]
internal sealed class AgentService(Func<CancellationToken, Task> run) : ServiceBase
{
    private CancellationTokenSource? _stop;
    private Task? _running;

    public static void Run(Func<CancellationToken, Task> run) => ServiceBase.Run(new AgentService(run)
    {
        ServiceName = ServiceInstaller.ServiceName,
        CanShutdown = true,
    });

    protected override void OnStart(string[] args)
    {
        _stop = new CancellationTokenSource();
        _running = Task.Run(() => run(_stop.Token));
        // It couldn't start (e.g. no homelab code yet, its log says): Windows shows the service stopped, not running idle.
        _running.ContinueWith(_ => Stop(), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    protected override void OnStop() => StopAgent();

    // Says goodbye to the apps before Windows goes down, so they show it as off at once.
    protected override void OnShutdown() => StopAgent();

    private void StopAgent()
    {
        _stop?.Cancel();
        try
        {
            _running?.Wait(TimeSpan.FromSeconds(10));
        }
        catch (AggregateException)
        {
            // It had failed: the log says why.
        }
    }
}
