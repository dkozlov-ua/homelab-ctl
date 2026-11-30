using System.Net;
using HomelabCtl.App.Services;
using HomelabCtl.App.ViewModels;
using HomelabCtl.Discovery;
using HomelabCtl.Monitoring;
using HomelabCtl.Net;
using HomelabCtl.Protocol;
using HomelabCtl.Settings;
using HomelabCtl.Updates;
using HomelabCtl.Tests.Support;
using UpsTools.Core;
using PowerAction = HomelabCtl.Protocol.PowerAction;
using UpsTools.Core.Sharing;

namespace HomelabCtl.App.Tests.Support;

/// <summary>UPS Tools' announcements, delivered by the test.</summary>
public sealed class FakeUpsTransport : IDiscoveryTransport
{
    public event Action<byte[], IPAddress>? Received;

    public bool Started { get; private set; }
    public bool Disposed { get; private set; }
    public Exception? StartFailure { get; init; }
    public int Sent { get; private set; }

    public void Start()
    {
        if (StartFailure is not null) throw StartFailure;
        Started = true;
    }

    public void Send(byte[] datagram) => Sent++;

    public void Inject(byte[] datagram, IPAddress from) => Received?.Invoke(datagram, from);

    public void Dispose() => Disposed = true;
}

/// <summary>A device for the tests: memory networks, a wake-up sender that records, transports the test can reach.</summary>
public sealed class FakePlatform(string folder) : IPlatform
{
    public string UpdateFile(Version version) => Releases.AppSetup(version);

    public string UpdateFolder => Path.Combine(SettingsFolder, "update");

    /// <summary>What installing an update says; null: it fails (e.g. the setup can't start).</summary>
    public UpdateStart? UpdateAnswer { get; set; } = new(true, "The setup updates Homelab Control and opens it again.");

    public List<string> Installed { get; } = [];

    public Task<UpdateStart> InstallUpdateAsync(string file)
    {
        Installed.Add(file);
        return UpdateAnswer is { } answer ? Task.FromResult(answer) : throw new System.ComponentModel.Win32Exception(2, "The system cannot find the file specified");
    }

    public MemoryNetwork Network { get; } = new();
    public List<MemoryTransport> AgentTransports { get; } = [];
    public List<FakeUpsTransport> UpsTransports { get; } = [];
    public Exception? UpsStartFailure { get; set; }

    public string SettingsFolder { get; } = folder;
    public string DeviceName => "TEST-PC";
    public FakeWakeSender Wake { get; } = new();
    public IWakeSender WakeSender => Wake;

    public IDatagramTransport AgentTransport()
    {
        var transport = Network.Join();
        AgentTransports.Add(transport);
        return transport;
    }

    public IDiscoveryTransport UpsTransport()
    {
        var transport = new FakeUpsTransport { StartFailure = UpsStartFailure };
        UpsTransports.Add(transport);
        return transport;
    }
}

public sealed class FakeClipboard : IClipboardText
{
    public string? Text { get; set; }

    public Task SetTextAsync(string text)
    {
        Text = text;
        return Task.CompletedTask;
    }

    public Task<string?> GetTextAsync() => Task.FromResult(Text);
}

/// <summary>
/// A homelab for a test: the app's view models over a real controller, agents that answer on loopback, and a UPS
/// that UPS Tools' own sharing server shares. Updates run at once, one at a time (no dispatcher).
/// </summary>
public sealed class Scene : IAsyncDisposable
{
    public const string UpsCode = "ABCD-EFGH-JKMN-PQRS";
    public static readonly PairedUps DeskUps = new("bluetti-ble", "AA:BB:CC:DD:EE:01", "EL100V2SIM", "EL100V2");

    private readonly TempFolder _folder = Sample.Folder();
    private readonly List<AgentServer> _agents = [];
    private SharingServer? _upsServer;
    private readonly Lock _ui = new();

    public Scene(Action<Action>? post = null)
    {
        Platform = new FakePlatform(_folder.Path);
        Homelab = new Homelab(new SettingsStore(Platform.SettingsFolder), Platform.AgentTransport, Platform.WakeSender,
            timings: new DeviceMonitor.Timings(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(3)));
        Ups = new UpsService(Platform, Log.Add);
        // At once, but one at a time, as the UI thread would run them: the monitors report from their own threads.
        ViewModel = new MainViewModel(Homelab, Ups, Clipboard, new UpdateViewModel(new Releases(GitHub), Platform, new Version(0, 2, 0)), post ?? (action =>
        {
            lock (_ui) action();
        }));
    }

