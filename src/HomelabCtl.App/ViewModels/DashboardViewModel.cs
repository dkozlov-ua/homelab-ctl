using System.Collections.ObjectModel;
using HomelabCtl.Monitoring;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;

namespace HomelabCtl.App.ViewModels;

/// <summary>A UPS of the mesh, to add a widget of.</summary>
public sealed record TargetChoice(string Id, string Label);

/// <summary>Whose widget to add: a device's (<see cref="Id"/>: its ID), a UPS's (its key), or a spacer (null).</summary>
public sealed record SourceChoice(string? Id, string Label, bool IsUps = false);

/// <summary>A widget to add (its ID is made as it is added).</summary>
public sealed record ItemChoice(WidgetSettings Widget, string Label);

/// <summary>A group to add a widget to or move it into; null: none, at the end of the dashboard.</summary>
public sealed record GroupChoice(string? Id, string Label);

/// <summary>
/// The dashboard: its widgets in groups (or in none), in their order. While editing: adding widgets and groups (each
/// in a dialog of its own, so that a phone's screen stays the dashboard's), and picking a widget to move (its arrows,
/// its group), resize or remove; or dragging it by its handle, or its corner to resize it. Every change is saved at
/// once, and the widget it was made to is shown (<see cref="RevealRequested"/>).
/// </summary>
public sealed class DashboardViewModel : ObservableObject
{
    private readonly Homelab _homelab;
    private readonly Func<string, DeviceViewModel> _device;
    private readonly Func<string, string?, UpsViewModel> _ups;
    private readonly Func<IReadOnlyList<TargetChoice>> _upsChoices;
    private readonly Func<string, string, string, Task<bool>> _confirm;
    private readonly Dictionary<string, WidgetViewModel> _widgets = [];

    /// <param name="device">The view model of a registered device (the widgets' devices are: the controller keeps it so).</param>
    /// <param name="ups">The view model of a UPS (made if there is none yet), with the title the widget was added with.</param>
    /// <param name="upsChoices">The UPSes of the mesh, to add a widget for.</param>
    /// <param name="confirm">Asks before a group goes with its widgets (title, message, button).</param>
    public DashboardViewModel(Homelab homelab, Func<string, DeviceViewModel> device, Func<string, string?, UpsViewModel> ups,
        Func<IReadOnlyList<TargetChoice>> upsChoices, Func<string, string, string, Task<bool>> confirm)
    {
        _homelab = homelab;
        _device = device;
        _ups = ups;
        _upsChoices = upsChoices;
        _confirm = confirm;
        EditCommand = new Command(() => IsEditing = !IsEditing);
        OpenAddWidgetCommand = new Command(() =>
        {
            RefreshSources();
            IsAddingWidget = true;
        });
        OpenAddGroupCommand = new Command(() =>
        {
            NewGroupName = "";
            IsAddingGroup = true;
        });
        CloseAddingCommand = new Command(CloseAdding);
        AddCommand = new Command(Add, () => SelectedItem is not null);
        AddGroupCommand = new Command(AddGroup);
        CloseSelectedCommand = new Command(() => Select(null));
        MoveEarlierCommand = new Command(() => MoveSelected(-1), () => Position() is { Index: > 0 });
        MoveLaterCommand = new Command(() => MoveSelected(+1), () => Position() is { } at && at.Index < at.Count - 1);
        WiderCommand = new Command(() => ResizeSelected(+1, 0), () => Selected?.Width < WidgetSettings.MaxWidth);
        NarrowerCommand = new Command(() => ResizeSelected(-1, 0), () => Selected?.Width > 1);
        TallerCommand = new Command(() => ResizeSelected(0, +1), () => Selected?.Height < WidgetSettings.MaxHeight);
        ShorterCommand = new Command(() => ResizeSelected(0, -1), () => Selected is { } widget && widget.Height > widget.Settings.MinHeight);
        RemoveSelectedCommand = new Command(() => _homelab.RemoveWidget(Selected!.Id), () => Selected is not null);
        ApplyHeadingCommand = new Command(ApplyHeading);
        Sync();
    }

