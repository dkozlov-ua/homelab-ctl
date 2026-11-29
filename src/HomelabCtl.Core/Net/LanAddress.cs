using System.Net;
using System.Net.Sockets;

namespace HomelabCtl.Net;

/// <summary>
/// The addresses of the local network: what the agents answer and the apps talk to, so that the homelab stays on the
/// local network even when a port is forwarded to it by mistake.
/// </summary>
public static class LanAddress
{
    /// <summary>An IPv4 address mapped into IPv6 (as a dual-mode socket sees IPv4 peers), as itself; any other as it is.</summary>
    public static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>
    /// This host (loopback), a private IPv4 network (10/8, 172.16/12, 192.168/16), IPv4 link-local (169.254/16), or
    /// an IPv6 unique local (fc00::/7) or link-local (fe80::/10) address; an IPv4 address mapped into IPv6 counts as
    /// itself.
    /// </summary>
    public static bool IsLocal(IPAddress address)
    {
        address = Plain(address);
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
        // IPv6 (an IPAddress is one or the other).
        var v6 = address.GetAddressBytes();
        return (v6[0] & 0xFE) == 0xFC || (v6[0] == 0xFE && (v6[1] & 0xC0) == 0x80);
    }

    /// <summary>The broadcast address of an IPv4 network, e.g. 192.168.0.255 for 192.168.0.236/24; null for IPv6 or a bad prefix.</summary>
    public static IPAddress? Broadcast(IPAddress address, int prefixLength)
    {
        address = Plain(address);
        if (address.AddressFamily != AddressFamily.InterNetwork || prefixLength is < 1 or > 30) return null;
        var value = (uint)IPAddress.NetworkToHostOrder(BitConverter.ToInt32(address.GetAddressBytes()));
        var host = uint.MaxValue >> prefixLength;
        var broadcast = (int)(value | host);
        return new IPAddress(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(broadcast)));
    }
}
