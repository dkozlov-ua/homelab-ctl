using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using HomelabCtl.Protocol;

namespace HomelabCtl.Agent.Windows;

/// <summary>
/// What Windows tells without a driver: the CPU load (GetSystemTimes), memory (GlobalMemoryStatusEx), uptime, the
/// fixed drives and the network cards' traffic. Temperatures and fans need a kernel driver on Windows, so the agent doesn't report them there.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsVitals(TimeProvider? time = null, Func<IEnumerable<DriveInfo>>? drives = null,
    Func<IEnumerable<System.Net.NetworkInformation.NetworkInterface>>? interfaces = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Func<IEnumerable<DriveInfo>> _drives = drives ?? DriveInfo.GetDrives;
    private readonly CpuMeter _cpu = new(SystemTimes, time);
    private readonly TrafficMeter _traffic = new(() => NetworkCards.Traffic(
        (interfaces ?? System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces)()), time);

    public async Task<Vitals> ReadAsync(CancellationToken cancellationToken)
    {
        var (total, available) = Memory();
        // At once: each waits a moment the first time.
        var cpu = _cpu.ReadAsync(cancellationToken);
        var traffic = _traffic.ReadAsync(cancellationToken);
        return new Vitals
        {
            Timestamp = _time.GetLocalNow(),
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
            CpuPercent = await cpu,
            MemoryTotalBytes = total,
            MemoryUsedBytes = total - available,
            Volumes = Volumes(_drives()),
            Networks = await traffic,
        };
    }

    /// <summary>The fixed drives that are ready, e.g. "C:" (its label too when it has one: "D: Games").</summary>
    internal static IReadOnlyList<VolumeUsage> Volumes(IEnumerable<DriveInfo> drives) =>
    [
        .. drives.Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
            .Select(d => new VolumeUsage(
                string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : $"{d.Name.TrimEnd('\\')} {d.VolumeLabel}",
                d.TotalSize, d.AvailableFreeSpace)),
    ];

    /// <summary>Idle and kernel + user time; kernel time includes idle.</summary>
    internal static (ulong Idle, ulong Total) SystemTimes()
    {
        Check(GetSystemTimes(out var idle, out var kernel, out var user), "GetSystemTimes");
        return (idle, kernel + user);
    }

    internal static (long Total, long Available) Memory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        Check(GlobalMemoryStatusEx(ref status), "GlobalMemoryStatusEx");
        return ((long)status.TotalPhys, (long)status.AvailPhys);
    }

    /// <summary>A Windows call that returned FALSE: why, from its last error.</summary>
    internal static void Check(bool succeeded, string call)
    {
        if (!succeeded) throw new InvalidOperationException($"{call} failed ({Marshal.GetLastPInvokeError()})");
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    [SuppressMessage("Style", "IDE1006", Justification = "Win32 layout")]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }
}
