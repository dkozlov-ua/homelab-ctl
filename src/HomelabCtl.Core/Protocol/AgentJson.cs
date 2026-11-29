using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using HomelabCtl.Discovery;
using HomelabCtl.Net;

namespace HomelabCtl.Protocol;

/// <summary>A request from an app; JSON in a <see cref="SecureChannel"/> message.</summary>
internal sealed record AgentRequest
{
    /// <summary>What the agent says about itself (<see cref="AgentInfo"/>).</summary>
    public const string Hello = "hello";

    /// <summary>A fresh reading of the device (<see cref="Vitals"/>).</summary>
    public const string Status = "status";

    /// <summary>Turn the device off, restart it or put it to sleep (<see cref="Action"/>).</summary>
    public const string Power = "power";

    /// <summary>
    /// Update the agent to the latest release on GitHub (0.2 and later): it finds, downloads and checks it itself,
    /// and answers with its version (<see cref="AgentResponse.UpdateVersion"/>) before it installs it.
    /// </summary>
    public const string Update = "update";

    public required string Op { get; init; }

    /// <summary>The name of the device that asks, for the agent's log.</summary>
    public string? From { get; init; }

    /// <summary>For <see cref="Power"/>.</summary>
    public PowerAction Action { get; init; }

    /// <summary>For <see cref="Power"/>: close apps even with unsaved work, rather than let them hold up a shutdown nobody is at the device to answer.</summary>
    public bool Force { get; init; }
}

/// <summary>The answer to an <see cref="AgentRequest"/>: what was asked for, or why not.</summary>
internal sealed record AgentResponse
{
    public AgentInfo? Info { get; init; }
    public Vitals? Vitals { get; init; }

    /// <summary>For <see cref="AgentRequest.Power"/> and <see cref="AgentRequest.Update"/>: it goes ahead once the answer is sent.</summary>
    public bool Accepted { get; init; }

    /// <summary>For <see cref="AgentRequest.Update"/>: the version the agent updates to, e.g. "0.3.0".</summary>
    public string? UpdateVersion { get; init; }

    public string? Error { get; init; }
}

/// <summary>
/// The JSON of the agent protocol and the announcements. Serializers generated at build time
/// (<see cref="AgentJsonContext"/>), so that it works in the trimmed builds (the NAS agent, Android) as it does
/// everywhere else; the options are the wire format, the same on every device.
/// </summary>
internal static class AgentJson
{
    public static readonly JsonSerializerOptions Options = new(AgentJsonContext.Default.Options);

    public static JsonTypeInfo<T> Info<T>() => (JsonTypeInfo<T>)Options.GetTypeInfo(typeof(T));

    public static byte[] Write<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Info<T>());

    /// <exception cref="LinkException">It isn't JSON of that type.</exception>
    public static T Read<T>(ReadOnlySpan<byte> json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, Info<T>()) ?? throw new LinkException("Unexpected data on the link");
        }
        catch (JsonException ex)
        {
            throw new LinkException("Unexpected data on the link", ex);
        }
    }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, IgnoreReadOnlyProperties = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentResponse))]
[JsonSerializable(typeof(DiscoveryMessage.Header))]
[JsonSerializable(typeof(DiscoveryMessage.Body))]
internal sealed partial class AgentJsonContext : JsonSerializerContext;
