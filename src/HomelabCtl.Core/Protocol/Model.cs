namespace HomelabCtl.Protocol;

/// <summary>What the apps can ask an agent to do with its device.</summary>
public enum PowerAction
{
    Shutdown,
    Restart,
    Sleep,
    Hibernate,
}

/// <summary>What kind of device an agent runs on: it decides the icon and the words, not what the device can do.</summary>
public enum DeviceKind
{
    Pc,
    Nas,
}

/// <summary>A network card of the device: its MAC address is what Wake-on-LAN needs once the device is off.</summary>
/// <param name="Mac">E.g. "24:5E:BE:61:BE:FB".</param>
/// <param name="Address">Its IPv4 address, e.g. "192.168.0.236".</param>
/// <param name="PrefixLength">Of its network, e.g. 24: where the wake-up packet's broadcast goes.</param>
public sealed record NetworkCard(string Name, string Mac, string Address, int PrefixLength);

/// <summary>What an agent says about itself and its device.</summary>
/// <param name="AgentId">Stays the same for the device across restarts and updates of the agent (its configuration keeps it).</param>
/// <param name="Host">The device's name, e.g. "DESKTOP-ABC" or "NAS61BEFB".</param>
/// <param name="Os">E.g. "Windows 11 Pro 25H2" or "QTS 5.2.11".</param>
/// <param name="Actions">What it can do (<see cref="PowerAction"/>), in the order the apps show them.</param>
public sealed record AgentInfo(
    string AgentId,
    string Host,
    DeviceKind Kind,
    string Os,
    string Version,
    IReadOnlyList<PowerAction> Actions,
    IReadOnlyList<NetworkCard> Cards);

/// <summary>A volume (a Windows drive, a NAS data volume) and how full it is.</summary>
public sealed record VolumeUsage(string Name, long TotalBytes, long FreeBytes)
{
    public long UsedBytes => TotalBytes - FreeBytes;

    public double UsedPercent => TotalBytes > 0 ? 100.0 * UsedBytes / TotalBytes : 0;
}

/// <summary>A temperature the device reports, e.g. "CPU" or "Disk 2".</summary>
public sealed record Temperature(string Name, double Celsius);

/// <summary>A fan the device reports.</summary>
public sealed record FanSpeed(string Name, int Rpm);

/// <summary>How fast a network card of the device receives and sends, since the previous reading.</summary>
/// <param name="Name">As the device names it, e.g. "Ethernet" or "eth0".</param>
public sealed record NetworkTraffic(string Name, double ReceivedBytesPerSecond, double SentBytesPerSecond);

/// <summary>What a disk's own health check (SMART) says of it, as the device sums it up.</summary>
/// <param name="Name">Its bay, e.g. "Disk 2".</param>
/// <param name="Smart">The device's word for it, e.g. "GOOD", "Warning", "Abnormal".</param>
/// <param name="Good">The check found nothing wrong.</param>
public sealed record DiskHealth(string Name, string Smart, bool Good);

/// <summary>
/// A RAID array a volume is on: how many disks it should have, how many it is without, and what it is doing.
/// </summary>
/// <param name="Name">As the device names it, e.g. "md1".</param>
/// <param name="Volume">The volume on it, as <see cref="VolumeUsage.Name"/> has it, e.g. "Volume 1".</param>
/// <param name="Level">E.g. "raid1", "raid5".</param>
/// <param name="Disks">How many disks it should have.</param>
/// <param name="Missing">How many of them it is without: more than none, and it is degraded.</param>
/// <param name="Action">"idle"; or "recover" (rebuilding onto a disk), "resync", "check", "repair", "reshape".</param>
/// <param name="Progress">How far the action has got (0–100); null while idle, or not told.</param>
public sealed record RaidArray(string Name, string Volume, string Level, int Disks, int Missing, string Action, double? Progress);

/// <summary>A device's state as its agent reads it. A value the device doesn't report is null, or the list is empty.</summary>
public sealed record Vitals
{
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>Since the device started.</summary>
    public TimeSpan Uptime { get; init; }

    /// <summary>All cores together, since the previous reading (0–100).</summary>
    public double? CpuPercent { get; init; }

    public long? MemoryTotalBytes { get; init; }
    public long? MemoryUsedBytes { get; init; }

    public double? MemoryPercent =>
        MemoryTotalBytes is { } total && total > 0 && MemoryUsedBytes is { } used ? 100.0 * used / total : null;

    public IReadOnlyList<VolumeUsage> Volumes { get; init; } = [];
    public IReadOnlyList<Temperature> Temperatures { get; init; } = [];
    public IReadOnlyList<FanSpeed> Fans { get; init; } = [];

    /// <summary>The device's physical network cards that are up; agents before 0.2 report none.</summary>
    public IReadOnlyList<NetworkTraffic> Networks { get; init; } = [];

    /// <summary>Its disks' health checks (a QNAP NAS's); agents before 0.4 report none.</summary>
    public IReadOnlyList<DiskHealth> Disks { get; init; } = [];

    /// <summary>The RAID arrays its volumes are on (a Linux device's); agents before 0.4 report none.</summary>
    public IReadOnlyList<RaidArray> Arrays { get; init; } = [];
}
