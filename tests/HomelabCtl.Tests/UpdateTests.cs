using System.Net;
using System.Text;
using HomelabCtl.Tests.Support;
using HomelabCtl.Updates;

namespace HomelabCtl.Tests;

public sealed class ReleasesTests
{
    private readonly FakeGitHub _github = new();
    private readonly Releases _releases;

    public ReleasesTests() => _releases = new Releases(_github, "HomelabCtl-Test", "0.2.0");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Files_and_versions_are_named_as_the_release_names_them()
    {
        var v = new Version(0, 3, 0);
        Assert.Equal("HomelabCtl-0.3.0-setup.exe", Releases.AppSetup(v));
        Assert.Equal("HomelabCtl-0.3.0-android.apk", Releases.AndroidApk(v));
        Assert.Equal("HomelabCtl-Agent-0.3.0-setup.exe", Releases.AgentSetup(v));
        Assert.Equal("HomelabCtl-Agent-0.3.0-qnap-arm64.tar.gz", Releases.AgentQnap(v));
        Assert.Equal(new Version(0, 2, 1), Releases.Parse("0.2.1"));
        Assert.Equal(new Version(0, 2, 1), Releases.Parse("0.2.1.0"));
        Assert.Equal(new Version(1, 0, 0), Releases.Parse("1.0.0+abc123"));
        Assert.Equal(new Version(0, 0, 0), Releases.Parse("0.2"));
        Assert.Equal(new Version(0, 0, 0), Releases.Parse("soon"));
        Assert.Equal(new Version(0, 0, 0), Releases.Parse(null));
        Assert.Equal("https://github.com/dkozlov-ua/homelab-ctl", Releases.ProjectUrl);
    }

