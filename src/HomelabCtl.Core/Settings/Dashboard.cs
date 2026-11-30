using HomelabCtl.Protocol;

namespace HomelabCtl.Settings;

public enum WidgetKind
{
    /// <summary>Before 0.2: a device's state and all its vitals. Read only: it becomes its State, CPU and Memory widgets.</summary>
    DeviceStatus,

    /// <summary>Before 0.2: a device's buttons. Read only: it becomes its Wake and power widgets.</summary>
    DeviceControls,

    /// <summary>Before 0.2: a UPS. Read only: it becomes its state, battery and load widgets.</summary>
    Ups,

    /// <summary>Widgets under a heading (<see cref="WidgetSettings.Title"/>, <see cref="WidgetSettings.Widgets"/>).</summary>
    Group,

    /// <summary>Nothing: a gap, to line the others up.</summary>
    Spacer,

    /// <summary>A device: whether it is on, its OS and uptime.</summary>
    State,

    Cpu,
    Memory,

    /// <summary>A volume of a device (<see cref="WidgetSettings.Name"/>): how full it is.</summary>
    Volume,

    /// <summary>A temperature a device reports (<see cref="WidgetSettings.Name"/>).</summary>
    Temperature,

    /// <summary>A fan of a device (<see cref="WidgetSettings.Name"/>).</summary>
    Fan,

    /// <summary>A network card of a device (<see cref="WidgetSettings.Name"/>): how fast it receives and sends.</summary>
    Network,

    /// <summary>A device's disks: their health checks (SMART), and the RAID arrays its volumes are on.</summary>
    Disks,

    /// <summary>A device's Wake up button.</summary>
    Wake,

    /// <summary>A device's power button (<see cref="WidgetSettings.Action"/>): Shut down, Restart, Sleep, Hibernate.</summary>
    Power,

    /// <summary>A UPS of the UPS Tools mesh: on the grid or on battery, and who it is read through.</summary>
    UpsState,

    /// <summary>A UPS's charge.</summary>
    UpsBattery,

    /// <summary>A UPS's load, and the time left on battery.</summary>
    UpsLoad,

    /// <summary>A UPS's input: the grid's voltage, and the power it draws from it.</summary>
    UpsGrid,
}

/// <summary>A widget on the dashboard, or a group of them.</summary>
/// <param name="Target">The device (<see cref="DeviceSettings.Id"/>) or the UPS (its key in the UPS Tools mesh, e.g. "bluetti-ble/AA:BB:…"); null for a group or a spacer.</param>
/// <param name="Title">A group's heading; a UPS's name in the mesh when the widget was added, shown while it isn't heard.</param>
public sealed record WidgetSettings(string Id, WidgetKind Kind, string? Target = null, string? Title = null)
{
    public const int MaxWidth = 4;
    public const int MaxHeight = 3;

    /// <summary>
    /// A <see cref="Height"/> of half a row, which only a button can have: it shows its button and nothing else, and
    /// two such buttons in a row, as wide as each other, share a cell, one above the other.
    /// </summary>
    public const int HalfHeight = 0;

    /// <summary>The volume, temperature, fan or network card, as the device names it.</summary>
    public string? Name { get; init; }

    /// <summary>The power button's action.</summary>
    public PowerAction? Action { get; init; }

    /// <summary>In columns of the dashboard's grid (1 to <see cref="MaxWidth"/>).</summary>
    public int Width { get; init; } = 1;

    /// <summary>In rows of the dashboard's grid (<see cref="MinHeight"/> to <see cref="MaxHeight"/>; <see cref="HalfHeight"/>: half a row).</summary>
    public int Height { get; init; } = 1;

    /// <summary>A group shown as its heading only.</summary>
    public bool Collapsed { get; init; }

    /// <summary>The widget's title (its first line) instead of what it shows by itself (e.g. "CPU"); null: that.</summary>
    public string? TitleText { get; init; }

