using System.Net;
using HomelabCtl.Agent;
using HomelabCtl.Discovery;
using HomelabCtl.Monitoring;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;
using HomelabCtl.Tests.Support;
using HomelabCtl.Updates;
using Microsoft.Extensions.Time.Testing;

namespace HomelabCtl.Tests;

/// <summary>The agent updating itself, against a GitHub of the test's (the agent here is 0.2.0).</summary>
public sealed class AgentUpdaterTests : IDisposable
{
    private readonly TempFolder _folder = Sample.Folder();
    private readonly FakeGitHub _github = new();
    private readonly FakeRunner _runner = new();

    public void Dispose() => _folder.Dispose();

    private string Updates => _folder.File("update");

    private AgentUpdater Updater(UpdateKind kind) => new(new Releases(_github), _runner, Updates, kind, new Version(0, 2, 0));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task On_windows_the_newer_setup_is_downloaded_checked_and_run_silently()
    {
        _github.Publish("v0.3.0", ("HomelabCtl-Agent-0.3.0-setup.exe", [1, 2, 3]), ("HomelabCtl-0.3.0-setup.exe", [4]));
        var updater = Updater(UpdateKind.Windows);

        Assert.Equal("0.3.0", await updater.PrepareAsync(Ct));
        var setup = Path.Combine(Updates, "HomelabCtl-Agent-0.3.0-setup.exe");
        Assert.Equal([1, 2, 3], File.ReadAllBytes(setup));
        Assert.Empty(_runner.Started); // not before it is told to

        // One update at a time: a second app asking meanwhile is told so.
        Assert.Equal("The agent is updating already", (await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepareAsync(Ct))).Message);

