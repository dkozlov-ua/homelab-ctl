using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using HomelabCtl.Agent;
using HomelabCtl.Agent.Linux;
using HomelabCtl.Agent.Windows;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace HomelabCtl.Tests;

/// <summary>Recorded on a QNAP TS-433 with QTS 5.2.11.</summary>
internal static class Qnap
{
    public const string Stat = "cpu  175638 1033 86534 784147 26655 9315 21455 0 0 0\ncpu0 37150 210 23572 184582 5809 5940 18898 0 0 0\n";
    public const string MemInfo = "MemTotal:        3978616 kB\nMemFree:          208764 kB\nMemAvailable:    1901796 kB\n";
    public const string Uptime = "2778.07 7900.02\n";

    public const string Mounts = """
        none / tmpfs rw,relatime,size=264192k,mode=755 0 0
        /proc /proc proc rw,relatime 0 0
        tmpfs /share tmpfs rw,relatime,size=16384k 0 0
        /dev/loop0 /usr ext3 rw,relatime 0 0
        /dev/md9 /mnt/HDA_ROOT ext3 rw,relatime,data=ordered 0 0
        /dev/loop1 /home ext3 rw,relatime,errors=remount-ro,data=ordered 0 0
        /dev/mapper/ce_cachedev2 /share/CE_CACHEDEV2_DATA ext4 rw,relatime,noacl,stripe=128 0 0
        /dev/mapper/ce_cachedev1 /share/CE_CACHEDEV1_DATA ext4 rw,relatime,noacl,stripe=256 0 0
        /dev/md13 /mnt/ext ext4 rw,relatime,nodelalloc,data=ordered 0 0
        tmpfs /share/CE_CACHEDEV1_DATA/.samba/lock/msg.lock tmpfs rw,relatime,size=49152k 0 0
        """;

    public const string ULinux = """
        [System]
        Model = TS-X33
        Server Comment = NAS Server
        Version = 5.2.11
        Build Number = 20261114
        [Samba]
        Version = 4.15.13
        """;

    public const string NetDev = """
        Inter-|   Receive                                                |  Transmit
         face |bytes    packets errs drop fifo frame compressed multicast|bytes    packets errs drop fifo colls carrier compressed
            lo: 9501028   40022    0    0    0     0          0         0  9501028   40022    0    0    0     0       0          0
        dummy0:       0       0    0    0    0     0          0         0        0       0    0    0    0     0       0          0
          eth1:       0       0    0    0    0     0          0         0        0       0    0    0    0     0       0          0
          eth0: 30256961222 28854236    0    0    0     0          0     14158 13755231063 19147341    0    0    0     0       0          0
         bond0:       0       0    0    0    0     0          0         0        0       0    0    0    0     0       0          0
        """;