    /// <summary>The widget's second line instead of what it shows by itself (e.g. the device's name); null: that.</summary>
    public string? SubtitleText { get; init; }

    public bool HideTitle { get; init; }
    public bool HideSubtitle { get; init; }

    /// <summary>A widget's own text: trimmed, and none for an empty one.</summary>
    public static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>A group's widgets, in their order (no groups: groups don't nest).</summary>
    public IReadOnlyList<WidgetSettings>? Widgets { get; init; }

    public bool IsGroup => Kind == WidgetKind.Group;

    /// <summary>A device's, a UPS's, or neither's (a group, a spacer).</summary>
    public bool IsDeviceWidget => Kind is >= WidgetKind.State and <= WidgetKind.Power;

    public bool IsUpsWidget => Kind is >= WidgetKind.UpsState;

    /// <summary>A Wake up or power button: it can be half a row high (<see cref="HalfHeight"/>).</summary>
    public bool IsButton => Kind is WidgetKind.Wake or WidgetKind.Power;

    /// <summary>As short as it can be: half a row for a button, a row for the others.</summary>
    public int MinHeight => IsButton ? HalfHeight : 1;

    public bool IsHalf => Height == HalfHeight;
}

/// <summary>
/// The dashboard as the settings keep it: a list of widgets and groups (a group's widgets in it), and what is done
/// to it. Each change makes a new list; the one given is left as it was.
/// </summary>
public static class Dashboard
{
    /// <summary>
    /// A new widget's size: a device's state, its disks and a UPS's state say more than the others (in words, not a
    /// number: "Rebuilding", "Volume 1: rebuilding 42 %"), and get two columns.
    /// </summary>
    public static WidgetSettings Sized(WidgetSettings widget) =>
        widget with { Width = widget.Kind is WidgetKind.State or WidgetKind.Disks or WidgetKind.UpsState ? 2 : 1, Height = 1 };

    /// <summary>A device's widgets when it is registered: its state, CPU, memory and buttons (its volumes, temperatures and fans follow once read).</summary>
    public static IReadOnlyList<WidgetSettings> DeviceWidgets(DeviceSettings device, Func<string> newId) =>
        [.. StatWidgets(device.Id, newId), .. ButtonWidgets(device, newId)];

    /// <summary>A device's state, CPU and memory.</summary>
    private static IReadOnlyList<WidgetSettings> StatWidgets(string deviceId, Func<string> newId) =>
        [.. new[] { WidgetKind.State, WidgetKind.Cpu, WidgetKind.Memory }.Select(kind => Sized(new WidgetSettings(newId(), kind, deviceId)))];

    /// <summary>A device's Wake up button and its power buttons.</summary>
    private static IReadOnlyList<WidgetSettings> ButtonWidgets(DeviceSettings device, Func<string> newId) =>
    [
        Sized(new WidgetSettings(newId(), WidgetKind.Wake, device.Id)),
        .. device.PowerActions.Select(action => Sized(new WidgetSettings(newId(), WidgetKind.Power, device.Id) { Action = action })),
    ];

    /// <summary>A device's widgets for the volumes, temperatures, fans, network cards and disks it reports.</summary>
    public static IReadOnlyList<WidgetSettings> SensorWidgets(string deviceId, SensorNames names, Func<string> newId) =>
    [
        .. names.Volumes.Select(name => Sized(new WidgetSettings(newId(), WidgetKind.Volume, deviceId) { Name = name })),
        .. names.Temperatures.Select(name => Sized(new WidgetSettings(newId(), WidgetKind.Temperature, deviceId) { Name = name })),
        .. names.Fans.Select(name => Sized(new WidgetSettings(newId(), WidgetKind.Fan, deviceId) { Name = name })),
        .. NetworkWidgets(deviceId, names, newId),
        .. DiskWidgets(deviceId, names, newId),
    ];

