using System.Globalization;
using HomelabCtl.Monitoring;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;

namespace HomelabCtl.App.ViewModels;

/// <summary>
/// One of a device's values, as its widget shows it: CPU, memory, a volume (with a bar), a temperature, a fan, a
/// network card's traffic, its disks' health; or, while it isn't reported, why not.
/// </summary>
public sealed class MeterViewModel(string name, bool hasBar, bool isRate = false) : ObservableObject
{
    public string Name { get; } = name;
    public bool HasBar { get; } = hasBar;

    /// <summary>A network card's traffic: two values, its download and upload, each with its unit kept small so that both fit.</summary>
    public bool IsRate { get; } = isRate;

    public bool IsReported { get; private set => Set(ref field, value); }

    /// <summary>"34 %", "45 °C", "1460 RPM", "↓ 312" (with <see cref="Unit"/>); "—" while not reported.</summary>
    public string Value { get; private set => Set(ref field, value); } = "—";

    /// <summary>"Mbit/s": a rate's unit, shown smaller than its number; "" for the other values.</summary>
    public string Unit { get; private set => Set(ref field, value); } = "";

    /// <summary>"↑ 4.1" (with <see cref="SecondUnit"/>): a network card's upload, as large as its download; "" for the other values.</summary>
    public string SecondValue { get; private set => Set(ref field, value); } = "";

    public string SecondUnit { get; private set => Set(ref field, value); } = "";

    /// <summary>"1.9 GB of 3.8 GB", "408 GB free of 1.5 TB"; while not reported, why: "Off", "Not reported".</summary>
    public string Detail { get; private set => Set(ref field, value); } = "";

    public double Percent { get; private set => Set(ref field, value); }
    public Tone Tone { get; private set => Set(ref field, value); }

    public void Report(string value, string detail = "", double percent = 0, Tone tone = Tone.Neutral) =>
        Show(true, value, "", "", "", detail, percent, tone);

    /// <summary>A network card's traffic: what it downloads and uploads, as numbers and units.</summary>
    public void ReportRates((string Number, string Unit) down, (string Number, string Unit) up) =>
        Show(true, $"↓ {down.Number}", down.Unit, $"↑ {up.Number}", up.Unit, "", 0, Tone.Neutral);

    public void NotReported(string why) => Show(false, "—", "", "", "", why, 0, Tone.Neutral);

    private void Show(bool reported, string value, string unit, string secondValue, string secondUnit, string detail, double percent, Tone tone) =>
        (IsReported, Value, Unit, SecondValue, SecondUnit, Detail, Percent, Tone) = (reported, value, unit, secondValue, secondUnit, detail, percent, tone);

    /// <summary>Full is a problem (a volume at 95 %, memory at 97 %), nearly full a warning.</summary>
    public static Tone ToneOf(double percent, double warning = 80, double bad = 90) =>
        percent >= bad ? Tone.Bad : percent >= warning ? Tone.Warning : Tone.Good;
}

/// <summary>
/// A registered device as its widgets and the Devices tab show it: one per device, updated as its monitor reads it.
/// Each of its values and buttons is one object for as long as the device is registered, which its widgets show.
/// </summary>
public sealed class DeviceViewModel : ObservableObject
{
    /// <param name="power">Asks to confirm, then turns it off (the main view model's: it has the confirmation).</param>
    /// <param name="updateAgent">Asks to confirm, then has its agent update itself.</param>
    public DeviceViewModel(DeviceSettings device, Func<DeviceViewModel, PowerAction, Task> power, Func<DeviceViewModel, Task> wake,
        Func<DeviceViewModel, Task> updateAgent)
    {
        Id = device.Id;
        WakeCommand = Command.Async(() => wake(this), () => CanWake);
        UpdateAgentCommand = Command.Async(() => updateAgent(this), () => IsOn);
        Power = power;
        Update(device);
        Update(new DeviceSnapshot(DeviceState.Checking));
    }

