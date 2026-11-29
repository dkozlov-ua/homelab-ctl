using System.Security.Cryptography;
using System.Text;

namespace HomelabCtl.Net;

/// <summary>
/// The secret the agents and the apps of one homelab share: 16 characters (80 bits) of Crockford's base32, shown as
/// four groups of four, e.g. <c>7KQ2-M9XD-4FTB-R1WE</c>. It seals the agents' announcements and keys every link to an
/// agent (<see cref="SecureChannel"/>), so that nobody else on the network can read a device or turn it off. It never
/// goes over the network.
/// </summary>
/// <remarks>
/// The same format as UPS Tools' sharing code, but its own keys (other salts and labels): a homelab code typed into
/// UPS Tools, or the other way round, opens nothing.
/// </remarks>
public static class HomelabCode
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    public const int Length = 16;

    public static string New()
    {
        var chars = new char[Length];
        for (var i = 0; i < Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return Format(new string(chars))!;
    }

    /// <summary>
    /// The code as typed, made canonical: without spaces and dashes, in upper case, with O read as 0 and I or L as 1;
    /// null when it isn't a code.
    /// </summary>
    public static string? Normalize(string? text)
    {
        if (text is null) return null;
        var code = new StringBuilder(Length);
        foreach (var c in text.ToUpperInvariant())
        {
            if (c is ' ' or '-') continue;
            var digit = c switch { 'O' => '0', 'I' or 'L' => '1', _ => c };
            if (!Alphabet.Contains(digit)) return null;
            code.Append(digit);
        }
        return code.Length == Length ? code.ToString() : null;
    }

    /// <summary>The code in groups of four, e.g. "7KQ2-M9XD-4FTB-R1WE"; null when it isn't a code.</summary>
    public static string? Format(string? text) =>
        Normalize(text) is { } code ? string.Join('-', Enumerable.Range(0, Length / 4).Select(i => code.Substring(i * 4, 4))) : null;

    /// <summary>The 256-bit key of the links to the agents.</summary>
    /// <exception cref="ArgumentException">It isn't a code.</exception>
    public static byte[] Key(string code)
    {
        var normalized = Normalize(code) ?? throw new ArgumentException("Not a homelab code", nameof(code));
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.ASCII.GetBytes(normalized), 32,
            salt: "HomelabCtl code"u8.ToArray(), info: []);
    }

    /// <summary>The key of the announcements (<see cref="Discovery.DiscoveryMessage"/>).</summary>
    public static byte[] DiscoveryKey(string code) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Key(code), 32, salt: [], info: "HomelabCtl discovery v1"u8.ToArray());

    /// <summary>
    /// Tells announcements sealed with this code from those with another, without giving the code away: 8 bytes of a
    /// keyed hash, so trying codes against it is as hard as against the links.
    /// </summary>
    public static byte[] Fingerprint(string code) => HMACSHA256.HashData(Key(code), "HomelabCtl fingerprint"u8)[..8];
}
