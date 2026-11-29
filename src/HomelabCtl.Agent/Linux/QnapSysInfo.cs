using System.Globalization;
using System.Text.RegularExpressions;
using HomelabCtl.Protocol;

namespace HomelabCtl.Agent.Linux;

/// <summary>
/// What QTS's own <c>/sbin/getsysinfo</c> tells as root beyond /sys: the system's temperature, each disk's, and the
/// fans. It answers "0 C/32 F" or "0 RPM" for what isn't there, which is left out.
/// </summary>
public sealed partial class QnapSysInfo(ICommandRunner runner, string tool = QnapSysInfo.Tool)
{
    public const string Tool = "/sbin/getsysinfo";

    /// <summary>Whether this is a QNAP NAS.</summary>
    public static bool IsQnap(string root = "/") => File.Exists(Path.Combine(root, "sbin", "getsysinfo"));

    public async Task<(IReadOnlyList<Temperature> Temperatures, IReadOnlyList<FanSpeed> Fans)> ReadAsync(CancellationToken cancellationToken)
    {
        var temperatures = new List<Temperature>();
        var fans = new List<FanSpeed>();

        if (Celsius(await AskAsync(["systmp"], cancellationToken)) is { } system) temperatures.Add(new Temperature("System", system));

        var disks = Count(await AskAsync(["hdnum"], cancellationToken));
        for (var disk = 1; disk <= disks; disk++)
            if (Celsius(await AskAsync(["hdtmp", disk.ToString(CultureInfo.InvariantCulture)], cancellationToken)) is { } celsius)
                temperatures.Add(new Temperature($"Disk {disk}", celsius));

        var fanCount = Count(await AskAsync(["sysfannum"], cancellationToken));
        for (var fan = 1; fan <= fanCount; fan++)
            if (Rpm(await AskAsync(["sysfan", fan.ToString(CultureInfo.InvariantCulture)], cancellationToken)) is { } rpm)
                fans.Add(new FanSpeed(fanCount == 1 ? "Fan" : $"Fan {fan}", rpm));

        return (temperatures, fans);
    }

    private async Task<string> AskAsync(string[] arguments, CancellationToken cancellationToken)
    {
        try
        {
            var result = await runner.RunAsync(tool, arguments, cancellationToken);
            return result.Succeeded ? result.Output : "";
        }
        catch (InvalidOperationException)
        {
            return "";
        }
    }

    /// <summary>"43 C/109 F" → 43; "0 C/32 F" (not there) → null.</summary>
    internal static double? Celsius(string output) => Positive(CelsiusPattern().Match(output));

    /// <summary>"1460 RPM" → 1460; "0 RPM" (stopped, or not there) → null.</summary>
    internal static int? Rpm(string output) => Positive(RpmPattern().Match(output));

    private static int? Positive(Match match)
    {
        if (!match.Success) return null;
        var value = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        return value > 0 ? value : null;
    }

    /// <summary>"4" → 4, capped at 32; anything else → 0.</summary>
    internal static int Count(string output) =>
        int.TryParse(output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 0, 32) : 0;

    [GeneratedRegex(@"(-?\d+)\s*C\b")]
    private static partial Regex CelsiusPattern();

    [GeneratedRegex(@"(\d+)\s*RPM")]
    private static partial Regex RpmPattern();
}
