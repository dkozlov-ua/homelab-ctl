using System.Globalization;
using System.Text.RegularExpressions;
using HomelabCtl.Protocol;

namespace HomelabCtl.Agent.Linux;

/// <summary>What a Linux device reads from <c>/proc</c> and <c>/sys</c>, under a root folder the tests point elsewhere.</summary>
public sealed partial class LinuxVitals(string root = "/", Func<string, (long Total, long Free)?>? volumeSize = null, QnapSysInfo? qnap = null,
    TimeProvider? time = null, TimeSpan? firstInterval = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Func<string, (long Total, long Free)?> _volumeSize = volumeSize ?? DriveSize;
    private CpuMeter? _cpu;
    private TrafficMeter? _traffic;

    private string At(string path) => Path.Combine(root, path.TrimStart('/'));

    public async Task<Vitals> ReadAsync(CancellationToken cancellationToken)
    {
        _cpu ??= new CpuMeter(() => ParseCpu(File.ReadAllText(At("/proc/stat"))), _time, firstInterval);
        _traffic ??= new TrafficMeter(ReadTraffic, _time, firstInterval);
        // At once: each waits a moment the first time.
        var cpu = _cpu.ReadAsync(cancellationToken);
        var traffic = _traffic.ReadAsync(cancellationToken);
        var (total, available) = ParseMemory(File.ReadAllText(At("/proc/meminfo")));
        var temperatures = ReadThermalZones().ToList();
        var fans = new List<FanSpeed>();
        var disks = new List<DiskHealth>();
        if (qnap is not null)
        {
            var extra = await qnap.ReadAsync(cancellationToken);
            temperatures.AddRange(extra.Temperatures.Where(t => temperatures.All(z => z.Name != t.Name)));
            fans.AddRange(extra.Fans);
            disks.AddRange(extra.Disks);
        }
        var (volumes, arrays) = ReadVolumes();
        return new Vitals
        {
            Timestamp = _time.GetLocalNow(),
            Uptime = ParseUptime(File.ReadAllText(At("/proc/uptime"))),
            CpuPercent = await cpu,
            MemoryTotalBytes = total,
            MemoryUsedBytes = total is { } t && available is { } a ? t - a : null,
            Volumes = volumes,
            Temperatures = temperatures,
            Fans = fans,
            Networks = await traffic,
            Disks = disks,
            Arrays = arrays,
        };
    }

    /// <summary>
    /// The counters of /proc/net/dev for the physical cards that are up: those /sys/class/net gives a device (not
    /// lo, bridges, bonds, Docker's or a VPN's), whose operstate is "up".
    /// </summary>
    private IReadOnlyList<TrafficCounters> ReadTraffic()
    {
        var file = At("/proc/net/dev");
        if (!File.Exists(file)) return [];
        var net = At("/sys/class/net");
        return [.. ParseNetDev(File.ReadAllText(file))
            .Where(c => Directory.Exists(Path.Combine(net, c.Name, "device")) && Read(Path.Combine(net, c.Name, "operstate")) == "up")];
    }

    /// <summary>
    /// /proc/net/dev: two lines of headings, then "  eth0: rx_bytes rx_packets … (8 receive fields) tx_bytes …".
    /// </summary>
    internal static IReadOnlyList<TrafficCounters> ParseNetDev(string dev)
    {
        var cards = new List<TrafficCounters>();
        foreach (var line in dev.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            var fields = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 9 || !ulong.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var received)
                || !ulong.TryParse(fields[8], NumberStyles.None, CultureInfo.InvariantCulture, out var sent)) continue;
            cards.Add(new TrafficCounters(line[..colon].Trim(), received, sent));
        }
        return cards;
    }

    /// <summary>The first line of /proc/stat: "cpu  user nice system idle iowait irq softirq steal …"; idle counts iowait too.</summary>
    internal static (ulong Idle, ulong Total) ParseCpu(string stat)
    {
        var line = stat.Split('\n').FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal))
            ?? throw new FormatException("/proc/stat has no cpu line");
        var values = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Select(v => ulong.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        if (values.Length < 4) throw new FormatException("/proc/stat's cpu line is too short");
        // guest and guest_nice (9th and 10th) are already in user and nice.
        var total = values.Take(8).Aggregate(0UL, (sum, v) => sum + v);
        var idle = values[3] + (values.Length > 4 ? values[4] : 0);
        return (idle, total);
    }

    /// <summary>MemTotal and MemAvailable of /proc/meminfo, in bytes.</summary>
    internal static (long? Total, long? Available) ParseMemory(string meminfo)
    {
        long? Field(string name)
        {
            var match = Regex.Match(meminfo, $@"^{name}:\s+(\d+) kB", RegexOptions.Multiline);
            return match.Success ? long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 1024 : null;
        }
        return (Field("MemTotal"), Field("MemAvailable"));
    }

    internal static TimeSpan ParseUptime(string uptime) =>
        TimeSpan.FromSeconds(double.Parse(uptime.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0], CultureInfo.InvariantCulture));

    /// <summary>/sys/class/thermal's zones, e.g. "cpu-thermal" at 43125 (m°C) → CPU 43.1 °C.</summary>
    private IEnumerable<Temperature> ReadThermalZones()
    {
        var folder = At("/sys/class/thermal");
        if (!Directory.Exists(folder)) yield break;
        foreach (var zone in Directory.GetDirectories(folder, "thermal_zone*").Order(StringComparer.Ordinal))
        {
            if (!int.TryParse(Read(Path.Combine(zone, "temp")), NumberStyles.Integer, CultureInfo.InvariantCulture, out var milli) || milli <= 0)
                continue;
            yield return new Temperature(ZoneName(Read(Path.Combine(zone, "type")) ?? Path.GetFileName(zone)), Math.Round(milli / 1000.0, 1));
        }
    }

    private static string? Read(string file) => File.Exists(file) ? File.ReadAllText(file).Trim() : null;

    /// <summary>"cpu-thermal" → "CPU", "gpu_thermal" → "GPU", "x86_pkg_temp" stays.</summary>
    internal static string ZoneName(string type)
    {
        var match = ZonePattern().Match(type);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : type;
    }

    [GeneratedRegex(@"^(cpu|gpu|soc|ddr|npu)[-_]thermal$", RegexOptions.IgnoreCase)]
    private static partial Regex ZonePattern();

    /// <summary>
    /// The volumes worth showing: on a QNAP NAS its data volumes (/share/CE_CACHEDEV1_DATA → "Volume 1"); elsewhere every
    /// filesystem on a real disk (/proc/mounts' /dev/… other than loop and ram devices), each device once. With them,
    /// the RAID arrays they are on (none for a volume whose size can't be read).
    /// </summary>
    private (IReadOnlyList<VolumeUsage> Volumes, IReadOnlyList<RaidArray> Arrays) ReadVolumes()
    {
        var volumes = new List<VolumeUsage>();
        var arrays = new List<RaidArray>();
        foreach (var (name, mountPoint, device) in ParseMounts(File.ReadAllText(At("/proc/mounts"))))
            if (_volumeSize(mountPoint) is { } size)
            {
                volumes.Add(new VolumeUsage(name, size.Total, size.Free));
                arrays.AddRange(ReadArrays(name, device));
            }
        return (volumes, arrays);
    }

    /// <summary>
    /// The md arrays under a volume's device: its /sys/class/block entry (a /dev/mapper/ name is a dm-N whose dm/name
    /// it is), followed down through what each is made of (its slaves) to the arrays, not into them. On a QNAP NAS
    /// that leaves out the arrays of its own system, which always look degraded (built for more disks than it has).
    /// </summary>
    private IEnumerable<RaidArray> ReadArrays(string volume, string device)
    {
        var blocks = At("/sys/class/block");
        if (BlockName(blocks, device) is not { } start) yield break;
        var seen = new HashSet<string>();
        var next = new Queue<string>([start]);
        while (next.TryDequeue(out var name))
        {
            if (!seen.Add(name)) continue;
            var block = Path.Combine(blocks, name);
            if (Directory.Exists(Path.Combine(block, "md")))
            {
                if (ReadArray(name, volume, Path.Combine(block, "md")) is { } array) yield return array;
                continue;
            }
            var slaves = Path.Combine(block, "slaves");
            if (Directory.Exists(slaves))
                foreach (var slave in Directory.GetFileSystemEntries(slaves).Select(Path.GetFileName).Order(StringComparer.Ordinal))
                    next.Enqueue(slave!);
        }
    }

    /// <summary>"/dev/md1" → "md1"; "/dev/mapper/ce_cachedev1" → the dm-N named so; null for what /sys doesn't have.</summary>
    private static string? BlockName(string blocks, string device)
    {
        const string mapper = "/dev/mapper/";
        if (device.StartsWith(mapper, StringComparison.Ordinal))
            return Directory.Exists(blocks)
                ? Directory.GetDirectories(blocks, "dm-*").Select(Path.GetFileName)
                    .FirstOrDefault(dm => Read(Path.Combine(blocks, dm!, "dm", "name")) == device[mapper.Length..])
                : null;
        var name = device.StartsWith("/dev/", StringComparison.Ordinal) ? device["/dev/".Length..] : "";
        return name.Length > 0 && !name.Contains('/') && Directory.Exists(Path.Combine(blocks, name)) ? name : null;
    }

    /// <summary>
    /// An array as /sys/class/block/mdN/md tells it: its level, its disks (raid_disks), how many it is without
    /// (degraded), and what it is doing (sync_action) and how far (sync_completed: "done / total" sectors, or "none").
    /// </summary>
    private static RaidArray? ReadArray(string name, string volume, string md)
    {
        int? Number(string file) => int.TryParse(Read(Path.Combine(md, file)), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        if (Read(Path.Combine(md, "level")) is not { Length: > 0 } level || Number("raid_disks") is not { } disks) return null;
        var action = Read(Path.Combine(md, "sync_action")) is { Length: > 0 } doing ? doing : "idle";
        return new RaidArray(name, volume, level, disks, Number("degraded") ?? 0, action,
            action == "idle" ? null : Progress(Read(Path.Combine(md, "sync_completed")) ?? ""));
    }

    /// <summary>"512 / 2048" → 25; "none", or anything else → null.</summary>
    internal static double? Progress(string completed)
    {
        var parts = completed.Split('/', StringSplitOptions.TrimEntries);
        return parts.Length == 2 && ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var done)
            && ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var total) && total > 0
            ? Math.Round(100.0 * done / total, 1)
            : null;
    }

    internal static IReadOnlyList<(string Name, string MountPoint, string Device)> ParseMounts(string mounts)
    {
        var entries = mounts.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split(' '))
            .Where(f => f.Length >= 3)
            .Select(f => (Device: f[0], MountPoint: f[1].Replace("\\040", " "), Type: f[2]))
            .ToList();

        var qnap = entries.Where(e => QnapVolume().IsMatch(e.MountPoint)).ToList();
        if (qnap.Count > 0)
            return [.. qnap.DistinctBy(e => e.MountPoint)
                .Select(e => ($"Volume {QnapVolume().Match(e.MountPoint).Groups[1].Value}", e.MountPoint, e.Device))
                .OrderBy(v => v.Item1, StringComparer.Ordinal)];

        string[] skipped = ["squashfs", "tmpfs", "devtmpfs", "overlay", "iso9660"];
        return [.. entries
            .Where(e => e.Device.StartsWith("/dev/", StringComparison.Ordinal) && !e.Device.StartsWith("/dev/loop", StringComparison.Ordinal)
                && !e.Device.StartsWith("/dev/ram", StringComparison.Ordinal) && !skipped.Contains(e.Type)
                && !e.MountPoint.StartsWith("/boot", StringComparison.Ordinal))
            .DistinctBy(e => e.Device)
            .Select(e => (e.MountPoint, e.MountPoint, e.Device))];
    }

    [GeneratedRegex(@"^/share/(?:CE_)?CACHEDEV(\d+)_DATA$")]
    private static partial Regex QnapVolume();

    private static (long Total, long Free)? DriveSize(string mountPoint)
    {
        try
        {
            var drive = new DriveInfo(mountPoint);
            return (drive.TotalSize, drive.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
