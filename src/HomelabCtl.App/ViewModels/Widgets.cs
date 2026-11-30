using HomelabCtl.Monitoring;
using HomelabCtl.Settings;

namespace HomelabCtl.App.ViewModels;

/// <summary>
/// A widget on the dashboard: one value or one button of a device or a UPS, or a gap. It takes cells of the
/// dashboard's grid (<see cref="Width"/> by <see cref="Height"/>); while editing, it is picked to move, resize,
/// retitle or remove (<see cref="DashboardViewModel.Selected"/>). Its heading is two lines (a title, a second line),
/// each of them its own (<see cref="WidgetSettings.TitleText"/>), what it shows by itself, or hidden.
/// </summary>
public abstract class WidgetViewModel(WidgetSettings settings, DashboardViewModel dashboard) : ObservableObject
{
    public WidgetSettings Settings { get; private set; } = settings;

    public string Id => Settings.Id;

    public DashboardViewModel Dashboard { get; } = dashboard;

    /// <summary>Its title by itself: "CPU", "Battery", the device's name.</summary>
    public abstract string Title { get; }

    /// <summary>Its second line by itself: whose it is ("NAS61BEFB · temperature"), or its state ("Online").</summary>
    public abstract string Subtitle { get; }

    /// <summary>On the edit bar, whatever it is titled: "NAS61BEFB · CPU temperature".</summary>
    public abstract string Label { get; }

    public string ShownTitle => Settings.TitleText ?? Title;
    public string ShownSubtitle => Settings.SubtitleText ?? Subtitle;
    public bool ShowsTitle => !Settings.HideTitle;
    public bool ShowsSubtitle => !Settings.HideSubtitle;

    /// <summary>In columns of the grid; changes as it is resized, before it is saved.</summary>
    public int Width { get; set => Set(ref field, value); } = settings.Width;

    /// <summary>In rows of the grid; <see cref="WidgetSettings.HalfHeight"/>: half a row (a button's).</summary>
    public int Height
    {
        get;
        set
        {
            if (Set(ref field, value)) OnPropertyChanged(nameof(IsHalf));
        }
    } = settings.Height;

    /// <summary>Half a row high: a button with no heading.</summary>
    public bool IsHalf => Height == WidgetSettings.HalfHeight;

    public bool IsSelected { get; set => Set(ref field, value); }

    /// <summary>A gap: no card, but while editing; no heading.</summary>
    public virtual bool IsSpacer => false;

    /// <summary>The settings it has now (its size, its heading: anything else is another widget).</summary>
    public void Update(WidgetSettings settings)
    {
        Settings = settings;
        (Width, Height) = (settings.Width, settings.Height);
        Refresh();
    }

    /// <summary>What its heading says by itself changed: its device was renamed, its state changed.</summary>
    public void Refresh()
    {
        foreach (var name in new[] { nameof(Title), nameof(Subtitle), nameof(Label), nameof(ShownTitle), nameof(ShownSubtitle), nameof(ShowsTitle), nameof(ShowsSubtitle) })
            OnPropertyChanged(name);
    }
}

/// <summary>A device's: whether it is on, its OS and uptime, and what went wrong.</summary>
public sealed class DeviceStateWidget(WidgetSettings settings, DeviceViewModel device, DashboardViewModel dashboard) : WidgetViewModel(settings, dashboard)
{
    public DeviceViewModel Device { get; } = device;
    public override string Title => Device.Name;
    public override string Subtitle => Device.StateText;
    public override string Label => $"{Device.Name} · State";
}

/// <summary>A device's value: CPU, memory, a volume, a temperature, a fan, a network card, its disks' health.</summary>
public sealed class MeterWidget(WidgetSettings settings, DeviceViewModel device, MeterViewModel meter, DashboardViewModel dashboard)
    : WidgetViewModel(settings, dashboard)
{
    public DeviceViewModel Device { get; } = device;
    public MeterViewModel Meter { get; } = meter;
    public override string Title => Meter.Name;

    public override string Subtitle => Settings.Kind switch
    {
        WidgetKind.Temperature => $"{Device.Name} · temperature",
        WidgetKind.Fan => $"{Device.Name} · fan",
        WidgetKind.Network => $"{Device.Name} · network",
        _ => Device.Name,
    };

    public override string Label => Settings.Kind switch
    {
        WidgetKind.Temperature => $"{Device.Name} · {Meter.Name} temperature",
        WidgetKind.Fan => $"{Device.Name} · {Meter.Name} speed",
        WidgetKind.Network => $"{Device.Name} · {Meter.Name} traffic",
        _ => $"{Device.Name} · {Meter.Name}",
    };
}

/// <summary>
/// A device's button: Wake up, or a power button. Its heading: the device, and its state; half a row high, it has
/// none, and shows the button only.
/// </summary>
public sealed class CommandWidget(WidgetSettings settings, DeviceViewModel device, string button, Command command, DashboardViewModel dashboard)
    : WidgetViewModel(settings, dashboard)
{
    public DeviceViewModel Device { get; } = device;

    /// <summary>"Wake up", "Shut down".</summary>
    public string Button { get; } = button;

    public Command Command { get; } = command;
    public override string Title => Device.Name;
    public override string Subtitle => Device.StateText;
    public override string Label => $"{Device.Name} · {Button} button";

    /// <summary>Waking is what the device's widgets are there for while it is off: the button stands out.</summary>
    public bool IsAccent => Settings.Kind == WidgetKind.Wake;
}

