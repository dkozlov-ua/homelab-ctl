using System.Net;
using System.Net.Sockets;
using HomelabCtl.Net;

namespace HomelabCtl.Protocol;

/// <summary>What the agent does for the requests: the device-specific half (the agent's collectors and power actions).</summary>
public interface IAgentHost
{
    /// <summary>The agent and its device as of now (the network cards can change).</summary>
    AgentInfo Describe();

    Task<Vitals> ReadVitalsAsync(CancellationToken cancellationToken);

    /// <summary>Does it: by now the app has its answer. Only an action in <see cref="AgentInfo.Actions"/> gets here.</summary>
    Task PowerAsync(PowerAction action, bool force, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the latest release of the agent ready to install (found, downloaded, checked), and says its version.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is none newer, or it can't be had: the message says why.</exception>
    Task<string> PrepareUpdateAsync(CancellationToken cancellationToken);

    /// <summary>Starts installing what <see cref="PrepareUpdateAsync"/> got ready: it stops this agent, and starts the new one.</summary>
    void InstallUpdate();
}

/// <summary>
/// Answers the apps' requests over TCP, to those that have the homelab code (<see cref="SecureChannel"/>) and are on
/// the local network (<see cref="LanAddress"/>).
/// </summary>
public sealed class AgentServer : IDisposable
{
    /// <summary>The TCP port, unless the agent's configuration says otherwise.</summary>
    public const int DefaultPort = 47872;

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RefusalLogInterval = TimeSpan.FromMinutes(1);

    private readonly IAgentHost _host;
    private readonly byte[] _key;
    private readonly Action<string>? _log;
    private readonly TimeSpan _powerDelay;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<TcpClient> _clients = [];
    private readonly Func<IPAddress, bool> _allowed;
    private readonly int _maxClients;
    private DateTime _lastRefusalLogged = DateTime.MinValue;

    /// <param name="port">The TCP port; 0 picks a free one (<see cref="Port"/>).</param>
    /// <param name="loopbackOnly">Listen on this device only (the tests); otherwise on every network.</param>
    /// <param name="powerDelay">How long after answering a power request it goes ahead: the answer gets out first (1 s unless a test says otherwise).</param>
    /// <param name="allowed">Who may ask: the local network unless a test says otherwise.</param>
    /// <param name="maxClients">Links at once (16): more apps than a homelab has, fewer than would wear the device down.</param>
    public AgentServer(IAgentHost host, string code, int port, bool loopbackOnly = false, Action<string>? log = null,
        TimeSpan? powerDelay = null, Func<IPAddress, bool>? allowed = null, int maxClients = 16)
    {
        _maxClients = maxClients;
        _host = host;
        _key = HomelabCode.Key(code);
        _log = log;
        _powerDelay = powerDelay ?? TimeSpan.FromSeconds(1);
        _allowed = allowed ?? LanAddress.IsLocal;
        if (loopbackOnly)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
        }
        else
        {
            _listener = new TcpListener(IPAddress.IPv6Any, port);
            _listener.Server.DualMode = true; // IPv4 too
        }
    }

    /// <summary>The port it listens on, once started.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <exception cref="SocketException">The port is in use, or not allowed.</exception>
    public void Start()
    {
        _listener.Server.ExclusiveAddressUse = true;
        _listener.Start();
        _ = AcceptLoopAsync();
    }

    private async Task AcceptLoopAsync()
    {
        while (true)
        {
            var client = await AcceptAsync();
            if (client is null) return;

            var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            lock (_clients)
            {
                if (_clients.Count >= _maxClients || !_allowed(remote))
                {
                    client.Dispose();
                    continue;
                }
                _clients.Add(client);
            }
            _ = ServeAsync(client, remote);
        }
    }

    /// <summary>The next connection; null once stopping.</summary>
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Only the OS fails an accept (a connection reset before it was taken): it carries on.")]
    private async Task<TcpClient?> AcceptAsync()
    {
        while (true)
        {
            try
            {
                return await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return null;
            }
            catch (SocketException)
            {
                // That one connection failed.
            }
        }
    }

