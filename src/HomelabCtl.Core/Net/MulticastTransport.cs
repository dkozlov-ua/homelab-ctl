using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace HomelabCtl.Net;

/// <summary>Carries the announcements between the agents and the apps of a network.</summary>
public interface IDatagramTransport : IDisposable
{
    /// <summary>A datagram arrived from <c>from</c>; raised on a background thread.</summary>
    event Action<byte[], IPAddress>? Received;

    void Start();

    /// <summary>Sends a datagram to everyone listening; failures are ignored (the next one goes out a few seconds later).</summary>
    void Send(byte[] datagram);
}

/// <summary>
/// UDP multicast on 239.255.47.71 (a group local to the organisation's network, which routers don't forward further,
/// next to UPS Tools' 239.255.47.70), on every network the device is on, so that the apps hear the agents without being
/// told where to look.
/// </summary>
public sealed class MulticastTransport : IDatagramTransport
{
    public static readonly IPAddress Group = IPAddress.Parse("239.255.47.71");

    /// <summary>The UDP port of the announcements, the same everywhere.</summary>
    public const int DefaultPort = 47871;

    private readonly int _port;
    private readonly IPAddress _bind;
    private readonly Func<IReadOnlyList<IPAddress>> _interfaces;
    private readonly Socket _socket;
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<IPAddress> _joined = [];
    private readonly TimeProvider _time;
    private readonly int _bufferSize;
    private DateTimeOffset _interfacesCheckedAt;

    /// <param name="bind">Where to listen: <see cref="IPAddress.Any"/>, or <see cref="IPAddress.Loopback"/> for this device only (the tests: no firewall prompt).</param>
    /// <param name="interfaces">The IPv4 addresses of the networks to announce on, asked again as networks come and go.</param>
    public MulticastTransport(int port, IPAddress bind, Func<IReadOnlyList<IPAddress>> interfaces, TimeProvider? time = null)
        : this(port, bind, interfaces, time, 64 * 1024)
    {
    }

    /// <param name="bufferSize">The largest datagram it takes (a test makes it small, to see a bigger one dropped).</param>
    internal MulticastTransport(int port, IPAddress bind, Func<IReadOnlyList<IPAddress>> interfaces, TimeProvider? time, int bufferSize)
    {
        _bufferSize = bufferSize;
        _port = port;
        _bind = bind;
        _interfaces = interfaces;
        _time = time ?? TimeProvider.System;
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); // other copies on this device listen too
        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
    }

    /// <summary>On every network of this device (<paramref name="networks"/>, or <see cref="SystemNetworks"/>).</summary>
    public static MulticastTransport ForLan(int port = DefaultPort, Func<IReadOnlyList<IPAddress>>? networks = null) =>
        new(port, IPAddress.Any, networks ?? SystemNetworks);

    /// <summary>On this device only: the tests, and nothing that needs a firewall rule.</summary>
    public static MulticastTransport ForLoopback(int port) => new(port, IPAddress.Loopback, () => [IPAddress.Loopback]);

    /// <summary>The IPv4 addresses of this device's networks that are up and carry multicast, loopback aside.</summary>
    public static IReadOnlyList<IPAddress> SystemNetworks() => SystemNetworks(NetworkInterface.GetAllNetworkInterfaces);

    internal static IReadOnlyList<IPAddress> SystemNetworks(Func<NetworkInterface[]> interfaces)
    {
        try
        {
            return [.. interfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast
                    && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    // Never null: a datagram can come in before anyone listens (the loop runs on its own), and is then dropped.
    public event Action<byte[], IPAddress>? Received = (_, _) => { };

    public void Start()
    {
        _socket.Bind(new IPEndPoint(_bind, _port));
        JoinNetworks();
        _ = Task.Run(ReceiveLoopAsync); // on the thread pool, not the thread that joined (the UI thread, in the apps)
    }

    private void JoinNetworks()
    {
        _interfacesCheckedAt = _time.GetUtcNow();
        foreach (var address in _interfaces())
        {
            lock (_joined)
            {
                if (_joined.Contains(address)) continue;
                try
                {
                    _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, address));
                    _joined.Add(address);
                }
                catch (SocketException)
                {
                    // Not ready yet (or not this device's): tried again later.
                }
            }
        }
    }

    public void Send(byte[] datagram)
    {
        // A network that came up since (e.g. Wi-Fi reconnected) joins the group too.
        if (_time.GetUtcNow() - _interfacesCheckedAt > TimeSpan.FromSeconds(30)) JoinNetworks();

        var target = new IPEndPoint(Group, _port);
        foreach (var address in _interfaces())
        {
            try
            {
                lock (_socket)
                {
                    _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
                    _socket.SendTo(datagram, target);
                }
            }
            catch (SocketException)
            {
                // That network is going away: the others still get it.
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[_bufferSize];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        // Until stopped: a receive stopped (or started stopped) throws, and ends it below.
        while (true)
        {
            try
            {
                var result = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _stop.Token);
                Received!.Invoke(buffer[..result.ReceivedBytes], ((IPEndPoint)result.RemoteEndPoint).Address);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                // e.g. a datagram too big, or a network that went away: carry on.
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _socket.Dispose();
    }
}