/// <summary>A UPS's: on the grid or on battery, and who it is read through.</summary>
public sealed class UpsStateWidget(WidgetSettings settings, UpsViewModel ups, DashboardViewModel dashboard) : WidgetViewModel(settings, dashboard)
{
    public UpsViewModel Ups { get; } = ups;
    public override string Title => Ups.Title;
    public override string Subtitle => Ups.StateText;
    public override string Label => $"{Ups.Title} · State";
}

/// <summary>A UPS's charge.</summary>
public sealed class UpsBatteryWidget(WidgetSettings settings, UpsViewModel ups, DashboardViewModel dashboard) : WidgetViewModel(settings, dashboard)
{
    public UpsViewModel Ups { get; } = ups;
    public override string Title => "Battery";
    public override string Subtitle => Ups.Title;
    public override string Label => $"{Ups.Title} · Battery";
}

/// <summary>A UPS's load, and the time left on battery.</summary>
public sealed class UpsLoadWidget(WidgetSettings settings, UpsViewModel ups, DashboardViewModel dashboard) : WidgetViewModel(settings, dashboard)
{
    public UpsViewModel Ups { get; } = ups;
    public override string Title => "Load";
    public override string Subtitle => Ups.Title;
    public override string Label => $"{Ups.Title} · Load";
}

/// <summary>A UPS's input: the grid's voltage, and what it draws from it.</summary>
public sealed class UpsGridWidget(WidgetSettings settings, UpsViewModel ups, DashboardViewModel dashboard) : WidgetViewModel(settings, dashboard)
{
    public UpsViewModel Ups { get; } = ups;
    public override string Title => "Grid";
    public override string Subtitle => Ups.Title;
    public override string Label => $"{Ups.Title} · Grid";
}

/// <summary>Nothing: a gap, to line the others up. Seen only while editing.</summary>
public sealed class SpacerWidget(WidgetSettings settings, DashboardViewModel dashboard) : WidgetViewModel(settings, dashboard)
{
    public override string Title => "Spacer";
    public override string Subtitle => "";
    public override string Label => "Spacer";
    public override bool IsSpacer => true;
}

/// <summary>
/// A part of the dashboard: a group (its heading, its widgets, collapsed or not), or widgets in no group between
/// groups (no heading).
/// </summary>
public sealed class SectionViewModel : ObservableObject
{
    private readonly Homelab _homelab;

    public SectionViewModel(WidgetSettings? group, DashboardViewModel dashboard, Homelab homelab)
    {
        _homelab = homelab;
        Id = group?.Id;
        Dashboard = dashboard;
        ToggleCommand = new Command(() => homelab.CollapseGroup(Id!, !IsCollapsed));
        RenameCommand = new Command(() =>
        {
            homelab.RenameGroup(Id!, EditedName);
            EditedName = Name; // an empty name stays the old one
        });
        MoveUpCommand = new Command(() => Move(-1), () => Index > 0);
        MoveDownCommand = new Command(() => Move(+1), () => Index < _homelab.Settings.Widgets.Count - 1);
        RemoveCommand = Command.Async(() => dashboard.RemoveAsync(this));
        if (group is not null) Update(group);
    }

    /// <summary>The group's ID; null for widgets in no group.</summary>
    public string? Id { get; }

    public bool IsGroup => Id is not null;

    public DashboardViewModel Dashboard { get; }

    public string Name { get; private set => Set(ref field, value); } = "";

    /// <summary>The name in its box while editing, until renamed (Enter, or leaving the box).</summary>
    public string EditedName { get; set => Set(ref field, value); } = "";

    public bool IsCollapsed { get; private set => Set(ref field, value); }

    /// <summary>Its widgets are shown: it isn't collapsed.</summary>
    public bool IsExpanded => !IsCollapsed;

    public System.Collections.ObjectModel.ObservableCollection<WidgetViewModel> Widgets { get; } = [];

    /// <summary>A group with no widget: while editing, it says where they come from.</summary>
    public bool IsEmpty { get; private set => Set(ref field, value); }

    public Command ToggleCommand { get; }
    public Command RenameCommand { get; }
    public Command MoveUpCommand { get; }
    public Command MoveDownCommand { get; }
    public Command RemoveCommand { get; }

    private int Index => _homelab.Settings.Widgets.ToList().FindIndex(w => w.Id == Id);

    private void Move(int delta) => _homelab.MoveWidget(Id!, null, Index + delta);

    public void Update(WidgetSettings group)
    {
        if (Name != group.Title!) EditedName = group.Title!;
        Name = group.Title!;
        IsCollapsed = group.Collapsed;
        OnPropertyChanged(nameof(IsExpanded));
    }

    /// <summary>Its widgets now: the same view models in their new order.</summary>
    public void Show(IReadOnlyList<WidgetViewModel> widgets)
    {
        if (!widgets.SequenceEqual(Widgets))
        {
            Widgets.Clear();
            foreach (var widget in widgets) Widgets.Add(widget);
        }
        Refresh();
    }

    internal void Refresh()
    {
        IsEmpty = Widgets.Count == 0;
        MoveUpCommand.Refresh();
        MoveDownCommand.Refresh();
    }
}