    /// <summary>A device's Disks widget, if it tells how its disks are.</summary>
    public static IReadOnlyList<WidgetSettings> DiskWidgets(string deviceId, SensorNames names, Func<string> newId) =>
        names.HasDisks ? [Sized(new WidgetSettings(newId(), WidgetKind.Disks, deviceId))] : [];

    /// <summary>A device's widgets for its network cards.</summary>
    public static IReadOnlyList<WidgetSettings> NetworkWidgets(string deviceId, SensorNames names, Func<string> newId) =>
        [.. (names.Networks ?? []).Select(name => Sized(new WidgetSettings(newId(), WidgetKind.Network, deviceId) { Name = name }))];

    /// <summary>The UPS's widgets: its state, battery and load.</summary>
    public static IReadOnlyList<WidgetSettings> UpsWidgets(string key, string? title, Func<string> newId) =>
        [.. new[] { WidgetKind.UpsState, WidgetKind.UpsBattery, WidgetKind.UpsLoad }.Select(kind => Sized(new WidgetSettings(newId(), kind, key, title)))];

    /// <summary>Every widget and group, a group's widgets after it.</summary>
    public static IEnumerable<WidgetSettings> All(IReadOnlyList<WidgetSettings> widgets) =>
        widgets.SelectMany(w => w.IsGroup ? [w, .. w.Widgets ?? []] : new[] { w });

    public static WidgetSettings? Find(IReadOnlyList<WidgetSettings> widgets, string id) => All(widgets).FirstOrDefault(w => w.Id == id);

    /// <summary>The group a widget is in; null at the top (or not there at all).</summary>
    public static WidgetSettings? GroupOf(IReadOnlyList<WidgetSettings> widgets, string id) =>
        widgets.FirstOrDefault(g => g.IsGroup && g.Widgets!.Any(w => w.Id == id));

    /// <summary>Without the widget (a group goes with its widgets).</summary>
    public static IReadOnlyList<WidgetSettings> Remove(IReadOnlyList<WidgetSettings> widgets, string id) =>
        [.. widgets.Where(w => w.Id != id).Select(w => w.IsGroup ? w with { Widgets = [.. w.Widgets!.Where(c => c.Id != id)] } : w)];

    /// <summary>The widget changed, where it is.</summary>
    public static IReadOnlyList<WidgetSettings> Change(IReadOnlyList<WidgetSettings> widgets, string id, Func<WidgetSettings, WidgetSettings> change) =>
    [
        .. widgets.Select(w => w.Id == id ? change(w)
            : w.IsGroup ? w with { Widgets = [.. w.Widgets!.Select(c => c.Id == id ? change(c) : c)] } : w),
    ];

    /// <summary>
    /// With the widget at a place: in a group (its ID) or at the top (null; also when there is no such group, and
    /// always for a group: groups don't nest). The index is clamped to the ends.
    /// </summary>
    public static IReadOnlyList<WidgetSettings> Insert(IReadOnlyList<WidgetSettings> widgets, WidgetSettings widget, string? groupId, int index)
    {
        if (widget.IsGroup || widgets.FirstOrDefault(g => g.IsGroup && g.Id == groupId) is not { } group)
            return InsertAt(widgets, widget, index);
        return Change(widgets, group.Id, g => g with { Widgets = InsertAt(g.Widgets!, widget, index) });
    }

    private static IReadOnlyList<WidgetSettings> InsertAt(IReadOnlyList<WidgetSettings> list, WidgetSettings widget, int index)
    {
        var copy = list.ToList();
        copy.Insert(Math.Clamp(index, 0, copy.Count), widget);
        return copy;
    }