    /// <summary>
    /// Runs what the test does as the UI thread would: not while what the monitors and the mesh tell is being shown
    /// (they tell it from their own threads here).
    /// </summary>
    public void Ui(Action action)
    {
        lock (_ui) action();
    }

    public FakePlatform Platform { get; }
    public Homelab Homelab { get; }
    public UpsService Ups { get; }
    public FakeClipboard Clipboard { get; } = new();
    public FakeGitHub GitHub { get; } = new();
    public MainViewModel ViewModel { get; }
    public List<string> Log { get; } = [];
    public SharingHub UpsHub { get; } = new() { Pc = "DESKTOP-UPS" };

    public string Folder => _folder.Path;

    public async Task StartAsync(bool withCode = true)
    {
        if (withCode) Homelab.SetHomelabCode(Sample.Code);
        await ViewModel.StartAsync();
    }

    /// <summary>An agent answering on loopback, announced on the scene's network.</summary>
    public FakeHost Agent(string id, string host, DeviceKind kind, IReadOnlyList<PowerAction>? actions = null, bool announce = true)
    {
        var device = new FakeHost { Info = Sample.Info(id, host, kind, actions) };
        var server = new AgentServer(device, Sample.Code, 0, loopbackOnly: true, powerDelay: TimeSpan.Zero);
        server.Start();
        _agents.Add(server);
        device.Port = server.Port;
        if (announce) Announce(device);
        return device;
    }

    /// <summary>The agent says it is there (as its announcer would).</summary>
    public void Announce(FakeHost device, bool bye = false) =>
        Platform.AgentTransports[^1].Inject(DiscoveryMessage.Announce(device.Info, device.Port, bye)
            .Seal(HomelabCode.DiscoveryKey(Sample.Code), HomelabCode.Fingerprint(Sample.Code), DateTimeOffset.UtcNow), IPAddress.Loopback);

    /// <summary>Stops an agent: its device is off.</summary>
    public void Stop(FakeHost device)
    {
        foreach (var server in _agents.Where(s => s.Port == device.Port).ToList())
        {
            server.Dispose();
            _agents.Remove(server);
        }
    }

    /// <summary>Registers a heard agent's device and reads it once.</summary>
    public async Task<DeviceViewModel> RegisterAsync(FakeHost device)
    {
        Homelab.AddDevice(Homelab.Directory!.Find(device.Info.AgentId)!);
        await Homelab.Monitor(device.Info.AgentId)!.PollAsync();
        return Device(device.Info.AgentId);
    }

    public DeviceViewModel Device(string id) =>
        ViewModel.Devices.Registered.Single(r => r.Device.Id == id).Device;

    /// <summary>UPS Tools' sharing server with the desk UPS, announced as held by DESKTOP-UPS.</summary>
    public void ShareUps(UpsStatus? status = null, string title = "Desk")
    {
        if (_upsServer is null)
        {
            _upsServer = new SharingServer(UpsHub, UpsCode, 0, loopbackOnly: true);
            _upsServer.Start();
        }
        UpsHub.Share(DeskUps, title, TimeSpan.FromSeconds(1));
        if (status is not null) UpsHub.Publish(DeskUps, status);
        AnnounceUps(UpsRole.Holding, title);
    }

    public void AnnounceUps(UpsRole role, string title = "Desk", bool bye = false, string instance = "ups-instance") =>
        Platform.UpsTransports[^1].Inject(new Announcement(instance, UpsHub.Pc, _upsServer?.Port ?? 1,
                [new AnnouncedUps(SharingHub.KeyOf(DeskUps), title, DeskUps, role)], Bye: bye)
            .Seal(SharingCode.DiscoveryKey(UpsCode), SharingCode.Fingerprint(UpsCode), DateTimeOffset.UtcNow), IPAddress.Loopback);

    public static UpsStatus Status(bool grid = true, int battery = 87, double load = 120, double input = 0, double? volts = null) => new()
    {
        AcInputVoltage = volts,
        Timestamp = DateTimeOffset.Now,
        GridPresent = grid,
        BatteryPercent = battery,
        CapacityWh = 1024,
        AcOutputW = load,
        AcInputW = input,
    };

    public async ValueTask DisposeAsync()
    {
        await ViewModel.DisposeAsync();
        foreach (var server in _agents) server.Dispose();
        _upsServer?.Dispose();
        _folder.Dispose();
    }
}
