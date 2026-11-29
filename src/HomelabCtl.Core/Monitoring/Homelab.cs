using System.Net;
using HomelabCtl.Discovery;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;

namespace HomelabCtl.Monitoring;

/// <summary>
/// The app's controller, without its UI: the settings, the agents heard on the network, a monitor for each registered
/// device, and the dashboard's widgets. The view models (both apps) call it and listen to it.
/// </summary>
public sealed class Homelab : IAsyncDisposable
{
    private readonly SettingsStore _store;
    private readonly Func<IDatagramTransport> _transport;
    private readonly IWakeSender _wake;
    private readonly TimeProvider _time;
    private readonly DeviceMonitor.Timings? _timings;
    private readonly Action<string>? _log;
    private readonly string? _from;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DeviceMonitor> _monitors = [];
    private IDatagramTransport? _activeTransport;
    private string? _code;
    private bool _started;

    /// <param name="transport">Makes the transport the announcements are heard on (a new one for each homelab code).</param>
    public Homelab(SettingsStore store, Func<IDatagramTransport> transport, IWakeSender wake, TimeProvider? time = null,
        DeviceMonitor.Timings? timings = null, Action<string>? log = null, string? from = null)
    {
        _from = from;
        _store = store;
        _transport = transport;
        _wake = wake;
        _time = time ?? TimeProvider.System;
        _timings = timings;
        _log = log;
        Settings = store.Load();
    }

    public AppSettings Settings { get; private set; }

    /// <summary>The agents heard on the network; null without a homelab code.</summary>
    public AgentDirectory? Directory { get; private set; }

    /// <summary>The settings changed: devices, widgets, codes. Raised on the thread that changed them.</summary>
    public event Action? SettingsChanged;

    /// <summary>The agents heard changed; raised on a background thread.</summary>
    public event Action? AgentsChanged;

    /// <summary>A device's snapshot changed (its ID, the snapshot); raised on a background thread.</summary>
    public event Action<string, DeviceSnapshot>? DeviceChanged;

    public DeviceMonitor? Monitor(string deviceId)
    {
        lock (_lock) return _monitors.GetValueOrDefault(deviceId);
    }

    public DeviceSettings? Device(string deviceId) => Settings.Devices.FirstOrDefault(d => d.Id == deviceId);

    public void Start()
    {
        _started = true;
        Restart();
    }

    /// <summary>Listens with the current code and makes a monitor for each device (again, after the code changed).</summary>
    private void Restart()
    {
        StopListening();
        if (!_started || Settings.HomelabCode is not { } code) return;

        var transport = _transport();
        var directory = new AgentDirectory(transport, code, _time);
        directory.Changed += () => OnAgentsChanged(directory);
        try
        {
            transport.Start();
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            _log?.Invoke($"Can't listen for the agents: {ex.Message}");
        }
        (_activeTransport, Directory, _code) = (transport, directory, code);
        directory.Probe();
        foreach (var device in Settings.Devices) StartMonitor(device, code, directory);
    }

    private void StopListening()
    {
        // Disposed, it raises nothing more.
        Directory?.Dispose();
        _activeTransport?.Dispose();
        (_activeTransport, Directory) = (null, null);
        List<DeviceMonitor> monitors;
        lock (_lock)
        {
            monitors = [.. _monitors.Values];
            _monitors.Clear();
        }
        foreach (var monitor in monitors) _ = monitor.DisposeAsync().AsTask();
    }

    private void StartMonitor(DeviceSettings device, string code, AgentDirectory directory)
    {
        DeviceMonitor monitor = null!;
        monitor = new DeviceMonitor(device, code, () => Locate(directory, monitor.Device), _wake, TimeSpan.FromSeconds(Settings.PollSeconds), _time, _timings, _from);
        monitor.Changed += snapshot => DeviceChanged?.Invoke(device.Id, snapshot);
        lock (_lock) _monitors[device.Id] = monitor;
        monitor.Start();
    }

    /// <summary>Where a device's agent is: where it was heard lately, or where it was last.</summary>
    internal static (IPAddress?, int) Locate(AgentDirectory directory, DeviceSettings device) =>
        directory.Find(device.Id) is { } heard ? (heard.Address, heard.Port)
        : (IPAddress.TryParse(device.Address, out var address) ? address : null, device.Port);

    private void OnAgentsChanged(AgentDirectory directory)
    {
        // What the agents say now (e.g. a new address after DHCP, a new MAC) is what the devices are from now on.
        foreach (var heard in directory.Agents)
        {
            if (Device(heard.Info.AgentId) is not { } device) continue;
            var updated = Describe(heard, device.Name);
            if (updated == device with { Actions = updated.Actions } && device.PowerActions.SequenceEqual(updated.PowerActions)) continue;
            Replace(updated);
        }
        AgentsChanged?.Invoke();
    }

    private void Replace(DeviceSettings device)
    {
        Save(Settings with { Devices = [.. Settings.Devices.Select(d => d.Id == device.Id ? device : d)] });
        if (Monitor(device.Id) is { } monitor)
        {
            monitor.Device = device;
            monitor.Poke(); // e.g. heard at a new address: read it there now
        }
    }