        updater.Install();
        var (file, arguments) = Assert.Single(_runner.Started);
        Assert.Equal(setup, file);
        Assert.Equal(["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", $"/LOG={Path.Combine(Updates, "setup.log")}"], arguments);
        Assert.Equal(UpdateKind.Windows, updater.Kind);
    }

    [Fact]
    public async Task On_the_nas_the_bundle_is_unpacked_and_its_install_sh_run_in_a_session_of_its_own()
    {
        _github.Publish("v0.3.0", ("HomelabCtl-Agent-0.3.0-qnap-arm64.tar.gz", [9, 9]));
        var stale = Path.Combine(Updates, "homelab-ctl-agent");
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, "old.txt"), "an earlier bundle");
        _runner.Effect = (file, args) =>
        {
            Assert.False(File.Exists(Path.Combine(stale, "old.txt"))); // the earlier bundle went first
            Directory.CreateDirectory(Path.Combine(args[3], "homelab-ctl-agent"));
            File.WriteAllText(Path.Combine(args[3], "homelab-ctl-agent", "install.sh"), "#!/bin/sh\n");
        };
        var updater = Updater(UpdateKind.Qnap);

        Assert.Equal("0.3.0", await updater.PrepareAsync(Ct));
        var (tar, tarArguments) = Assert.Single(_runner.Calls);
        Assert.Equal("/bin/tar", tar);
        Assert.Equal(["-xzf", Path.Combine(Updates, "HomelabCtl-Agent-0.3.0-qnap-arm64.tar.gz"), "-C", Updates], tarArguments);

        updater.Install();
        var (shell, arguments) = Assert.Single(_runner.Started);
        Assert.Equal("/bin/sh", shell);
        Assert.Equal(["-c", "exec setsid /bin/sh \"$0\" </dev/null >\"$1\" 2>&1", Path.Combine(stale, "install.sh"), Path.Combine(Updates, "install.log")],
            arguments);
    }

    [Fact]
    public async Task A_bundle_that_wont_unpack_is_an_error_and_another_try_is_allowed()
    {
        _github.Publish("v0.3.0", ("HomelabCtl-Agent-0.3.0-qnap-arm64.tar.gz", [9]));
        var updater = Updater(UpdateKind.Qnap);

        _runner.Default = new CommandResult(2, "gzip: stdin: not in gzip format");
        Assert.Equal("Couldn't unpack the update: gzip: stdin: not in gzip format",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepareAsync(Ct))).Message);

        _runner.Default = new CommandResult(0, "");
        Assert.Equal("Couldn't unpack the update: it has no install.sh",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepareAsync(Ct))).Message);
    }

    [Fact]
    public async Task Only_a_newer_version_is_installed_and_failures_say_why()
    {
        var updater = Updater(UpdateKind.Windows);
        _github.Publish("v0.2.0", ("HomelabCtl-Agent-0.2.0-setup.exe", [1]));
        Assert.Equal("The agent is up to date (0.2.0)", (await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepareAsync(Ct))).Message);
        _github.Publish("v0.1.0", ("HomelabCtl-Agent-0.1.0-setup.exe", [1]));
        Assert.Equal("The agent is up to date (0.2.0)", (await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepareAsync(Ct))).Message);

        _github.Publish("v0.3.0", ("HomelabCtl-0.3.0-setup.exe", [1])); // no agent in it
        Assert.Equal("Couldn't get the update: The release v0.3.0 has no HomelabCtl-Agent-0.3.0-setup.exe",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepareAsync(Ct))).Message);

        _github.Failure = new HttpRequestException("x", new IOException("No such host is known."));
        Assert.Equal("Couldn't get the update: No such host is known.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepareAsync(Ct))).Message);
        _github.Failure = new TaskCanceledException();
        Assert.Equal("Couldn't get the update: GitHub did not answer in time",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => updater.PrepareAsync(Ct))).Message);

        // The agent stopping meanwhile is no failure to report.
        using var stopping = new CancellationTokenSource();
        await stopping.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.PrepareAsync(stopping.Token));

        // Nothing got ready: nothing to install.
        Assert.Equal("No update is ready", Assert.Throws<InvalidOperationException>(updater.Install).Message);
        Assert.Empty(_runner.Started);
    }

    [Fact]
    public async Task A_setup_that_wont_start_is_an_error_and_another_try_is_allowed()
    {
        _github.Publish("v0.3.0", ("HomelabCtl-Agent-0.3.0-setup.exe", [1]));
        var updater = Updater(UpdateKind.Windows);
        await updater.PrepareAsync(Ct);
        _runner.Failure = new InvalidOperationException("Can't run setup: Access is denied.");
        Assert.Equal("Can't run setup: Access is denied.", Assert.Throws<InvalidOperationException>(updater.Install).Message);

        _runner.Failure = null;
        Assert.Equal("0.3.0", await updater.PrepareAsync(Ct));
    }

    [Fact]
    public async Task A_device_the_releases_have_no_agent_for_isnt_updated()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Updater(UpdateKind.None).PrepareAsync(Ct));
        Assert.Equal("This agent can't update itself here: the releases have no agent for this device", ex.Message);
        Assert.Empty(_github.Requests);
    }

    [Fact]
    public async Task The_host_updates_through_its_updater_and_says_when_it_has_none()
    {
        _github.Publish("v9.0.0", ("HomelabCtl-Agent-9.0.0-setup.exe", [1]));
        var host = new DeviceHost(new AgentConfig("id"), DeviceKind.Pc, "Windows", () => [], _ => null!, (_, _, _) => Task.CompletedTask, () => [],
            DeviceHost.UpdaterFor(UpdateKind.Windows, _runner, Updates, _github));
        Assert.Equal("9.0.0", await host.PrepareUpdateAsync(Ct));
        host.InstallUpdate();
        Assert.Single(_runner.Started);
        Assert.Equal("HomelabCtl-Agent", Assert.Single(_github.Requests[0].Headers.UserAgent).Product!.Name);

        var without = new DeviceHost(new AgentConfig("id"), DeviceKind.Pc, "Windows", () => [], _ => null!, (_, _, _) => Task.CompletedTask, () => []);
        Assert.Null(without.Updater);
        Assert.Equal("This agent can't update itself", (await Assert.ThrowsAsync<InvalidOperationException>(() => without.PrepareUpdateAsync(Ct))).Message);
        Assert.Equal("This agent can't update itself", Assert.Throws<InvalidOperationException>(without.InstallUpdate).Message);

        // Each device gets the release file it can run.
        Assert.Equal(UpdateKind.Windows, DeviceHost.ForThisDevice(new AgentConfig("id"), _runner, Updates).Updater!.Kind);
        Assert.Equal(UpdateKind.None, DeviceHost.ForThisDevice(new AgentConfig("id"), _runner, Updates, windows: false).Updater!.Kind);
        using var nas = Qnap.Root();
        Directory.CreateDirectory(Path.Combine(nas.Path, "sbin"));
        File.WriteAllText(Path.Combine(nas.Path, "sbin", "getsysinfo"), "");
        Assert.Equal(UpdateKind.Qnap, DeviceHost.ForLinux(new AgentConfig("id"), _runner, Updates, nas.Path).Updater!.Kind);
    }

    [Fact]
    public async Task The_command_line_updates_as_an_app_would()
    {
        var output = new StringWriter();
        var host = new FakeHost { Update = () => "0.3.0" };
        var cli = new AgentCli(output, _runner, host: _ => host);
        var config = _folder.File("agent.json");

        Assert.Equal(AgentCli.Ok, await cli.RunAsync(["--update", "--config", config], Ct));
        Assert.True(host.Installed.Task.IsCompleted);
        Assert.Contains($"Updating to 0.3.0: the installer stops this agent and starts the new one (its log: {_folder.File("update")})", output.ToString());

        host.Update = () => throw new InvalidOperationException("The agent is up to date (0.3.0)");
        Assert.Equal(AgentCli.Failed, await cli.RunAsync(["--update", "--config", config], Ct));
        Assert.EndsWith("The agent is up to date (0.3.0)" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public void Processes_can_be_started_to_run_on_their_own()
    {
        new ProcessRunner().Start("cmd.exe", ["/c", "exit 0"]);
        Assert.Throws<InvalidOperationException>(() => new ProcessRunner().Start("no-such-tool-here.exe", []));
    }
}

/// <summary>The update request between an app and an agent.</summary>
public sealed class AgentUpdateProtocolTests : IDisposable
{
    private readonly FakeHost _host = new();
    private readonly List<string> _log = [];
    private readonly AgentServer _server;

    public AgentUpdateProtocolTests()
    {
        _server = new AgentServer(_host, Sample.Code, 0, loopbackOnly: true, log: Log, powerDelay: TimeSpan.FromMilliseconds(1));
        _server.Start();
    }

    public void Dispose() => _server.Dispose();

    private void Log(string line)
    {
        lock (_log) _log.Add(line);
    }

    private string[] Logged()
    {
        lock (_log) return [.. _log];
    }

    private Task<AgentClient> ConnectAsync(AgentServer? server = null) =>
        AgentClient.ConnectAsync(IPAddress.Loopback, (server ?? _server).Port, Sample.Code, "the NAS", TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_update_is_answered_with_its_version_once_ready_and_then_installed()
    {
        _host.Update = () => "0.3.0";
        using var client = await ConnectAsync();
        client.From = "PHONE";

        Assert.Equal("0.3.0", await client.UpdateAgentAsync(TestContext.Current.CancellationToken));
        await _host.Installed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Contains("PHONE (127.0.0.1) asked to update the agent", Logged());
        Assert.Contains("Updating the agent to 0.3.0", Logged());
    }

    [Fact]
    public async Task An_agent_that_cant_update_says_why_and_one_too_old_to_is_told_apart()
    {
        using var client = await ConnectAsync();
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal("The agent is up to date (0.2.0)", (await Assert.ThrowsAsync<AgentRefusedException>(() => client.UpdateAgentAsync(ct))).Message);

        // What an agent of before 0.2 answers.
        _host.Update = () => throw new InvalidOperationException("Unknown request 'update'");
        Assert.Equal("Its agent is too old to update itself: update it by hand once (its setup; on the NAS, install.sh)",
            (await Assert.ThrowsAsync<AgentRefusedException>(() => client.UpdateAgentAsync(ct))).Message);
        Assert.False(_host.Installed.Task.IsCompleted);
        Assert.Equal("NAS61BEFB", (await client.HelloAsync(ct)).Host); // the link stays
    }

    [Fact]
    public async Task An_install_that_fails_is_logged_and_one_cut_short_by_stopping_isnt_done()
    {
        _host.Update = () => "0.3.0";
        _host.Install = () => throw new InvalidOperationException("Can't run setup: Access is denied.");
        using (var client = await ConnectAsync())
            await client.UpdateAgentAsync(TestContext.Current.CancellationToken);
        await Wait.UntilAsync(() => Logged().Contains("Couldn't update the agent: Can't run setup: Access is denied."), "the failure to be logged");

        var slow = new FakeHost { Update = () => "0.3.0" };
        var server = new AgentServer(slow, Sample.Code, 0, loopbackOnly: true, powerDelay: TimeSpan.FromMinutes(10));
        server.Start();
        using (var client = await ConnectAsync(server))
            await client.UpdateAgentAsync(TestContext.Current.CancellationToken);
        server.Dispose();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(slow.Installed.Task.IsCompleted);
    }

    [Fact]
    public async Task An_agent_without_a_log_still_updates_and_fails_quietly_and_a_nameless_request_is_an_apps()
    {
        var ct = TestContext.Current.CancellationToken;
        var quiet = new FakeHost { Update = () => "0.3.0", Install = () => throw new InvalidOperationException("nope") };
        using var server = new AgentServer(quiet, Sample.Code, 0, loopbackOnly: true, powerDelay: TimeSpan.Zero);
        server.Start();
        using (var client = await ConnectAsync(server))
            await client.UpdateAgentAsync(ct);
        await quiet.Installed.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // A request without its sender's name, over a raw link.
        _host.Update = () => "0.3.0";
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, _server.Port, ct);
        using var channel = await SecureChannel.ConnectAsync(tcp.GetStream(), HomelabCode.Key(Sample.Code), ct);
        await channel.SendAsync("""{"Op":"update"}"""u8.ToArray(), ct);
        Assert.Contains("\"UpdateVersion\":\"0.3.0\"", System.Text.Encoding.UTF8.GetString(await channel.ReceiveAsync(ct)));
        Assert.Contains("An app (127.0.0.1) asked to update the agent", Logged());
    }

    [Fact]
    public async Task An_update_that_takes_too_long_to_answer_drops_the_link()
    {
        var gate = new TaskCompletionSource();
        _host.Update = () =>
        {
            gate.Task.Wait(TimeSpan.FromSeconds(5));
            return "0.3.0";
        };
        using var client = await ConnectAsync();
        client.UpdateTime = TimeSpan.FromMilliseconds(100);
        Assert.Equal("the NAS stopped answering",
            (await Assert.ThrowsAsync<LinkException>(() => client.UpdateAgentAsync(TestContext.Current.CancellationToken))).Message);
        gate.SetResult();
    }
}

/// <summary>A device whose agent updates itself, as the app follows it.</summary>
public sealed class AgentUpdateMonitorTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeHost _host = new() { Update = () => "0.3.0" };
    private AgentServer? _server;
    private int _port;
    private IPAddress? _address = IPAddress.Loopback;
    private readonly DeviceMonitor _monitor;

    public AgentUpdateMonitorTests()
    {
        StartAgent();
        var device = new DeviceSettings("agent-1", "NAS", DeviceKind.Nas, "24:5E:BE:61:BE:FB", "192.0.2.236", 24);
        _monitor = new DeviceMonitor(device, Sample.Code, () => (_address, _port), new FakeWakeSender(), TimeSpan.FromSeconds(5), _time,
            new DeviceMonitor.Timings(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(3)));
    }

    private void StartAgent(int port = 0)
    {
        _server = new AgentServer(_host, Sample.Code, port, loopbackOnly: true, powerDelay: TimeSpan.FromMilliseconds(1));
        _server.Start();
        _port = _server.Port;
    }

    private void StopAgent()
    {
        _server?.Dispose();
        _server = null;
    }

    public async ValueTask DisposeAsync()
    {
        await _monitor.DisposeAsync();
        StopAgent();
    }

    private DeviceState State => _monitor.Snapshot.State;

    private async Task UpdateAsync()
    {
        await _monitor.PollAsync();
        Assert.Equal("0.3.0", await _monitor.UpdateAgentAsync(TestContext.Current.CancellationToken));
        Assert.Equal(DeviceState.UpdatingAgent, State);
        Assert.True(_monitor.Snapshot.IsOn);
    }

    [Fact]
    public async Task Updating_lasts_until_the_agent_answers_as_the_new_version()
    {
        await UpdateAsync();

        // The old agent still answers: still updating. Then it stops, and the new one starts.
        await _monitor.PollAsync();
        Assert.Equal(DeviceState.UpdatingAgent, State);
        StopAgent();
        await _monitor.PollAsync();
        Assert.Equal(DeviceState.UpdatingAgent, State);
        _host.Info = _host.Info with { Version = "0.3.0" };
        StartAgent(_port);
        await _monitor.PollAsync();
        Assert.Equal((DeviceState.Online, null), (State, _monitor.Snapshot.Error));

        // Done: no more hellos needed, and nothing more expected.
        await _monitor.PollAsync();
        Assert.Equal(DeviceState.Online, State);
    }

    [Fact]
    public async Task An_agent_that_doesnt_update_in_time_is_online_with_why()
    {
        await UpdateAsync();
        _time.Advance(TimeSpan.FromMinutes(4));
        await _monitor.PollAsync();
        Assert.Equal(DeviceState.Online, State);
        Assert.Equal("Its agent didn't update within 3 m: its log (agent.log) says why", _monitor.Snapshot.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_agent_that_doesnt_come_back_in_time_is_said_so(bool deviceAnswers)
    {
        await UpdateAsync();
        StopAgent();
        await _monitor.PollAsync(); // its link breaks
        Assert.Equal(DeviceState.UpdatingAgent, State);
        if (!deviceAnswers) _address = null;
        _time.Advance(TimeSpan.FromMinutes(4));
        await _monitor.PollAsync();
        Assert.Equal(deviceAnswers ? DeviceState.NoAgent : DeviceState.Offline, State);
        Assert.Equal("Its agent didn't come back within 3 m of updating: its log (agent.log) says why", _monitor.Snapshot.Error);
    }

    [Fact]
    public async Task An_agent_that_cant_update_leaves_the_device_as_it_was()
    {
        await _monitor.PollAsync();
        _host.Update = () => throw new InvalidOperationException("The agent is up to date (0.2.0)");
        await Assert.ThrowsAsync<AgentRefusedException>(() => _monitor.UpdateAgentAsync(TestContext.Current.CancellationToken));
        Assert.Equal(DeviceState.Online, State);
    }

    [Fact]
    public void A_device_keeps_its_agents_version_as_announced()
    {
        var heard = new HeardAgent(Sample.Info() with { Version = "0.3.0" }, IPAddress.Loopback, 47872, default);
        Assert.Equal("0.3.0", Homelab.Describe(heard, "NAS").AgentVersion);
    }
}