    private async Task ServeAsync(TcpClient client, IPAddress remoteAddress)
    {
        var remote = LanAddress.Plain(remoteAddress).ToString();
        try
        {
            client.NoDelay = true;
            SecureChannel channel;
            using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                handshake.CancelAfter(HandshakeTimeout);
                channel = await SecureChannel.AcceptAsync(client.GetStream(), _key, handshake.Token);
            }

            using (channel)
            {
                var first = true;
                while (true)
                {
                    byte[] message;
                    using (var idle = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                    {
                        idle.CancelAfter(IdleTimeout);
                        try
                        {
                            message = await channel.ReceiveAsync(idle.Token);
                        }
                        catch (WrongCodeException) when (first)
                        {
                            LogRefusal(remote);
                            await channel.RefuseAsync(_stop.Token);
                            return;
                        }
                    }

                    var request = AgentJson.Read<AgentRequest>(message);
                    if (first) _log?.Invoke($"{request.From ?? "An app"} ({remote}) connected");
                    first = false;
                    var response = await AnswerAsync(request, remote);
                    await channel.SendAsync(AgentJson.Write(response), _stop.Token);
                    if (response.Accepted && request.Op == AgentRequest.Power) _ = PowerLaterAsync(request.Action, request.Force);
                }
            }
        }
        catch (Exception)
        {
            // It went away, timed out or sent something else: drop it.
        }
        finally
        {
            lock (_clients) _clients.Remove(client);
            client.Dispose();
        }
    }

    private void LogRefusal(string remote)
    {
        // Someone trying codes mustn't fill the log.
        if (DateTime.UtcNow - _lastRefusalLogged < RefusalLogInterval) return;
        _lastRefusalLogged = DateTime.UtcNow;
        _log?.Invoke($"Refused {remote}: wrong homelab code");
    }

    private async Task<AgentResponse> AnswerAsync(AgentRequest request, string remote)
    {
        try
        {
            switch (request.Op)
            {
                case AgentRequest.Hello:
                    return new AgentResponse { Info = _host.Describe() };

                case AgentRequest.Status:
                    return new AgentResponse { Vitals = await _host.ReadVitalsAsync(_stop.Token) };

                case AgentRequest.Power:
                    if (!_host.Describe().Actions.Contains(request.Action))
                        return new AgentResponse { Error = $"This device can't {Words.Verb(request.Action)}" };
                    _log?.Invoke($"{request.From ?? "An app"} ({remote}) asked to {Words.Verb(request.Action)}{(request.Force ? ", closing apps" : "")}");
                    return new AgentResponse { Accepted = true };

                case AgentRequest.Update:
                    _log?.Invoke($"{request.From ?? "An app"} ({remote}) asked to update the agent");
                    var version = await _host.PrepareUpdateAsync(_stop.Token);
                    _log?.Invoke($"Updating the agent to {version}");
                    _ = UpdateLaterAsync();
                    return new AgentResponse { Accepted = true, UpdateVersion = version };

                default:
                    return new AgentResponse { Error = $"Unknown request '{request.Op}'" };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AgentResponse { Error = ex.Message };
        }
    }

    private async Task PowerLaterAsync(PowerAction action, bool force)
    {
        try
        {
            await Task.Delay(_powerDelay, _stop.Token);
            await _host.PowerAsync(action, force, _stop.Token);
        }
        catch (OperationCanceledException)
        {
            // The agent is stopping.
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Couldn't {Words.Verb(action)}: {ex.Message}");
        }
    }

    /// <summary>Installs the update once the answer is out (it goes ahead even if the app has gone meanwhile).</summary>
    private async Task UpdateLaterAsync()
    {
        try
        {
            await Task.Delay(_powerDelay, _stop.Token);
            _host.InstallUpdate();
        }
        catch (OperationCanceledException)
        {
            // The agent is stopping.
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Couldn't update the agent: {ex.Message}");
        }
    }

    /// <summary>Stops listening and drops every link.</summary>
    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _listener.Stop();
        lock (_clients)
        {
            foreach (var client in _clients) client.Dispose();
            _clients.Clear();
        }
    }
}
