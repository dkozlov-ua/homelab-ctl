using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using HomelabCtl.Net;
using HomelabCtl.Protocol;

namespace HomelabCtl.Agent;

/// <summary>The agent's configuration, agent.json.</summary>
/// <param name="AgentId">Made up on the first start, kept from then on: how the apps know the device.</param>
/// <param name="Code">The homelab code (<see cref="HomelabCode"/>); without it the agent doesn't start.</param>
/// <param name="Name">What the device is called in the apps at first; its host name when not set.</param>
public sealed record AgentConfig(string AgentId, string? Code = null, int Port = AgentServer.DefaultPort, string? Name = null);

/// <summary>
/// Keeps agent.json where only the administrators (on Windows) or root (on Linux) can read it, since the code in it
/// lets anyone turn the homelab off: %ProgramData%\HomelabCtl on Windows, next to the agent on Linux (on the NAS, its
/// data volume: QTS's own folders don't survive a restart).
/// </summary>
public sealed class AgentConfigStore(string path)
{
    public string Path { get; } = path;

    /// <summary>Where it is unless <c>--config</c> says otherwise.</summary>
    public static string DefaultPath => DefaultPathFor(OperatingSystem.IsWindows());

    internal static string DefaultPathFor(bool windows) => windows
        ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HomelabCtl", "agent.json")
        : System.IO.Path.Combine(AppContext.BaseDirectory, "agent.json");

    /// <summary>Whether it keeps the file the Windows way (the folder's ACL) or the Linux way (the file's mode); a test says otherwise.</summary>
    internal bool Windows { get; init; } = OperatingSystem.IsWindows();

    /// <summary>The configuration, with an agent ID made up and saved if it had none (or there was no file).</summary>
    /// <exception cref="FormatException">The file isn't the agent's configuration.</exception>
    public AgentConfig Load()
    {
        AgentConfig? config = null;
        if (File.Exists(Path))
        {
            try
            {
                config = JsonSerializer.Deserialize(File.ReadAllText(Path), AgentConfigJson.Default.AgentConfig);
            }
            catch (JsonException ex)
            {
                throw new FormatException($"{Path} isn't the agent's configuration: {ex.Message}", ex);
            }
        }
        if (config is { AgentId.Length: > 0 }) return config;
        config = new AgentConfig(Guid.NewGuid().ToString("N"), config?.Code, config?.Port ?? AgentServer.DefaultPort, config?.Name);
        Save(config);
        return config;
    }

    /// <summary>Sets the homelab code, keeping the rest.</summary>
    /// <exception cref="ArgumentException">It isn't a code.</exception>
    public AgentConfig SetCode(string code)
    {
        var formatted = HomelabCode.Format(code) ?? throw new ArgumentException("That isn't a homelab code: 16 letters and digits, e.g. 7KQ2-M9XD-4FTB-R1WE");
        var config = Load() with { Code = formatted };
        Save(config);
        return config;
    }

    public void Save(AgentConfig config)
    {
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;
        Directory.CreateDirectory(folder);
#pragma warning disable CA1416 // Windows is OperatingSystem.IsWindows(), unless a test says otherwise
        if (Windows) SecureFolder(folder, ExtraReader);
#pragma warning restore CA1416

        var temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, AgentConfigJson.Default.AgentConfig));
        if (!Windows) RestrictToOwner(temp);
        File.Move(temp, Path, overwrite: true);
    }

    /// <summary>rw------- (root only, as the agent runs on the NAS).</summary>
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Linux only: on Windows (where the tests run) the folder's ACL does this.")]
    private static void RestrictToOwner(string file)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>Who else may read and write the folder, on Windows: a test's own account, so that it can clean up.</summary>
    internal SecurityIdentifier? ExtraReader { get; init; }

    /// <summary>The folder for SYSTEM and the administrators only, nothing inherited (%ProgramData% lets every user read).</summary>
    [SupportedOSPlatform("windows")]
    internal static void SecureFolder(string folder, SecurityIdentifier? extra = null)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        SecurityIdentifier[] owners =
        [
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
            .. extra is null ? Array.Empty<SecurityIdentifier>() : [extra],
        ];
        foreach (var sid in owners)
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(folder).SetAccessControl(security);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentConfig))]
internal sealed partial class AgentConfigJson : JsonSerializerContext;
