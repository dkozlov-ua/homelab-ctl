using System.Net;
using System.Security.Principal;
using HomelabCtl.Agent;
using HomelabCtl.Discovery;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Tests.Support;

namespace HomelabCtl.Tests;

public sealed class AgentRuntimeTests
{
    [Fact]
    public async Task The_running_agent_announces_itself_answers_and_says_goodbye()
    {
        using var folder = Sample.Folder();
        var network = new MemoryNetwork();
        var app = network.Join();
        app.Start();
        using var directory = new AgentDirectory(app, Sample.Code);
        var console = new StringWriter();
        var log = new AgentLog(folder.File("agent.log"), console);
        var host = new FakeHost();

        var runtime = new AgentRuntime(new AgentConfig("agent-1", Sample.Code, 0), host, log, network.Join(), loopbackOnly: true);
        var heard = Assert.Single(directory.Agents);
        Assert.Equal(runtime.Port, heard.Port);
        Assert.Contains("Agent 0.1.0 started on NAS61BEFB (QTS 5.2.11), port", console.ToString());
        Assert.Contains("can shut down, restart", console.ToString());

        using (var client = await AgentClient.ConnectAsync(IPAddress.Loopback, runtime.Port, Sample.Code, "x", TestContext.Current.CancellationToken))
            Assert.Equal(12.5, (await client.StatusAsync(TestContext.Current.CancellationToken)).CpuPercent);

        using var stop = new CancellationTokenSource();
        var running = runtime.RunAsync(stop.Token);
        Assert.False(running.IsCompleted);
        stop.Cancel();
        await running;
        runtime.Dispose();
        Assert.Empty(directory.Agents);
        Assert.Contains("Agent stopped", console.ToString());
    }

    [Fact]
    public void Without_a_code_it_doesnt_start_and_a_network_it_cant_announce_on_is_logged()
    {
        using var folder = Sample.Folder();
        var log = new AgentLog(folder.File("agent.log"));
        var ex = Assert.Throws<InvalidOperationException>(() => new AgentRuntime(new AgentConfig("a"), new FakeHost(), log, new MemoryNetwork().Join(), true));
        Assert.StartsWith("No homelab code yet", ex.Message);

        var broken = new MemoryTransport(new MemoryNetwork(), IPAddress.Loopback) { StartFailure = new System.Net.Sockets.SocketException(10048) };
        using var runtime = new AgentRuntime(new AgentConfig("a", Sample.Code, 0), new FakeHost(), log, broken, true);
        Assert.Contains("Can't announce on the network", File.ReadAllText(log.Path));
    }
}

public sealed class AgentCliTests : IDisposable
{
    private readonly TempFolder _folder = Sample.Folder();
    private readonly StringWriter _output = new();
    private readonly FakeRunner _runner = new();
    private readonly MemoryNetwork _network = new();
    private Func<CancellationToken, Task>? _serviceRun;

    public void Dispose() => _folder.Dispose();

    private string Config => _folder.File("agent.json");

    private AgentCli Cli() => new(_output, _runner,
        host: _ => new FakeHost(),
        runtime: (config, host, log) => new AgentRuntime(config, host, log, _network.Join(), loopbackOnly: true),
        service: run => _serviceRun = run,
        exePath: @"C:\Program Files\HomelabCtl Agent\HomelabCtl.Agent.exe");

    private Task<int> Run(params string[] args) => Cli().RunAsync([.. args, "--config", Config], TestContext.Current.CancellationToken);

    private AgentConfigStore Store => new(Config) { ExtraReader = WindowsIdentity.GetCurrent().User };

    [Fact]
    public async Task Set_code_and_name_then_show()
    {
        Store.Load(); // the folder secured with this account in it, so the test can clean up
        Assert.Equal(AgentCli.Ok, await Run("--set-code", "7kq2m9xd4ftbr1we"));
        Assert.Equal(AgentCli.Ok, await Run("--set-name", " Storage "));
        Assert.Equal(("Storage", Sample.Code), (Store.Load().Name, Store.Load().Code));
        Assert.Equal(AgentCli.Ok, await Run("--set-name", ""));
        Assert.Null(Store.Load().Name);

        File.WriteAllText(_folder.File("code.txt"), Sample.OtherCode + "\nignored");
        Assert.Equal(AgentCli.Ok, await Run("--set-code-file", _folder.File("code.txt")));
        Assert.Equal(Sample.OtherCode, Store.Load().Code);
        File.WriteAllText(_folder.File("empty.txt"), "");
        Assert.Equal(AgentCli.Failed, await Run("--set-code-file", _folder.File("empty.txt")));

        Assert.Equal(AgentCli.Ok, await Run("--show"));
        var shown = _output.ToString();
        Assert.Contains("Homelab code   set", shown);
        Assert.DoesNotContain(Sample.OtherCode, shown);
        Assert.Contains("Device         NAS61BEFB (NAS, QTS 5.2.11)", shown);
        Assert.Contains("Network card   eth0: 24:5E:BE:61:BE:FB, 127.0.0.1/24", shown);
    }

