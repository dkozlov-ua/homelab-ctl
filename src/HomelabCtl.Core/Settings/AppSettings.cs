using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using HomelabCtl.Protocol;

namespace HomelabCtl.Settings;

/// <summary>A registered device: an agent the app was told to watch, and what it knows about it while it is off.</summary>
/// <param name="Id">The agent's ID (<see cref="AgentInfo.AgentId"/>).</param>
/// <param name="Name">What the app calls it: the host name unless renamed.</param>
/// <param name="Mac">For Wake-on-LAN: the MAC address of the card the agent was heard through.</param>
/// <param name="Address">Where the agent was last heard: where to look when it isn't heard now, and where the wake-up packet's broadcast goes.</param>
/// <param name="Actions">What the device can do, as its agent last said.</param>
public sealed record DeviceSettings(
    string Id,
    string Name,
    DeviceKind Kind,
    string? Mac = null,
    string? Address = null,
    int? PrefixLength = null,
    int Port = AgentServer.DefaultPort,
    string? Os = null,
    IReadOnlyList<PowerAction>? Actions = null)
{
    public IReadOnlyList<PowerAction> PowerActions => Actions ?? [];
}

public enum WidgetKind
{
    /// <summary>Monitoring: whether the device is on, its uptime, CPU, memory, volumes, temperatures.</summary>
    DeviceStatus,

    /// <summary>Control: wake it, shut it down, restart it, put it to sleep.</summary>
    DeviceControls,

    /// <summary>Monitoring: a UPS of the UPS Tools mesh (grid, battery, load, time left).</summary>
    Ups,
}

/// <summary>A widget on the dashboard.</summary>
/// <param name="Target">The device (<see cref="DeviceSettings.Id"/>) or the UPS (its key in the UPS Tools mesh, e.g. "bluetti-ble/AA:BB:…").</param>
/// <param name="Title">For a UPS: what the mesh called it when the widget was added, shown while it isn't heard.</param>
public sealed record WidgetSettings(string Id, WidgetKind Kind, string Target, string? Title = null);

/// <summary>The app's settings, saved in settings.json (<see cref="SettingsStore"/>).</summary>
public sealed record AppSettings
{
    public const int MinPollSeconds = 2;
    public const int MaxPollSeconds = 300;

    /// <summary>The homelab code the agents have (<see cref="Net.HomelabCode"/>); null until set.</summary>
    public string? HomelabCode { get; init; }

    /// <summary>The UPS Tools sharing code: with it, the app reads the mesh's UPSes; null: no UPSes.</summary>
    public string? UpsSharingCode { get; init; }

    /// <summary>How often the devices are read.</summary>
    public int PollSeconds { get; init; } = 5;

    public IReadOnlyList<DeviceSettings> Devices { get; init; } = [];

    /// <summary>The dashboard, in its order.</summary>
    public IReadOnlyList<WidgetSettings> Widgets { get; init; } = [];
}

/// <summary>
/// Keeps <see cref="AppSettings"/> in a folder (%APPDATA%\HomelabCtl on Windows, the app's own storage on Android),
/// and moves them between devices as text (<see cref="Export"/>, <see cref="Import"/>).
/// </summary>
public sealed class SettingsStore(string folder)
{
    public string Folder { get; } = folder;

    public string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>The settings; the defaults when there are none, or they can't be read (the bad file is kept as settings.json.bad).</summary>
    public AppSettings Load()
    {
        if (!File.Exists(FilePath)) return new AppSettings();
        try
        {
            return Parse(File.ReadAllText(FilePath));
        }
        catch (FormatException)
        {
            File.Copy(FilePath, FilePath + ".bad", overwrite: true);
            return new AppSettings();
        }
    }

    /// <summary>Writes them whole or not at all: a crash halfway leaves the previous file.</summary>
    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Folder);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, Export(settings));
        File.Move(temp, FilePath, overwrite: true);
    }

    /// <summary>The settings as JSON text, to copy to another device; it includes the codes, so it is as secret as they are.</summary>
    public static string Export(AppSettings settings) => JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings);

    /// <exception cref="FormatException">It isn't the app's settings.</exception>
    public static AppSettings Import(string text) => Parse(text);

    private static AppSettings Parse(string text)
    {
        AppSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize(text, SettingsJsonContext.Default.AppSettings);
        }
        catch (JsonException ex)
        {
            throw new FormatException("These aren't Homelab Control settings", ex);
        }
        if (settings is null) throw new FormatException("These aren't Homelab Control settings");
        return Sanitize(settings);
    }

    /// <summary>What was read, made consistent: a bad code dropped, the period within bounds, no widget of a device that isn't registered.</summary>
    internal static AppSettings Sanitize(AppSettings settings)
    {
        var devices = (settings.Devices ?? []).Where(d => d is { Id: not null, Name: not null }).DistinctBy(d => d.Id).ToList();
        var ids = devices.Select(d => d.Id).ToHashSet();
        return settings with
        {
            HomelabCode = Net.HomelabCode.Format(settings.HomelabCode),
            UpsSharingCode = Net.HomelabCode.Format(settings.UpsSharingCode),
            PollSeconds = Math.Clamp(settings.PollSeconds, AppSettings.MinPollSeconds, AppSettings.MaxPollSeconds),
            Devices = devices,
            Widgets = [.. (settings.Widgets ?? [])
                .Where(w => w is { Id: not null, Target: not null } && (w.Kind == WidgetKind.Ups || ids.Contains(w.Target)))
                .DistinctBy(w => w.Id)],
        };
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, IgnoreReadOnlyProperties = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