    /// <summary>A device's settings from what its agent said: the MAC of the card it was heard through.</summary>
    internal static DeviceSettings Describe(HeardAgent heard, string name)
    {
        var address = heard.Address.ToString();
        var card = heard.Info.Cards.FirstOrDefault(c => c.Address == address) ?? heard.Info.Cards.FirstOrDefault();
        return new DeviceSettings(heard.Info.AgentId, name, heard.Info.Kind, WakeOnLan.FormatMac(card?.Mac), address,
            card?.PrefixLength, heard.Port, heard.Info.Os, heard.Info.Actions);
    }

    /// <summary>Sets the homelab code (null: none); the agents are heard with it from now on.</summary>
    /// <exception cref="ArgumentException">It isn't a code.</exception>
    public void SetHomelabCode(string? code)
    {
        var formatted = code is null ? null : HomelabCode.Format(code) ?? throw new ArgumentException("Not a homelab code", nameof(code));
        if (formatted == Settings.HomelabCode) return;
        Save(Settings with { HomelabCode = formatted });
        Restart();
    }

    /// <summary>Sets the UPS Tools sharing code (null: no UPSes).</summary>
    /// <exception cref="ArgumentException">It isn't a code.</exception>
    public void SetUpsSharingCode(string? code)
    {
        var formatted = code is null ? null : HomelabCode.Format(code) ?? throw new ArgumentException("Not a sharing code", nameof(code));
        if (formatted != Settings.UpsSharingCode) Save(Settings with { UpsSharingCode = formatted });
    }

    public void SetPollSeconds(int seconds)
    {
        seconds = Math.Clamp(seconds, AppSettings.MinPollSeconds, AppSettings.MaxPollSeconds);
        if (seconds == Settings.PollSeconds) return;
        Save(Settings with { PollSeconds = seconds });
        lock (_lock)
            foreach (var monitor in _monitors.Values) monitor.Period = TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Registers a heard agent's device, with a status and a controls widget on the dashboard; again: updates it.</summary>
    public DeviceSettings AddDevice(HeardAgent heard)
    {
        if (Device(heard.Info.AgentId) is { } existing)
        {
            var updated = Describe(heard, existing.Name);
            Replace(updated);
            return updated;
        }

        var device = Describe(heard, heard.Info.Host);
        Save(Settings with
        {
            Devices = [.. Settings.Devices, device],
            Widgets =
            [
                .. Settings.Widgets,
                new WidgetSettings(NewId(), WidgetKind.DeviceStatus, device.Id),
                new WidgetSettings(NewId(), WidgetKind.DeviceControls, device.Id),
            ],
        });
        if (Directory is { } directory) StartMonitor(device, _code!, directory);
        return device;
    }

    public void RenameDevice(string deviceId, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || Device(deviceId) is not { } device || device.Name == name) return;
        Replace(device with { Name = name });
    }

    /// <summary>Forgets a device, with its widgets.</summary>
    public void ForgetDevice(string deviceId)
    {
        if (Device(deviceId) is null) return;
        Save(Settings with
        {
            Devices = [.. Settings.Devices.Where(d => d.Id != deviceId)],
            Widgets = [.. Settings.Widgets.Where(w => w.Kind == WidgetKind.Ups || w.Target != deviceId)],
        });
        DeviceMonitor? monitor;
        lock (_lock)
            if (_monitors.Remove(deviceId, out monitor)) _ = monitor.DisposeAsync().AsTask();
    }

    /// <summary>Adds a widget at the end of the dashboard.</summary>
    /// <exception cref="ArgumentException">A device widget for a device that isn't registered.</exception>
    public WidgetSettings AddWidget(WidgetKind kind, string target, string? title = null)
    {
        if (kind != WidgetKind.Ups && Device(target) is null) throw new ArgumentException("No such device", nameof(target));
        var widget = new WidgetSettings(NewId(), kind, target, title);
        Save(Settings with { Widgets = [.. Settings.Widgets, widget] });
        return widget;
    }

    public void RemoveWidget(string widgetId)
    {
        if (Settings.Widgets.All(w => w.Id != widgetId)) return;
        Save(Settings with { Widgets = [.. Settings.Widgets.Where(w => w.Id != widgetId)] });
    }

    /// <summary>Moves a widget to another place on the dashboard (clamped to the ends).</summary>
    public void MoveWidget(string widgetId, int index)
    {
        var widgets = Settings.Widgets.ToList();
        var from = widgets.FindIndex(w => w.Id == widgetId);
        if (from < 0) return;
        index = Math.Clamp(index, 0, widgets.Count - 1);
        if (index == from) return;
        var widget = widgets[from];
        widgets.RemoveAt(from);
        widgets.Insert(index, widget);
        Save(Settings with { Widgets = widgets });
    }

    /// <summary>The settings as text, to paste into the app on another device (<see cref="Import"/>).</summary>
    public string Export() => SettingsStore.Export(Settings);

    /// <summary>Replaces the settings with ones from another device.</summary>
    /// <exception cref="FormatException">They aren't the app's settings.</exception>
    public void Import(string text)
    {
        Save(SettingsStore.Import(text));
        Restart();
    }

    private void Save(AppSettings settings)
    {
        Settings = settings;
        _store.Save(settings);
        SettingsChanged?.Invoke();
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public async ValueTask DisposeAsync()
    {
        _started = false;
        List<DeviceMonitor> monitors;
        lock (_lock) monitors = [.. _monitors.Values];
        StopListening();
        foreach (var monitor in monitors) await monitor.DisposeAsync();
    }
}
