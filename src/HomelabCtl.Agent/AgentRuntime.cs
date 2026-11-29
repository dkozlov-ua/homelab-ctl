using HomelabCtl.Discovery;
using HomelabCtl.Net;
using HomelabCtl.Protocol;

namespace HomelabCtl.Agent;

/// <summary>The running agent: the server the apps ask, and the announcements that let them find it.</summary>
public sealed class AgentRuntime : IDisposable
{
    private readonly AgentServer _server;
    private readonly IDatagramTransport _transport;
    private readonly AgentAnnouncer _announcer;
    private readonly AgentLog _log;

    /// <exception cref="InvalidOperationException">The configuration has no homelab code.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">The port is taken.</exception>
    public AgentRuntime(AgentConfig config, IAgentHost host, AgentLog log, IDatagramTransport transport, bool loopbackOnly = false,
        TimeSpan? announcePeriod = null)
    {
        if (config.Code is not { } code)
            throw new InvalidOperationException("No homelab code yet: set it with --set-code (the apps' Settings → Homelab code shows it)");
        _log = log;
        _server = new AgentServer(host, code, config.Port, loopbackOnly, log.Info);
        _server.Start();
        _transport = transport;
        try
        {
            _transport.Start();
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            // The apps can still reach it at its last known address.
            log.Info($"Can't announce on the network: {ex.Message}");
        }
        _announcer = new AgentAnnouncer(_transport, code, host.Describe, _server.Port, announcePeriod);
        var info = host.Describe();
        log.Info($"Agent {info.Version} started on {info.Host} ({info.Os}), port {_server.Port}; can {string.Join(", ", info.Actions.Select(Words.Verb))}");
    }

    public int Port => _server.Port;

    /// <summary>Runs until cancelled (Ctrl+C, SIGTERM, the service stopping).</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (cancellationToken.Register(() => stopped.TrySetResult()))
            await stopped.Task;
    }

    public void Dispose()
    {
        _announcer.Dispose(); // says goodbye first
        _transport.Dispose();
        _server.Dispose();
        _log.Info("Agent stopped");
    }
}
