using System.Net;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;
using HomelabCtl.Updates;

namespace HomelabCtl.Monitoring;

public enum DeviceState
{
    /// <summary>Not read yet.</summary>
    Checking,

    /// <summary>Its agent answers.</summary>
    Online,

    /// <summary>Its agent doesn't answer: the device is off, asleep, or off the network.</summary>
    Offline,

    /// <summary>Its agent answers, with another homelab code: it can't be read or controlled.</summary>
    WrongCode,

    /// <summary>The device answers, its agent doesn't (stopped, or not started yet): it is on, but can't be read or controlled.</summary>
    NoAgent,

    /// <summary>A wake-up packet went out: until the agent answers.</summary>
    Waking,

    /// <summary>It agreed to shut down: until its agent stops answering.</summary>
    ShuttingDown,

    /// <summary>It agreed to sleep or hibernate: until its agent stops answering.</summary>
    Sleeping,

    /// <summary>It agreed to restart: until its agent has stopped answering and answers again.</summary>
    Restarting,

    /// <summary>Its agent is updating itself: until it answers as the new version. The device stays on.</summary>
    UpdatingAgent,
}

/// <summary>A device as the app sees it now.</summary>
/// <param name="Vitals">Its latest reading; kept while it is off, as the last one.</param>
/// <param name="Error">Why the latest read, wake-up or power action failed.</param>
/// <param name="LastSeen">When its agent last answered.</param>
public sealed record DeviceSnapshot(DeviceState State, Vitals? Vitals = null, string? Error = null, DateTimeOffset? LastSeen = null)
{
    public bool IsOn => State is DeviceState.Online or DeviceState.ShuttingDown or DeviceState.Sleeping or DeviceState.UpdatingAgent;
}

/// <summary>
/// Reads one device's agent every few seconds and follows what happens to it: on, off, waking up after a wake-up
/// packet, going down after a shutdown. A command answers once it is under way; the state says how it went.
/// </summary>
public sealed class DeviceMonitor : IAsyncDisposable
{
    public sealed record Timings(TimeSpan Wake, TimeSpan Down, TimeSpan Restart, TimeSpan Update)
    {
        /// <summary>
        /// A PC can take a while to POST and log in; a NAS longer still to check its disks. An agent's update is
        /// downloaded before it is agreed to: installing it takes seconds.
        /// </summary>
        public static readonly Timings Default = new(Wake: TimeSpan.FromMinutes(5), Down: TimeSpan.FromMinutes(3), Restart: TimeSpan.FromMinutes(10),
            Update: TimeSpan.FromMinutes(3));
    }

    /// <summary>Failed reads in a row before a device that was on counts as off: one slow answer isn't an outage.</summary>
    private const int FailuresBeforeOffline = 2;

    private readonly string _code;
    private readonly Func<(IPAddress? Address, int Port)> _locate;
    private readonly IWakeSender _wake;
    private readonly TimeProvider _time;
    private readonly Timings _timings;
    private readonly string _from;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _link = new(1, 1);
    private TaskCompletionSource _poke = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private AgentClient? _client;
    private Task? _loop;
    private int _failures;
    private (DeviceState State, DateTimeOffset Deadline, bool SeenOffline)? _transition;
    private volatile Version? _updateTo;

    /// <param name="locate">Where the agent is now: where it was heard, or last known.</param>
    /// <param name="from">This device's name, for the agent's log; the machine name unless the platform knows better (Android).</param>
    public DeviceMonitor(DeviceSettings device, string code, Func<(IPAddress? Address, int Port)> locate, IWakeSender wake,
        TimeSpan period, TimeProvider? time = null, Timings? timings = null, string? from = null)
    {
        _from = from ?? Environment.MachineName;
        Device = device;
        _code = code;
        _locate = locate;
        _wake = wake;
        Period = period;
        _time = time ?? TimeProvider.System;
        _timings = timings ?? Timings.Default;
    }

    /// <summary>The device as registered; the app updates it as the agent's announcements change it.</summary>
    public DeviceSettings Device { get; set; }

    public TimeSpan Period { get; set; }

    public DeviceSnapshot Snapshot { get; private set; } = new(DeviceState.Checking);

    /// <summary>The snapshot changed; raised on a background thread.</summary>
    public event Action<DeviceSnapshot>? Changed;

