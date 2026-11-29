using System.Collections.Concurrent;
using System.Net;
using HomelabCtl.Agent;
using HomelabCtl.Net;
using HomelabCtl.Protocol;

namespace HomelabCtl.Tests.Support;

/// <summary>A network of <see cref="MemoryTransport"/>s: what one sends, all of them get at once (the sender too, as multicast does).</summary>
public sealed class MemoryNetwork
{
    private readonly List<MemoryTransport> _members = [];

    public MemoryTransport Join(IPAddress? address = null)
    {
        var transport = new MemoryTransport(this, address ?? IPAddress.Loopback);
        lock (_members) _members.Add(transport);
        return transport;
    }

    public int Sent { get; private set; }

    internal void Deliver(byte[] datagram, IPAddress from)
    {
        MemoryTransport[] members;
        lock (_members)
        {
            Sent++;
            members = [.. _members];
        }
        foreach (var member in members) member.Deliver(datagram, from);
    }

    internal void Leave(MemoryTransport transport)
    {
        lock (_members) _members.Remove(transport);
    }
}

public sealed class MemoryTransport(MemoryNetwork network, IPAddress address) : IDatagramTransport
{
    public event Action<byte[], IPAddress>? Received;

    public bool Started { get; private set; }
    public bool Disposed { get; private set; }
    public Exception? StartFailure { get; init; }

    public List<byte[]> SentDatagrams { get; } = [];

    public void Start()
    {
        if (StartFailure is not null) throw StartFailure;
        Started = true;
    }

    public void Send(byte[] datagram)
    {
        lock (SentDatagrams) SentDatagrams.Add(datagram);
        network.Deliver(datagram, address);
    }

    internal void Deliver(byte[] datagram, IPAddress from)
    {
        if (Started && !Disposed) Received?.Invoke(datagram, from);
    }

    /// <summary>As if it came from elsewhere on the network.</summary>
    public void Inject(byte[] datagram, IPAddress from) => Received?.Invoke(datagram, from);

    public void Dispose()
    {
        Disposed = true;
        network.Leave(this);
    }
}

/// <summary>An agent's device, as the tests want it.</summary>
public sealed class FakeHost : IAgentHost
{
    public AgentInfo Info { get; set; } = Sample.Info();

    /// <summary>Where its server listens, when a test runs one.</summary>
    public int Port { get; set; }

    public Func<Vitals> Vitals { get; set; } = () => new Vitals { Timestamp = DateTimeOffset.Now, CpuPercent = 12.5 };

    public Exception? PowerFailure { get; set; }

    public ConcurrentQueue<(PowerAction Action, bool Force)> PowerCalls { get; } = new();

    public TaskCompletionSource Powered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public AgentInfo Describe() => Info;

    public Task<Vitals> ReadVitalsAsync(CancellationToken cancellationToken) => Task.FromResult(Vitals());

    public Task PowerAsync(PowerAction action, bool force, CancellationToken cancellationToken)
    {
        PowerCalls.Enqueue((action, force));
        Powered.TrySetResult();
        return PowerFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
    }
}

/// <summary>Commands answered from a script; what was asked is kept.</summary>
public sealed class FakeRunner : ICommandRunner
{
    public List<(string File, IReadOnlyList<string> Arguments)> Calls { get; } = [];

    /// <summary>The answer to a command line ("file arg arg"); unknown lines answer <see cref="Default"/>.</summary>
    public Dictionary<string, CommandResult> Answers { get; } = [];

    public CommandResult Default { get; set; } = new(0, "");

    public Exception? Failure { get; set; }

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        lock (Calls) Calls.Add((file, arguments));
        if (Failure is not null) throw Failure;
        var line = string.Join(' ', [Path.GetFileName(file), .. arguments]);
        return Task.FromResult(Answers.GetValueOrDefault(line, Default));
    }

    public IEnumerable<string> Lines => Calls.Select(c => string.Join(' ', [Path.GetFileName(c.File), .. c.Arguments]));
}

/// <summary>Records the magic packets instead of sending them.</summary>
public sealed class FakeWakeSender : IWakeSender
{
    public List<(byte[] Packet, IReadOnlyList<IPEndPoint> Targets)> Sent { get; } = [];

    public Exception? Failure { get; set; }

    public Task SendAsync(byte[] packet, IReadOnlyList<IPEndPoint> targets, CancellationToken cancellationToken)
    {
        if (Failure is not null) throw Failure;
        Sent.Add((packet, targets));
        return Task.CompletedTask;
    }
}

public static class Sample
{
    public const string Code = "7KQ2-M9XD-4FTB-R1WE";
    public const string OtherCode = "0000-1111-2222-3333";

    public static AgentInfo Info(string id = "agent-1", string host = "NAS61BEFB", DeviceKind kind = DeviceKind.Nas,
        IReadOnlyList<PowerAction>? actions = null, string address = "127.0.0.1") =>
        new(id, host, kind, "QTS 5.2.11", "0.1.0", actions ?? [PowerAction.Shutdown, PowerAction.Restart],
            [new NetworkCard("eth0", "24:5E:BE:61:BE:FB", address, 24)]);

    /// <summary>A folder of its own under the temp folder, deleted with the returned object.</summary>
    public static TempFolder Folder() => new();
}

public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hlc-tests", Guid.NewGuid().ToString("N"));

    public TempFolder() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public static class Wait
{
    /// <summary>Waits for a condition the code under test reaches on another thread.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException($"Timed out waiting for {what}");
            await Task.Delay(10);
        }
    }
}