    internal Func<DeviceViewModel, PowerAction, Task> Power { get; }

    public string Id { get; }

    public DeviceSettings Settings { get; private set; } = null!;

    public string Name { get; private set => Set(ref field, value); } = "";
    public DeviceKind Kind { get; private set => Set(ref field, value); }
    public bool IsNas => Kind == DeviceKind.Nas;
    public string KindText => Words.Kind(Kind);
    public string Os { get; private set => Set(ref field, value); } = "";
    public string MacText { get; private set => Set(ref field, value); } = "";
    public string AddressText { get; private set => Set(ref field, value); } = "";

    /// <summary>"Agent 0.2.0", as it last announced itself.</summary>
    public string AgentText { get; private set => Set(ref field, value); } = "";

    public DeviceState State { get; private set => Set(ref field, value); }
    public string StateText { get; private set => Set(ref field, value); } = "";
    public Tone StateTone { get; private set => Set(ref field, value); }
    public bool IsOn { get; private set => Set(ref field, value); }
    public bool IsBusy { get; private set => Set(ref field, value); }

    /// <summary>"QTS 5.2.11 · up 1 h 27 m" while on; "Last seen 12:40" while off.</summary>
    public string Detail { get; private set => Set(ref field, value); } = "";
    public string? Error { get; private set => Set(ref field, value); }
    public bool HasError => Error is not null;

    public MeterViewModel Cpu { get; } = new("CPU", hasBar: true);
    public MeterViewModel Memory { get; } = new("Memory", hasBar: true);

    /// <summary>Its disks' health and its RAID arrays': "Healthy", "Rebuilding", "Degraded", "Unhealthy".</summary>
    public MeterViewModel Disks { get; } = new("Disks", hasBar: false);

    private readonly Dictionary<string, MeterViewModel> _volumes = [];
    private readonly Dictionary<string, MeterViewModel> _temperatures = [];
    private readonly Dictionary<string, MeterViewModel> _fans = [];
    private readonly Dictionary<string, MeterViewModel> _networks = [];
    private readonly Dictionary<PowerAction, PowerButtonViewModel> _buttons = [];
    private Vitals? _vitals;

    /// <summary>A volume by its name (e.g. "Volume 1"), whether the device reports it now or not.</summary>
    public MeterViewModel Volume(string name) => Meter(_volumes, name, hasBar: true);

    /// <summary>A temperature by its name (e.g. "CPU", "Disk 2"); Windows reports none.</summary>
    public MeterViewModel Temperature(string name) => Meter(_temperatures, name, hasBar: false);

    public MeterViewModel Fan(string name) => Meter(_fans, name, hasBar: false);

    /// <summary>A network card by its name (e.g. "Ethernet", "eth0"): what it receives and sends.</summary>
    public MeterViewModel Network(string name) => Meter(_networks, name, hasBar: false, isRate: true);

    private MeterViewModel Meter(Dictionary<string, MeterViewModel> meters, string name, bool hasBar, bool isRate = false)
    {
        if (!meters.TryGetValue(name, out var meter))
        {
            meters[name] = meter = new MeterViewModel(name, hasBar, isRate);
            Read(meter);
        }
        return meter;
    }

    /// <summary>A power button, whether the device offers it now or not (then it is disabled).</summary>
    public PowerButtonViewModel Button(PowerAction action)
    {
        if (!_buttons.TryGetValue(action, out var button)) _buttons[action] = button = new PowerButtonViewModel(this, action);
        return button;
    }

    public Command WakeCommand { get; }

    /// <summary>Has its agent update itself to the latest release: while it is on.</summary>
    public Command UpdateAgentCommand { get; }

    /// <summary>Off (not on its way down, not waking already), and its MAC known: a wake-up packet can go.</summary>
    public bool CanWake => State == DeviceState.Offline && Settings.Mac is not null;

