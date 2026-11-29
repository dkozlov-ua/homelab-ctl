using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace HomelabCtl.Net;

/// <summary>
/// Wakes a device with a magic packet: 6 bytes of 0xFF and its MAC address 16 times, as a UDP broadcast to port 9 on
/// the local network (255.255.255.255) and on the device's own network (e.g. 192.168.0.255), sent a few times. The
/// device's network card must have Wake-on-LAN on (its BIOS/UEFI and driver settings on a PC; Control Panel → Hardware
/// → General on a QNAP NAS).
/// </summary>
public static class WakeOnLan
{
    public const int Port = 9;

    /// <summary>The MAC address as 6 bytes; null when it isn't one. Takes "24:5E:BE:61:BE:FB", "24-5e-be-61-be-fb", "245EBE61BEFB".</summary>
    public static byte[]? ParseMac(string? text)
    {
        if (text is null) return null;
        var hex = text.Replace(":", "").Replace("-", "").Replace(".", "").Trim();
        if (hex.Length != 12) return null;
        var mac = new byte[6];
        for (var i = 0; i < 6; i++)
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out mac[i])) return null;
        return mac;
    }

    /// <summary>The MAC address as the apps show it, e.g. "24:5E:BE:61:BE:FB"; null when it isn't one.</summary>
    public static string? FormatMac(string? text) => ParseMac(text) is { } mac ? string.Join(':', mac.Select(b => b.ToString("X2"))) : null;

    public static byte[] MagicPacket(byte[] mac)
    {
        if (mac.Length != 6) throw new ArgumentException("A MAC address has 6 bytes", nameof(mac));
        var packet = new byte[6 + 16 * 6];
        Array.Fill(packet, (byte)0xFF, 0, 6);
        for (var i = 0; i < 16; i++) mac.CopyTo(packet, 6 + i * 6);
        return packet;
    }

    /// <summary>Where the packet goes: the local broadcast, and the broadcast of the device's last known network when known.</summary>
    public static IReadOnlyList<IPEndPoint> Targets(IPAddress? lastAddress, int? prefixLength)
    {
        var targets = new List<IPEndPoint> { new(IPAddress.Broadcast, Port) };
        if (lastAddress is not null && prefixLength is { } prefix && LanAddress.Broadcast(lastAddress, prefix) is { } broadcast
            && !broadcast.Equals(IPAddress.Broadcast))
            targets.Add(new IPEndPoint(broadcast, Port));
        return targets;
    }
}

/// <summary>Sends the magic packets (<see cref="WakeOnLan"/>).</summary>
public interface IWakeSender
{
    Task SendAsync(byte[] packet, IReadOnlyList<IPEndPoint> targets, CancellationToken cancellationToken);
}

/// <summary>UDP broadcast, three times a third of a second apart: one packet lost on Wi-Fi doesn't leave the device asleep.</summary>
public sealed class UdpWakeSender : IWakeSender
{
    private readonly TimeSpan _gap;

    public UdpWakeSender(TimeSpan? gap = null) => _gap = gap ?? TimeSpan.FromMilliseconds(330);

    public async Task SendAsync(byte[] packet, IReadOnlyList<IPEndPoint> targets, CancellationToken cancellationToken)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        SocketException? failure = null;
        var sent = false;
        for (var round = 0; round < 3; round++)
        {
            if (round > 0) await Task.Delay(_gap, cancellationToken);
            foreach (var target in targets)
            {
                try
                {
                    await udp.SendAsync(packet, target, cancellationToken);
                    sent = true;
                }
                catch (SocketException ex)
                {
                    failure = ex; // e.g. no network for that broadcast: the other target may still get through
                }
            }
        }
        if (!sent) throw new LinkException($"Couldn't send the wake-up packet: {failure!.Message}", failure);
    }
}
