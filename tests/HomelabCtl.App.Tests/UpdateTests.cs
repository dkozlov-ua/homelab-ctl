using System.Diagnostics;
using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using HomelabCtl.App.Services;
using HomelabCtl.App.Tests.Support;
using HomelabCtl.App.ViewModels;
using HomelabCtl.App.Views;
using HomelabCtl.Tests.Support;
using HomelabCtl.Updates;

namespace HomelabCtl.App.Tests;

/// <summary>Settings → Updates, against a GitHub of the test's (the scene's app is 0.2.0).</summary>
public sealed class UpdateViewModelTests : IAsyncLifetime
{
    private readonly Scene _scene = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _scene.DisposeAsync();

    private UpdateViewModel Update => _scene.ViewModel.Settings.Update;

    [Fact]
    public async Task A_newer_release_is_found_downloaded_and_installed()
    {
        Assert.Equal(("Check for updates", "", null, true), (Update.ActionText, Update.Status, Update.ReleasePage, Update.ActCommand.CanExecute(null)));
        var setup = new byte[300_000];
        _scene.GitHub.Publish("v0.3.0", ("HomelabCtl-0.3.0-setup.exe", setup), ("HomelabCtl-0.3.0-android.apk", [1]));

        var changes = new List<string>();
        Update.PropertyChanged += (_, e) => changes.Add(e.PropertyName == nameof(Update.ActionText) ? Update.ActionText : e.PropertyName!);
        await Update.ActCommand.ExecuteAsync();
        Assert.Equal(("Update to 0.3.0", "Homelab Control 0.3.0 is available."), (Update.ActionText, Update.Status));
        Assert.Equal("https://github.com/dkozlov-ua/homelab-ctl/releases/tag/v0.3.0", Update.ReleasePage);
        Assert.Contains("Checking…", changes);
        Assert.False(Update.IsBusy);

        changes.Clear();
        await Update.ActCommand.ExecuteAsync();
        var file = Assert.Single(_scene.Platform.Installed);
        Assert.Equal(Path.Combine(_scene.Platform.UpdateFolder, "HomelabCtl-0.3.0-setup.exe"), file);
        Assert.Equal(setup, File.ReadAllBytes(file));
        Assert.Contains(changes, c => c.StartsWith("Downloading… ", StringComparison.Ordinal));
        Assert.Equal("Downloading… 100%", changes.Last(c => c.StartsWith("Downloading", StringComparison.Ordinal)).Replace(" %", "%"));
        Assert.Equal(("Installing…", "The setup updates Homelab Control and opens it again."), (Update.ActionText, Update.Status));
        // The app is about to close: the button stays busy.
        Assert.True(Update.IsBusy);
        Assert.False(Update.ActCommand.CanExecute(null));
    }

    [Fact]
    public async Task On_a_phone_the_app_stays_and_the_button_comes_back()
    {
        _scene.GitHub.Publish("v0.3.0", ("HomelabCtl-0.3.0-setup.exe", [1, 2, 3]));
        _scene.Platform.UpdateAnswer = new UpdateStart(false, "Allow Homelab Control to install apps, then tap Update again.");
        await Update.ActCommand.ExecuteAsync();
        await Update.ActCommand.ExecuteAsync();
        Assert.Equal(("Update to 0.3.0", "Allow Homelab Control to install apps, then tap Update again.", false),
            (Update.ActionText, Update.Status, Update.IsBusy));

        // Again: the setup can't start.
        _scene.Platform.UpdateAnswer = null;
        await Update.ActCommand.ExecuteAsync();
        Assert.Equal(("Update to 0.3.0", "The update failed: The system cannot find the file specified", false), (Update.ActionText, Update.Status, Update.IsBusy));

        // Or the download is damaged.
        _scene.GitHub.Files[_scene.GitHub.Files.Keys.Single()] = [9];
        await Update.ActCommand.ExecuteAsync();
        Assert.StartsWith("The update failed: The download of HomelabCtl-0.3.0-setup.exe is damaged", Update.Status);
        Assert.Equal(2, _scene.Platform.Installed.Count);
    }

