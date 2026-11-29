namespace HomelabCtl.Protocol;

/// <summary>How the agent and the apps say things, in one place.</summary>
public static class Words
{
    /// <summary>E.g. "shut down", for "Couldn't shut down".</summary>
    public static string Verb(PowerAction action) => action switch
    {
        PowerAction.Shutdown => "shut down",
        PowerAction.Restart => "restart",
        PowerAction.Sleep => "sleep",
        PowerAction.Hibernate => "hibernate",
        _ => action.ToString().ToLowerInvariant(),
    };

    /// <summary>E.g. "Shut down", for a button.</summary>
    public static string Button(PowerAction action)
    {
        var verb = Verb(action);
        return char.ToUpperInvariant(verb[0]) + verb[1..];
    }

    public static string Kind(DeviceKind kind) => kind == DeviceKind.Nas ? "NAS" : "PC";

    /// <summary>E.g. "3 d 4 h", "5 h 12 m", "7 m".</summary>
    public static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} d {t.Hours} h"
        : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} m"
        : $"{Math.Max(0, (int)t.TotalMinutes)} m";

    /// <summary>E.g. "512 MB", "3.6 GB", "8.9 TB".</summary>
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 || value >= 100
            ? $"{value.ToString("0", System.Globalization.CultureInfo.CurrentCulture)} {units[unit]}"
            : $"{value.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture)} {units[unit]}";
    }

    /// <summary>A network rate given in bytes per second, said in bits as links are: e.g. "0 bit/s", "850 kbit/s", "12.4 Mbit/s", "1 Gbit/s".</summary>
    public static string BitRate(double bytesPerSecond)
    {
        var (number, unit) = BitRateParts(bytesPerSecond);
        return $"{number} {unit}";
    }

    /// <summary>A network rate as <see cref="BitRate"/> says it, its number and unit apart: ("12.4", "Mbit/s").</summary>
    public static (string Number, string Unit) BitRateParts(double bytesPerSecond)
    {
        string[] units = ["bit/s", "kbit/s", "Mbit/s", "Gbit/s", "Tbit/s"];
        var value = Math.Max(0, bytesPerSecond * 8);
        var unit = 0;
        while (value >= 999.5 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        return (value.ToString(unit == 0 || value >= 99.95 ? "0" : "0.#", System.Globalization.CultureInfo.CurrentCulture), units[unit]);
    }
}
