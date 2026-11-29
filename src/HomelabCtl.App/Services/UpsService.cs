namespace HomelabCtl.App.Services;

/// <summary>
/// The UPS Tools mesh as the settings say: none without a sharing code, a member that listens with it, and another
/// one when the code changes.
/// </summary>
public sealed class UpsService(IPlatform platform, Action<string>? log = null) : IAsyncDisposable
{
    private UpsMesh? _mesh;
    private string? _code;

    /// <summary>The UPSes heard of, or their readings, changed; raised on a background thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<UpsReading> Upses => _mesh?.Upses ?? [];

    public UpsReading? Find(string key) => _mesh?.Find(key);

    public bool IsListening => _mesh is not null;

    /// <summary>Listens with this code from now on; null: stops listening.</summary>
    public async Task ApplyAsync(string? code)
    {
        if (code == _code) return;
        await StopAsync();
        _code = code;
        if (code is not null)
        {
            var mesh = new UpsMesh(code, platform.UpsTransport(), from: platform.DeviceName);
            mesh.Changed += OnChanged;
            try
            {
                mesh.Start();
            }
            catch (System.Net.Sockets.SocketException ex)
            {
                log?.Invoke($"Can't listen for UPS Tools: {ex.Message}");
            }
            _mesh = mesh;
        }
        Changed?.Invoke();
    }

    private void OnChanged() => Changed?.Invoke();

    private async Task StopAsync()
    {
        if (_mesh is { } mesh)
        {
            _mesh = null;
            mesh.Changed -= OnChanged;
            await mesh.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _code = null;
        await StopAsync();
    }
}
