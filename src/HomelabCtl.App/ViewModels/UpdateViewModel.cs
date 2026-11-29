using HomelabCtl.App.Services;
using HomelabCtl.Updates;

namespace HomelabCtl.App.ViewModels;

/// <summary>
/// The update button in Settings: "Check for updates", then "Update to X.Y.Z" when GitHub has a newer release, which
/// downloads it and installs it (Windows: its setup closes the app, updates it and opens it again; Android: the
/// phone asks to confirm). As in UPS Tools, the app checks only when asked.
/// </summary>
public sealed class UpdateViewModel : ObservableObject
{
    private readonly Releases _releases;
    private readonly IPlatform _platform;
    private readonly Version _current;
    private ReleaseFile? _available;

    /// <param name="current">This app's version: the assembly's unless a test says otherwise.</param>
    public UpdateViewModel(Releases releases, IPlatform platform, Version? current = null)
    {
        _releases = releases;
        _platform = platform;
        _current = current ?? CurrentVersion;
        ActCommand = Command.Async(ActAsync, () => !IsBusy);
    }

    /// <summary>This app's version, e.g. 0.2.0 (VERSION, through the build).</summary>
    public static Version CurrentVersion { get; } = Releases.Parse(typeof(UpdateViewModel).Assembly.GetName().Version!.ToString(3));

    public string ActionText { get; private set => Set(ref field, value); } = "Check for updates";

    public bool IsBusy
    {
        get;
        private set
        {
            field = value;
            OnPropertyChanged();
            ActCommand.Refresh();
        }
    }

    /// <summary>"Homelab Control 0.3.0 is available.", "You have the latest version.", or what went wrong.</summary>
    public string Status { get; private set => Set(ref field, value); } = "";

    /// <summary>The newer release's page ("What's new"); null until one is found.</summary>
    public string? ReleasePage { get; private set => Set(ref field, value); }

    public Command ActCommand { get; }

    /// <summary>Checks for a newer release, or, once one is found, downloads and installs it.</summary>
    private Task ActAsync() => _available is { } release ? InstallAsync(release) : CheckAsync();

    private async Task CheckAsync()
    {
        IsBusy = true;
        ActionText = "Checking…";
        Status = "";
        try
        {
            var latest = await _releases.LatestAsync(_platform.UpdateFile);
            if (latest.Version > _current)
            {
                _available = latest;
                ReleasePage = latest.PageUrl;
                ActionText = $"Update to {latest.Version.ToString(3)}";
                Status = $"Homelab Control {latest.Version.ToString(3)} is available.";
                return;
            }
            ActionText = "Check for updates";
            Status = "You have the latest version.";
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException)
        {
            ActionText = "Check for updates";
            Status = $"Could not check for updates: {Releases.Reason(ex)}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task InstallAsync(ReleaseFile release)
    {
        var version = release.Version.ToString(3);
        IsBusy = true;
        ActionText = "Downloading…";
        Status = $"Downloading Homelab Control {version}.";
        try
        {
            var file = await _releases.DownloadAsync(release, _platform.UpdateFolder, new Reporter(p => ActionText = $"Downloading… {p:P0}"));
            ActionText = "Installing…";
            var start = await _platform.InstallUpdateAsync(file);
            Status = start.Message;
            if (start.AppCloses) return; // busy for good
            ActionText = $"Update to {version}";
            IsBusy = false;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TaskCanceledException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ActionText = $"Update to {version}";
            Status = $"The update failed: {Releases.Reason(ex)}";
            IsBusy = false;
        }
    }

    /// <summary>
    /// Progress told where it happens: the download goes on in the UI's context, and a report posted instead (as
    /// <see cref="Progress{T}"/> does) could arrive after "Installing…".
    /// </summary>
    private sealed class Reporter(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
