using HomelabCtl.App.Services;
using HomelabCtl.Monitoring;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;

namespace HomelabCtl.App.ViewModels;

/// <summary>A question the app asks before doing something it can't undo: shut down a PC, forget a device.</summary>
public sealed class ConfirmationViewModel : ObservableObject
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ConfirmationViewModel(string title, string message, string confirmLabel, string? option = null)
    {
        Title = title;
        Message = message;
        ConfirmLabel = confirmLabel;
        Option = option;
        ConfirmCommand = new Command(() => _answer.TrySetResult(true));
        CancelCommand = new Command(() => _answer.TrySetResult(false));
    }

    public string Title { get; }
    public string Message { get; }
    public string ConfirmLabel { get; }

    /// <summary>A checkbox's text, e.g. "Close apps even with unsaved work"; null: none.</summary>
    public string? Option { get; }
    public bool HasOption => Option is not null;
    public bool OptionChecked { get; set => Set(ref field, value); }

    public Command ConfirmCommand { get; }
    public Command CancelCommand { get; }

    public Task<bool> Answer => _answer.Task;
}

/// <summary>
/// The app: the tabs (dashboard, devices, settings), a view model for each registered device and each UPS that the
/// widgets share, the question being asked, and what the controller and the mesh tell (raised on their threads,
/// posted to the UI's).
/// </summary>
public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly Homelab _homelab;
    private readonly UpsService _ups;
    private readonly Action<Action> _post;
    private readonly Dictionary<string, DeviceViewModel> _devices = [];
    private readonly Dictionary<string, UpsViewModel> _upses = [];

    /// <param name="post">Runs an action on the UI thread (Avalonia's dispatcher; at once in the tests).</param>
    public MainViewModel(Homelab homelab, UpsService ups, IClipboardText clipboard, UpdateViewModel update, Action<Action> post)
    {
        _homelab = homelab;
        _ups = ups;
        _post = post;
        SyncDevices();
        Dashboard = new DashboardViewModel(homelab, Device, Ups, UpsChoices, ConfirmAsync);
        Devices = new DevicesViewModel(homelab, Device, ForgetAsync);
        Settings = new SettingsViewModel(homelab, ups, clipboard, update, ConfirmAsync);
        DismissNoticeCommand = new Command(() => Notice = null);

        homelab.SettingsChanged += OnSettingsChanged;
        homelab.AgentsChanged += () => _post(Devices.Sync);
        homelab.DeviceChanged += (id, snapshot) => _post(() => OnDeviceChanged(id, snapshot));
        ups.Changed += () => _post(OnUpsChanged);
    }

    public DashboardViewModel Dashboard { get; }
    public DevicesViewModel Devices { get; }
    public SettingsViewModel Settings { get; }

    /// <summary>The tab shown: the dashboard, or Settings while there is no homelab code yet.</summary>
    public int SelectedTab { get; set => Set(ref field, value); }

    public ConfirmationViewModel? Confirmation { get; private set => Set(ref field, value); }

    /// <summary>Something that went wrong with what the user asked (e.g. the PC didn't answer).</summary>
    public string? Notice { get; private set => Set(ref field, value); }

    public Command DismissNoticeCommand { get; }

    /// <summary>
    /// Android's Back: cancels the question being asked, or steps out of editing the dashboard (its dialog, its picked
    /// widget, editing itself); false: nothing to step out of, and the app goes to the background as usual.
    /// </summary>
    public bool Back()
    {
        if (Confirmation is { } question)
        {
            question.CancelCommand.Execute(null);
            return true;
        }
        return SelectedTab == 0 && Dashboard.Back();
    }

    public async Task StartAsync()
    {
        _homelab.Start();
        await _ups.ApplyAsync(_homelab.Settings.UpsSharingCode);
        if (_homelab.Settings.HomelabCode is null) SelectedTab = 2;
    }

    /// <summary>Asks; the answer is the user's (null: the question is still open when another comes, which cancels it).</summary>
    public async Task<bool> ConfirmAsync(string title, string message, string confirmLabel) =>
        (await AskAsync(new ConfirmationViewModel(title, message, confirmLabel))).Confirmed;

    private async Task<(bool Confirmed, bool Option)> AskAsync(ConfirmationViewModel question)
    {
        Confirmation?.CancelCommand.Execute(null);
        Confirmation = question;
        var confirmed = await question.Answer;
        if (Confirmation == question) Confirmation = null;
        return (confirmed, question.OptionChecked);
    }

    private DeviceViewModel Device(string id) => _devices[id];

    private UpsViewModel Ups(string key, string? title)
    {
        if (!_upses.TryGetValue(key, out var ups))
        {
            ups = new UpsViewModel(key, title ?? key);
            if (_ups.Find(key) is { } reading) ups.Update(reading);
            _upses[key] = ups;
        }
        return ups;
    }

    private IReadOnlyList<TargetChoice> UpsChoices() => [.. _ups.Upses.Select(u => new TargetChoice(u.Key, u.Title))];

    private void OnSettingsChanged()
    {
        SyncDevices();
        Dashboard.Sync();
        Devices.Sync();
        Settings.Sync();
    }

    private void OnUpsChanged()
    {
        foreach (var (key, ups) in _upses)
        {
            if (_ups.Find(key) is { } reading) ups.Update(reading);
            else ups.NotHeard();
        }
        Settings.SyncUps();
        if (Dashboard.IsEditing) Dashboard.RefreshSources();
        Dashboard.RefreshHeadings();
    }

    /// <summary>What a device's monitor read: its view model shows it, and the names of what it reports are kept.</summary>
    internal void OnDeviceChanged(string id, DeviceSnapshot snapshot)
    {
        // A reading that comes after its device was forgotten has nobody to go to.
        if (!_devices.TryGetValue(id, out var device)) return;
        device.Update(snapshot);
        Dashboard.RefreshHeadings();
        // (Off, a device's last vitals are the ones it had: the same names again change nothing.)
        if (snapshot.Vitals is { } vitals) _homelab.NoteSensors(id, vitals);
    }

    /// <summary>A view model for each registered device, with what its monitor last read.</summary>
    private void SyncDevices()
    {
        foreach (var device in _homelab.Settings.Devices)
        {
            if (_devices.TryGetValue(device.Id, out var known))
            {
                known.Update(device);
                continue;
            }
            // Made as the device is registered, before its monitor starts: its readings come as DeviceChanged.
            _devices[device.Id] = new DeviceViewModel(device, PowerAsync, WakeAsync, UpdateAgentAsync);
        }
        foreach (var gone in _devices.Keys.Except(_homelab.Settings.Devices.Select(d => d.Id)).ToList()) _devices.Remove(gone);
    }

    private async Task PowerAsync(DeviceViewModel device, PowerAction action)
    {
        var what = Words.Verb(action);
        var message = action switch
        {
            PowerAction.Restart => $"{device.Name} restarts; it is back in a minute or two.",
            PowerAction.Shutdown when device.IsNas => $"{device.Name} shuts down: its shares and services stop until it is woken up.",
            PowerAction.Shutdown => $"{device.Name} shuts down. Wake it from here again, if Wake-on-LAN is on.",
            _ => $"{device.Name} goes to {(action == PowerAction.Hibernate ? "hibernation" : "sleep")}; wake it from here again.",
        };
        // A PC with somebody's unsaved work can hold a shutdown up until they answer, at a PC nobody may be at.
        var option = device.IsNas || action == PowerAction.Sleep ? null : "Close apps even with unsaved work";
        var (confirmed, force) = await AskAsync(new ConfirmationViewModel($"{Words.Button(action)} {device.Name}?", message, Words.Button(action), option));
        if (!confirmed) return;
        await GuardAsync(device, $"Couldn't {what} {device.Name}", () => _homelab.Monitor(device.Id)!.PowerAsync(action, force, CancellationToken.None));
    }

    private async Task UpdateAgentAsync(DeviceViewModel device)
    {
        if (!await ConfirmAsync($"Update the agent on {device.Name}?",
            "The agent gets the latest release from GitHub, checks it, installs it and starts again, in a minute or so. " +
            "The device itself keeps running.", "Update agent"))
            return;
        await GuardAsync(device, $"Couldn't update the agent on {device.Name}", () => _homelab.Monitor(device.Id)!.UpdateAgentAsync(CancellationToken.None));
    }

    private Task WakeAsync(DeviceViewModel device) =>
        GuardAsync(device, $"Couldn't wake {device.Name}", () => _homelab.Monitor(device.Id)!.WakeAsync(CancellationToken.None));

    private async Task GuardAsync(DeviceViewModel device, string what, Func<Task> work)
    {
        if (_homelab.Monitor(device.Id) is null)
        {
            Notice = $"{what}: set the homelab code in Settings first";
            return;
        }
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            device.Fail(ex.Message);
            Notice = $"{what}: {ex.Message}";
        }
    }

    private async Task ForgetAsync(DeviceViewModel device)
    {
        if (await ConfirmAsync($"Forget {device.Name}?",
            "Its widgets go too. Its agent keeps running: it shows up under Heard on the network again, to add back.", "Forget"))
            _homelab.ForgetDevice(device.Id);
    }

    public async ValueTask DisposeAsync()
    {
        _homelab.SettingsChanged -= OnSettingsChanged;
        await _ups.DisposeAsync();
        await _homelab.DisposeAsync();
    }
}