    /// <summary>A message of the app's own (e.g. a wake-up that couldn't be sent), until the next reading says otherwise.</summary>
    public void Fail(string message) => Error = message;

    public void Update(DeviceSettings device)
    {
        Settings = device;
        Name = device.Name;
        Kind = device.Kind;
        OnPropertyChanged(nameof(IsNas));
        OnPropertyChanged(nameof(KindText));
        Os = device.Os ?? "";
        MacText = device.Mac ?? "MAC address not known yet";
        AddressText = device.Address ?? "Not heard yet";
        AgentText = device.AgentVersion is { } version ? $"Agent {version}" : "Agent version not known yet";
        RefreshCommands();
    }

    public void Update(DeviceSnapshot snapshot)
    {
        State = snapshot.State;
        IsOn = snapshot.State is DeviceState.Online;
        IsBusy = snapshot.State is DeviceState.Waking or DeviceState.ShuttingDown or DeviceState.Sleeping or DeviceState.Restarting
            or DeviceState.UpdatingAgent or DeviceState.Checking;
        (StateText, StateTone) = snapshot.State switch
        {
            DeviceState.Online => ("Online", Tone.Good),
            DeviceState.Offline => ("Off", Tone.Neutral),
            DeviceState.WrongCode => ("Wrong homelab code", Tone.Bad),
            DeviceState.NoAgent => ("On, agent not running", Tone.Warning),
            DeviceState.Waking => ("Waking up…", Tone.Warning),
            DeviceState.ShuttingDown => ("Shutting down…", Tone.Warning),
            DeviceState.Sleeping => ("Going to sleep…", Tone.Warning),
            DeviceState.Restarting => ("Restarting…", Tone.Warning),
            DeviceState.UpdatingAgent => ("Updating the agent…", Tone.Warning),
            _ => ("Checking…", Tone.Neutral),
        };
        Error = snapshot.Error;
        OnPropertyChanged(nameof(HasError));

        _vitals = snapshot.IsOn ? snapshot.Vitals : null;
        Detail = _vitals is { } vitals
            ? string.Join(" · ", new[] { Os, $"up {Words.Duration(vitals.Uptime)}" }.Where(s => s.Length > 0))
            : snapshot.LastSeen is { } seen ? $"Last seen {seen.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}" : "Not seen yet";

        foreach (var meter in new[] { Cpu, Memory, Disks }.Concat(_volumes.Values).Concat(_temperatures.Values).Concat(_fans.Values).Concat(_networks.Values))
            Read(meter);
        RefreshCommands();
    }

    /// <summary>What the last reading says of a value.</summary>
    private void Read(MeterViewModel meter)
    {
        if (_vitals is not { } vitals)
        {
            meter.NotReported(StateText);
            return;
        }
        if (meter == Cpu && vitals.CpuPercent is { } cpu)
            meter.Report($"{cpu:0} %", "", cpu, MeterViewModel.ToneOf(cpu, 85, 95));
        else if (meter == Memory && vitals.MemoryPercent is { } memory)
            meter.Report($"{memory:0} %", $"{Words.Bytes(vitals.MemoryUsedBytes!.Value)} of {Words.Bytes(vitals.MemoryTotalBytes!.Value)}", memory,
                MeterViewModel.ToneOf(memory, 85, 95));
        else if (Its(_volumes, meter) && vitals.Volumes.FirstOrDefault(v => v.Name == meter.Name) is { } volume)
            meter.Report($"{volume.UsedPercent:0} %", $"{Words.Bytes(volume.FreeBytes)} free of {Words.Bytes(volume.TotalBytes)}", volume.UsedPercent,
                MeterViewModel.ToneOf(volume.UsedPercent));
        else if (Its(_temperatures, meter) && vitals.Temperatures.FirstOrDefault(t => t.Name == meter.Name) is { } temperature)
            meter.Report($"{temperature.Celsius:0} °C");
        else if (Its(_fans, meter) && vitals.Fans.FirstOrDefault(f => f.Name == meter.Name) is { } fan)
            meter.Report($"{fan.Rpm} RPM");
        else if (Its(_networks, meter) && vitals.Networks.FirstOrDefault(n => n.Name == meter.Name) is { } network)
            meter.ReportRates(Words.BitRateParts(network.ReceivedBytesPerSecond), Words.BitRateParts(network.SentBytesPerSecond));
        else if (meter == Disks && (vitals.Disks.Count > 0 || vitals.Arrays.Count > 0))
        {
            var (value, detail, tone) = DiskHealthOf(vitals.Disks, vitals.Arrays);
            meter.Report(value, detail, 0, tone);
        }
        else
            meter.NotReported("Not reported");
    }

