using System.Net;
using UpsTools.Core;
using UpsTools.Core.Sharing;

namespace HomelabCtl.App.Services;

/// <summary>A UPS of the UPS Tools mesh, as the app last read it.</summary>
/// <param name="Key">How the mesh names it (<see cref="SharingHub.KeyOf"/>): what a UPS widget keeps.</param>
/// <param name="Title">What the device connected to it calls it, e.g. "Desk".</param>
/// <param name="Holder">The device connected to it over Bluetooth, which the app reads it through; null: none is.</param>
/// <param name="Status">Its latest reading; kept while a read fails, as the last one.</param>
/// <param name="Error">Why the latest read failed, or why there is none.</param>
public sealed record UpsReading(string Key, string Title, string? Holder, UpsStatus? Status, string? Error, DateTimeOffset? ReadAt);

/// <summary>
/// The app as a member of a UPS Tools mesh that only listens: it hears the devices' announcements (UDP multicast,
/// sealed with the sharing code) and reads each UPS from the device connected to it, as another UPS Tools would,
/// with UPS Tools' own protocol (the external/ups-tools submodule). It never announces itself, so the mesh doesn't
/// know it is there: it can't take a UPS over, or change which device connects to one.
/// </summary>
public sealed class UpsMesh : IAsyncDisposable
{
    /// <summary>A device not heard for this long (3 announcements missed) is gone, as UPS Tools has it.</summary>
    public static readonly TimeSpan Expiry = TimeSpan.FromSeconds(17);

    private readonly string _code;
    private readonly IDiscoveryTransport _transport;
    private readonly TimeProvider _time;
    private readonly Func<IPAddress, int, string, string, IUpsConnection> _connect;
    private readonly byte[] _key;
    private readonly byte[] _fingerprint;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Feed> _feeds = [];
    private readonly ITimer _timer;