    [Fact]
    public async Task The_same_version_or_an_older_one_is_not_an_update_and_failures_say_why()
    {
        _scene.GitHub.Publish("v0.2.0", ("HomelabCtl-0.2.0-setup.exe", [1]));
        await Update.ActCommand.ExecuteAsync();
        Assert.Equal(("Check for updates", "You have the latest version.", null), (Update.ActionText, Update.Status, Update.ReleasePage));

        _scene.GitHub.Publish("v0.1.0", ("HomelabCtl-0.1.0-setup.exe", [1]));
        await Update.ActCommand.ExecuteAsync();
        Assert.Equal("You have the latest version.", Update.Status);

        _scene.GitHub.Publish("v0.3.0", ("HomelabCtl-0.3.0-android.apk", [1])); // no setup for Windows in it
        await Update.ActCommand.ExecuteAsync();
        Assert.Equal(("Check for updates", "Could not check for updates: The release v0.3.0 has no HomelabCtl-0.3.0-setup.exe"),
            (Update.ActionText, Update.Status));

        _scene.GitHub.Failure = new HttpRequestException("x", new IOException("No such host is known."));
        await Update.ActCommand.ExecuteAsync();
        Assert.Equal("Could not check for updates: No such host is known.", Update.Status);
        _scene.GitHub.Failure = new TaskCanceledException();
        await Update.ActCommand.ExecuteAsync();
        Assert.Equal("Could not check for updates: GitHub did not answer in time", Update.Status);
        Assert.False(Update.IsBusy);
    }

    [Fact]
    public void The_apps_version_is_its_builds()
    {
        Assert.Equal(typeof(UpdateViewModel).Assembly.GetName().Version!.ToString(3), UpdateViewModel.CurrentVersion.ToString(3));
        Assert.Equal("Check for updates", new UpdateViewModel(new Releases(_scene.GitHub), _scene.Platform).ActionText);
    }
}

public sealed class DesktopUpdateTests
{
    [Fact]
    public async Task On_windows_the_setup_runs_silently_and_the_app_closes()
    {
        var started = new List<ProcessStartInfo>();
        var quit = 0;
        var platform = new DesktopPlatform(Path.Combine("C:\\data", "HomelabCtl-test"), started.Add, () => quit++);
        Assert.Equal("HomelabCtl-1.2.3-setup.exe", platform.UpdateFile(new Version(1, 2, 3)));
        Assert.Equal(Path.Combine(Path.GetTempPath(), "HomelabCtl-test-update"), platform.UpdateFolder);

        var answer = await platform.InstallUpdateAsync("C:\\temp\\HomelabCtl-update\\HomelabCtl-1.2.3-setup.exe");

        Assert.Equal((true, "The setup updates Homelab Control and opens it again."), (answer.AppCloses, answer.Message));
        var info = Assert.Single(started);
        Assert.Equal("C:\\temp\\HomelabCtl-update\\HomelabCtl-1.2.3-setup.exe", info.FileName);
        Assert.Equal("/SILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTAPP=yes \"/LOG=C:\\temp\\HomelabCtl-update\\setup.log\"", info.Arguments);
        Assert.False(info.UseShellExecute);
        Assert.Equal(1, quit);
    }
}

