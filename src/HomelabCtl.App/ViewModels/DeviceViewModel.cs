using System.Collections.ObjectModel;
using System.Globalization;
using HomelabCtl.Monitoring;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;

namespace HomelabCtl.App.ViewModels;

/// <summary>A bar with a label: CPU, memory, a volume.</summary>
public sealed class MeterViewModel : ObservableObject
{
    public string Name { get; set => Set(ref field, value); } = "";
    public double Percent { get; set => Set(ref field, value); }
    public string Text { get; set => Set(ref field, value); } = "";
    public Tone Tone { get; set => Set(ref field, value); }

    /// <summary>Full is a problem (a volume at 95 %, memory at 97 %), nearly full a warning.</summary>
    public static Tone ToneOf(double percent, double warning = 80, double bad = 90) =>
        percent >= bad ? Tone.Bad : percent >= warning ? Tone.Warning : Tone.Good;
}

/// <summary>
/// A registered device as both of its widgets (status, controls) and the Devices tab show it: one per device, updated
/// as its monitor reads it.
/// </summary>
public sealed class DeviceViewModel : ObservableObject
{
    /// <param name="power">Asks to confirm, then turns it off (the main view model's: it has the confirmation).</param>
    public DeviceViewModel(DeviceSettings device, Func<DeviceViewModel, PowerAction, Task> power, Func<DeviceViewModel, Task> wake)
    {
        Id = device.Id;
        WakeCommand = Command.Async(() => wake(this), () => CanWake);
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

    public DeviceState State { get; private set => Set(ref field, value); }
    public string StateText { get; private set => Set(ref field, value); } = "";
    public Tone StateTone { get; private set => Set(ref field, value); }
    public bool IsOn { get; private set => Set(ref field, value); }
    public bool IsBusy { get; private set => Set(ref field, value); }

    /// <summary>"QTS 5.2.11 · up 1 h 27 m" while on; "Last seen 12:40" while off.</summary>
    public string Detail { get; private set => Set(ref field, value); } = "";
    public string? Error { get; private set => Set(ref field, value); }
    public bool HasError => Error is not null;

    public MeterViewModel Cpu { get; } = new() { Name = "CPU" };
    public MeterViewModel Memory { get; } = new() { Name = "Memory" };
    public bool HasCpu { get; private set => Set(ref field, value); }
    public bool HasMemory { get; private set => Set(ref field, value); }
    public ObservableCollection<MeterViewModel> Volumes { get; } = [];

    /// <summary>"CPU 45 °C · GPU 41 °C · Disk 1 35 °C"; empty when it reports none (Windows).</summary>
    public string Temperatures { get; private set => Set(ref field, value); } = "";
    public bool HasTemperatures => Temperatures.Length > 0;
    public string Fans { get; private set => Set(ref field, value); } = "";
    public bool HasFans => Fans.Length > 0;

    /// <summary>Its power buttons, as its agent says it can.</summary>
    public ObservableCollection<PowerButtonViewModel> PowerButtons { get; } = [];

    public Command WakeCommand { get; }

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
        if (!PowerButtons.Select(b => b.Action).SequenceEqual(device.PowerActions))
        {
            PowerButtons.Clear();
            foreach (var action in device.PowerActions) PowerButtons.Add(new PowerButtonViewModel(this, action));
        }
        RefreshCommands();
    }

    public void Update(DeviceSnapshot snapshot)
    {
        State = snapshot.State;
        IsOn = snapshot.State is DeviceState.Online;
        IsBusy = snapshot.State is DeviceState.Waking or DeviceState.ShuttingDown or DeviceState.Sleeping or DeviceState.Restarting
            or DeviceState.Checking;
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
            _ => ("Checking…", Tone.Neutral),
        };
        Error = snapshot.Error;
        OnPropertyChanged(nameof(HasError));

        var vitals = snapshot.IsOn ? snapshot.Vitals : null;
        Detail = vitals is not null
            ? string.Join(" · ", new[] { Os, $"up {Words.Duration(vitals.Uptime)}" }.Where(s => s.Length > 0))
            : snapshot.LastSeen is { } seen ? $"Last seen {seen.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}" : "Not seen yet";

        HasCpu = vitals?.CpuPercent is not null;
        if (vitals?.CpuPercent is { } cpu)
        {
            Cpu.Percent = cpu;
            Cpu.Text = $"{cpu:0} %";
            Cpu.Tone = MeterViewModel.ToneOf(cpu, 85, 95);
        }
        HasMemory = vitals?.MemoryPercent is not null;
        if (vitals?.MemoryPercent is { } memory)
        {
            Memory.Percent = memory;
            Memory.Text = $"{memory:0} % · {Words.Bytes(vitals.MemoryUsedBytes!.Value)} of {Words.Bytes(vitals.MemoryTotalBytes!.Value)}";
            Memory.Tone = MeterViewModel.ToneOf(memory, 85, 95);
        }
        SyncVolumes(vitals?.Volumes ?? []);
        Temperatures = string.Join(" · ", (vitals?.Temperatures ?? []).Select(t => $"{t.Name} {t.Celsius:0} °C"));
        Fans = string.Join(" · ", (vitals?.Fans ?? []).Select(f => $"{f.Name} {f.Rpm} RPM"));
        OnPropertyChanged(nameof(HasTemperatures));
        OnPropertyChanged(nameof(HasFans));
        RefreshCommands();
    }

    private void SyncVolumes(IReadOnlyList<VolumeUsage> volumes)
    {
        while (Volumes.Count > volumes.Count) Volumes.RemoveAt(Volumes.Count - 1);
        for (var i = 0; i < volumes.Count; i++)
        {
            if (i == Volumes.Count) Volumes.Add(new MeterViewModel());
            var (meter, volume) = (Volumes[i], volumes[i]);
            meter.Name = volume.Name;
            meter.Percent = volume.UsedPercent;
            meter.Text = $"{volume.UsedPercent:0} % · {Words.Bytes(volume.FreeBytes)} free of {Words.Bytes(volume.TotalBytes)}";
            meter.Tone = MeterViewModel.ToneOf(volume.UsedPercent);
        }
    }

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(CanWake));
        WakeCommand.Refresh();
        foreach (var button in PowerButtons) button.Command.Refresh();
    }
}

/// <summary>One of a device's power buttons: Shut down, Restart, Sleep, Hibernate.</summary>
public sealed class PowerButtonViewModel
{
    public PowerButtonViewModel(DeviceViewModel device, PowerAction action)
    {
        Action = action;
        Label = Words.Button(action);
        Command = Command.Async(() => device.Power(device, action), () => device.IsOn);
    }

    public PowerAction Action { get; }
    public string Label { get; }
    public Command Command { get; }
}