    /// <summary>A /proc and /sys of the NAS under a folder.</summary>
    public static TempFolder Root(string? stat = null, bool thermal = true, bool blocks = true)
    {
        var root = Sample.Folder();
        void Write(string path, string text)
        {
            var file = Path.Combine(root.Path, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        Write("proc/stat", stat ?? Stat);
        Write("proc/meminfo", MemInfo);
        Write("proc/uptime", Uptime);
        Write("proc/mounts", Mounts);
        Write("etc/config/uLinux.conf", ULinux);
        Write("proc/net/dev", NetDev);
        // eth0 is up; eth1 is a card without a cable; lo, dummy0 and bond0 are no card at all.
        Directory.CreateDirectory(Path.Combine(root.Path, "sys/class/net/eth0/device"));
        Write("sys/class/net/eth0/operstate", "up\n");
        Directory.CreateDirectory(Path.Combine(root.Path, "sys/class/net/eth1/device"));
        Write("sys/class/net/eth1/operstate", "down\n");
        Write("sys/class/net/lo/operstate", "unknown\n");
        Write("sys/class/net/bond0/operstate", "down\n");
        if (thermal)
        {
            Write("sys/class/thermal/thermal_zone0/type", "cpu-thermal\n");
            Write("sys/class/thermal/thermal_zone0/temp", "43125\n");
            Write("sys/class/thermal/thermal_zone1/type", "gpu-thermal\n");
            Write("sys/class/thermal/thermal_zone1/temp", "38888\n");
            Write("sys/class/thermal/thermal_zone2/temp", "0\n"); // a zone that isn't there
            Directory.CreateDirectory(Path.Combine(root.Path, "sys/class/thermal/thermal_zone3")); // no temp file
            Write("sys/class/thermal/thermal_zone4/temp", "51000\n"); // no type file
        }
        if (blocks) Blocks(Write);
        return root;
    }

    /// <summary>
    /// /sys/class/block as the NAS has it, trimmed: each volume's device-mapper stack down to its md array (Volume 1 on
    /// md1, two disks; Volume 2 on md2, one), and md13, an array of its own system, built for 128 disks.
    /// </summary>
    private static void Blocks(Action<string, string> write)
    {
        void Dm(string dm, string name, params string[] slaves)
        {
            write($"sys/class/block/{dm}/dm/name", name + "\n");
            foreach (var slave in slaves) write($"sys/class/block/{dm}/slaves/{slave}", "");
        }
        void Md(string md, string level, int disks, int degraded, params string[] slaves)
        {
            write($"sys/class/block/{md}/md/level", level + "\n");
            write($"sys/class/block/{md}/md/raid_disks", $"{disks}\n");
            write($"sys/class/block/{md}/md/degraded", $"{degraded}\n");
            write($"sys/class/block/{md}/md/sync_action", "idle\n");
            write($"sys/class/block/{md}/md/sync_completed", "none\n");
            foreach (var slave in slaves) write($"sys/class/block/{md}/slaves/{slave}", "");
        }
        Dm("dm-16", "ce_cachedev1", "dm-0");
        Dm("dm-0", "cachedev1", "dm-7");
        Dm("dm-7", "vg1-lv1", "dm-5");
        Dm("dm-5", "vg1-tp1-tpool", "dm-1", "dm-2", "dm-4");
        Dm("dm-1", "vg1-tp1_tmeta", "md1");
        Dm("dm-2", "vg1-tp1_tierdata_0");
        Dm("dm-4", "vg1-tp1_tierdata_2", "md1");
        Dm("dm-17", "ce_cachedev2", "dm-13");
        Dm("dm-13", "vg2-tp2-tpool", "dm-9", "dm-12");
        Dm("dm-9", "vg2-tp2_tmeta", "md2");
        Dm("dm-12", "vg2-tp2_tierdata_2", "md2");
        Md("md1", "raid1", 2, 0, "sdb3", "sdc3");
        Md("md2", "raid1", 1, 0, "sda3");
        Md("md13", "raid1", 128, 125, "sda4", "sdb4", "sdc4");
        write("sys/class/block/dm-3/size", "0\n"); // a dm-N without a name
        write("sys/class/block/sda2/size", "0\n"); // a partition: no slaves, no array
    }
}

public sealed class LinuxVitalsTests
{
    [Fact]
    public async Task A_qnap_nas_reports_its_load_memory_uptime_volumes_and_temperatures()
    {
        using var root = Qnap.Root();
        var runner = new FakeRunner();
        runner.Answers["getsysinfo systmp"] = new(0, "41 C/105 F");
        runner.Answers["getsysinfo hdnum"] = new(0, "2");
        runner.Answers["getsysinfo hdtmp 1"] = new(0, "35 C/95 F");
        runner.Answers["getsysinfo hdtmp 2"] = new(0, "0 C/32 F");
        runner.Answers["getsysinfo hdsmart 1"] = new(0, "GOOD\n");
        runner.Answers["getsysinfo hdsmart 2"] = new(0, "--");
        runner.Answers["getsysinfo sysfannum"] = new(0, "1");
        runner.Answers["getsysinfo sysfan 1"] = new(0, "1460 RPM");
        var sizes = new Dictionary<string, (long, long)>
        {
            ["/share/CE_CACHEDEV1_DATA"] = (1_600_000_000_000, 438_000_000_000),
            ["/share/CE_CACHEDEV2_DATA"] = (9_700_000_000_000, 850_000_000_000),
        };
        var vitals = new LinuxVitals(root.Path, p => sizes.TryGetValue(p, out var s) ? s : null, new QnapSysInfo(runner),
            new FakeTimeProvider(), TimeSpan.Zero);

        var reading = await vitals.ReadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromSeconds(2778.07), reading.Uptime);
        Assert.Equal(3978616L * 1024, reading.MemoryTotalBytes);
        Assert.Equal((3978616L - 1901796L) * 1024, reading.MemoryUsedBytes);
        Assert.Null(reading.CpuPercent); // the same counters twice: no load to tell
        Assert.Equal(["Volume 1", "Volume 2"], reading.Volumes.Select(v => v.Name));
        Assert.Equal(438_000_000_000, reading.Volumes[0].FreeBytes);
        Assert.Equal(["CPU", "GPU", "thermal_zone4", "System", "Disk 1"], reading.Temperatures.Select(t => t.Name));
        Assert.Equal(43.1, reading.Temperatures[0].Celsius);
        Assert.Equal(("Fan", 1460), (Assert.Single(reading.Fans).Name, reading.Fans[0].Rpm));
        Assert.Equal(new NetworkTraffic("eth0", 0, 0), Assert.Single(reading.Networks)); // the same counters twice
        Assert.Equal(new DiskHealth("Disk 1", "GOOD", true), Assert.Single(reading.Disks)); // disk 2: an empty bay
        // The arrays of its volumes, not md13, its system's.
        Assert.Equal([new RaidArray("md1", "Volume 1", "raid1", 2, 0, "idle", null), new RaidArray("md2", "Volume 2", "raid1", 1, 0, "idle", null)],
            reading.Arrays);
    }

    [Fact]
    public async Task An_array_rebuilding_onto_a_new_disk_says_how_far_it_has_got()
    {
        using var root = Qnap.Root(thermal: false);
        var md = Path.Combine(root.Path, "sys/class/block/md1/md");
        File.WriteAllText(Path.Combine(md, "degraded"), "1\n");
        File.WriteAllText(Path.Combine(md, "sync_action"), "recover\n");
        File.WriteAllText(Path.Combine(md, "sync_completed"), "512 / 2048\n");
        File.Delete(Path.Combine(root.Path, "sys/class/block/md2/md/level")); // an array it can't make out: left out
        Assert.Equal(new RaidArray("md1", "Volume 1", "raid1", 2, 1, "recover", 25), Assert.Single(await ArraysAsync(root)));
        File.Delete(Path.Combine(md, "sync_completed")); // how far isn't told
        Assert.Null(Assert.Single(await ArraysAsync(root)).Progress);
        File.WriteAllText(Path.Combine(md, "sync_action"), ""); // nor what it is doing: idle
        Assert.Equal("idle", Assert.Single(await ArraysAsync(root)).Action);

        // What isn't told: no degraded or sync_action file (none missing, idle); raid_disks that isn't a number (left out).
        File.Delete(Path.Combine(md, "degraded"));
        File.Delete(Path.Combine(md, "sync_action"));
        Assert.Equal(new RaidArray("md1", "Volume 1", "raid1", 2, 0, "idle", null), Assert.Single(await ArraysAsync(root)));
        File.WriteAllText(Path.Combine(md, "raid_disks"), "two\n");
        Assert.Empty(await ArraysAsync(root));
    }

    [Fact]
    public async Task Elsewhere_a_volume_is_followed_from_its_dev_name()
    {
        using var root = Qnap.Root(thermal: false);
        File.WriteAllText(Path.Combine(root.Path, "proc/mounts"), """
            /dev/md2 / ext4 rw 0 0
            /dev/sda2 /data ext4 rw 0 0
            /dev/sdz1 /z ext4 rw 0 0
            /dev/disk/by-label/x /x ext4 rw 0 0
            """);
        var arrays = await ArraysAsync(root);
        Assert.Equal(("md2", "/"), (Assert.Single(arrays).Name, arrays[0].Volume)); // a partition has none; nor what /sys doesn't have

        // No /sys/class/block at all.
        Directory.Delete(Path.Combine(root.Path, "sys/class/block"), recursive: true);
        Assert.Empty(await ArraysAsync(root));
        File.WriteAllText(Path.Combine(root.Path, "proc/mounts"), Qnap.Mounts);
        Assert.Empty(await ArraysAsync(root));

        // A QNAP volume on no device: its name isn't under /dev.
        File.WriteAllText(Path.Combine(root.Path, "proc/mounts"), "none /share/CACHEDEV3_DATA ext4 rw 0 0\n");
        Assert.Empty(await ArraysAsync(root));
    }

    /// <summary>The arrays a reading has, each volume taken to be readable.</summary>
    private static async Task<IReadOnlyList<RaidArray>> ArraysAsync(TempFolder root) =>
        (await new LinuxVitals(root.Path, _ => (100, 50), time: new FakeTimeProvider(), firstInterval: TimeSpan.Zero)
            .ReadAsync(TestContext.Current.CancellationToken)).Arrays;

    [Theory]
    [InlineData("512 / 2048", 25.0)]
    [InlineData("1/3", 33.3)]
    [InlineData("none", null)]
    [InlineData("1 / 0", null)]
    [InlineData("x / 5", null)]
    [InlineData("5 / x", null)]
    public void Sync_progress_parses(string completed, double? percent) => Assert.Equal(percent, LinuxVitals.Progress(completed));

    [Fact]
    public async Task Network_traffic_is_what_the_counters_moved_per_second()
    {
        using var root = Qnap.Root(thermal: false);
        var time = new FakeTimeProvider();
        var vitals = new LinuxVitals(root.Path, _ => null, time: time, firstInterval: TimeSpan.Zero);
        await vitals.ReadAsync(TestContext.Current.CancellationToken);

        // 50 MB in and 2.5 MB out over 5 s.
        var dev = Qnap.NetDev.Replace("30256961222", "30306961222").Replace("13755231063", "13757731063");
        File.WriteAllText(Path.Combine(root.Path, "proc/net/dev"), dev);
        time.Advance(TimeSpan.FromSeconds(5));
        var reading = await vitals.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new NetworkTraffic("eth0", 10_000_000, 500_000), Assert.Single(reading.Networks));

        // A Linux without /proc/net/dev (a container, say): no cards.
        File.Delete(Path.Combine(root.Path, "proc/net/dev"));
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty((await vitals.ReadAsync(TestContext.Current.CancellationToken)).Networks);
    }