    /// <summary>
    /// How the disks are, the worst first: an array without a disk it should have and not rebuilding ("Degraded"), a
    /// disk whose check found something ("Unhealthy"), an array rebuilding onto a new disk, or syncing (after an
    /// unclean stop, say); else "Healthy" (a check of an array going on, too). The detail says where, each of them.
    /// </summary>
    internal static (string Value, string Detail, Tone Tone) DiskHealthOf(IReadOnlyList<DiskHealth> disks, IReadOnlyList<RaidArray> arrays)
    {
        static string Percent(RaidArray a) => a.Progress is { } p ? $" {p:0} %" : "";
        var degraded = arrays.Where(a => a.Missing > 0 && a.Action != "recover").ToList();
        var failing = disks.Where(d => !d.Good).ToList();
        var rebuilding = arrays.Where(a => a.Missing > 0 && a.Action == "recover").ToList();
        var syncing = arrays.Where(a => a.Missing == 0 && a.Action is not ("idle" or "check")).ToList();
        var checking = arrays.Where(a => a.Missing == 0 && a.Action == "check").ToList();

        var problems = degraded.Select(a => $"{a.Volume}: {a.Disks - a.Missing} of {a.Disks} disks")
            .Concat(failing.Select(d => $"{d.Name}: SMART {d.Smart}"))
            .Concat(rebuilding.Select(a => $"{a.Volume}: rebuilding{Percent(a)}"))
            .Concat(syncing.Select(a => $"{a.Volume}: syncing{Percent(a)}"))
            .Concat(checking.Select(a => $"{a.Volume}: checking{Percent(a)}"));
        var detail = string.Join(" · ", problems);

        if (degraded.Count > 0) return ("Degraded", detail, Tone.Bad);
        if (failing.Count > 0) return ("Unhealthy", detail, Tone.Bad);
        if (rebuilding.Count > 0) return ("Rebuilding", detail, Tone.Warning);
        if (syncing.Count > 0) return ("Syncing", detail, Tone.Warning);
        if (detail.Length == 0)
            detail = disks.Count == 0 ? "RAID in sync" : disks.Count == 1 ? "1 disk, SMART good" : $"{disks.Count} disks, SMART good";
        return ("Healthy", detail, Tone.Good);
    }

    private static bool Its(Dictionary<string, MeterViewModel> meters, MeterViewModel meter) => meters.GetValueOrDefault(meter.Name) == meter;

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(CanWake));
        WakeCommand.Refresh();
        UpdateAgentCommand.Refresh();
        foreach (var button in _buttons.Values) button.Command.Refresh();
    }
}

/// <summary>One of a device's power buttons: Shut down, Restart, Sleep, Hibernate; enabled while it is on and offers it.</summary>
public sealed class PowerButtonViewModel
{
    public PowerButtonViewModel(DeviceViewModel device, PowerAction action)
    {
        Action = action;
        Label = Words.Button(action);
        Command = Command.Async(() => device.Power(device, action), () => device.IsOn && device.Settings.PowerActions.Contains(action));
    }

    public PowerAction Action { get; }
    public string Label { get; }
    public Command Command { get; }
}
