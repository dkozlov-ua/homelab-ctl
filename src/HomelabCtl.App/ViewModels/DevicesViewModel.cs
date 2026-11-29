using System.Collections.ObjectModel;
using HomelabCtl.Discovery;
using HomelabCtl.Monitoring;
using HomelabCtl.Protocol;

namespace HomelabCtl.App.ViewModels;

/// <summary>A registered device on the Devices tab: its name to change, what is known of it, and Forget.</summary>
public sealed class DeviceRowViewModel : ObservableObject
{
    public DeviceRowViewModel(DeviceViewModel device, Homelab homelab, Func<DeviceViewModel, Task> forget)
    {
        Device = device;
        EditedName = device.Name;
        RenameCommand = new Command(() =>
        {
            homelab.RenameDevice(device.Id, EditedName);
            EditedName = device.Name; // an empty name stays the old one
        });
        ForgetCommand = Command.Async(() => forget(device));
    }

    public DeviceViewModel Device { get; }

    public string EditedName { get; set => Set(ref field, value); }

    public Command RenameCommand { get; }
    public Command ForgetCommand { get; }
}

/// <summary>An agent heard on the network that isn't registered yet.</summary>
public sealed class HeardAgentViewModel(HeardAgent agent, Homelab homelab)
{
    public string Title => agent.Info.Host;

    /// <summary>"NAS · QTS 5.2.11 · 192.168.0.236".</summary>
    public string Detail => $"{Words.Kind(agent.Info.Kind)} · {agent.Info.Os} · {agent.Address}";

    public Command AddCommand { get; } = new(() => homelab.AddDevice(agent));
}

/// <summary>The Devices tab: the registered devices, and the agents heard that could be.</summary>
public sealed class DevicesViewModel : ObservableObject
{
    private readonly Homelab _homelab;
    private readonly Func<string, DeviceViewModel> _device;
    private readonly Func<DeviceViewModel, Task> _forget;

    public DevicesViewModel(Homelab homelab, Func<string, DeviceViewModel> device, Func<DeviceViewModel, Task> forget)
    {
        _homelab = homelab;
        _device = device;
        _forget = forget;
        Sync();
    }

    public ObservableCollection<DeviceRowViewModel> Registered { get; } = [];
    public ObservableCollection<HeardAgentViewModel> Heard { get; } = [];

    public bool HasCode { get; private set => Set(ref field, value); }
    public bool HasRegistered { get; private set => Set(ref field, value); }
    public bool HasHeard { get; private set => Set(ref field, value); }

    /// <summary>"Heard with another homelab code: OLD-PC": agents that need this code set (or the app theirs).</summary>
    public string Foreign { get; private set => Set(ref field, value); } = "";
    public bool HasForeign => Foreign.Length > 0;

    public void Sync()
    {
        HasCode = _homelab.Settings.HomelabCode is not null;

        var ids = _homelab.Settings.Devices.Select(d => d.Id).ToList();
        if (!Registered.Select(r => r.Device.Id).SequenceEqual(ids))
        {
            var kept = Registered.ToDictionary(r => r.Device.Id);
            Registered.Clear();
            foreach (var id in ids)
                Registered.Add(kept.GetValueOrDefault(id) ?? new DeviceRowViewModel(_device(id), _homelab, _forget));
        }
        foreach (var row in Registered) row.EditedName = row.Device.Name;
        HasRegistered = Registered.Count > 0;

        var heard = (_homelab.Directory?.Agents ?? []).Where(a => !ids.Contains(a.Info.AgentId)).ToList();
        Heard.Clear();
        foreach (var agent in heard) Heard.Add(new HeardAgentViewModel(agent, _homelab));
        HasHeard = Heard.Count > 0;

        var foreign = _homelab.Directory?.Foreign ?? [];
        Foreign = foreign.Count > 0 ? $"Heard with another homelab code: {string.Join(", ", foreign)}" : "";
        OnPropertyChanged(nameof(HasForeign));
    }
}
