using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using HomelabCtl.Protocol;
using Microsoft.Win32;

namespace HomelabCtl.Agent.Windows;

/// <summary>
/// Shutdown, restart and hibernate through shutdown.exe; sleep through SetSuspendState (shutdown.exe can't). Without
/// <c>force</c>, an app with unsaved work can hold up a shutdown until someone at the PC answers it; with it, such
/// apps are closed.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPower(ICommandRunner runner, ISuspend? suspend = null)
{
    private readonly ISuspend _suspend = suspend ?? new Suspend();

    public IReadOnlyList<PowerAction> Actions =>
    [
        PowerAction.Shutdown,
        PowerAction.Restart,
        .. _suspend.CanSleep ? [PowerAction.Sleep] : Array.Empty<PowerAction>(),
        .. _suspend.CanHibernate ? [PowerAction.Hibernate] : Array.Empty<PowerAction>(),
    ];

    /// <summary>shutdown.exe's arguments for an action.</summary>
    internal static IReadOnlyList<string> Arguments(PowerAction action, bool force) => action switch
    {
        PowerAction.Shutdown => ["/s", "/t", "0", .. force ? ["/f"] : Array.Empty<string>()],
        PowerAction.Restart => ["/r", "/t", "0", .. force ? ["/f"] : Array.Empty<string>()],
        PowerAction.Hibernate => ["/h", .. force ? ["/f"] : Array.Empty<string>()],
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public async Task PowerAsync(PowerAction action, bool force, CancellationToken cancellationToken)
    {
        if (action == PowerAction.Sleep)
        {
            _suspend.Sleep(force);
            return;
        }
        var shutdown = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
        var result = await runner.RunAsync(shutdown, Arguments(action, force), cancellationToken);
        if (!result.Succeeded) throw new InvalidOperationException($"shutdown.exe failed ({result.ExitCode}): {result.Output}");
    }

    /// <summary>The OS's name, e.g. "Windows 11 Pro 25H2" (the registry still says "Windows 10" on Windows 11).</summary>
    public static string OsName()
    {
        const string Key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        return OsName(Registry.GetValue(Key, "ProductName", null) as string, Registry.GetValue(Key, "DisplayVersion", null) as string,
            Environment.OSVersion.Version.Build);
    }

    internal static string OsName(string? product, string? displayVersion, int build)
    {
        var name = product ?? "Windows";
        if (build >= 22000) name = name.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
        return displayVersion is { Length: > 0 } ? $"{name} {displayVersion}" : name;
    }
}

/// <summary>Sleep, and whether the PC can sleep or hibernate: real only on a real PC, faked in the tests.</summary>
public interface ISuspend
{
    bool CanSleep { get; }
    bool CanHibernate { get; }

    void Sleep(bool force);
}

/// <summary>powrprof's SetSuspendState, with the shutdown privilege the service's token has but doesn't enable.</summary>
[SupportedOSPlatform("windows")]
[ExcludeFromCodeCoverage(Justification = "Puts the PC to sleep: tried by hand, not by the tests.")]
internal sealed partial class Suspend : ISuspend
{
    public bool CanSleep => IsPwrSuspendAllowed();
    public bool CanHibernate => IsPwrHibernateAllowed();

    public void Sleep(bool force)
    {
        EnableShutdownPrivilege();
        if (!SetSuspendState(hibernate: false, force, disableWakeEvent: false))
            throw new InvalidOperationException($"SetSuspendState failed ({Marshal.GetLastPInvokeError()})");
    }

    private static void EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token)) return;
        try
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var luid)) return;
            var privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = SePrivilegeEnabled };
            AdjustTokenPrivileges(token, false, ref privileges, 0, 0, 0);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private const uint TokenAdjustPrivileges = 0x20;
    private const uint TokenQuery = 0x8;
    private const uint SePrivilegeEnabled = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint Count;
        public long Luid;
        public uint Attributes;
    }

    [LibraryImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsPwrSuspendAllowed();

    [LibraryImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsPwrHibernateAllowed();

    [LibraryImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetSuspendState([MarshalAs(UnmanagedType.Bool)] bool hibernate,
        [MarshalAs(UnmanagedType.Bool)] bool force, [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupPrivilegeValueW(string? system, string name, out long luid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        ref TokenPrivileges newState, uint bufferLength, nint previousState, nint returnLength);
}
