using System.Net;
using System.Net.Sockets;
using HomelabCtl.Net;

namespace HomelabCtl.Protocol;

/// <summary>A link to an agent (<see cref="AgentServer"/>): one request at a time.</summary>
public sealed class AgentClient : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(15);

    private readonly SecureChannel _channel;
    private readonly SemaphoreSlim _one = new(1, 1);

    private AgentClient(SecureChannel channel, string device)
    {
        _channel = channel;
        Device = device;
    }

    /// <summary>What the device is called in messages.</summary>
    public string Device { get; }

    /// <summary>This device's name, for the agent's log.</summary>
    public string From { get; set; } = Environment.MachineName;

    /// <summary>How long an answer may take (a test makes it short).</summary>
    internal TimeSpan AnswerTime { get; set; } = AnswerTimeout;

    /// <summary>Connects to the agent at <paramref name="address"/> and checks that both ends have the same code.</summary>
    /// <param name="device">What to call it in messages.</param>
    /// <exception cref="LinkException">It can't be reached, isn't an agent, or the code is wrong (<see cref="WrongCodeException"/> once asked).</exception>
    public static async Task<AgentClient> ConnectAsync(IPAddress address, int port, string code, string device, CancellationToken cancellationToken)
    {
        var tcp = new TcpClient(AddressFamily.InterNetworkV6) { NoDelay = true };
        tcp.Client.DualMode = true;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConnectTimeout);
            try
            {
                await tcp.ConnectAsync(address, port, timeout.Token);
                var channel = await SecureChannel.ConnectAsync(tcp.GetStream(), HomelabCode.Key(code), timeout.Token);
                return new AgentClient(channel, device);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new LinkException($"{device} didn't answer");
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                throw new AgentNotRunningException(device, ex);
            }
            catch (SocketException ex)
            {
                throw new LinkException($"Can't reach {device}: {ex.Message}", ex);
            }
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    public async Task<AgentInfo> HelloAsync(CancellationToken cancellationToken) =>
        (await AskAsync(new AgentRequest { Op = AgentRequest.Hello, From = From }, cancellationToken)).Info
        ?? throw new LinkException("Unexpected answer");

    public async Task<Vitals> StatusAsync(CancellationToken cancellationToken) =>
        (await AskAsync(new AgentRequest { Op = AgentRequest.Status, From = From }, cancellationToken)).Vitals
        ?? throw new LinkException("Unexpected answer");

    /// <summary>Asks the device to shut down, restart or sleep; returns once the agent has agreed to.</summary>
    public async Task PowerAsync(PowerAction action, bool force, CancellationToken cancellationToken)
    {
        var response = await AskAsync(new AgentRequest { Op = AgentRequest.Power, From = From, Action = action, Force = force }, cancellationToken);
        if (!response.Accepted) throw new LinkException("Unexpected answer");
    }

    private async Task<AgentResponse> AskAsync(AgentRequest request, CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(AnswerTime);
            AgentResponse response;
            try
            {
                await _channel.SendAsync(AgentJson.Write(request), limit.Token);
                response = AgentJson.Read<AgentResponse>(await _channel.ReceiveAsync(limit.Token));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new LinkException($"{Device} stopped answering");
            }
            if (response.Error is { } error) throw new AgentRefusedException(error);
            return response;
        }
        finally
        {
            _one.Release();
        }
    }

    public void Dispose()
    {
        _channel.Dispose();
        _one.Dispose();
    }
}

/// <summary>The device answers, but nothing listens on the agent's port: it is on, and its agent isn't running.</summary>
public sealed class AgentNotRunningException(string device, Exception inner) : LinkException($"{device} is on, but its agent isn't running", inner);

/// <summary>The agent answered, but couldn't do what was asked (e.g. a device that can't sleep): the link is fine.</summary>
public sealed class AgentRefusedException(string message) : LinkException(message);
