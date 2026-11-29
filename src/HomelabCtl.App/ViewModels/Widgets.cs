using HomelabCtl.Settings;

namespace HomelabCtl.App.ViewModels;

/// <summary>
/// A widget on the dashboard. Monitoring and control are separate widgets, so that each can go where it is
/// needed: e.g. the NAS's status on top, its controls below with the PCs'.
/// </summary>
public abstract class WidgetViewModel(string id, WidgetKind kind, DashboardViewModel dashboard) : ObservableObject
{
    public string Id { get; } = id;
    public WidgetKind Kind { get; } = kind;

    /// <summary>What the widget is, on its edit bar: "Status", "Controls", "UPS".</summary>
    public abstract string KindText { get; }

    public DashboardViewModel Dashboard { get; } = dashboard;

    public Command RemoveCommand => field ??= new Command(() => Dashboard.Remove(this));
    public Command MoveUpCommand => field ??= new Command(() => Dashboard.Move(this, -1), () => Dashboard.IndexOf(this) > 0);
    public Command MoveDownCommand => field ??= new Command(() => Dashboard.Move(this, +1), () => Dashboard.IndexOf(this) < Dashboard.Widgets.Count - 1);
}

public sealed class DeviceStatusWidget(string id, DeviceViewModel device, DashboardViewModel dashboard)
    : WidgetViewModel(id, WidgetKind.DeviceStatus, dashboard)
{
    public DeviceViewModel Device { get; } = device;
    public override string KindText => "Status";
}

public sealed class DeviceControlsWidget(string id, DeviceViewModel device, DashboardViewModel dashboard)
    : WidgetViewModel(id, WidgetKind.DeviceControls, dashboard)
{
    public DeviceViewModel Device { get; } = device;
    public override string KindText => "Controls";
}

public sealed class UpsWidget(string id, UpsViewModel ups, DashboardViewModel dashboard) : WidgetViewModel(id, WidgetKind.Ups, dashboard)
{
    public UpsViewModel Ups { get; } = ups;
    public override string KindText => "UPS";
}