    [Fact]
    public void Net_dev_lines_that_are_no_card_are_skipped()
    {
        var cards = LinuxVitals.ParseNetDev("""
            Inter-|   Receive |  Transmit
            eth0: 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16
            short: 1 2 3
            badrx: x 2 3 4 5 6 7 8 9 10
            badtx: 1 2 3 4 5 6 7 8 -9 10
            wlan0:7 0 0 0 0 0 0 0 8
            """);
        Assert.Equal([new TrafficCounters("eth0", 1, 9), new TrafficCounters("wlan0", 7, 8)], cards);
    }

    [Fact]
    public async Task The_cpu_load_is_the_share_of_time_not_idle_between_two_readings()
    {
        using var root = Qnap.Root(thermal: false);
        var time = new FakeTimeProvider();
        var vitals = new LinuxVitals(root.Path, _ => null, time: time, firstInterval: TimeSpan.Zero);
        await vitals.ReadAsync(TestContext.Current.CancellationToken);

        // 1000 more jiffies in total, 250 of them idle or waiting: 75 % busy.
        File.WriteAllText(Path.Combine(root.Path, "proc/stat"), "cpu  176238 1033 86684 784347 26705 9315 21455 0 0 0\n");
        time.Advance(TimeSpan.FromSeconds(5));
        var reading = await vitals.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(75, reading.CpuPercent!.Value, 1);
        Assert.Empty(reading.Temperatures);
        Assert.Empty(reading.Volumes);
        Assert.Empty(reading.Fans);
    }

    [Theory]
    [InlineData("intr 1 2 3\n")]
    [InlineData("cpu  1 2 3\n")]
    public void A_stat_without_a_proper_cpu_line_is_an_error(string stat) => Assert.Throws<FormatException>(() => LinuxVitals.ParseCpu(stat));

    [Fact]
    public void Parsers()
    {
        Assert.Equal((784147UL + 26655, 175638UL + 1033 + 86534 + 784147 + 26655 + 9315 + 21455), LinuxVitals.ParseCpu(Qnap.Stat));
        Assert.Equal((4UL, 10UL), LinuxVitals.ParseCpu("cpu  1 2 3 4\n")); // an old kernel: no iowait
        Assert.Equal((null, null), LinuxVitals.ParseMemory("nothing"));
        Assert.Equal("CPU", LinuxVitals.ZoneName("cpu_thermal"));
        Assert.Equal("x86_pkg_temp", LinuxVitals.ZoneName("x86_pkg_temp"));
    }

