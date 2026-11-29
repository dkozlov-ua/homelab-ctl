using System.Net.NetworkInformation;
using System.Net.Sockets;
using HomelabCtl.Net;
using HomelabCtl.Protocol;

namespace HomelabCtl.Agent;

/// <summary>The device's network cards that Wake-on-LAN could use: up, with a MAC address and an IPv4 address on the local network.</summary>
public static class NetworkCards
{
    public static IReadOnlyList<NetworkCard> Read() => From(NetworkInterface.GetAllNetworkInterfaces());

    internal static IReadOnlyList<NetworkCard> From(IEnumerable<NetworkInterface> interfaces) =>
    [
        .. interfaces
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => (Card: n, Mac: WakeOnLan.FormatMac(n.GetPhysicalAddress().ToString())))
            .Where(n => n.Mac is not null && n.Mac != "00:00:00:00:00:00")
            .SelectMany(n => n.Card.GetIPProperties().UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && LanAddress.IsLocal(a.Address)
                    && !System.Net.IPAddress.IsLoopback(a.Address))
                .Select(a => new NetworkCard(n.Card.Name, n.Mac!, a.Address.ToString(), a.PrefixLength))),
    ];
}
