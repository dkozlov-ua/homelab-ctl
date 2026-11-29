using HomelabCtl.Net;
using UpsTools.Core.Sharing;

namespace HomelabCtl.App.Services;

/// <summary>What the app needs from the device it runs on: each head (Windows, Android) gives its own.</summary>
public interface IPlatform
{
    /// <summary>Where settings.json is: %APPDATA%\HomelabCtl on Windows, the app's own storage on Android.</summary>
    string SettingsFolder { get; }

    /// <summary>This device's name, for the agents' and UPS Tools' logs.</summary>
    string DeviceName { get; }

    /// <summary>The transport the agents' announcements are heard on (a new one each time).</summary>
    IDatagramTransport AgentTransport();

    /// <summary>The transport UPS Tools' announcements are heard on (a new one each time).</summary>
    IDiscoveryTransport UpsTransport();

    IWakeSender WakeSender { get; }
}

/// <summary>The clipboard: settings and codes are copied and pasted through it.</summary>
public interface IClipboardText
{
    Task SetTextAsync(string text);

    Task<string?> GetTextAsync();
}