    /// <summary>
    /// With the widgets right after the last of those that match (in its group, or at the top); unchanged when none
    /// matches.
    /// </summary>
    public static IReadOnlyList<WidgetSettings> InsertAfter(IReadOnlyList<WidgetSettings> widgets, Func<WidgetSettings, bool> match,
        IReadOnlyList<WidgetSettings> added)
    {
        if (All(widgets).LastOrDefault(w => !w.IsGroup && match(w)) is not { } after) return widgets;
        var group = GroupOf(widgets, after.Id);
        var list = group?.Widgets ?? widgets;
        var index = list.ToList().FindIndex(w => w.Id == after.Id) + 1;
        foreach (var widget in added) widgets = Insert(widgets, widget, group?.Id, index++);
        return widgets;
    }

    /// <summary>
    /// What was read, made consistent: the widgets of before 0.2 made today's (a group for each device and one for
    /// the UPSes), no widget of a device that isn't registered or missing what it shows, no groups in groups, no
    /// ID twice, sizes within bounds (half a row for buttons only).
    /// </summary>
    internal static IReadOnlyList<WidgetSettings> Sanitize(IReadOnlyList<WidgetSettings>? widgets, IReadOnlyList<DeviceSettings> devices)
    {
        var known = devices.ToDictionary(d => d.Id);
        var ids = new HashSet<string>();

        bool Valid(WidgetSettings? w) => w is { Id: not null } && ids.Add(w.Id) && w switch
        {
            { Kind: WidgetKind.Group or WidgetKind.Spacer } => true,
            { Target: null } => false,
            { IsUpsWidget: true } or { Kind: WidgetKind.Ups } => true,
            _ when !known.ContainsKey(w.Target) => false,
            { Kind: WidgetKind.Volume or WidgetKind.Temperature or WidgetKind.Fan or WidgetKind.Network, Name: null } => false,
            { Kind: WidgetKind.Power, Action: null } => false,
            _ => true,
        };

        WidgetSettings Bounded(WidgetSettings w) => w with
        {
            Width = Math.Clamp(w.Width, 1, WidgetSettings.MaxWidth),
            Height = Math.Clamp(w.Height, w.MinHeight, WidgetSettings.MaxHeight),
            Title = w.IsGroup ? w.Title ?? "Group" : w.Title,
            TitleText = WidgetSettings.Text(w.TitleText),
            SubtitleText = WidgetSettings.Text(w.SubtitleText),
            Widgets = w.IsGroup ? [.. (w.Widgets ?? []).Where(c => c?.Kind > WidgetKind.Group && Valid(c)).Select(Bounded)] : null,
        };

        var valid = (widgets ?? []).Where(Valid).Select(Bounded).ToList();
        return Migrate(valid, known);
    }

    /// <summary>The widgets of before 0.2 in groups: one for each device (named after it), one for the UPSes.</summary>
    private static IReadOnlyList<WidgetSettings> Migrate(List<WidgetSettings> widgets, Dictionary<string, DeviceSettings> devices)
    {
        var result = new List<WidgetSettings>();
        var groups = new Dictionary<string, int>();
        foreach (var widget in widgets)
        {
            if (widget.Kind is not (WidgetKind.DeviceStatus or WidgetKind.DeviceControls or WidgetKind.Ups))
            {
                result.Add(widget);
                continue;
            }

            var n = 0;
            string NewId() => $"{widget.Id}-{++n}";
            var isUps = widget.Kind == WidgetKind.Ups;
            var key = isUps ? "" : widget.Target!;
            if (!groups.TryGetValue(key, out var at))
            {
                (at, groups[key]) = (result.Count, result.Count);
                result.Add(new WidgetSettings($"{widget.Id}-group", WidgetKind.Group, Title: isUps ? "UPS" : devices[key].Name) { Widgets = [] });
            }
            IReadOnlyList<WidgetSettings> made = widget.Kind switch
            {
                WidgetKind.Ups => UpsWidgets(widget.Target!, widget.Title, NewId),
                WidgetKind.DeviceStatus => StatWidgets(key, NewId),
                _ => ButtonWidgets(devices[key], NewId),
            };
            result[at] = result[at] with { Widgets = [.. result[at].Widgets!, .. made] };
        }
        return result;
    }
}
