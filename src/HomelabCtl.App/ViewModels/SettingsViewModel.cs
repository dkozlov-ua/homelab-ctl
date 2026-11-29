using HomelabCtl.App.Services;
using HomelabCtl.Monitoring;
using HomelabCtl.Net;
using HomelabCtl.Settings;

namespace HomelabCtl.App.ViewModels;

/// <summary>
/// The Settings tab: the homelab code, the UPS Tools mesh, the update period, moving the settings to another device,
/// and updating the app.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly Homelab _homelab;
    private readonly UpsService _ups;
    private readonly IClipboardText _clipboard;
    private readonly Func<string, string, string, Task<bool>> _confirm;

    /// <param name="confirm">Asks (title, message, button) and says whether the user agreed.</param>
    public SettingsViewModel(Homelab homelab, UpsService ups, IClipboardText clipboard, UpdateViewModel update,
        Func<string, string, string, Task<bool>> confirm)
    {
        Update = update;
        _homelab = homelab;
        _ups = ups;
        _clipboard = clipboard;
        _confirm = confirm;
        ApplyCodeCommand = new Command(ApplyCode);
        NewCodeCommand = Command.Async(NewCodeAsync);
        CopyCodeCommand = Command.Async(() => _clipboard.SetTextAsync(_homelab.Settings.HomelabCode!), () => _homelab.Settings.HomelabCode is not null);
        ApplyUpsCodeCommand = Command.Async(ApplyUpsCodeAsync);
        ClearUpsCodeCommand = Command.Async(ClearUpsCodeAsync, () => _homelab.Settings.UpsSharingCode is not null);
        CopySettingsCommand = Command.Async(CopySettingsAsync);
        PasteSettingsCommand = Command.Async(PasteSettingsAsync);
        Sync();
    }

    public string Version { get; } = $"Version {typeof(SettingsViewModel).Assembly.GetName().Version!.ToString(3)}";

    public UpdateViewModel Update { get; }

    public string HomelabCode { get; set => Set(ref field, value); } = "";
    public string? CodeMessage { get; private set => Set(ref field, value); }
    public Command ApplyCodeCommand { get; }
    public Command NewCodeCommand { get; }
    public Command CopyCodeCommand { get; }

    public string UpsCode { get; set => Set(ref field, value); } = "";
    public string? UpsMessage { get; private set => Set(ref field, value); }
    public Command ApplyUpsCodeCommand { get; }
    public Command ClearUpsCodeCommand { get; }

    /// <summary>"Hearing 2 UPSes: Desk, Server rack"; or why none.</summary>
    public string UpsStatus { get; private set => Set(ref field, value); } = "";

    public decimal PollSeconds
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            _homelab.SetPollSeconds((int)value);
            if (_homelab.Settings.PollSeconds != (int)value) PollSeconds = _homelab.Settings.PollSeconds;
        }
    }

    public string? TransferMessage { get; private set => Set(ref field, value); }
    public Command CopySettingsCommand { get; }
    public Command PasteSettingsCommand { get; }

    /// <summary>What the settings are now (after a change here, or an import).</summary>
    public void Sync()
    {
        HomelabCode = _homelab.Settings.HomelabCode ?? "";
        UpsCode = _homelab.Settings.UpsSharingCode ?? "";
        PollSeconds = _homelab.Settings.PollSeconds;
        CopyCodeCommand.Refresh();
        ClearUpsCodeCommand.Refresh();
        SyncUps();
    }

    public void SyncUps()
    {
        var upses = _ups.Upses;
        UpsStatus = !_ups.IsListening ? "Off: no sharing code"
            : upses.Count == 0 ? "Listening; no UPS heard yet (UPS Tools must share with this code)"
            : $"Hearing {upses.Count} {(upses.Count == 1 ? "UPS" : "UPSes")}: {string.Join(", ", upses.Select(u => u.Title))}";
    }

    private void ApplyCode()
    {
        try
        {
            _homelab.SetHomelabCode(HomelabCode);
            CodeMessage = "Saved: the agents with this code show on the Devices tab";
        }
        catch (ArgumentException)
        {
            CodeMessage = "That isn't a code: 16 letters and digits, e.g. 7KQ2-M9XD-4FTB-R1WE";
        }
    }

    private async Task NewCodeAsync()
    {
        if (_homelab.Settings.HomelabCode is not null && !await _confirm("New homelab code",
            "The agents keep the old code until you set the new one on each of them; until then, this app can't reach them.", "Make a new code"))
            return;
        HomelabCode = Net.HomelabCode.New();
        ApplyCode();
        CodeMessage = "New code: set it on each agent (the setup asks for it; on the NAS, install.sh)";
    }

    private async Task ApplyUpsCodeAsync()
    {
        if (Net.HomelabCode.Format(UpsCode) is not { } code)
        {
            UpsMessage = "That isn't a sharing code: copy it from UPS Tools → Configuration → Network sharing";
            return;
        }
        _homelab.SetUpsSharingCode(code);
        await _ups.ApplyAsync(code);
        UpsMessage = "Saved";
    }

    private async Task ClearUpsCodeAsync()
    {
        _homelab.SetUpsSharingCode(null);
        await _ups.ApplyAsync(null);
        UpsMessage = "UPS Tools is off";
    }

    private async Task CopySettingsAsync()
    {
        await _clipboard.SetTextAsync(_homelab.Export());
        TransferMessage = "Copied: paste them into the app on the other device. They include the codes: keep them to yourself";
    }

    private async Task PasteSettingsAsync()
    {
        var text = await _clipboard.GetTextAsync();
        AppSettings settings;
        try
        {
            settings = SettingsStore.Import(text ?? "");
        }
        catch (FormatException)
        {
            TransferMessage = "The clipboard has no Homelab Control settings: copy them on the other device first";
            return;
        }
        if (!await _confirm("Replace the settings",
            $"These settings have {settings.Devices.Count} {(settings.Devices.Count == 1 ? "device" : "devices")} and {Dashboard.All(settings.Widgets).Count(w => !w.IsGroup)} widgets; they replace this app's.",
            "Replace"))
            return;
        _homelab.Import(text!);
        await _ups.ApplyAsync(_homelab.Settings.UpsSharingCode);
        TransferMessage = "Settings replaced";
    }
}
