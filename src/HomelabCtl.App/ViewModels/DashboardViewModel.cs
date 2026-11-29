using System.Collections.ObjectModel;
using HomelabCtl.Monitoring;
using HomelabCtl.Settings;

namespace HomelabCtl.App.ViewModels;

/// <summary>A kind of widget the user can add.</summary>
public sealed record WidgetChoice(WidgetKind Kind, string Label);

/// <summary>What a widget to add is about: a device or a UPS.</summary>
public sealed record TargetChoice(string Id, string Label);

/// <summary>
/// The dashboard: the widgets in their order, and, while editing, adding, removing and moving them (with their
/// buttons, or by dragging a widget by its handle). Every change is saved at once.
/// </summary>
public sealed class DashboardViewModel : ObservableObject
{
    private readonly Homelab _homelab;
    private readonly Func<string, DeviceViewModel> _device;
    private readonly Func<string, string?, UpsViewModel> _ups;
    private readonly Func<IReadOnlyList<TargetChoice>> _upsChoices;

    /// <param name="device">The view model of a registered device (the widgets' devices are: the controller keeps it so).</param>
    /// <param name="ups">The view model of a UPS (made if there is none yet), with the title the widget was added with.</param>
    /// <param name="upsChoices">The UPSes of the mesh, to add a widget for.</param>
    public DashboardViewModel(Homelab homelab, Func<string, DeviceViewModel> device, Func<string, string?, UpsViewModel> ups,
        Func<IReadOnlyList<TargetChoice>> upsChoices)
    {
        _homelab = homelab;
        _device = device;
        _ups = ups;
        _upsChoices = upsChoices;
        EditCommand = new Command(() => IsEditing = !IsEditing);
        AddCommand = new Command(Add, () => SelectedTarget is not null);
        SelectedKind = Kinds[0];
        Sync();
    }

    public ObservableCollection<WidgetViewModel> Widgets { get; } = [];

    public bool IsEmpty { get; private set => Set(ref field, value); } = true;

    public bool IsEditing
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            if (value) RefreshTargets();
        }
    }

    public Command EditCommand { get; }

    public IReadOnlyList<WidgetChoice> Kinds { get; } =
    [
        new(WidgetKind.DeviceStatus, "Device status"),
        new(WidgetKind.DeviceControls, "Device controls"),
        new(WidgetKind.Ups, "UPS"),
    ];

    public WidgetChoice SelectedKind
    {
        get;
        set
        {
            if (Set(ref field, value)) RefreshTargets();
        }
    } = null!;

    public ObservableCollection<TargetChoice> Targets { get; } = [];

    public TargetChoice? SelectedTarget
    {
        get;
        set
        {
            if (Set(ref field, value)) AddCommand.Refresh();
        }
    }

    /// <summary>Why there is nothing to add, e.g. no device is registered yet.</summary>
    public string TargetsHint { get; private set => Set(ref field, value); } = "";

    public Command AddCommand { get; }

    /// <summary>The choices for the kind picked: the registered devices, or the UPSes the mesh mentions.</summary>
    public void RefreshTargets()
    {
        var choices = SelectedKind.Kind == WidgetKind.Ups
            ? _upsChoices()
            : [.. _homelab.Settings.Devices.Select(d => new TargetChoice(d.Id, d.Name))];
        var selected = SelectedTarget?.Id;
        Targets.Clear();
        foreach (var choice in choices) Targets.Add(choice);
        SelectedTarget = Targets.FirstOrDefault(t => t.Id == selected) ?? Targets.FirstOrDefault();
        TargetsHint = Targets.Count > 0 ? ""
            : SelectedKind.Kind == WidgetKind.Ups ? "No UPS heard: set the UPS Tools sharing code in Settings"
            : "No device yet: add one on the Devices tab";
    }

    private void Add()
    {
        var target = SelectedTarget!;
        _homelab.AddWidget(SelectedKind.Kind, target.Id, SelectedKind.Kind == WidgetKind.Ups ? target.Label : null);
    }

    public int IndexOf(WidgetViewModel widget) => Widgets.IndexOf(widget);

    public void Remove(WidgetViewModel widget) => _homelab.RemoveWidget(widget.Id);

    /// <summary>One place earlier (-1) or later (+1).</summary>
    public void Move(WidgetViewModel widget, int delta) => _homelab.MoveWidget(widget.Id, IndexOf(widget) + delta);

    /// <summary>While dragging: shows the widget at another place, without saving yet (<see cref="Commit"/>).</summary>
    public void MoveTo(WidgetViewModel widget, int index)
    {
        var from = IndexOf(widget);
        index = Math.Clamp(index, 0, Widgets.Count - 1);
        if (from < 0 || from == index) return;
        Widgets.Move(from, index);
        RefreshMoves();
    }

    /// <summary>The drag ended: the widget stays where it was dropped.</summary>
    public void Commit(WidgetViewModel widget) => _homelab.MoveWidget(widget.Id, IndexOf(widget));

    /// <summary>The widgets as the settings have them; the view models of those still there are kept.</summary>
    public void Sync()
    {
        var existing = Widgets.ToDictionary(w => w.Id);
        var wanted = new List<WidgetViewModel>();
        foreach (var settings in _homelab.Settings.Widgets)
        {
            if (existing.TryGetValue(settings.Id, out var kept))
            {
                wanted.Add(kept);
                continue;
            }
            wanted.Add(settings.Kind switch
            {
                WidgetKind.DeviceStatus => new DeviceStatusWidget(settings.Id, _device(settings.Target), this),
                WidgetKind.DeviceControls => new DeviceControlsWidget(settings.Id, _device(settings.Target), this),
                _ => new UpsWidget(settings.Id, _ups(settings.Target, settings.Title), this),
            });
        }

        if (!wanted.SequenceEqual(Widgets))
        {
            Widgets.Clear();
            foreach (var widget in wanted) Widgets.Add(widget);
        }
        IsEmpty = Widgets.Count == 0;
        RefreshMoves();
        if (IsEditing) RefreshTargets();
    }

    private void RefreshMoves()
    {
        foreach (var widget in Widgets)
        {
            widget.MoveUpCommand.Refresh();
            widget.MoveDownCommand.Refresh();
        }
    }
}