    [Fact]
    public void Volumes_elsewhere_are_the_filesystems_on_real_disks()
    {
        var mounts = """
            /dev/sda2 / ext4 rw 0 0
            /dev/sda1 /boot/efi vfat rw 0 0
            /dev/sda2 /var/lib/docker ext4 rw 0 0
            /dev/sdb1 /mnt/My\040Disk ext4 rw 0 0
            /dev/loop3 /snap/core squashfs ro 0 0
            /dev/ram0 /ram ext2 rw 0 0
            /dev/sr0 /media/cd iso9660 ro 0 0
            tmpfs /run tmpfs rw 0 0
            short line
            """;
        Assert.Equal([("/", "/", "/dev/sda2"), ("/mnt/My Disk", "/mnt/My Disk", "/dev/sdb1")], LinuxVitals.ParseMounts(mounts));
    }

    [Fact]
    public async Task The_real_drive_size_is_read_from_the_system()
    {
        using var root = Qnap.Root(thermal: false);
        // On Windows the paths of /proc/mounts aren't drives: no volumes, and no exception either.
        File.WriteAllText(Path.Combine(root.Path, "proc/mounts"), $"/dev/sda1 {Path.GetPathRoot(root.Path)!.Replace('\\', '/')} ext4 rw 0 0\n/dev/sdb1 ::bad:: ext4 rw 0 0\n");
        var reading = await new LinuxVitals(root.Path, time: new FakeTimeProvider(), firstInterval: TimeSpan.Zero)
            .ReadAsync(TestContext.Current.CancellationToken);
        Assert.Single(reading.Volumes);
        Assert.True(reading.Volumes[0].TotalBytes > 0);
    }
}

public sealed class QnapSysInfoTests
{
    [Fact]
    public async Task Without_root_or_the_tool_there_is_nothing_extra()
    {
        var failing = new FakeRunner { Default = new(1, "permission denied") };
        var (temperatures, fans, disks) = await new QnapSysInfo(failing).ReadAsync(TestContext.Current.CancellationToken);
        Assert.Empty(temperatures);
        Assert.Empty(fans);
        Assert.Empty(disks);

        var missing = new FakeRunner { Failure = new InvalidOperationException("no such file") };
        Assert.Empty((await new QnapSysInfo(missing).ReadAsync(TestContext.Current.CancellationToken)).Temperatures);
    }

    [Fact]
    public async Task Several_fans_are_numbered()
    {
        var runner = new FakeRunner();
        runner.Answers["getsysinfo sysfannum"] = new(0, "2");
        runner.Answers["getsysinfo sysfan 1"] = new(0, "900 RPM");
        runner.Answers["getsysinfo sysfan 2"] = new(0, "0 RPM");
        var (_, fans, _) = await new QnapSysInfo(runner, "/sbin/getsysinfo").ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Fan 1", Assert.Single(fans).Name);
    }

    [Fact]
    public void Its_answers_parse()
    {
        Assert.Equal(43, QnapSysInfo.Celsius("43 C/109 F"));
        Assert.Null(QnapSysInfo.Celsius("0 C/32 F"));
        Assert.Null(QnapSysInfo.Celsius(""));
        Assert.Equal(1460, QnapSysInfo.Rpm("1460 RPM"));
        Assert.Null(QnapSysInfo.Rpm("0 RPM"));
        Assert.Null(QnapSysInfo.Rpm("fan"));
        Assert.Equal(4, QnapSysInfo.Count(" 4\n"));
        Assert.Equal(32, QnapSysInfo.Count("999"));
        Assert.Equal(0, QnapSysInfo.Count("no"));
        Assert.Equal("GOOD", QnapSysInfo.Smart("GOOD\n"));
        Assert.Equal("Abnormal", QnapSysInfo.Smart(" Abnormal "));
        Assert.Null(QnapSysInfo.Smart("--"));
        Assert.Null(QnapSysInfo.Smart(""));
        Assert.True(QnapSysInfo.IsGood("GOOD"));
        Assert.True(QnapSysInfo.IsGood("Normal"));
        Assert.False(QnapSysInfo.IsGood("Warning"));
    }

    [Fact]
    public void A_qnap_is_told_by_its_tool()
    {
        using var root = Sample.Folder();
        Assert.False(QnapSysInfo.IsQnap(root.Path));
        Directory.CreateDirectory(Path.Combine(root.Path, "sbin"));
        File.WriteAllText(Path.Combine(root.Path, "sbin", "getsysinfo"), "");
        Assert.True(QnapSysInfo.IsQnap(root.Path));
        Assert.False(QnapSysInfo.IsQnap()); // not on this PC
    }
}

public sealed class LinuxSystemTests
{
    [Fact]
    public void The_os_is_qts_or_os_release_or_linux()
    {
        using var qnap = Qnap.Root(thermal: false);
        Assert.Equal("QTS 5.2.11", LinuxSystem.OsName(qnap.Path));

        using var debian = Sample.Folder();
        Directory.CreateDirectory(Path.Combine(debian.Path, "etc", "config"));
        File.WriteAllText(Path.Combine(debian.Path, "etc", "config", "uLinux.conf"), "[Other]\nVersion = 1\n");
        File.WriteAllText(Path.Combine(debian.Path, "etc", "os-release"), "NAME=Debian\nPRETTY_NAME=\"Debian GNU/Linux 13 (trixie)\"\n");
        Assert.Equal("Debian GNU/Linux 13 (trixie)", LinuxSystem.OsName(debian.Path));

        File.WriteAllText(Path.Combine(debian.Path, "etc", "os-release"), "NAME=Something\n");
        Assert.Equal("Linux", LinuxSystem.OsName(debian.Path));
        using var empty = Sample.Folder();
        Assert.Equal("Linux", LinuxSystem.OsName(empty.Path));
    }

