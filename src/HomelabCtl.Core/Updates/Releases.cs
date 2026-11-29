using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace HomelabCtl.Updates;

/// <summary>A file of a release on GitHub: a setup, the APK or the NAS agent's bundle.</summary>
/// <param name="PageUrl">The release's page, with its notes ("What's new").</param>
/// <param name="Sha256">The file's SHA-256 as GitHub lists it, lowercase hex.</param>
public sealed record ReleaseFile(Version Version, string PageUrl, string Name, Uri Url, long Size, string Sha256);

/// <summary>
/// Updates from the project's GitHub releases, for the apps and the agents alike: the latest release, one of its
/// files, downloaded and checked against the SHA-256 GitHub lists for it. Only this repository's releases count, and
/// nothing is run from here: what does is up to whoever asked (a setup, Android's installer, the NAS's install.sh).
/// </summary>
/// <param name="handler">Talks to GitHub; the real network unless a test says otherwise.</param>
public sealed class Releases(HttpMessageHandler? handler = null, string product = "HomelabCtl", string version = "0")
{
    public const string Repository = "dkozlov-ua/homelab-ctl";

    public const string ProjectUrl = $"https://github.com/{Repository}";

    private static readonly Uri LatestUrl = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private static readonly string DownloadPrefix = $"https://github.com/{Repository}/releases/download/";

    private readonly HttpClient _http = CreateClient(handler, product, version);

    private static HttpClient CreateClient(HttpMessageHandler? handler, string product, string version)
    {
        var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromMinutes(5);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(product, version));
        return http;
    }

    /// <summary>The Windows app's setup of a version, e.g. "HomelabCtl-0.2.0-setup.exe".</summary>
    public static string AppSetup(Version v) => $"HomelabCtl-{v.ToString(3)}-setup.exe";

    public static string AndroidApk(Version v) => $"HomelabCtl-{v.ToString(3)}-android.apk";

    /// <summary>The agent's setup for Windows PCs.</summary>
    public static string AgentSetup(Version v) => $"HomelabCtl-Agent-{v.ToString(3)}-setup.exe";

    /// <summary>The agent's bundle for the QNAP NAS.</summary>
    public static string AgentQnap(Version v) => $"HomelabCtl-Agent-{v.ToString(3)}-qnap-arm64.tar.gz";

    /// <summary>A version as the apps and agents say it, e.g. "0.2.0"; 0.0.0 for one that isn't X.Y.Z.</summary>
    public static Version Parse(string? text) =>
        Version.TryParse(text?.Split('+')[0], out var v) && v.Build >= 0 ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    /// <summary>The latest release's file of that name (by its version).</summary>
    /// <exception cref="IOException">GitHub didn't answer as it should, or the release has no such file.</exception>
    /// <exception cref="HttpRequestException">No connection to GitHub.</exception>
    /// <exception cref="TaskCanceledException">GitHub didn't answer in time.</exception>
    public async Task<ReleaseFile> LatestAsync(Func<Version, string> name, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}");
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
            return Find(json.RootElement, name);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new IOException("GitHub's answer isn't a release", ex);
        }
    }

    internal static ReleaseFile Find(JsonElement release, Func<Version, string> name)
    {
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version) || version.Build < 0)
            throw new IOException($"The latest release has an unexpected tag '{tag}'");
        var page = release.TryGetProperty("html_url", out var url) ? url.GetString() ?? "" : "";

        var wanted = name(version);
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != wanted) continue;

            var download = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (!download.StartsWith(DownloadPrefix, StringComparison.Ordinal))
                throw new IOException($"{wanted} is not on {Repository}'s releases");
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            if (digest is null || !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 7 + 64)
                throw new IOException($"GitHub lists no SHA-256 for {wanted}");

            return new ReleaseFile(version, page, wanted, new Uri(download), asset.GetProperty("size").GetInt64(), digest[7..].ToLowerInvariant());
        }
        throw new IOException($"The release {tag} has no {wanted}");
    }

    /// <summary>
    /// Downloads the file into a folder (emptied first, but for files in use) and checks its SHA-256; returns its
    /// path. A download that doesn't match is deleted and throws. <paramref name="progress"/> gets 0..1.
    /// </summary>
    public async Task<string> DownloadAsync(ReleaseFile file, string folder, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.EnumerateFiles(folder))
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use: a setup still running from here keeps its file.
            }
        }

        var path = Path.Combine(folder, file.Name);
        var partial = path + ".partial";
        using (var response = await _http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            if (!response.IsSuccessStatusCode)
                throw new IOException($"The download failed: {(int)response.StatusCode} {response.ReasonPhrase}");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    hash.AppendData(buffer, 0, read);
                    total += read;
                    if (file.Size > 0) progress?.Report(Math.Min(1, (double)total / file.Size));
                }
            }

            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != file.Sha256)
            {
                File.Delete(partial);
                throw new IOException($"The download of {file.Name} is damaged: its SHA-256 isn't the one GitHub lists");
            }
        }
        File.Move(partial, path, overwrite: true);
        return path;
    }

    /// <summary>Why checking or downloading failed, in a few words for the user.</summary>
    public static string Reason(Exception ex) => ex switch
    {
        TaskCanceledException => "GitHub did not answer in time",
        HttpRequestException { InnerException: { } inner } => inner.Message,
        _ => ex.Message,
    };
}
