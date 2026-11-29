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

    /// <summary>
    /// The byte counters of the physical cards that are up (Windows; Linux reads /proc/net/dev): no loopback or
    /// tunnel, a MAC address, and not a virtual adapter (Hyper-V's for WSL, VMware's, VirtualBox's). A service (the
    /// agent) also sees each card's filter drivers as cards of its own, with its MAC address and its traffic
    /// ("Ethernet-WFP Native MAC Layer LightWeight Filter-0000"): of the cards with one MAC address, the one with the
    /// shortest name counts, the card itself.
    /// </summary>
    internal static IReadOnlyList<TrafficCounters> Traffic(IEnumerable<NetworkInterface> interfaces) =>
    [
        .. interfaces
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                && WakeOnLan.FormatMac(n.GetPhysicalAddress().ToString()) is { } mac && mac != "00:00:00:00:00:00")
            .GroupBy(n => n.GetPhysicalAddress().ToString())
            .Select(cards => cards.MinBy(n => n.Name.Length)!)
            .Select(n => (Card: n, Statistics: n.GetIPStatistics()))
            .Select(n => new TrafficCounters(n.Card.Name, (ulong)n.Statistics.BytesReceived, (ulong)n.Statistics.BytesSent)),
    ];
}