    [Fact]
    public async Task Power_runs_poweroff_and_reboot()
    {
        var runner = new FakeRunner();
        var power = new LinuxPower(runner);
        var ct = TestContext.Current.CancellationToken;
        await power.PowerAsync(PowerAction.Shutdown, ct);
        await power.PowerAsync(PowerAction.Restart, ct);
        Assert.Equal(["/sbin/poweroff", "/sbin/reboot"], runner.Calls.Select(c => c.File));
        await Assert.ThrowsAsync<NotSupportedException>(() => power.PowerAsync(PowerAction.Sleep, ct));

        runner.Default = new(1, "must be root");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => power.PowerAsync(PowerAction.Shutdown, ct));
        Assert.Equal("poweroff failed (1): must be root", ex.Message);
        Assert.Equal([PowerAction.Shutdown, PowerAction.Restart], LinuxPower.Actions);
    }
}

public sealed class WindowsAgentTests
{
    [Fact]
    public async Task This_pc_reports_its_load_memory_and_drives()
    {
        var vitals = new WindowsVitals();
        var reading = await vitals.ReadAsync(TestContext.Current.CancellationToken);
        Assert.InRange(reading.CpuPercent ?? 0, 0, 100);
        Assert.True(reading.MemoryTotalBytes > reading.MemoryUsedBytes);
        Assert.True(reading.Uptime > TimeSpan.Zero);
        Assert.Contains(reading.Volumes, v => v.Name.StartsWith("C:", StringComparison.Ordinal));
        Assert.Empty(reading.Temperatures);
        Assert.All(reading.Networks, n => Assert.True(n.ReceivedBytesPerSecond >= 0 && n.SentBytesPerSecond >= 0));
    }

    [Fact]
    public void Only_ready_fixed_drives_count_and_a_label_shows()
    {
        var c = new DriveInfo("C");
        Assert.Single(WindowsVitals.Volumes([c]));
        Assert.Empty(WindowsVitals.Volumes([new DriveInfo("B")])); // not ready, or not there
        var name = WindowsVitals.Volumes([c])[0].Name;
        Assert.Equal(string.IsNullOrWhiteSpace(c.VolumeLabel) ? "C:" : $"C: {c.VolumeLabel}", name);
    }

    [Fact]
    public async Task Power_actions_run_shutdown_exe_or_sleep()
    {
        var runner = new FakeRunner();
        var suspend = new FakeSuspend { CanSleep = true, CanHibernate = true };
        var power = new WindowsPower(runner, suspend);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal([PowerAction.Shutdown, PowerAction.Restart, PowerAction.Sleep, PowerAction.Hibernate], power.Actions);
        await power.PowerAsync(PowerAction.Shutdown, false, ct);
        await power.PowerAsync(PowerAction.Restart, true, ct);
        await power.PowerAsync(PowerAction.Hibernate, false, ct);
        await power.PowerAsync(PowerAction.Sleep, true, ct);
        Assert.Equal(["shutdown.exe /s /t 0", "shutdown.exe /r /t 0 /f", "shutdown.exe /h"], runner.Lines);
        Assert.Equal([true], suspend.Slept);

        Assert.Equal(["/s", "/t", "0", "/f"], WindowsPower.Arguments(PowerAction.Shutdown, true));
        Assert.Equal(["/h", "/f"], WindowsPower.Arguments(PowerAction.Hibernate, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowsPower.Arguments(PowerAction.Sleep, false));

        runner.Default = new(1190, "A system shutdown has already been scheduled.");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => power.PowerAsync(PowerAction.Shutdown, false, ct));
        Assert.StartsWith("shutdown.exe failed (1190)", ex.Message);

        Assert.Equal([PowerAction.Shutdown, PowerAction.Restart], new WindowsPower(runner, new FakeSuspend()).Actions);
        Assert.NotEmpty(new WindowsPower(runner).Actions); // the real one answers too
    }

    [Fact]
    public void The_os_name_says_windows_11_where_the_registry_doesnt()
    {
        Assert.Equal("Windows 11 Pro 25H2", WindowsPower.OsName("Windows 10 Pro", "25H2", 26200));
        Assert.Equal("Windows 10 Pro 22H2", WindowsPower.OsName("Windows 10 Pro", "22H2", 19045));
        Assert.Equal("Windows", WindowsPower.OsName(null, null, 19045));
        Assert.StartsWith("Windows", WindowsPower.OsName());
    }

    [Fact]
    public async Task Installing_creates_or_updates_the_service_and_its_firewall_rules()
    {
        var runner = new FakeRunner();
        runner.Answers["sc.exe query HomelabCtlAgent"] = new(1060, "The specified service does not exist");
        runner.Answers["netsh.exe advfirewall firewall delete rule name=Homelab Control agent"] = new(1, "No rules match");
        var log = new List<string>();
        var installer = new ServiceInstaller(runner, log.Add);
        var ct = TestContext.Current.CancellationToken;

        await installer.InstallAsync(@"C:\Program Files\HomelabCtl Agent\HomelabCtl.Agent.exe", 47872, ct);

        var lines = runner.Lines.ToList();
        Assert.Contains(lines, l => l.StartsWith("sc.exe create HomelabCtlAgent binPath= \"C:\\Program Files\\HomelabCtl Agent\\HomelabCtl.Agent.exe\" --service start= auto", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("protocol=TCP localport=47872 profile=private,domain"));
        Assert.Contains(lines, l => l.Contains("protocol=UDP localport=47871 profile=private,domain"));
        Assert.Equal("sc.exe start HomelabCtlAgent", lines[^1]);
        Assert.All(runner.Calls, c => Assert.StartsWith(Environment.SystemDirectory, c.File));

        // Again (an update): the service is configured rather than created.
        runner.Calls.Clear();
        runner.Answers.Remove("sc.exe query HomelabCtlAgent");
        await installer.InstallAsync(@"C:\x\HomelabCtl.Agent.exe", 1, ct);
        Assert.Contains(runner.Lines, l => l.StartsWith("sc.exe config HomelabCtlAgent", StringComparison.Ordinal));

        // A step that fails stops it with what the tool said.
        runner.Answers["sc.exe description HomelabCtlAgent Lets the Homelab Control apps on your network see this PC's vitals and turn it off."] = new(5, "Access is denied.");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => installer.InstallAsync(@"C:\x\a.exe", 1, ct));
        Assert.Equal("sc.exe description failed (5): Access is denied.", ex.Message);
    }

