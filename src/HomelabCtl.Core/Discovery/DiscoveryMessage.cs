using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using HomelabCtl.Net;
using HomelabCtl.Protocol;

namespace HomelabCtl.Discovery;

public enum DiscoveryKind
{
    /// <summary>An agent tells where it is and what its device is, every few seconds.</summary>
    Announce,

    /// <summary>An app that just started asks the agents to announce themselves at once.</summary>
    Probe,
}

/// <summary>
/// A datagram of discovery (<see cref="IDatagramTransport"/>), readable only with the homelab code: sealed with
/// AES-GCM under <see cref="HomelabCode.DiscoveryKey"/>. An announcement's agent ID and host stay readable, with the
/// code's <see cref="HomelabCode.Fingerprint"/>, so that the apps can tell about an agent that has another code.
/// </summary>
/// <param name="Info">For <see cref="DiscoveryKind.Announce"/>: the agent and its device.</param>
/// <param name="Port">For <see cref="DiscoveryKind.Announce"/>: where the agent takes requests (TCP).</param>
/// <param name="Bye">For <see cref="DiscoveryKind.Announce"/>: the agent is stopping (e.g. the device shuts down): the apps forget it at once.</param>
public sealed record DiscoveryMessage(DiscoveryKind Kind, AgentInfo? Info = null, int Port = 0, bool Bye = false)
{
    private static readonly byte[] Magic = "HLCD\x01"u8.ToArray();
    private const int FingerprintLength = 8;
    private const int NonceLength = 12;
    private const int TagLength = 16;

    /// <summary>A message older than this (by the sender's clock) is ignored: it was played back.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    public static DiscoveryMessage Announce(AgentInfo info, int port, bool bye = false) => new(DiscoveryKind.Announce, info, port, bye);

    public static DiscoveryMessage Probe() => new(DiscoveryKind.Probe);

    internal sealed record Header(string? AgentId, string? Host);

    internal sealed record Body(DiscoveryKind Kind, long SentMs, AgentInfo? Info, int Port, bool Bye);

    public byte[] Seal(byte[] key, byte[] fingerprint, DateTimeOffset now)
    {
        var header = AgentJson.Write(new Header(Info?.AgentId, Info?.Host));
        var body = AgentJson.Write(new Body(Kind, now.ToUnixTimeMilliseconds(), Info, Port, Bye));

        var clear = new byte[Magic.Length + FingerprintLength + 2 + header.Length];
        Magic.CopyTo(clear, 0);
        fingerprint.CopyTo(clear, Magic.Length);
        BinaryPrimitives.WriteUInt16BigEndian(clear.AsSpan(Magic.Length + FingerprintLength), (ushort)header.Length);
        header.CopyTo(clear, Magic.Length + FingerprintLength + 2);

        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var sealedBody = new byte[body.Length + TagLength];
        using (var aes = new AesGcm(key, TagLength))
            aes.Encrypt(nonce, body, sealedBody.AsSpan(0, body.Length), sealedBody.AsSpan(body.Length), clear);
        return [.. clear, .. nonce, .. sealedBody];
    }

    /// <summary>What a datagram says.</summary>
    /// <returns>
    /// The message; or, for an announcement sealed with another code, null with <paramref name="foreign"/> set to who
    /// sent it; or null and null for anything else (not a message, changed, played back, a probe with another code).
    /// </returns>
    public static DiscoveryMessage? Open(byte[] datagram, byte[] key, byte[] fingerprint, DateTimeOffset now, out (string AgentId, string Host)? foreign)
    {
        foreign = null;
        try
        {
            var headerStart = Magic.Length + FingerprintLength + 2;
            if (datagram.Length < headerStart || !datagram.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return null;
            var headerLength = BinaryPrimitives.ReadUInt16BigEndian(datagram.AsSpan(Magic.Length + FingerprintLength));
            var bodyStart = headerStart + headerLength + NonceLength;
            if (datagram.Length < bodyStart + TagLength) return null;
            var header = JsonSerializer.Deserialize(datagram.AsSpan(headerStart, headerLength), AgentJson.Info<Header>());

            if (!datagram.AsSpan(Magic.Length, FingerprintLength).SequenceEqual(fingerprint))
            {
                if (header is { AgentId: { } agentId, Host: { } host }) foreign = (agentId, host);
                return null;
            }

            var body = new byte[datagram.Length - bodyStart - TagLength];
            using (var aes = new AesGcm(key, TagLength))
                aes.Decrypt(datagram.AsSpan(headerStart + headerLength, NonceLength), datagram.AsSpan(bodyStart, body.Length),
                    datagram.AsSpan(datagram.Length - TagLength), body, datagram.AsSpan(0, headerStart + headerLength));
            var opened = JsonSerializer.Deserialize(body, AgentJson.Info<Body>());
            if (opened is null || (now - DateTimeOffset.FromUnixTimeMilliseconds(opened.SentMs)).Duration() > MaxAge) return null;
            if (opened.Kind == DiscoveryKind.Announce && opened.Info is null) return null;
            return new DiscoveryMessage(opened.Kind, opened.Info, opened.Port, opened.Bye);
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException)
        {
            return null;
        }
    }
}