    /// <summary>
    /// Starts polling, on the thread pool whatever thread starts it (the UI thread, in the apps): its awaits then never
    /// wait for that thread, which may be waiting for it to stop.
    /// </summary>
    public void Start() => _loop ??= Task.Run(LoopAsync);

    /// <summary>Reads it now rather than at the next period (e.g. it was just heard on the network).</summary>
    public void Poke()
    {
        lock (_lock) _poke.TrySetResult();
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            await PollAsync();
            Task poked;
            lock (_lock)
            {
                if (_poke.Task.IsCompleted) _poke = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                poked = _poke.Task;
            }
            try
            {
                await Task.WhenAny(Task.Delay(Period, _time, _stop.Token), poked).WaitAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One read, and what it means for the state.</summary>
    internal async Task PollAsync()
    {
        try
        {
            // While its agent updates, what version answers tells when it is done.
            var updated = false;
            if (_updateTo is { } target && Snapshot.State == DeviceState.UpdatingAgent)
                updated = Releases.Parse((await WithClientAsync((client, ct) => client.HelloAsync(ct), _stop.Token)).Version) >= target;
            var vitals = await WithClientAsync((client, ct) => client.StatusAsync(ct), _stop.Token);
            Succeeded(vitals, updated);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // Stopping.
        }
        catch (WrongCodeException ex)
        {
            Update(_ => (DeviceState.WrongCode, ex.Message));
        }
        catch (AgentNotRunningException)
        {
            Failed(agentStopped: true);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException)
        {
            Failed(agentStopped: false);
        }
    }

    /// <summary>Sends the wake-up packet.</summary>
    /// <exception cref="InvalidOperationException">No MAC address is known for it.</exception>
    /// <exception cref="LinkException">The packet couldn't go out.</exception>
    public async Task WakeAsync(CancellationToken cancellationToken)
    {
        var mac = WakeOnLan.ParseMac(Device.Mac)
            ?? throw new InvalidOperationException($"No MAC address is known for {Device.Name}: its agent must be heard once while it is on");
        var last = IPAddress.TryParse(Device.Address, out var address) ? address : null;
        await _wake.SendAsync(WakeOnLan.MagicPacket(mac), WakeOnLan.Targets(last, Device.PrefixLength), cancellationToken);
        Begin(DeviceState.Waking, _timings.Wake);
    }

    /// <summary>Asks the agent to shut down, restart, sleep or hibernate.</summary>
    /// <exception cref="LinkException">The agent can't be reached, or refused (<see cref="AgentRefusedException"/>).</exception>
    public async Task PowerAsync(PowerAction action, bool force, CancellationToken cancellationToken)
    {
        await WithClientAsync(async (client, ct) =>
        {
            await client.PowerAsync(action, force, ct);
            return true;
        }, cancellationToken);
        switch (action)
        {
            case PowerAction.Restart:
                Begin(DeviceState.Restarting, _timings.Restart);
                break;
            case PowerAction.Shutdown:
                Begin(DeviceState.ShuttingDown, _timings.Down);
                break;
            default:
                Begin(DeviceState.Sleeping, _timings.Down);
                break;
        }
    }

    /// <summary>
    /// Asks its agent to update itself to the latest release: once the agent has it (downloaded and checked), it
    /// installs it and restarts, and the device is <see cref="DeviceState.UpdatingAgent"/> until it answers as the new
    /// version. Returns that version.
    /// </summary>
    /// <exception cref="LinkException">The agent can't be reached, or refused (<see cref="AgentRefusedException"/>: up to date, can't get it, too old).</exception>
    public async Task<string> UpdateAgentAsync(CancellationToken cancellationToken)
    {
        var version = await WithClientAsync((client, ct) => client.UpdateAgentAsync(ct), cancellationToken);
        _updateTo = Releases.Parse(version);
        Begin(DeviceState.UpdatingAgent, _timings.Update);
        return version;
    }

    /// <summary>Runs a request on the link, connecting first if there is none; a failed request drops the link.</summary>
    private async Task<T> WithClientAsync<T>(Func<AgentClient, CancellationToken, Task<T>> request, CancellationToken cancellationToken)
    {
        await _link.WaitAsync(cancellationToken);
        try
        {
            if (_client is null)
            {
                var (address, port) = _locate();
                if (address is null) throw new LinkException($"{Device.Name} hasn't been heard on the network yet");
                _client = await AgentClient.ConnectAsync(address, port, _code, Device.Name, cancellationToken);
                _client.From = _from;
            }
            try
            {
                return await request(_client, cancellationToken);
            }
            catch (Exception ex) when (ex is not AgentRefusedException)
            {
                _client.Dispose();
                _client = null;
                throw;
            }
        }
        finally
        {
            _link.Release();
        }
    }

    private void Begin(DeviceState state, TimeSpan timeout)
    {
        Update(_ =>
        {
            _transition = (state, _time.GetUtcNow() + timeout, false);
            return (state, null);
        });
        Poke();
    }

    /// <param name="updated">Its agent answered as the version it updates to.</param>
    private void Succeeded(Vitals vitals, bool updated)
    {
        var now = _time.GetUtcNow();
        Update(snapshot =>
        {
            _failures = 0;
            switch (_transition)
            {
                case { State: DeviceState.UpdatingAgent } when updated:
                    _transition = null;
                    return (DeviceState.Online, null);
                case { State: DeviceState.UpdatingAgent } t when now > t.Deadline:
                    _transition = null;
                    return (DeviceState.Online, $"Its agent didn't update within {Words.Duration(_timings.Update)}: its log (agent.log) says why");
                case { State: DeviceState.UpdatingAgent } t:
                    return (t.State, null);
                case { State: DeviceState.ShuttingDown or DeviceState.Sleeping } t when now > t.Deadline:
                    _transition = null;
                    return (DeviceState.Online, $"Still on {Words.Duration(_timings.Down)} after it agreed to {(t.State == DeviceState.Sleeping ? "sleep" : "shut down")}");
                case { State: DeviceState.ShuttingDown or DeviceState.Sleeping } t:
                    return (t.State, null);
                case { State: DeviceState.Restarting, SeenOffline: false } t when now <= t.Deadline:
                    return (t.State, null);
                default:
                    _transition = null;
                    return (DeviceState.Online, null);
            }
        }, vitals, now);
    }

    /// <summary>
    /// A read failed: the device is off (it doesn't answer), or on without its agent (it refuses), unless that is what
    /// a command under way expects. Being off is no error: the state says it.
    /// </summary>
    private void Failed(bool agentStopped)
    {
        var now = _time.GetUtcNow();
        Update(snapshot =>
        {
            _failures++;
            switch (_transition)
            {
                case { State: DeviceState.Waking } t when now > t.Deadline:
                    _transition = null;
                    return (DeviceState.Offline, $"Didn't wake up within {Words.Duration(_timings.Wake)}: is Wake-on-LAN on in its settings?");
                case { State: DeviceState.Waking }:
                    return (DeviceState.Waking, null);
                case { State: DeviceState.Restarting } t when now > t.Deadline:
                    _transition = null;
                    return (DeviceState.Offline, $"Didn't come back within {Words.Duration(_timings.Restart)} of restarting");
                case { State: DeviceState.Restarting } t:
                    _transition = t with { SeenOffline = true };
                    return (DeviceState.Restarting, null);
                case { State: DeviceState.ShuttingDown or DeviceState.Sleeping }:
                    _transition = null;
                    return (DeviceState.Offline, null);
                case { State: DeviceState.UpdatingAgent } t when now > t.Deadline:
                    _transition = null;
                    return (agentStopped ? DeviceState.NoAgent : DeviceState.Offline,
                        $"Its agent didn't come back within {Words.Duration(_timings.Update)} of updating: its log (agent.log) says why");
                case { State: DeviceState.UpdatingAgent }:
                    return (DeviceState.UpdatingAgent, null);
            }
            if (agentStopped) return (DeviceState.NoAgent, null);
            var wasOn = snapshot.State is DeviceState.Online;
            return (wasOn && _failures < FailuresBeforeOffline ? DeviceState.Online : DeviceState.Offline, null);
        });
    }

    /// <summary>Changes the snapshot under the lock, and tells when it changed.</summary>
    private void Update(Func<DeviceSnapshot, (DeviceState State, string? Error)> next, Vitals? vitals = null, DateTimeOffset? seen = null)
    {
        DeviceSnapshot before, after;
        lock (_lock)
        {
            before = Snapshot;
            var (state, error) = next(before);
            after = new DeviceSnapshot(state, vitals ?? before.Vitals, error, seen ?? before.LastSeen);
            Snapshot = after;
        }
        if (after != before) Changed?.Invoke(after);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_loop is not null) await _loop;
        await _link.WaitAsync();
        _client?.Dispose();
        _client = null;
        _link.Release();
    }
}