    [Fact]
    public async Task The_latest_release_gives_the_file_asked_for_with_its_sha256()
    {
        _github.Publish("v0.3.0", ("HomelabCtl-0.3.0-setup.exe", [1, 2, 3]), ("HomelabCtl-0.3.0-android.apk", [4, 5]));

        var file = await _releases.LatestAsync(Releases.AndroidApk, Ct);

        Assert.Equal(new Version(0, 3, 0), file.Version);
        Assert.Equal("HomelabCtl-0.3.0-android.apk", file.Name);
        Assert.Equal($"{FakeGitHub.Download}v0.3.0/HomelabCtl-0.3.0-android.apk", file.Url.ToString());
        Assert.Equal(2, file.Size);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData([4, 5])), file.Sha256);
        Assert.Equal("https://github.com/dkozlov-ua/homelab-ctl/releases/tag/v0.3.0", file.PageUrl);
        var request = Assert.Single(_github.Requests);
        Assert.Equal("HomelabCtl-Test/0.2.0", request.Headers.UserAgent.ToString());
        Assert.Equal("application/vnd.github+json", Assert.Single(request.Headers.Accept).MediaType);
    }

    [Theory]
    [InlineData("""{ "tag_name": "v0.3.0", "assets": [] }""", "The release v0.3.0 has no HomelabCtl-0.3.0-setup.exe")]
    [InlineData("""{ "tag_name": "nightly", "assets": [] }""", "The latest release has an unexpected tag 'nightly'")]
    [InlineData("""{ "tag_name": "v0.3", "assets": [] }""", "The latest release has an unexpected tag 'v0.3'")]
    [InlineData("""{ "tag_name": null, "assets": [] }""", "The latest release has an unexpected tag ''")]
    [InlineData("""{ "tag_name": "v0.3.0", "assets": [ { "name": "HomelabCtl-0.3.0-setup.exe", "browser_download_url": "https://example.com/x.exe", "size": 1, "digest": "sha256:00" } ] }""",
        "HomelabCtl-0.3.0-setup.exe is not on dkozlov-ua/homelab-ctl's releases")]
    [InlineData("""{ "tag_name": "v0.3.0", "assets": [ { "name": "HomelabCtl-0.3.0-setup.exe", "browser_download_url": null, "size": 1 } ] }""",
        "HomelabCtl-0.3.0-setup.exe is not on dkozlov-ua/homelab-ctl's releases")]
    [InlineData("""{ "tag_name": "v0.3.0", "assets": [ { "name": "HomelabCtl-0.3.0-setup.exe", "browser_download_url": "https://github.com/dkozlov-ua/homelab-ctl/releases/download/v0.3.0/HomelabCtl-0.3.0-setup.exe", "size": 1 } ] }""",
        "GitHub lists no SHA-256 for HomelabCtl-0.3.0-setup.exe")]
    [InlineData("""{ "tag_name": "v0.3.0", "assets": [ { "name": "HomelabCtl-0.3.0-setup.exe", "browser_download_url": "https://github.com/dkozlov-ua/homelab-ctl/releases/download/v0.3.0/HomelabCtl-0.3.0-setup.exe", "size": 1, "digest": "md5:0000" } ] }""",
        "GitHub lists no SHA-256 for HomelabCtl-0.3.0-setup.exe")]
    [InlineData("""{ "tag_name": "v0.3.0", "assets": [ { "name": "HomelabCtl-0.3.0-setup.exe", "browser_download_url": "https://github.com/dkozlov-ua/homelab-ctl/releases/download/v0.3.0/HomelabCtl-0.3.0-setup.exe", "size": 1, "digest": "sha256:00" } ] }""",
        "GitHub lists no SHA-256 for HomelabCtl-0.3.0-setup.exe")]
    [InlineData("""{ "message": "Not Found" }""", "GitHub's answer isn't a release")]
    [InlineData("""[ 1 ]""", "GitHub's answer isn't a release")]
    [InlineData("""{ "tag_name": 3 }""", "GitHub's answer isn't a release")]
    [InlineData("""not json""", "GitHub's answer isn't a release")]
    public async Task A_release_without_a_proper_file_is_an_error(string json, string message)
    {
        _github.Latest = json;
        var ex = await Assert.ThrowsAsync<IOException>(() => _releases.LatestAsync(Releases.AppSetup, Ct));
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task A_release_without_a_page_still_counts_and_GitHub_failing_says_how()
    {
        var digest = new string('A', 64);
        _github.Latest = $$"""{ "tag_name": "V1.0.0", "html_url": null, "assets": [ { "name": "x", "size": 0 }, { "name": "HomelabCtl-1.0.0-setup.exe", "browser_download_url": "{{FakeGitHub.Download}}v1.0.0/HomelabCtl-1.0.0-setup.exe", "size": 9, "digest": "sha256:{{digest}}" } ] }""";
        var file = await _releases.LatestAsync(Releases.AppSetup, Ct);
        Assert.Equal(("", new string('a', 64)), (file.PageUrl, file.Sha256));
        _github.Latest = """{ "tag_name": "v1.0.0", "assets": [] }""";
        Assert.Equal("The release v1.0.0 has no HomelabCtl-1.0.0-setup.exe",
            (await Assert.ThrowsAsync<IOException>(() => _releases.LatestAsync(Releases.AppSetup, Ct))).Message);

        _github.LatestStatus = HttpStatusCode.Forbidden;
        Assert.Equal("GitHub answered 403 Forbidden", (await Assert.ThrowsAsync<IOException>(() => _releases.LatestAsync(Releases.AppSetup, Ct))).Message);

        _github.Failure = new HttpRequestException("No route", new IOException("No such host is known."));
        await Assert.ThrowsAsync<HttpRequestException>(() => _releases.LatestAsync(Releases.AppSetup, Ct));

        // The real network, as the apps and agents make it (nothing is sent: no request is made).
        Assert.NotNull(new Releases());
    }

    [Fact]
    public async Task A_download_is_checked_against_its_sha256_and_reports_its_progress()
    {
        using var folder = Sample.Folder();
        var content = Encoding.UTF8.GetBytes(new string('x', 200_000));
        _github.Publish("v0.3.0", ("HomelabCtl-0.3.0-setup.exe", content));
        File.WriteAllText(folder.File("HomelabCtl-0.2.0-setup.exe"), "an earlier download");
        var file = await _releases.LatestAsync(Releases.AppSetup, Ct);

        var reports = new List<double>();
        var path = await _releases.DownloadAsync(file, folder.Path, new Reporter(reports.Add), Ct);

        Assert.Equal(folder.File("HomelabCtl-0.3.0-setup.exe"), path);
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(folder.Path)); // the earlier one went
        Assert.NotEmpty(reports);
        Assert.Equal(1, reports[^1]);
        Assert.Equal(reports.Order(), reports);

        // A file in use stays (a setup still writing its log); no size given: no progress, but the download is fine.
        using (File.Open(folder.File("setup.log"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.Equal(path, await _releases.DownloadAsync(file, folder.Path, null, Ct));
            Assert.True(File.Exists(folder.File("setup.log")));
        }
        reports.Clear();
        Assert.Equal(path, await _releases.DownloadAsync(file with { Size = 0 }, folder.Path, new Reporter(reports.Add), Ct));
        Assert.Empty(reports);
        Assert.Equal(path, await _releases.DownloadAsync(file, folder.Path, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_damaged_or_missing_download_is_an_error_and_leaves_nothing()
    {
        using var folder = Sample.Folder();
        _github.Publish("v0.3.0", ("HomelabCtl-0.3.0-setup.exe", [1, 2, 3]));
        var file = await _releases.LatestAsync(Releases.AppSetup, Ct);

        _github.Files[file.Url.ToString()] = [1, 2, 4];
        var damaged = await Assert.ThrowsAsync<IOException>(() => _releases.DownloadAsync(file, folder.Path, null, Ct));
        Assert.Equal("The download of HomelabCtl-0.3.0-setup.exe is damaged: its SHA-256 isn't the one GitHub lists", damaged.Message);
        Assert.Empty(Directory.GetFiles(folder.Path));

        _github.Files.Clear();
        var missing = await Assert.ThrowsAsync<IOException>(() => _releases.DownloadAsync(file, folder.Path, null, Ct));
        Assert.Equal("The download failed: 404 Not Found", missing.Message);
    }

    [Fact]
    public void Failures_are_said_in_a_few_words()
    {
        Assert.Equal("GitHub did not answer in time", Releases.Reason(new TaskCanceledException()));
        Assert.Equal("No such host is known.", Releases.Reason(new HttpRequestException("x", new IOException("No such host is known."))));
        Assert.Equal("Bad gateway", Releases.Reason(new HttpRequestException("Bad gateway")));
        Assert.Equal("GitHub answered 500", Releases.Reason(new IOException("GitHub answered 500")));
    }

    private sealed class Reporter(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