    [Fact]
    public async Task Uninstalling_removes_what_is_there()
    {
        var runner = new FakeRunner { Default = new(1060, "does not exist") };
        runner.Answers["netsh.exe advfirewall firewall delete rule name=Homelab Control agent"] = new(1, "No rules match");
        var log = new List<string>();
        await new ServiceInstaller(runner, log.Add).UninstallAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["sc.exe stop HomelabCtlAgent", "sc.exe delete HomelabCtlAgent", "netsh.exe advfirewall firewall delete rule name=Homelab Control agent"], runner.Lines);
        Assert.Equal("Removed the HomelabCtlAgent service and its firewall rules", Assert.Single(log));
    }

    private sealed class FakeSuspend : ISuspend
    {
        public bool CanSleep { get; init; }
        public bool CanHibernate { get; init; }
        public List<bool> Slept { get; } = [];

        public void Sleep(bool force) => Slept.Add(force);
    }
}

public sealed class AgentPartsTests
{
    [Fact]
    public async Task The_cpu_meter_measures_between_readings_and_not_too_often()
    {
        var time = new FakeTimeProvider();
        var samples = new Queue<(ulong, ulong)>([(100, 1000), (150, 1100), (150, 1100), (160, 1300), (170, 1300), (100, 1400)]);
        var meter = new CpuMeter(() => samples.Dequeue(), time, TimeSpan.Zero);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(50, await meter.ReadAsync(ct)); // 100 jiffies, 50 idle
        Assert.Equal(50, await meter.ReadAsync(ct)); // within half a second: the same, no sample
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(50, await meter.ReadAsync(ct)); // the counters didn't move: as it was
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(95, await meter.ReadAsync(ct)); // 200 more, 10 idle
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(95, await meter.ReadAsync(ct)); // idle moved, total didn't
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(95, await meter.ReadAsync(ct)); // idle went backwards (counters reset)
    }

    [Fact]
    public async Task The_traffic_meter_measures_between_readings_and_not_too_often()
    {
        var time = new FakeTimeProvider();
        var samples = new Queue<TrafficCounters[]>(
        [
            [new("a", 1000, 100), new("b", 0, 0)],
            [new("a", 1000, 100), new("b", 0, 0), new("b", 999, 999)], // a name twice: the first counts
            [new("a", 2000, 300), new("b", 50, 50)],
            [new("a", 2500, 400), new("c", 10, 10)], // b is gone, c is new
            [new("a", 100, 400), new("c", 5, 20)], // a was reset; c too, before it had a rate
            [new("a", 600, 900), new("c", 15, 30)],
        ]);
        var meter = new TrafficMeter(() => samples.Dequeue(), time, TimeSpan.Zero);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal([new("a", 0, 0), new("b", 0, 0)], await meter.ReadAsync(ct)); // the first reading: two samples
        Assert.Equal(2, (await meter.ReadAsync(ct)).Count); // within half a second: the same, no sample
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([new("a", 1000, 200), new("b", 50, 50)], await meter.ReadAsync(ct));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([new NetworkTraffic("a", 500, 100)], await meter.ReadAsync(ct));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([new NetworkTraffic("a", 500, 100)], await meter.ReadAsync(ct)); // a's last rate stands; c has none yet
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal([new("a", 250, 250), new("c", 5, 5)], await meter.ReadAsync(ct));
    }