    /// <summary>The groups, and the widgets in no group between them.</summary>
    public ObservableCollection<SectionViewModel> Sections { get; } = [];

    public bool IsEmpty { get; private set => Set(ref field, value); } = true;

    /// <summary>What an empty dashboard says: where its widgets come from.</summary>
    public string EmptyText => _homelab.Settings.Devices.Count == 0
        ? "No widgets yet. Add your devices on the Devices tab: each one comes with a group of its widgets. Edit adds more, e.g. a UPS's."
        : "No widgets yet. Edit adds them: your devices' and your UPSes'.";

    public bool IsEditing
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            if (value) RefreshSources();
            else
            {
                CloseAdding();
                Select(null);
            }
        }
    }

    public Command EditCommand { get; }

    /// <summary>
    /// Asks the view to scroll something into sight: a widget (one picked, added, moved or resized) or a group's
    /// heading (one added).
    /// </summary>
    public event Action<object>? RevealRequested;

    /// <summary>
    /// What Back does here: closes the dialog that is open, or lets go of the picked widget, or ends editing; false:
    /// none of them was there to close.
    /// </summary>
    public bool Back()
    {
        if (IsAdding) CloseAdding();
        else if (Selected is not null) Select(null);
        else if (IsEditing) IsEditing = false;
        else return false;
        return true;
    }

    // Adding: a dialog for a widget, another for a group.

    public bool IsAddingWidget
    {
        get;
        private set
        {
            if (Set(ref field, value)) OnPropertyChanged(nameof(IsAdding));
        }
    }

    public bool IsAddingGroup
    {
        get;
        private set
        {
            if (Set(ref field, value)) OnPropertyChanged(nameof(IsAdding));
        }
    }

    /// <summary>One of the dialogs is open.</summary>
    public bool IsAdding => IsAddingWidget || IsAddingGroup;

    public Command OpenAddWidgetCommand { get; }
    public Command OpenAddGroupCommand { get; }
    public Command CloseAddingCommand { get; }

    private void CloseAdding() => IsAddingWidget = IsAddingGroup = false;

    /// <summary>The registered devices, the UPSes of the mesh, and a spacer.</summary>
    public ObservableCollection<SourceChoice> Sources { get; } = [];

    public SourceChoice? SelectedSource
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            RefreshItems();
            // A device's widget goes to its group by default (the one it came with, if it still has its name).
            if (Groups.FirstOrDefault(g => g.Id is not null && g.Label == value?.Label) is { } its) SelectedGroup = its;
        }
    }

    /// <summary>The widgets the source has: a device's state, values and buttons; a UPS's state, battery and load.</summary>
    public ObservableCollection<ItemChoice> Items { get; } = [];

    public ItemChoice? SelectedItem
    {
        get;
        set
        {
            if (Set(ref field, value)) AddCommand.Refresh();
        }
    }

    /// <summary>No group, then the groups.</summary>
    public ObservableCollection<GroupChoice> Groups { get; } = [];

    /// <summary>Where a widget is added.</summary>
    public GroupChoice? SelectedGroup { get; set => Set(ref field, value); }

    /// <summary>Where devices and UPSes come from, while there are none.</summary>
    public string Hint { get; private set => Set(ref field, value); } = "";

    public Command AddCommand { get; }

    public string NewGroupName { get; set => Set(ref field, value); } = "";

    public Command AddGroupCommand { get; }

    // The widget picked while editing.

    public WidgetViewModel? Selected { get; private set => Set(ref field, value); }

    public bool HasSelected => Selected is not null;

    /// <summary>How many columns the picked widget takes, between its Narrower and Wider buttons.</summary>
    public string WidthText => Selected is { } widget ? $"{widget.Width}" : "";

    /// <summary>How many rows: "½" for a button half a row high.</summary>
    public string HeightText => Selected is { } widget ? widget.IsHalf ? "½" : $"{widget.Height}" : "";

    /// <summary>The group the picked widget is in; set: it moves to the end of another.</summary>
    public GroupChoice? SelectedInto
    {
        get => Selected is { } widget ? Groups.FirstOrDefault(g => g.Id == Dashboard.GroupOf(_homelab.Settings.Widgets, widget.Id)?.Id) : null;
        set
        {
            if (Selected is not { } widget || value is null || value == SelectedInto) return;
            _homelab.MoveWidget(widget.Id, value.Id, int.MaxValue);
            Reveal(widget);
        }
    }

    /// <summary>The picked widget's group and heading are shown too, not only its place and size.</summary>
    public bool ShowsMore { get; set => Set(ref field, value); }

    public Command CloseSelectedCommand { get; }
    public Command MoveEarlierCommand { get; }
    public Command MoveLaterCommand { get; }
    public Command WiderCommand { get; }
    public Command NarrowerCommand { get; }
    public Command TallerCommand { get; }
    public Command ShorterCommand { get; }
    public Command RemoveSelectedCommand { get; }

    /// <summary>The picked widget has a heading to retitle (a spacer has none, nor a button half a row high).</summary>
    public bool HasHeading => Selected is { IsSpacer: false, IsHalf: false };

    /// <summary>
    /// The picked widget's own title (empty: what it shows by itself), as typed: saved with
    /// <see cref="ApplyHeadingCommand"/> (Enter, or leaving the box), as a line is shown or hidden, or as another widget
    /// is picked.
    /// </summary>
    public string EditedTitle { get; set => Set(ref field, value); } = "";

    public string EditedSubtitle { get; set => Set(ref field, value); } = "";

    public bool TitleShown
    {
        get;
        set
        {
            if (Set(ref field, value)) ApplyHeading();
        }
    } = true;

    public bool SubtitleShown
    {
        get;
        set
        {
            if (Set(ref field, value)) ApplyHeading();
        }
    } = true;

    public Command ApplyHeadingCommand { get; }

    private bool _loadingHeading;

    private void ApplyHeading()
    {
        if (_loadingHeading || Selected is not { } widget) return;
        _homelab.RetitleWidget(widget.Id, EditedTitle, !TitleShown, EditedSubtitle, !SubtitleShown);
    }

    /// <summary>The boxes say what the picked widget's heading is.</summary>
    private void LoadHeading()
    {
        _loadingHeading = true;
        var settings = Selected?.Settings;
        EditedTitle = settings?.TitleText ?? "";
        EditedSubtitle = settings?.SubtitleText ?? "";
        TitleShown = settings?.HideTitle != true;
        SubtitleShown = settings?.HideSubtitle != true;
        _loadingHeading = false;
    }

    /// <summary>What the widgets' headings say by themselves changed: a device's or a UPS's state, a UPS's name.</summary>
    public void RefreshHeadings()
    {
        foreach (var widget in _widgets.Values) widget.Refresh();
    }

    /// <summary>A widget tapped while editing: picked (<see cref="Pick"/>); the one picked already: let go.</summary>
    public void Tap(WidgetViewModel widget)
    {
        if (widget == Selected) Select(null);
        else Pick(widget);
    }

    /// <summary>Picks a widget and shows it: its bar, under the dashboard, may cover where it was.</summary>
    public void Pick(WidgetViewModel widget)
    {
        Select(widget);
        Reveal(widget);
    }

    /// <summary>Picks a widget to move, resize or remove (null: none).</summary>
    public void Select(WidgetViewModel? widget)
    {
        var other = widget != Selected;
        if (other) ApplyHeading(); // what was typed for the one picked until now
        if (Selected is { } previous) previous.IsSelected = false;
        Selected = widget;
        if (widget is not null) widget.IsSelected = true;
        if (other) LoadHeading();
        RefreshSelected();
    }

    private void RefreshSelected()
    {
        OnPropertyChanged(nameof(HasSelected));
        OnPropertyChanged(nameof(HasHeading));
        OnPropertyChanged(nameof(WidthText));
        OnPropertyChanged(nameof(HeightText));
        OnPropertyChanged(nameof(SelectedInto));
        foreach (var command in new[] { MoveEarlierCommand, MoveLaterCommand, WiderCommand, NarrowerCommand, TallerCommand, ShorterCommand, RemoveSelectedCommand })
            command.Refresh();
    }

    /// <summary>Where the picked widget is: its group (null: none), its index in its list, how long the list is.</summary>
    private (string? Group, int Index, int Count)? Position()
    {
        if (Selected is not { } widget) return null;
        var group = Dashboard.GroupOf(_homelab.Settings.Widgets, widget.Id);
        var list = group?.Widgets ?? _homelab.Settings.Widgets;
        return (group?.Id, list.ToList().FindIndex(w => w.Id == widget.Id), list.Count);
    }

    private void MoveSelected(int delta)
    {
        var at = Position()!.Value;
        _homelab.MoveWidget(Selected!.Id, at.Group, at.Index + delta);
        Reveal(Selected);
    }

    private void ResizeSelected(int wider, int taller)
    {
        _homelab.ResizeWidget(Selected!.Id, Selected.Width + wider, Selected.Height + taller);
        Reveal(Selected);
    }

    private void Reveal(object shown) => RevealRequested?.Invoke(shown);

    // Dragging.

    /// <summary>While dragging: shows the widget at another place (in a section, at an index), without saving yet (<see cref="Commit"/>).</summary>
    public void MoveTo(WidgetViewModel widget, SectionViewModel section, int index)
    {
        if (Sections.FirstOrDefault(s => s.Widgets.Contains(widget)) is not { } from) return;
        var at = from.Widgets.IndexOf(widget);
        index = Math.Clamp(index, 0, section.Widgets.Count - (from == section ? 1 : 0));
        if (from == section)
        {
            if (index != at) from.Widgets.Move(at, index);
            return;
        }
        from.Widgets.RemoveAt(at);
        section.Widgets.Insert(index, widget);
        from.Refresh();
        section.Refresh();
    }

    /// <summary>The drag ended: the widget stays where it was dropped.</summary>
    public void Commit(WidgetViewModel widget)
    {
        if (Sections.FirstOrDefault(s => s.Widgets.Contains(widget)) is not { } section) return;
        var index = section.Widgets.IndexOf(widget);
        // Widgets in no group are in the dashboard's own list, with the groups.
        if (!section.IsGroup) index += Sections.TakeWhile(s => s != section).Sum(s => s.IsGroup ? 1 : s.Widgets.Count);
        _homelab.MoveWidget(widget.Id, section.Id, index);
        Sync();
    }

    /// <summary>
    /// While resizing: the widget in another size (kept within bounds; a button can be half a row high), not saved yet
    /// (<see cref="CommitSize"/>).
    /// </summary>
    public void ResizeTo(WidgetViewModel widget, int width, int height)
    {
        widget.Width = Math.Clamp(width, 1, WidgetSettings.MaxWidth);
        widget.Height = Math.Clamp(height, widget.Settings.MinHeight, WidgetSettings.MaxHeight);
        if (widget == Selected) RefreshSelected();
    }

    /// <summary>The resizing ended: the widget keeps the size it has.</summary>
    public void CommitSize(WidgetViewModel widget) => _homelab.ResizeWidget(widget.Id, widget.Width, widget.Height);

    /// <summary>Removes a group, with its widgets: asked first, if it has any.</summary>
    public async Task RemoveAsync(SectionViewModel group)
    {
        var count = group.Widgets.Count;
        if (count > 0 && !await _confirm($"Remove {group.Name}?", count == 1 ? "Its widget goes too." : $"Its {count} widgets go too.", "Remove"))
            return;
        _homelab.RemoveWidget(group.Id!);
    }

    // Adding.

    /// <summary>
    /// The choices: the registered devices, the UPSes the mesh mentions, a spacer; and their widgets. Lists that
    /// haven't changed are left as they are: emptied, a list's picker lets go of what was picked in it.
    /// </summary>
    public void RefreshSources()
    {
        var sources = new List<SourceChoice>();
        sources.AddRange(_homelab.Settings.Devices.Select(d => new SourceChoice(d.Id, d.Name)));
        sources.AddRange(_upsChoices().Select(u => new SourceChoice(u.Id, u.Label, IsUps: true)));
        sources.Add(new SourceChoice(null, "Spacer"));
        if (!sources.SequenceEqual(Sources))
        {
            var selected = SelectedSource;
            Sources.Clear();
            foreach (var source in sources) Sources.Add(source);
            SelectedSource = Sources.FirstOrDefault(s => s == selected) ?? Sources[0];
        }
        RefreshItems(); // e.g. a device's volumes, read since
        Hint = sources.Count > 1 ? "" : "Devices are added on the Devices tab; UPSes come from the UPS Tools mesh (its code is in Settings).";
    }

    private void RefreshItems()
    {
        var items = ItemsOf(SelectedSource).ToList();
        if (items.SequenceEqual(Items)) return;
        var selected = SelectedItem;
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        SelectedItem = Items.FirstOrDefault(i => i.Label == selected?.Label) ?? Items.FirstOrDefault();
    }

    private IEnumerable<ItemChoice> ItemsOf(SourceChoice? source)
    {
        ItemChoice Item(WidgetKind kind, string label, string? name = null, PowerAction? action = null) =>
            new(Dashboard.Sized(new WidgetSettings("", kind, source!.Id, source.IsUps ? source.Label : null) { Name = name, Action = action }), label);

        if (source is null) yield break;
        if (source.Id is null)
        {
            yield return Item(WidgetKind.Spacer, "Spacer");
        }
        else if (source.IsUps)
        {
            yield return Item(WidgetKind.UpsState, "State");
            yield return Item(WidgetKind.UpsBattery, "Battery");
            yield return Item(WidgetKind.UpsLoad, "Load");
            yield return Item(WidgetKind.UpsGrid, "Grid");
        }
        else if (_homelab.Device(source.Id) is { } device)
        {
            yield return Item(WidgetKind.State, "State");
            yield return Item(WidgetKind.Cpu, "CPU");
            yield return Item(WidgetKind.Memory, "Memory");
            var sensors = device.Sensors ?? new SensorNames([], [], []);
            foreach (var name in sensors.Volumes) yield return Item(WidgetKind.Volume, name, name);
            foreach (var name in sensors.Temperatures) yield return Item(WidgetKind.Temperature, $"{name} temperature", name);
            foreach (var name in sensors.Fans) yield return Item(WidgetKind.Fan, $"{name} speed", name);
            foreach (var name in sensors.Networks ?? []) yield return Item(WidgetKind.Network, $"{name} traffic", name);
            if (sensors.HasDisks) yield return Item(WidgetKind.Disks, "Disks");
            yield return Item(WidgetKind.Wake, "Wake up button");
            foreach (var action in device.PowerActions) yield return Item(WidgetKind.Power, $"{Words.Button(action)} button", action: action);
        }
    }

    /// <summary>
    /// Adds the widget (its group opened, if it was collapsed), and picks it, in sight: on a phone it may well be
    /// below what the screen shows.
    /// </summary>
    private void Add()
    {
        var group = SelectedGroup?.Id;
        if (Sections.FirstOrDefault(s => s.IsGroup && s.Id == group) is { IsCollapsed: true }) _homelab.CollapseGroup(group!, false);
        var added = _widgets[_homelab.AddWidget(SelectedItem!.Widget, group).Id]; // the settings' change has made it
        CloseAdding();
        Pick(added);
    }

    /// <summary>Adds the group, shows it, and makes it where widgets are added next.</summary>
    private void AddGroup()
    {
        var group = _homelab.AddGroup(NewGroupName);
        NewGroupName = "";
        CloseAdding();
        SelectedGroup = Groups.First(g => g.Id == group.Id);
        Reveal(Sections.First(s => s.Id == group.Id));
    }

    // Following the settings.

    /// <summary>The dashboard as the settings have it; the view models of what is still there are kept.</summary>
    public void Sync()
    {
        var groups = Sections.Where(s => s.IsGroup).ToDictionary(s => s.Id!);
        var loose = new Queue<SectionViewModel>(Sections.Where(s => !s.IsGroup));
        var kept = new HashSet<string>();
        var sections = new List<SectionViewModel>();
        List<WidgetViewModel>? run = null;

        void EndRun()
        {
            if (run is null) return;
            var section = loose.Count > 0 ? loose.Dequeue() : new SectionViewModel(null, this, _homelab);
            section.Show(run);
            sections.Add(section);
            run = null;
        }

        foreach (var item in _homelab.Settings.Widgets)
        {
            if (!item.IsGroup)
            {
                (run ??= []).Add(Widget(item, kept));
                continue;
            }
            EndRun();
            if (groups.TryGetValue(item.Id, out var group)) group.Update(item);
            else group = new SectionViewModel(item, this, _homelab);
            group.Show([.. item.Widgets!.Select(w => Widget(w, kept))]);
            sections.Add(group);
        }
        EndRun();

        foreach (var gone in _widgets.Keys.Except(kept).ToList()) _widgets.Remove(gone);
        if (!sections.SequenceEqual(Sections))
        {
            Sections.Clear();
            foreach (var section in sections) Sections.Add(section);
        }
        foreach (var section in Sections) section.Refresh();
        IsEmpty = _homelab.Settings.Widgets.Count == 0;
        OnPropertyChanged(nameof(EmptyText));

        var choices = new List<GroupChoice> { new(null, "No group") };
        choices.AddRange(Sections.Where(s => s.IsGroup).Select(s => new GroupChoice(s.Id, s.Name)));
        if (!choices.SequenceEqual(Groups))
        {
            var into = SelectedGroup;
            Groups.Clear();
            foreach (var choice in choices) Groups.Add(choice);
            SelectedGroup = Groups.FirstOrDefault(g => g.Id == into?.Id) ?? Groups[0];
        }
        SelectedGroup ??= Groups[0];

        Select(Selected is { } selected && _widgets.ContainsKey(selected.Id) ? selected : null);
        if (IsEditing) RefreshSources();
    }

    /// <summary>The view model of a widget the settings have: the one it has, or a new one.</summary>
    private WidgetViewModel Widget(WidgetSettings settings, HashSet<string> kept)
    {
        kept.Add(settings.Id);
        if (_widgets.TryGetValue(settings.Id, out var widget))
        {
            widget.Update(settings);
            return widget;
        }
        return _widgets[settings.Id] = Make(settings);
    }

    private WidgetViewModel Make(WidgetSettings settings)
    {
        if (settings.IsUpsWidget)
        {
            var ups = _ups(settings.Target!, settings.Title);
            return settings.Kind switch
            {
                WidgetKind.UpsState => new UpsStateWidget(settings, ups, this),
                WidgetKind.UpsBattery => new UpsBatteryWidget(settings, ups, this),
                WidgetKind.UpsGrid => new UpsGridWidget(settings, ups, this),
                _ => new UpsLoadWidget(settings, ups, this),
            };
        }
        if (!settings.IsDeviceWidget) return new SpacerWidget(settings, this);

        var device = _device(settings.Target!);
        return settings.Kind switch
        {
            WidgetKind.State => new DeviceStateWidget(settings, device, this),
            WidgetKind.Cpu => new MeterWidget(settings, device, device.Cpu, this),
            WidgetKind.Memory => new MeterWidget(settings, device, device.Memory, this),
            WidgetKind.Volume => new MeterWidget(settings, device, device.Volume(settings.Name!), this),
            WidgetKind.Temperature => new MeterWidget(settings, device, device.Temperature(settings.Name!), this),
            WidgetKind.Fan => new MeterWidget(settings, device, device.Fan(settings.Name!), this),
            WidgetKind.Network => new MeterWidget(settings, device, device.Network(settings.Name!), this),
            WidgetKind.Disks => new MeterWidget(settings, device, device.Disks, this),
            WidgetKind.Wake => new CommandWidget(settings, device, "Wake up", device.WakeCommand, this),
            _ => new CommandWidget(settings, device, Words.Button(settings.Action!.Value), device.Button(settings.Action!.Value).Command, this),
        };
    }
}