public sealed class UpdateViewTests
{
    [AvaloniaFact]
    public async Task Whats_new_opens_the_release_page_once_there_is_one()
    {
        await using var scene = new Scene();
        var view = new SettingsView { DataContext = scene.ViewModel.Settings };
        var window = new Window { Content = view };
        window.Show();
        // The test's window opens nothing for real.
        Assert.Equal("NoopLauncher", TopLevel.GetTopLevel(view)!.Launcher.GetType().Name);
        var whatsNew = view.FindControl<Button>("WhatsNewButton")!;
        Assert.False(whatsNew.IsVisible);
        whatsNew.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // no page yet: nothing

        scene.GitHub.Publish("v0.3.0", ("HomelabCtl-0.3.0-setup.exe", [1]));
        await scene.ViewModel.Settings.Update.ActCommand.ExecuteAsync();
        Assert.True(whatsNew.IsVisible);
        Assert.Equal("Update to 0.3.0", view.FindControl<Button>("UpdateButton")!.Content);
        whatsNew.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Close();

        // Out of a window, or without its view model: nothing.
        var loose = new SettingsView { DataContext = scene.ViewModel.Settings };
        loose.FindControl<Button>("WhatsNewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        new SettingsView().FindControl<Button>("WhatsNewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

/// <summary>Devices → Update agent, over a real agent on loopback that plays the update.</summary>
public sealed class AgentUpdateViewModelTests : IAsyncLifetime
{
    private readonly Scene _scene = new();
    private FakeHost _nas = null!;

    public async ValueTask InitializeAsync()
    {
        await _scene.StartAsync();
        _nas = _scene.Agent("nas", "STORAGE", HomelabCtl.Protocol.DeviceKind.Nas);
    }

    public ValueTask DisposeAsync() => _scene.DisposeAsync();

    private MainViewModel Main => _scene.ViewModel;

    [Fact]
    public async Task Updating_an_agent_asks_first_and_shows_until_it_answers_as_the_new_version()
    {
        var device = await _scene.RegisterAsync(_nas);
        Assert.Equal("Agent 0.1.0", device.AgentText);
        Assert.True(device.UpdateAgentCommand.CanExecute(null));

        _nas.Update = () => "0.3.0";
        var updating = device.UpdateAgentCommand.ExecuteAsync();
        var question = Main.Confirmation!;
        Assert.Equal(("Update the agent on STORAGE?", "Update agent", false), (question.Title, question.ConfirmLabel, question.HasOption));
        Assert.Contains("The device itself keeps running", question.Message);
        question.ConfirmCommand.Execute(null);
        await updating;
        await _nas.Installed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(("Updating the agent…", HomelabCtl.App.ViewModels.Tone.Warning, true), (device.StateText, device.StateTone, device.IsBusy));
        Assert.False(device.UpdateAgentCommand.CanExecute(null));

        // The new agent answers, and announces itself as it.
        _nas.Info = _nas.Info with { Version = "0.3.0" };
        _scene.Announce(_nas);
        await _scene.Homelab.Monitor("nas")!.PollAsync();
        Assert.Equal(("Online", "Agent 0.3.0"), (device.StateText, device.AgentText));
        Assert.Null(Main.Notice);
    }

    [Fact]
    public async Task Cancelling_does_nothing_and_what_the_agent_refuses_is_said()
    {
        var device = await _scene.RegisterAsync(_nas);
        var asking = device.UpdateAgentCommand.ExecuteAsync();
        Main.Confirmation!.CancelCommand.Execute(null);
        await asking;
        Assert.False(_nas.Installed.Task.IsCompleted);

        var refused = device.UpdateAgentCommand.ExecuteAsync();
        Main.Confirmation!.ConfirmCommand.Execute(null);
        await refused;
        Assert.Equal("Couldn't update the agent on STORAGE: The agent is up to date (0.2.0)", Main.Notice);
        Assert.Equal("Online", device.StateText);

        // Off: nothing to update.
        device.Update(new HomelabCtl.Monitoring.DeviceSnapshot(HomelabCtl.Monitoring.DeviceState.Offline));
        Assert.False(device.UpdateAgentCommand.CanExecute(null));
        device.Update(device.Settings with { AgentVersion = null });
        Assert.Equal("Agent version not known yet", device.AgentText);
    }
}