    [Fact]
    public async Task The_first_traffic_reading_waits_for_an_interval_of_its_own()
    {
        var samples = new Queue<TrafficCounters[]>([[new("a", 0, 0)], [new("a", 0, 0)]]);
        Assert.Equal([new NetworkTraffic("a", 0, 0)],
            await new TrafficMeter(() => samples.Dequeue(), firstInterval: TimeSpan.FromMilliseconds(1)).ReadAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await new TrafficMeter(() => []).ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_first_cpu_reading_waits_for_an_interval_of_its_own()
    {
        var samples = new Queue<(ulong, ulong)>([(0, 0), (10, 20)]);
        Assert.Equal(50, await new CpuMeter(() => samples.Dequeue(), firstInterval: TimeSpan.FromMilliseconds(1)).ReadAsync(TestContext.Current.CancellationToken));
        Assert.Null(await new CpuMeter(() => (0, 0)).ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_network_cards_are_those_wake_on_lan_can_use()
    {
        var cards = NetworkCards.From(
        [
            new FakeInterface("eth0", "245EBE61BEFB", ["192.168.0.236/24", "fe80::1/64", "8.8.8.8/24"]),
            new FakeInterface("lo", "000000000000", ["127.0.0.1/8"], NetworkInterfaceType.Loopback),
            new FakeInterface("zero", "000000000000", ["192.168.1.2/24"]),
            new FakeInterface("tun0", "AABBCCDDEEFF", ["10.8.0.2/24"], NetworkInterfaceType.Tunnel),
            new FakeInterface("down", "AABBCCDDEE00", ["192.168.2.2/24"], status: OperationalStatus.Down),
            new FakeInterface("nomac", "", ["192.168.3.2/24"]),
            new FakeInterface("odd", "AABBCCDDEE01", ["127.0.0.2/8"]),
        ]);
        Assert.Equal(new NetworkCard("eth0", "24:5E:BE:61:BE:FB", "192.168.0.236", 24), Assert.Single(cards));
        Assert.NotNull(NetworkCards.Read());
    }

    [Fact]
    public void The_log_goes_to_its_file_and_the_console_and_rolls_over()
    {
        using var folder = Sample.Folder();
        var console = new StringWriter();
        var log = new AgentLog(folder.File("sub/agent.log"), console, new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero)));
        log.Info("hello");
        Assert.EndsWith("  hello" + Environment.NewLine, console.ToString());
        Assert.Contains("hello", File.ReadAllText(log.Path));

        File.WriteAllText(log.Path, new string('x', (int)AgentLog.MaxBytes + 1));
        log.Info("after");
        Assert.True(File.Exists(log.Path + ".1"));
        Assert.DoesNotContain("x", File.ReadAllText(log.Path));

        // A log that can't be written (here: a folder in its way) doesn't stop anything.
        Directory.CreateDirectory(folder.File("blocked"));
        new AgentLog(folder.File("blocked")).Info("nowhere");
        using var locked = File.Open(folder.File("locked.log"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        new AgentLog(folder.File("locked.log")).Info("nowhere");
    }

    [Fact]
    public async Task Processes_run_with_their_output_or_fail_to_start()
    {
        var runner = new ProcessRunner();
        var ct = TestContext.Current.CancellationToken;
        var echo = await runner.RunAsync("cmd.exe", ["/c", "echo hi && echo oops 1>&2 && exit 3"], ct);
        Assert.Equal(3, echo.ExitCode);
        Assert.False(echo.Succeeded);
        Assert.Contains("hi", echo.Output);
        Assert.Contains("oops", echo.Output);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync("no-such-tool-here.exe", [], ct));
    }

    [Fact]
    public async Task Processes_dont_get_the_agents_own_library_path()
    {
        Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", "/share/CE_CACHEDEV1_DATA/.homelab-ctl/lib");
        try
        {
            var result = await new ProcessRunner().RunAsync("cmd.exe", ["/c", "echo [%LD_LIBRARY_PATH%]"], TestContext.Current.CancellationToken);
            Assert.Equal("[%LD_LIBRARY_PATH%]", result.Output); // cmd leaves an unset variable as it is
        }
        finally
        {
            Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", null);
        }
    }

    [Fact]
    public void The_host_describes_its_device()
    {
        var host = new DeviceHost(new AgentConfig("id", Name: "Storage"), DeviceKind.Nas, "QTS 5.2.11", () => [PowerAction.Shutdown],
            _ => Task.FromResult(new Vitals { Timestamp = default }), (_, _, _) => Task.CompletedTask, () => []);
        var info = host.Describe();
        Assert.Equal(("id", "Storage", DeviceKind.Nas, "QTS 5.2.11"), (info.AgentId, info.Host, info.Kind, info.Os));
        Assert.Matches(@"^\d+\.\d+\.\d+$", info.Version);
        Assert.Equal(Environment.MachineName,
            new DeviceHost(new AgentConfig("id"), DeviceKind.Pc, "x", () => [], _ => null!, (_, _, _) => Task.CompletedTask).Describe().Host);

        var mine = DeviceHost.ForThisDevice(new AgentConfig("id"), new FakeRunner(), Path.Combine(Path.GetTempPath(), "hlc-tests-updates")).Describe();
        Assert.Equal(DeviceKind.Pc, mine.Kind);
        Assert.StartsWith("Windows", mine.Os);
    }

    [Fact]
    public void Traffic_is_counted_on_physical_cards_that_are_up()
    {
        var counters = NetworkCards.Traffic(
        [
            new FakeInterface("Ethernet", "02-00-00-00-00-01", [], received: 1000, sent: 10),
            new FakeInterface("vEthernet (WSL)", "00-15-5D-00-00-02", [], description: "Hyper-V Virtual Ethernet Adapter"),
            new FakeInterface("Wi-Fi", "02-00-00-00-00-03", [], NetworkInterfaceType.Wireless80211, OperationalStatus.Down),
            new FakeInterface("Loopback", "", [], NetworkInterfaceType.Loopback),
            new FakeInterface("VPN", "", [], NetworkInterfaceType.Tunnel),
            new FakeInterface("No MAC", "", []),
            new FakeInterface("Zero MAC", "00-00-00-00-00-00", []),
            new FakeInterface("USB", "02-00-00-00-00-04", [], NetworkInterfaceType.GigabitEthernet, received: 5, sent: 6),
            // What a service sees besides: the cards' filter drivers, with their MAC address and traffic.
            new FakeInterface("Ethernet-WFP Native MAC Layer LightWeight Filter-0000", "02-00-00-00-00-01", [], received: 1000, sent: 10),
            new FakeInterface("Ethernet-QoS Packet Scheduler-0000", "02-00-00-00-00-01", [], received: 1000, sent: 10),
        ]);
        Assert.Equal([new TrafficCounters("Ethernet", 1000, 10), new TrafficCounters("USB", 5, 6)], counters);
    }

    [Fact]
    public async Task Windows_reports_the_traffic_of_its_cards()
    {
        var cards = new[] { new FakeInterface("Ethernet", "02-00-00-00-00-01", [], received: 1000, sent: 10) };
        var reading = await new WindowsVitals(TimeProvider.System, () => [], () => cards).ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new NetworkTraffic("Ethernet", 0, 0), Assert.Single(reading.Networks));
    }

    private sealed class FakeInterface(string name, string mac, string[] addresses, NetworkInterfaceType type = NetworkInterfaceType.Ethernet,
        OperationalStatus status = OperationalStatus.Up, string description = "A network card", long received = 0, long sent = 0) : NetworkInterface
    {
        public override string Name => name;
        public override string Description => description;
        public override IPInterfaceStatistics GetIPStatistics() => new FakeStatistics(received, sent);
        public override NetworkInterfaceType NetworkInterfaceType => type;
        public override OperationalStatus OperationalStatus => status;
        public override PhysicalAddress GetPhysicalAddress() => mac.Length == 0 ? PhysicalAddress.None : PhysicalAddress.Parse(mac);
        public override IPInterfaceProperties GetIPProperties() => new FakeProperties(addresses);
    }

    private sealed class FakeStatistics(long received, long sent) : IPInterfaceStatistics
    {
        public override long BytesReceived => received;
        public override long BytesSent => sent;
        public override long IncomingPacketsDiscarded => 0;
        public override long IncomingPacketsWithErrors => 0;
        public override long IncomingUnknownProtocolPackets => 0;
        public override long NonUnicastPacketsReceived => 0;
        public override long NonUnicastPacketsSent => 0;
        public override long OutgoingPacketsDiscarded => 0;
        public override long OutgoingPacketsWithErrors => 0;
        public override long OutputQueueLength => 0;
        public override long UnicastPacketsReceived => 0;
        public override long UnicastPacketsSent => 0;
    }

    private sealed class FakeProperties(string[] addresses) : IPInterfaceProperties
    {
        public override UnicastIPAddressInformationCollection UnicastAddresses
        {
            get
            {
                var collection = (UnicastIPAddressInformationCollection)Activator.CreateInstance(typeof(UnicastIPAddressInformationCollection), nonPublic: true)!;
                var add = typeof(UnicastIPAddressInformationCollection).GetMethod("InternalAdd", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                foreach (var a in addresses)
                {
                    var parts = a.Split('/');
                    add.Invoke(collection, [new FakeAddress(IPAddress.Parse(parts[0]), int.Parse(parts[1]))]);
                }
                return collection;
            }
        }

        public override IPAddressInformationCollection AnycastAddresses => throw new NotSupportedException();
        public override IPAddressCollection DhcpServerAddresses => throw new NotSupportedException();
        public override IPAddressCollection DnsAddresses => throw new NotSupportedException();
        public override string DnsSuffix => "";
        public override GatewayIPAddressInformationCollection GatewayAddresses => throw new NotSupportedException();
        public override bool IsDnsEnabled => false;
        public override bool IsDynamicDnsEnabled => false;
        public override MulticastIPAddressInformationCollection MulticastAddresses => throw new NotSupportedException();
        public override IPAddressCollection WinsServersAddresses => throw new NotSupportedException();
        public override IPv4InterfaceProperties GetIPv4Properties() => throw new NotSupportedException();
        public override IPv6InterfaceProperties GetIPv6Properties() => throw new NotSupportedException();
    }

    private sealed class FakeAddress(IPAddress address, int prefix) : UnicastIPAddressInformation
    {
        public override IPAddress Address => address;
        public override int PrefixLength => prefix;
        public override IPAddress IPv4Mask => IPAddress.Any;
        public override long AddressPreferredLifetime => 0;
        public override long AddressValidLifetime => 0;
        public override long DhcpLeaseLifetime => 0;
        public override DuplicateAddressDetectionState DuplicateAddressDetectionState => DuplicateAddressDetectionState.Preferred;
        public override PrefixOrigin PrefixOrigin => PrefixOrigin.Manual;
        public override SuffixOrigin SuffixOrigin => SuffixOrigin.Manual;
        public override bool IsDnsEligible => true;
        public override bool IsTransient => false;
    }
}

public sealed class AgentConfigTests
{
    private static AgentConfigStore Store(TempFolder folder, string name = "agent.json") =>
        new(folder.File(Path.Combine("cfg", name))) { ExtraReader = WindowsIdentity.GetCurrent().User };

    [Fact]
    public void The_first_load_makes_up_an_id_and_keeps_it()
    {
        using var folder = Sample.Folder();
        var store = Store(folder);
        var first = store.Load();
        Assert.Matches("^[0-9a-f]{32}$", first.AgentId);
        Assert.Null(first.Code);
        Assert.Equal(AgentServer.DefaultPort, first.Port);
        Assert.Equal(first, store.Load());
    }

    [Fact]
    public void The_code_is_checked_and_kept_formatted()
    {
        using var folder = Sample.Folder();
        var store = Store(folder);
        Assert.Equal(Sample.Code, store.SetCode("7kq2 m9xd 4ftb r1we").Code);
        Assert.Equal(Sample.Code, store.Load().Code);
        Assert.Throws<ArgumentException>(() => store.SetCode("1234"));
    }

    [Fact]
    public void A_file_without_an_id_gets_one_and_keeps_the_rest_and_a_broken_one_is_an_error()
    {
        using var folder = Sample.Folder();
        var store = Store(folder);
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, """{ "Code": "7KQ2-M9XD-4FTB-R1WE", "Port": 1234, "Name": "Storage" }""");
        var config = store.Load();
        Assert.Equal((Sample.Code, 1234, "Storage"), (config.Code, config.Port, config.Name));
        Assert.NotEmpty(config.AgentId);

        File.WriteAllText(store.Path, "{ broken");
        Assert.Throws<FormatException>(store.Load);
        File.WriteAllText(store.Path, "null");
        Assert.NotEmpty(store.Load().AgentId);
    }

    [Fact]
    public void The_folder_is_for_the_administrators_only()
    {
        using var folder = Sample.Folder();
        var store = Store(folder);
        store.Load();
        var rules = new DirectoryInfo(Path.GetDirectoryName(store.Path)!).GetAccessControl()
            .GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAccessRule>()
            .Select(r => r.IdentityReference.Value).ToHashSet();
        Assert.Contains("S-1-5-18", rules);     // SYSTEM
        Assert.Contains("S-1-5-32-544", rules); // Administrators
        Assert.DoesNotContain("S-1-5-32-545", rules); // Users
        Assert.EndsWith(Path.Combine("HomelabCtl", "agent.json"), AgentConfigStore.DefaultPath);
    }
}
