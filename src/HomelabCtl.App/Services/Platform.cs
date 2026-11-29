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

    /// <summary>The release file that updates the app here: its setup on Windows, its APK on Android.</summary>
    string UpdateFile(Version version);

    /// <summary>Where updates are downloaded to: a folder of their own, emptied for each.</summary>
    string UpdateFolder { get; }

    /// <summary>Installs a downloaded update: says what happens now, or why it can't yet.</summary>
    Task<UpdateStart> InstallUpdateAsync(string file);
}

/// <summary>What installing an update did.</summary>
/// <param name="AppCloses">The app is about to close for it (Windows: its setup runs); false: the app stays (Android asks to confirm, or can't install yet).</param>
/// <param name="Message">What happens now, or what the user must do first.</param>
public sealed record UpdateStart(bool AppCloses, string Message);

/// <summary>The clipboard: settings and codes are copied and pasted through it.</summary>
public interface IClipboardText
{
    Task SetTextAsync(string text);

    Task<string?> GetTextAsync();
}