    /// <param name="code">The UPS Tools sharing code.</param>
    /// <param name="connect">A link to a UPS through a device (address, port, UPS key, device name); a real one unless a test says otherwise.</param>
    public UpsMesh(string code, IDiscoveryTransport transport, TimeProvider? time = null,
        Func<IPAddress, int, string, string, IUpsConnection>? connect = null, string? from = null)
    {
        _code = code;
        _transport = transport;
        _time = time ?? TimeProvider.System;
        var name = from ?? Environment.MachineName;
        _connect = connect ?? ((address, port, key, pc) => new NetworkUpsConnection(address, port, code, key, pc) { From = $"{name} (Homelab Control)" });
        _key = SharingCode.DiscoveryKey(code);
        _fingerprint = SharingCode.Fingerprint(code);
        _transport.Received += OnReceived;
        _timer = _time.CreateTimer(_ => Expire(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    /// <summary>The UPSes heard of, or their readings, changed; raised on a background thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<UpsReading> Upses
    {
        get
        {
            lock (_lock) return [.. _feeds.Values.Select(f => f.Reading).OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)];
        }
    }

    public UpsReading? Find(string key)
    {
        lock (_lock) return _feeds.GetValueOrDefault(key)?.Reading;
    }

    /// <exception cref="System.Net.Sockets.SocketException">Can't listen (e.g. the port is taken by something else).</exception>
    public void Start() => _transport.Start();

    private void OnReceived(byte[] datagram, IPAddress from)
    {
        var now = _time.GetUtcNow();
        if (Announcement.Open(datagram, _key, _fingerprint, now, out _) is not { } announcement) return;
        var address = from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
        var changed = false;
        lock (_lock)
        {
            if (announcement.Bye)
            {
                // It stopped: whatever it held, nobody holds now (until another one says so, within seconds).
                foreach (var feed in _feeds.Values.Where(f => f.HolderInstance == announcement.Instance))
                    changed |= feed.Release("Its device stopped sharing it");
            }
            else
            {
                foreach (var ups in announcement.Upses)
                {
                    if (!_feeds.TryGetValue(ups.Key, out var feed))
                    {
                        feed = new Feed(this, ups.Key, ups.Title);
                        _feeds[ups.Key] = feed;
                        changed = true;
                    }
                    feed.LastHeard = now;
                    if (ups.Role == UpsRole.Holding)
                        changed |= feed.Hold(announcement.Instance, announcement.Pc, address, announcement.Port, ups.Title, now);
                }
            }
        }
        if (changed) Changed?.Invoke();
    }

    private void Expire()
    {
        var now = _time.GetUtcNow();
        var changed = false;
        List<Feed> gone = [];
        lock (_lock)
        {
            foreach (var feed in _feeds.Values.ToList())
            {
                if (now - feed.LastHeard > Expiry)
                {
                    _feeds.Remove(feed.Key);
                    gone.Add(feed);
                    changed = true;
                }
                else if (feed.HolderHeard is { } heard && now - heard > Expiry)
                {
                    changed |= feed.Release("Its device isn't heard any more");
                }
            }
        }
        foreach (var feed in gone) feed.Release(null);
        if (changed) Changed?.Invoke();
    }

    private void Publish() => Changed?.Invoke();

    public async ValueTask DisposeAsync()
    {
        _transport.Received -= OnReceived;
        await _timer.DisposeAsync();
        List<Feed> feeds;
        lock (_lock)
        {
            feeds = [.. _feeds.Values];
            _feeds.Clear();
        }
        foreach (var feed in feeds) await feed.StopAsync();
        _transport.Dispose();
    }

    /// <summary>Where a UPS is read: the device holding it (its running copy of UPS Tools), at its address.</summary>
    private sealed record Route(string Instance, IPAddress Address, int Port);

    /// <summary>One UPS: who holds it, and the loop that reads it through that device.</summary>
    private sealed class Feed(UpsMesh mesh, string key, string title)
    {
        private CancellationTokenSource? _stop;
        private Task? _reading;

        public string Key { get; } = key;
        public DateTimeOffset LastHeard { get; set; }
        public string? HolderInstance { get; private set; }
        public DateTimeOffset? HolderHeard { get; private set; }
        private Route? _route;

        public UpsReading Reading { get; private set; } = new(key, title, null, null, "No device is connected to it", null);

        /// <summary>Under the mesh's lock: the device that holds it said so; a new device (or address) starts a new read loop.</summary>
        public bool Hold(string instance, string pc, IPAddress address, int port, string upsTitle, DateTimeOffset now)
        {
            HolderHeard = now;
            var route = new Route(instance, address, port);
            var moved = !route.Equals(_route);
            if (!moved && Reading.Title == upsTitle) return false;
            (_route, HolderInstance) = (route, instance);
            Reading = Reading with { Title = upsTitle, Holder = pc, Error = moved ? null : Reading.Error };
            if (moved) StartReading(address, port, pc);
            return true;
        }

        /// <summary>Under the mesh's lock, or once removed: nobody holds it now.</summary>
        public bool Release(string? why)
        {
            if (_route is null) return false;
            (_route, HolderInstance, HolderHeard) = (null, null, null);
            Reading = Reading with { Holder = null, Error = why };
            _ = StopReadingAsync();
            return true;
        }

        private void StartReading(IPAddress address, int port, string pc)
        {
            _ = StopReadingAsync();
            var stop = new CancellationTokenSource();
            _stop = stop;
            var connection = mesh._connect(address, port, Key, pc);
            // On the thread pool, not the thread that heard the UPS (the UI thread, if the mesh's transport was started
            // there): its awaits then never wait for that thread, which may be waiting for it to stop.
            _reading = Task.Run(() => ReadLoopAsync(connection, stop.Token));
        }

        private async Task ReadLoopAsync(IUpsConnection connection, CancellationToken stop)
        {
            await using (connection)
            {
                // Until stopped: a read cancelled (or started cancelled) ends it.
                while (true)
                {
                    try
                    {
                        var status = await connection.ReadAsync(stop);
                        Update(r => r with { Status = status, Error = null, ReadAt = mesh._time.GetUtcNow() }, stop);
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or TimeoutException)
                    {
                        // The connection waits before trying again on its own.
                        Update(r => r with { Error = ex.Message }, stop);
                    }
                }
            }
        }

        private void Update(Func<UpsReading, UpsReading> change, CancellationToken stop)
        {
            lock (mesh._lock)
            {
                if (stop.IsCancellationRequested) return; // a newer loop (or none) owns the reading
                Reading = change(Reading);
            }
            mesh.Publish();
        }

        private Task StopReadingAsync()
        {
            var (stop, reading) = (_stop, _reading);
            (_stop, _reading) = (null, null);
            stop?.Cancel();
            return reading ?? Task.CompletedTask;
        }

        public Task StopAsync() => StopReadingAsync();
    }
}
