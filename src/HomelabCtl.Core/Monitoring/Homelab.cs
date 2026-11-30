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

    /// <summary>
    /// Held while the settings change (agents are heard, and devices read, on threads of their own), until what
    /// changed has been told: each change starts from the one before it.
    /// </summary>
    private readonly Lock _settings = new();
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
        lock (_settings)
        {
            _started = true;
            Restart();
        }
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
        lock (_settings)
        {
            foreach (var heard in directory.Agents)
            {
                if (Device(heard.Info.AgentId) is not { } device) continue;
                var updated = Describe(heard, device.Name) with { Sensors = device.Sensors };
                if (updated == device with { Actions = updated.Actions } && device.PowerActions.SequenceEqual(updated.PowerActions)) continue;
                Replace(updated);
            }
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
            card?.PrefixLength, heard.Port, heard.Info.Os, heard.Info.Actions, AgentVersion: heard.Info.Version);
    }

    /// <summary>Sets the homelab code (null: none); the agents are heard with it from now on.</summary>
    /// <exception cref="ArgumentException">It isn't a code.</exception>
    public void SetHomelabCode(string? code)
    {
        lock (_settings)
        {
            var formatted = code is null ? null : HomelabCode.Format(code) ?? throw new ArgumentException("Not a homelab code", nameof(code));
            if (formatted == Settings.HomelabCode) return;
            Save(Settings with { HomelabCode = formatted });
            Restart();
        }
    }

    /// <summary>Sets the UPS Tools sharing code (null: no UPSes).</summary>
    /// <exception cref="ArgumentException">It isn't a code.</exception>
    public void SetUpsSharingCode(string? code)
    {
        lock (_settings)
        {
            var formatted = code is null ? null : HomelabCode.Format(code) ?? throw new ArgumentException("Not a sharing code", nameof(code));
            if (formatted != Settings.UpsSharingCode) Save(Settings with { UpsSharingCode = formatted });
        }
    }

    public void SetPollSeconds(int seconds)
    {
        lock (_settings)
        {
            seconds = Math.Clamp(seconds, AppSettings.MinPollSeconds, AppSettings.MaxPollSeconds);
            if (seconds == Settings.PollSeconds) return;
            Save(Settings with { PollSeconds = seconds });
            lock (_lock)
                foreach (var monitor in _monitors.Values) monitor.Period = TimeSpan.FromSeconds(seconds);
        }
    }

    /// <summary>
    /// Registers a heard agent's device, with a group of its widgets on the dashboard (its state, CPU, memory and
    /// buttons; its volumes, temperatures and fans join them once read: <see cref="NoteSensors"/>); again: updates it.
    /// </summary>
    public DeviceSettings AddDevice(HeardAgent heard)
    {
        lock (_settings)
        {
            if (Device(heard.Info.AgentId) is { } existing)
            {
                var updated = Describe(heard, existing.Name) with { Sensors = existing.Sensors };
                Replace(updated);
                return updated;
            }

            var device = Describe(heard, heard.Info.Host);
            var group = new WidgetSettings(NewId(), WidgetKind.Group, Title: device.Name) { Widgets = Dashboard.DeviceWidgets(device, NewId) };
            Save(Settings with { Devices = [.. Settings.Devices, device], Widgets = [.. Settings.Widgets, group] });
            if (Directory is { } directory) StartMonitor(device, _code!, directory);
            return device;
        }
    }

    public void RenameDevice(string deviceId, string name)
    {
        lock (_settings)
        {
            name = name.Trim();
            if (name.Length == 0 || Device(deviceId) is not { } device || device.Name == name) return;
            Replace(device with { Name = name });
        }
    }

    /// <summary>
    /// What a device reported (its vitals, read on the thread that changes the settings): the names of its volumes,
    /// temperatures, fans, network cards and disks are kept, to add widgets for while it is off. The first time, it
    /// gets a widget for each, after its other stats; so do its network cards, and its disks, the first time it
    /// reports them (its agent was updated to one that does).
    /// </summary>
    public void NoteSensors(string deviceId, Vitals vitals)
    {
        lock (_settings)
        {
            if (Device(deviceId) is not { } device) return;
            var names = SensorNames.Of(vitals);
            if (names.Matches(device.Sensors)) return;
            var added = device.Sensors is not { } known ? Dashboard.SensorWidgets(deviceId, names, NewId)
                :
                [
                    .. known.HasNetworks ? [] : Dashboard.NetworkWidgets(deviceId, names, NewId),
                    .. known.HasDisks ? [] : Dashboard.DiskWidgets(deviceId, names, NewId),
                ];
            var widgets = Dashboard.InsertAfter(Settings.Widgets, w => w.Target == deviceId && w.Kind is >= WidgetKind.State and <= WidgetKind.Disks,
                added);
            Save(Settings with { Devices = [.. Settings.Devices.Select(d => d.Id == deviceId ? d with { Sensors = names } : d)], Widgets = widgets });
        }
    }

    /// <summary>Forgets a device, with its widgets, and the groups only they were in.</summary>
    public void ForgetDevice(string deviceId)
    {
        lock (_settings)
        {
            if (Device(deviceId) is null) return;
            bool Its(WidgetSettings w) => w.IsDeviceWidget && w.Target == deviceId;
            Save(Settings with
            {
                Devices = [.. Settings.Devices.Where(d => d.Id != deviceId)],
                Widgets =
                [
                    .. Settings.Widgets
                        .Where(w => !Its(w) && !(w.IsGroup && w.Widgets!.Count > 0 && w.Widgets.All(Its)))
                        .Select(w => w.IsGroup ? w with { Widgets = [.. w.Widgets!.Where(c => !Its(c))] } : w),
                ],
            });
            DeviceMonitor? monitor;
            lock (_lock)
                if (_monitors.Remove(deviceId, out monitor)) _ = monitor.DisposeAsync().AsTask();
        }
    }

    /// <summary>Adds a widget (its ID is made here) at the end of a group, or of the dashboard (null).</summary>
    /// <exception cref="ArgumentException">A device's widget for a device that isn't registered.</exception>
    public WidgetSettings AddWidget(WidgetSettings widget, string? groupId = null)
    {
        lock (_settings)
        {
            if (widget.IsDeviceWidget && Device(widget.Target!) is null) throw new ArgumentException("No such device", nameof(widget));
            widget = widget with { Id = NewId() };
            Save(Settings with { Widgets = Dashboard.Insert(Settings.Widgets, widget, groupId, int.MaxValue) });
            return widget;
        }
    }

    /// <summary>Adds an empty group at the end of the dashboard.</summary>
    public WidgetSettings AddGroup(string name)
    {
        name = name.Trim();
        return AddWidget(new WidgetSettings("", WidgetKind.Group, Title: name.Length > 0 ? name : "Group") { Widgets = [] });
    }

    /// <summary>Removes a widget; a group, with its widgets.</summary>
    public void RemoveWidget(string widgetId)
    {
        lock (_settings)
        {
            if (Dashboard.Find(Settings.Widgets, widgetId) is null) return;
            Save(Settings with { Widgets = Dashboard.Remove(Settings.Widgets, widgetId) });
        }
    }

    /// <summary>
    /// Moves a widget into a group (its ID; null: the top of the dashboard, as for a group, groups don't nest), at
    /// an index of its list without it (clamped to the ends).
    /// </summary>
    public void MoveWidget(string widgetId, string? groupId, int index)
    {
        lock (_settings)
        {
            if (Dashboard.Find(Settings.Widgets, widgetId) is not { } widget) return;
            var widgets = Dashboard.Insert(Dashboard.Remove(Settings.Widgets, widgetId), widget, groupId, index);
            if (Dashboard.All(widgets).Select(w => w.Id).SequenceEqual(Dashboard.All(Settings.Widgets).Select(w => w.Id))
                && Dashboard.GroupOf(widgets, widgetId)?.Id == Dashboard.GroupOf(Settings.Widgets, widgetId)?.Id) return;
            Save(Settings with { Widgets = widgets });
        }
    }

    /// <summary>Resizes a widget, in columns and rows of the grid (kept within bounds: a button can be half a row high).</summary>
    public void ResizeWidget(string widgetId, int width, int height)
    {
        lock (_settings)
        {
            if (Dashboard.Find(Settings.Widgets, widgetId) is not { } widget) return;
            width = Math.Clamp(width, 1, WidgetSettings.MaxWidth);
            height = Math.Clamp(height, widget.MinHeight, WidgetSettings.MaxHeight);
            if ((widget.Width, widget.Height) == (width, height)) return;
            Save(Settings with { Widgets = Dashboard.Change(Settings.Widgets, widgetId, w => w with { Width = width, Height = height }) });
        }
    }

    /// <summary>Renames a group; an empty name leaves it as it is.</summary>
    public void RenameGroup(string groupId, string name)
    {
        lock (_settings)
        {
            name = name.Trim();
            if (name.Length == 0 || Dashboard.Find(Settings.Widgets, groupId) is not { IsGroup: true } group || group.Title == name) return;
            Save(Settings with { Widgets = Dashboard.Change(Settings.Widgets, groupId, g => g with { Title = name }) });
        }
    }

    /// <summary>Shows a group as its heading only, or with its widgets again.</summary>
    public void CollapseGroup(string groupId, bool collapsed)
    {
        lock (_settings)
        {
            if (Dashboard.Find(Settings.Widgets, groupId) is not { IsGroup: true } group || group.Collapsed == collapsed) return;
            Save(Settings with { Widgets = Dashboard.Change(Settings.Widgets, groupId, g => g with { Collapsed = collapsed }) });
        }
    }

    /// <summary>
    /// Sets a widget's title and second line: its own text (empty: what it shows by itself), or hidden. A group's
    /// stay as they are.
    /// </summary>
    public void RetitleWidget(string widgetId, string? title, bool hideTitle, string? subtitle, bool hideSubtitle)
    {
        lock (_settings)
        {
            (title, subtitle) = (WidgetSettings.Text(title), WidgetSettings.Text(subtitle));
            if (Dashboard.Find(Settings.Widgets, widgetId) is not { IsGroup: false } widget
                || (widget.TitleText, widget.HideTitle, widget.SubtitleText, widget.HideSubtitle) == (title, hideTitle, subtitle, hideSubtitle)) return;
            Save(Settings with
            {
                Widgets = Dashboard.Change(Settings.Widgets, widgetId,
                    w => w with { TitleText = title, HideTitle = hideTitle, SubtitleText = subtitle, HideSubtitle = hideSubtitle }),
            });
        }
    }

    /// <summary>The settings as text, to paste into the app on another device (<see cref="Import"/>).</summary>
    public string Export() => SettingsStore.Export(Settings);

    /// <summary>Replaces the settings with ones from another device.</summary>
    /// <exception cref="FormatException">They aren't the app's settings.</exception>
    public void Import(string text)
    {
        lock (_settings)
        {
            Save(SettingsStore.Import(text));
            Restart();
        }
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