    [Fact]
    public async Task Show_says_when_the_code_isnt_set()
    {
        Store.Load();
        await Run("--show");
        Assert.Contains("not set (--set-code)", _output.ToString());
    }

    [Fact]
    public async Task Bad_input_is_an_error_or_a_usage_message()
    {
        Store.Load();
        Assert.Equal(AgentCli.Failed, await Run("--set-code", "1234"));
        Assert.Contains("That isn't a homelab code", _output.ToString());
        Assert.Equal(AgentCli.Usage, await Cli().RunAsync(["--set-code"], TestContext.Current.CancellationToken));
        Assert.Equal(AgentCli.Usage, await Cli().RunAsync(["--dance"], TestContext.Current.CancellationToken));
        Assert.Equal(AgentCli.Usage, await Cli().RunAsync(["--show", "--install"], TestContext.Current.CancellationToken));
        Assert.Equal(AgentCli.Ok, await Run("--version"));
        Assert.Contains($"Homelab Control agent {DeviceHost.Version}", _output.ToString());
        Assert.Equal(AgentCli.Ok, await Run("--help"));
    }

    [Fact]
    public async Task Without_options_it_runs_until_stopped_and_without_a_code_it_says_why()
    {
        Store.Load();
        Assert.Equal(AgentCli.Failed, await Run());
        Assert.Contains("No homelab code yet", _output.ToString());
        Assert.Contains("Couldn't start: No homelab code yet", File.ReadAllText(_folder.File("agent.log")));

        Store.Save(Store.Load() with { Code = Sample.Code, Port = 0 }); // any free port: this PC may run an agent of its own
        using var stop = new CancellationTokenSource();
        var running = Cli().RunAsync(["--config", Config], stop.Token);
        await Wait.UntilAsync(() => _output.ToString().Contains("started"), "the agent to start");
        stop.Cancel();
        Assert.Equal(AgentCli.Ok, await running);
    }

    [Fact]
    public async Task As_a_service_it_hands_the_agent_to_the_service()
    {
        Store.Load(); // no code yet: the service says why it can't start, in the log
        Assert.Equal(AgentCli.Ok, await Run("--service"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _serviceRun!(TestContext.Current.CancellationToken));
        Assert.Contains("Couldn't start: No homelab code yet", File.ReadAllText(_folder.File("agent.log")));

        Store.Save(Store.Load() with { Code = Sample.Code, Port = 0 }); // any free port: this PC may run an agent of its own
        Assert.Equal(AgentCli.Ok, await Run("--service"));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await _serviceRun!(stop.Token);
        Assert.Contains("Agent stopped", File.ReadAllText(_folder.File("agent.log")));
    }

    [Fact]
    public async Task Install_and_uninstall_register_the_service()
    {
        Store.Load();
        _runner.Answers["sc.exe query HomelabCtlAgent"] = new(1060, "");
        Assert.Equal(AgentCli.Ok, await Run("--install"));
        Assert.Contains(_runner.Lines, l => l.Contains("binPath= \"C:\\Program Files\\HomelabCtl Agent\\HomelabCtl.Agent.exe\" --service"));
        Assert.Equal(AgentCli.Ok, await Run("--uninstall"));
        Assert.Contains("sc.exe delete HomelabCtlAgent", _runner.Lines);

        _runner.Default = new(5, "Access is denied.");
        Assert.Equal(AgentCli.Failed, await Run("--uninstall"));
        Assert.Contains("Access is denied.", _output.ToString());
    }

    [Fact]
    public async Task The_default_parts_are_this_devices()
    {
        // Only what doesn't start anything: the defaults are built, --version needs none of them.
        var cli = new AgentCli(_output, _runner);
        Assert.Equal(AgentCli.Ok, await cli.RunAsync(["--version"], TestContext.Current.CancellationToken));
        Store.Load();
        Assert.Equal(AgentCli.Ok, await cli.RunAsync(["--show", "--config", Config], TestContext.Current.CancellationToken));
        Assert.Contains("(PC, Windows", _output.ToString());
    }
}
