using System.Net;
using System.Security.Cryptography;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>The Windows updater's logic (Support/AppUpdates.cs): versions, choosing a release from the GitHub API's
/// answer, and the download's checks. No network: sample JSON and a fake HTTP handler.</summary>
public class AppUpdateTests
{
    private static AppVersion V(string s) => AppVersion.Parse(s)!.Value;

    // Shaped like GET /repos/yourShika/songless/releases: iPhone releases (an .ipa only), Windows ones (tag
    // "windows-v…" or "v…"), a draft, a prerelease, an asset still uploading, and one on a foreign URL.
    private const string Sample = """
    [
      { "tag_name": "v1.2.1", "name": "Songless 1.2.1", "draft": false, "prerelease": false, "body": "iPhone",
        "assets": [ { "name": "Songless.ipa", "size": 5005959, "state": "uploaded",
          "digest": "sha256:ea4d0d8cbda3ab9a7a1a9be3274416c44024d5f4e2adacb49e1fe2b9ecec512e",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/v1.2.1/Songless.ipa" } ] },
      { "tag_name": "windows-v1.3.0", "name": "", "draft": false, "prerelease": false, "body": "## New\r\n- **EQ** presets\r\n- See [the notes](https://example.com)",
        "assets": [
          { "name": "Songless-1.3.0-x64.msi", "size": 48041057, "state": "uploaded",
            "digest": "sha256:3178DE08A043D699F135FCEB0B3D899D2F081F1A77FBE8CB9369E42E42D04D66",
            "browser_download_url": "https://github.com/yourShika/songless/releases/download/windows-v1.3.0/Songless-1.3.0-x64.msi" },
          { "name": "Songless-1.3.0-arm64.msi", "size": 47000000, "state": "uploaded",
            "browser_download_url": "https://github.com/yourShika/songless/releases/download/windows-v1.3.0/Songless-1.3.0-arm64.msi" } ] },
      { "tag_name": "v1.4.0", "name": "Songless 1.4.0 beta", "draft": false, "prerelease": true, "body": "",
        "assets": [ { "name": "Songless-1.4.0-x64.msi", "size": 100, "state": "uploaded",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/v1.4.0/Songless-1.4.0-x64.msi" } ] },
      { "tag_name": "windows-v9.0.0", "name": "Draft", "draft": true, "prerelease": false, "body": "",
        "assets": [ { "name": "Songless-9.0.0-x64.msi", "size": 100, "state": "uploaded",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/windows-v9.0.0/Songless-9.0.0-x64.msi" } ] },
      { "tag_name": "windows-v8.0.0", "name": "Uploading", "draft": false, "prerelease": false, "body": "",
        "assets": [ { "name": "Songless-8.0.0-x64.msi", "size": 100, "state": "starter",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/windows-v8.0.0/Songless-8.0.0-x64.msi" } ] },
      { "tag_name": "windows-v7.0.0", "name": "Elsewhere", "draft": false, "prerelease": false, "body": "",
        "assets": [ { "name": "Songless-7.0.0-x64.msi", "size": 100, "state": "uploaded",
          "browser_download_url": "https://github.com/someone/else/releases/download/windows-v7.0.0/Songless-7.0.0-x64.msi" } ] },
      { "tag_name": "windows-v1.0.0", "name": "Songless for Windows 1.0.0", "draft": false, "prerelease": false, "body": "First",
        "assets": [ { "name": "Songless-1.0.0-x64.msi", "size": 48041057, "state": "uploaded",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/windows-v1.0.0/Songless-1.0.0-x64.msi" } ] }
    ]
    """;

    [Theory]
    [InlineData("1.2.0", 1, 2, 0)]
    [InlineData("v1.2", 1, 2, 0)]
    [InlineData("1.10.3", 1, 10, 3)]
    [InlineData("1.2.3.4", 1, 2, 3)]
    public void ParsesVersions(string text, int major, int minor, int build) =>
        Assert.Equal(new AppVersion(major, minor, build), AppVersion.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.x.0")]
    [InlineData("1.2.0-beta")]
    [InlineData("windows-v1.2.0")]
    [InlineData("1..2")]
    [InlineData("-1.2.0")]
    public void RejectsOtherVersions(string text) => Assert.Null(AppVersion.Parse(text));

    [Fact]
    public void ComparesNumericallyAndIgnoresTheFourthField()
    {
        Assert.True(V("1.10.0") > V("1.9.9"));
        Assert.True(V("2.0") > V("1.99.99"));
        Assert.True(V("1.2.1") > V("1.2"));
        Assert.Equal(V("1.2.0"), V("1.2.0.7"));
        Assert.Equal(V("1.1.0"), AppVersion.From(new Version(1, 1, 0, 0)));
        Assert.Equal(V("1.1.0"), AppVersion.From(new Version(1, 1)));
        Assert.Equal("1.10.03", V("1.10.3").ToString());
        Assert.Equal("1.35.00", V("1.35.00").ToString());
    }

    [Fact]
    public void ComparesTheXXxXXSchemeNumberByNumber()
    {
        // x.xx.xx = major . features . fixes; the feature number can pass 99 (and MSI's 255: build-msi.ps1 maps it).
        Assert.Equal(new AppVersion(1, 35, 0), V("1.35.00"));
        Assert.Equal(new AppVersion(1, 135, 7), V("1.135.07"));
        Assert.True(V("1.35.01") > V("1.35.00"));
        Assert.True(V("1.36.00") > V("1.35.99"));
        Assert.True(V("1.135.07") > V("1.35.01"));
        Assert.True(V("1.300.00") > V("1.255.99"));
        Assert.True(V("2.00.00") > V("1.999.99"));
        // The MSIs before this scheme were named 1.1.0, 1.2.0 and 1.35.0.
        Assert.True(V("1.35.01") > V("1.35.0"));
        Assert.Equal(V("1.35.0"), V("1.35.00"));
    }

    [Fact]
    public void ReadsTheVersionFromTheInstallersName()
    {
        Assert.Equal(V("1.2.0"), AppUpdates.InstallerVersion("Songless-1.2.0-x64.msi"));
        Assert.Equal(V("1.2.0"), AppUpdates.InstallerVersion("Songless-1.2-x64.msi"));
        Assert.Null(AppUpdates.InstallerVersion("Songless-1.2.0-arm64.msi"));
        Assert.Equal(V("1.2.0"), AppUpdates.InstallerVersion("Songless-1.2.0-arm64.msi", "arm64"));
        Assert.Null(AppUpdates.InstallerVersion("Songless.ipa"));
        Assert.Null(AppUpdates.InstallerVersion("Songless-1.2.0-x64.msi.sha256"));
        Assert.Null(AppUpdates.InstallerVersion("../Songless-1.2.0-x64.msi"));
        Assert.Null(AppUpdates.InstallerVersion("Other-1.2.0-x64.msi"));
        Assert.Equal("Songless-1.03.00-x64.msi", AppUpdates.InstallerFileName(V("1.3")));
        // As build-msi.ps1 names it.
        Assert.Equal(V("1.35.0"), AppUpdates.InstallerVersion("Songless-1.35.00-x64.msi"));
        Assert.Equal(V("1.135.7"), AppUpdates.InstallerVersion("Songless-1.135.07-x64.msi"));
        Assert.Equal("Songless-1.35.00-x64.msi", AppUpdates.InstallerFileName(V("1.35.00")));
        Assert.Equal("Songless-1.135.07-x64.msi", AppUpdates.InstallerFileName(V("1.135.07")));
    }

    // The tag convention (docs/maintainers.md#releasing): windows-v<x.xx.xx> for Windows, ios-v<x.xx.xx> for the iPhone,
    // both in the same repository.
    private const string TaggedSample = """
    [
      { "tag_name": "ios-v1.67.00", "name": "Songless for iPhone 1.67.00", "draft": false, "prerelease": false, "body": "",
        "assets": [ { "name": "Songless.ipa", "size": 5005959, "state": "uploaded",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/ios-v1.67.00/Songless.ipa" } ] },
      { "tag_name": "ios-v1.68.00", "name": "An MSI attached to an iPhone release by mistake", "draft": false, "prerelease": false, "body": "",
        "assets": [ { "name": "Songless-1.68.00-x64.msi", "size": 100, "state": "uploaded",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/ios-v1.68.00/Songless-1.68.00-x64.msi" } ] },
      { "tag_name": "windows-v1.135.07", "name": "Songless for Windows 1.135.07", "draft": false, "prerelease": true, "body": "",
        "assets": [ { "name": "Songless-1.135.07-x64.msi", "size": 100, "state": "uploaded",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/windows-v1.135.07/Songless-1.135.07-x64.msi" } ] },
      { "tag_name": "windows-v1.35.01", "name": "Songless for Windows 1.35.01", "draft": false, "prerelease": false, "body": "",
        "assets": [ { "name": "Songless-1.35.01-x64.msi", "size": 100, "state": "uploaded",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/windows-v1.35.01/Songless-1.35.01-x64.msi" } ] },
      { "tag_name": "windows-v1.35.00", "name": "Songless for Windows 1.35.00", "draft": false, "prerelease": false, "body": "",
        "assets": [ { "name": "Songless-1.35.00-x64.msi", "size": 100, "state": "uploaded",
          "browser_download_url": "https://github.com/yourShika/songless/releases/download/windows-v1.35.00/Songless-1.35.00-x64.msi" } ] }
    ]
    """;

    [Fact]
    public void ReadsWindowsTagsAndIgnoresTheIPhonesOnes()
    {
        var releases = AppUpdates.ParseReleases(TaggedSample);
        Assert.Equal(["windows-v1.135.07", "windows-v1.35.01", "windows-v1.35.00"], releases.Select(r => r.Tag));
        Assert.Equal([V("1.135.07"), V("1.35.01"), V("1.35.00")], releases.Select(r => r.Version));
        Assert.True(AppUpdates.IsOtherAppsTag("ios-v1.67.00"));
        Assert.True(AppUpdates.IsOtherAppsTag("IOS-v1.67.00"));
        Assert.False(AppUpdates.IsOtherAppsTag("windows-v1.35.00"));
        Assert.False(AppUpdates.IsOtherAppsTag("v1.2.0"));
        Assert.False(AppUpdates.IsOtherAppsTag(null));
        // This is 1.35.00 (ProductInfo.Version's form): 1.35.01 is offered, the 1.135.07 prerelease only when asked for,
        // the iPhone's 1.68.00 never.
        var current = V("1.35.00");
        Assert.Equal("windows-v1.35.01", AppUpdates.Newest(releases, current, includePrereleases: false)?.Tag);
        Assert.Equal("windows-v1.135.07", AppUpdates.Newest(releases, current, includePrereleases: true)?.Tag);
        Assert.Null(AppUpdates.Newest(releases, V("1.135.07"), includePrereleases: true));
        Assert.Equal("1.35.01", AppUpdates.Newest(releases, current, includePrereleases: false)?.Version.ToString());
    }

    [Fact]
    public void KeepsOnlyReleasesWithAnInstallerFromThisRepository()
    {
        var releases = AppUpdates.ParseReleases(Sample);
        Assert.Equal(["windows-v1.3.0", "v1.4.0", "windows-v1.0.0"], releases.Select(r => r.Tag));
        var r130 = releases[0];
        Assert.Equal(V("1.3.0"), r130.Version);
        Assert.Equal("windows-v1.3.0", r130.Title); // no name: the tag
        Assert.Equal("Songless-1.3.0-x64.msi", r130.Asset.Name);
        Assert.Equal(48041057, r130.Asset.Size);
        Assert.Equal("3178de08a043d699f135fceb0b3d899d2f081f1a77fbe8cb9369e42e42d04d66", r130.Asset.Sha256);
        Assert.Null(releases[2].Asset.Sha256);
        Assert.True(releases[1].Prerelease);
    }

    [Fact]
    public void PicksTheNewestNewerRelease()
    {
        var releases = AppUpdates.ParseReleases(Sample);
        Assert.Equal(V("1.3.0"), AppUpdates.Newest(releases, V("1.1.0"), includePrereleases: false)?.Version);
        Assert.Equal(V("1.4.0"), AppUpdates.Newest(releases, V("1.1.0"), includePrereleases: true)?.Version);
        Assert.Null(AppUpdates.Newest(releases, V("1.3.0"), includePrereleases: false));
        Assert.Null(AppUpdates.Newest(releases, V("2.0.0"), includePrereleases: true));
        // Order in the answer doesn't matter (GitHub sorts by date, not version).
        Assert.Equal(V("1.3.0"), AppUpdates.Newest(releases.Reverse(), V("1.0.0"), false)?.Version);
        Assert.Null(AppUpdates.Newest(AppUpdates.ParseReleases("[]"), V("1.0.0"), true));
    }

    [Fact]
    public void UpdateInstallsTheNewestReleaseNotTheRememberedOne()
    {
        // Remembered 1.0.0 from an earlier check; 1.3.0 came out since (BUG-16).
        var releases = AppUpdates.ParseReleases(Sample);
        var remembered = releases.First(r => r.Version == V("1.0.0"));
        Assert.Equal(V("1.3.0"), AppUpdates.ToInstall(remembered, releases, V("0.9.0"), includePrereleases: false)?.Version);
        // The check right before failed: the remembered release.
        Assert.Same(remembered, AppUpdates.ToInstall(remembered, null, V("0.9.0"), includePrereleases: false));
        // Nothing newer any more (withdrawn): nothing to install.
        Assert.Null(AppUpdates.ToInstall(remembered, AppUpdates.ParseReleases("[]"), V("0.9.0"), includePrereleases: false));
    }

    [Fact]
    public void RefusesAnswersThatArentAList()
    {
        Assert.Throws<UpdateException>(() => AppUpdates.ParseReleases("""{ "message": "API rate limit exceeded" }"""));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => AppUpdates.ParseReleases("<html>"));
    }

    [Fact]
    public void ChecksAtMostEverySixHours()
    {
        var now = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        Assert.True(AppUpdates.IsDue(null, now));
        Assert.False(AppUpdates.IsDue(now.AddHours(-5.9), now));
        Assert.True(AppUpdates.IsDue(now.AddHours(-6), now));
        Assert.True(AppUpdates.IsDue(now.AddDays(2), now)); // the clock went back
    }

    [Theory]
    [InlineData("https://github.com/yourShika/songless/releases/download/windows-v1.2.0/Songless-1.2.0-x64.msi", true)]
    [InlineData("https://github.com/yourshika/Songless/releases/download/v1.2.0/Songless-1.2.0-x64.msi", true)]
    [InlineData("http://github.com/yourShika/songless/releases/download/v1.2.0/Songless-1.2.0-x64.msi", false)]
    [InlineData("https://github.com:8443/yourShika/songless/releases/download/v1.2.0/Songless-1.2.0-x64.msi", false)]
    [InlineData("https://evil.com/yourShika/songless/releases/download/v1.2.0/Songless-1.2.0-x64.msi", false)]
    [InlineData("https://github.com.evil.com/yourShika/songless/releases/download/v1.2.0/Songless-1.2.0-x64.msi", false)]
    [InlineData("https://github.com/someone/songless/releases/download/v1.2.0/Songless-1.2.0-x64.msi", false)]
    [InlineData("https://github.com/yourShika/songless/archive/v1.2.0/Songless-1.2.0-x64.msi", false)]
    [InlineData("https://github.com/yourShika/songless/releases/download/v1.2.0/Other.msi", false)]
    [InlineData("https://github.com/yourShika/songless/releases/download/v1.2.0/Songless-1.2.0-x64.msi?x=1", false)]
    public void TrustsOnlyThisRepositorysReleaseAssets(string url, bool trusted) =>
        Assert.Equal(trusted, AppUpdates.IsReleaseAssetUrl(new Uri(url), "Songless-1.2.0-x64.msi"));

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/1/2", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-2e65be/1", true)]
    [InlineData("https://github.com/yourShika/songless/releases/download/v1/x", true)]
    [InlineData("http://release-assets.githubusercontent.com/x", false)]
    [InlineData("https://githubusercontent.com.evil.com/x", false)]
    [InlineData("https://raw.githubusercontent.com/x", false)]
    public void FollowsRedirectsOnlyToGitHubsDownloadHosts(string url, bool trusted) =>
        Assert.Equal(trusted, AppUpdates.IsDownloadHost(new Uri(url)));

    [Fact]
    public void ReadsSha256Digests()
    {
        Assert.Equal(new string('a', 64), AppUpdates.Sha256("sha256:" + new string('A', 64)));
        Assert.Null(AppUpdates.Sha256(null));
        Assert.Null(AppUpdates.Sha256("sha512:" + new string('a', 128)));
        Assert.Null(AppUpdates.Sha256("sha256:abc"));
        Assert.Null(AppUpdates.Sha256("sha256:" + new string('g', 64)));
        var hash = SHA256.HashData("hello"u8);
        Assert.True(AppUpdates.DigestMatches(Convert.ToHexString(hash), hash));
        Assert.False(AppUpdates.DigestMatches(new string('0', 64), hash));
    }

    [Fact]
    public void TurnsReleaseNotesIntoPlainText()
    {
        var notes = AppUpdates.PlainNotes("## New\r\n\r\n\r\n- **EQ** presets\r\n  * `code` and [a link](https://example.com)\n# Fixes\nPlain line");
        Assert.Equal("New\n\n• EQ presets\n  • code and a link\nFixes\nPlain line", notes);
        Assert.Equal("", AppUpdates.PlainNotes("  \r\n"));
        Assert.Equal("Has Check for Updates, 2 * 3 = 6", AppUpdates.PlainNotes("Has *Check for Updates*, 2 * 3 = 6"));
    }

    // MARK: Download

    private static readonly byte[] Payload = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();
    private static readonly Uri AssetUrl = new("https://github.com/yourShika/songless/releases/download/windows-v1.3.0/Songless-1.3.0-x64.msi");

    private static UpdateAsset Asset(string? sha256 = "", long? size = null) =>
        new("Songless-1.3.0-x64.msi", size ?? Payload.Length, AssetUrl,
            sha256 == "" ? Convert.ToHexStringLower(SHA256.HashData(Payload)) : sha256);

    /// <summary>Answers like GitHub: the asset URL redirects (here: says it ended at <paramref name="finalUrl"/>).</summary>
    private sealed class FakeDownloads(byte[] body, string finalUrl = "https://release-assets.githubusercontent.com/github-production-release-asset/1/2", HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.StartsWith("Songless-Windows/", request.Headers.UserAgent.ToString());
            request.RequestUri = new Uri(finalUrl);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body), RequestMessage = request });
        }
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "songless-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task DownloadsAndChecksTheInstaller()
    {
        var dir = TempDir();
        try
        {
            var handler = new FakeDownloads(Payload);
            using var http = new HttpClient(handler);
            var progress = new List<double>();
            var path = await AppUpdates.DownloadAsync(http, Asset(), dir, new SyncProgress(progress.Add));
            Assert.Equal(Path.Combine(dir, "Songless-1.3.0-x64.msi"), path);
            Assert.Equal(Payload, await File.ReadAllBytesAsync(path));
            Assert.Equal(1.0, progress[^1]);
            Assert.True(AppUpdates.VerifyFile(path, Asset()));
            Assert.False(File.Exists(path + ".part"));
            // Already there and checked: not downloaded again.
            await AppUpdates.DownloadAsync(http, Asset(), dir);
            Assert.Equal(1, handler.Requests);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task WithoutADigestChecksTheSizeOnly()
    {
        var dir = TempDir();
        try
        {
            using var http = new HttpClient(new FakeDownloads(Payload));
            var path = await AppUpdates.DownloadAsync(http, Asset(sha256: null), dir);
            Assert.True(File.Exists(path));
            using var shorter = new HttpClient(new FakeDownloads(Payload[..1000]));
            Assert.False(AppUpdates.VerifyFile(path, Asset(sha256: null, size: 1000)));
            File.Delete(path);
            await Assert.ThrowsAsync<UpdateException>(() => AppUpdates.DownloadAsync(shorter, Asset(sha256: null), dir));
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RefusesAFileThatDoesntMatchItsDigest()
    {
        var dir = TempDir();
        try
        {
            var tampered = (byte[])Payload.Clone();
            tampered[1234] ^= 0xFF;
            using var http = new HttpClient(new FakeDownloads(tampered));
            var e = await Assert.ThrowsAsync<UpdateException>(() => AppUpdates.DownloadAsync(http, Asset(), dir));
            Assert.Contains("checksum", e.Message);
            Assert.Empty(Directory.GetFiles(dir)); // nothing left to run
            // A file already there that doesn't match is replaced, not used.
            await File.WriteAllBytesAsync(Path.Combine(dir, "Songless-1.3.0-x64.msi"), tampered);
            Assert.False(AppUpdates.VerifyFile(Path.Combine(dir, "Songless-1.3.0-x64.msi"), Asset()));
            using var good = new HttpClient(new FakeDownloads(Payload));
            var path = await AppUpdates.DownloadAsync(good, Asset(), dir);
            Assert.Equal(Payload, await File.ReadAllBytesAsync(path));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RefusesOtherAddressesAndRedirects()
    {
        var dir = TempDir();
        try
        {
            using var redirected = new HttpClient(new FakeDownloads(Payload, "https://example.com/Songless-1.3.0-x64.msi"));
            await Assert.ThrowsAsync<UpdateException>(() => AppUpdates.DownloadAsync(redirected, Asset(), dir));
            using var http = new HttpClient(new FakeDownloads(Payload));
            var foreign = Asset() with { DownloadUrl = new Uri("https://github.com/someone/else/releases/download/v1/Songless-1.3.0-x64.msi") };
            await Assert.ThrowsAsync<UpdateException>(() => AppUpdates.DownloadAsync(http, foreign, dir));
            var renamed = Asset() with { Name = "Setup.exe" };
            await Assert.ThrowsAsync<UpdateException>(() => AppUpdates.DownloadAsync(http, renamed, dir));
            using var missing = new HttpClient(new FakeDownloads([], status: HttpStatusCode.NotFound));
            await Assert.ThrowsAsync<UpdateException>(() => AppUpdates.DownloadAsync(missing, Asset(), dir));
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ReadsAFeedFromAFileForTests()
    {
        var dir = TempDir();
        try
        {
            var file = Path.Combine(dir, "releases.json");
            await File.WriteAllTextAsync(file, Sample);
            using var http = new HttpClient(new FakeDownloads([]));
            var releases = await AppUpdates.FetchAsync(http, new Uri(file));
            Assert.Equal(3, releases.Count);
            await Assert.ThrowsAsync<UpdateException>(() => AppUpdates.FetchAsync(http, new Uri("http://api.github.com/repos/x/y/releases")));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>GitHub's pages: the iPhone's releases first, the Windows one wherever it is.</summary>
    private sealed class FakePages(params string[] pages) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.Query);
            var body = Asked.Count <= pages.Length ? pages[Asked.Count - 1] : "[]";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body), RequestMessage = request });
        }
    }

    private static string IPhoneReleases(int count) =>
        $"[{string.Join(",", Enumerable.Range(0, count).Select(i => $$"""{"tag_name":"v1.2.{{i}}","draft":false,"prerelease":false,"body":"","assets":[]}"""))}]";

    [Fact]
    public async Task PagesOnUntilAWindowsReleaseIsFound()
    {
        var pages = new FakePages(IPhoneReleases(100), IPhoneReleases(100), Sample, IPhoneReleases(100));
        using var http = new HttpClient(pages);
        Assert.NotEmpty(await AppUpdates.FetchAsync(http, AppUpdates.ReleasesUrl));
        Assert.Equal(["?per_page=100", "?per_page=100&page=2", "?per_page=100&page=3"], pages.Asked);
    }

    /// <summary>The whole list without a Windows release says nothing about this version: an error, not "up to date".</summary>
    [Fact]
    public async Task NoWindowsReleaseIsAnError()
    {
        var few = new FakePages(IPhoneReleases(100), IPhoneReleases(3));
        using var http = new HttpClient(few);
        await Assert.ThrowsAsync<UpdateException>(() => AppUpdates.FetchAsync(http, AppUpdates.ReleasesUrl));
        Assert.Equal(2, few.Asked.Count);
        var endless = new FakePages([.. Enumerable.Repeat(IPhoneReleases(100), 30)]);
        using var http2 = new HttpClient(endless);
        await Assert.ThrowsAsync<UpdateException>(() => AppUpdates.FetchAsync(http2, AppUpdates.ReleasesUrl));
        Assert.Equal(10, endless.Asked.Count);
    }

    [Theory]
    [InlineData(null, null, AppUpdates.InstallOutcome.None)]
    [InlineData("1.4.1", 0, AppUpdates.InstallOutcome.Installed)]
    [InlineData("1.4.0", 1603, AppUpdates.InstallOutcome.Installed)]
    [InlineData("1.4.2", 1603, AppUpdates.InstallOutcome.Failed)]
    [InlineData("1.4.2", null, AppUpdates.InstallOutcome.Failed)]
    [InlineData("1.4.2", 1602, AppUpdates.InstallOutcome.Cancelled)]
    public void TheNextLaunchKnowsHowTheInstallWent(string? target, int? status, AppUpdates.InstallOutcome outcome) =>
        Assert.Equal(outcome, AppUpdates.Outcome(target, AppVersion.Parse("1.4.1")!.Value, status));

    [Fact]
    public void ReadsTheInstallersStatusInAnyLanguage()
    {
        Assert.Equal(1603, AppUpdates.InstallerStatus("Action start 20:01:02: InstallFiles.\r\nMSI (s) (A4:B0) [20:01:09:120]: Product: Songless -- Installation failed.\r\n\r\nMSI (s) (A4:B0) [20:01:09:121]: Das Produkt wurde durch Windows Installer installiert. Produktname: Songless. Produktversion: 1.4.2. Installation erfolgreich oder Fehlerstatus: 1603.\r\n\r\n"));
        Assert.Equal(1602, AppUpdates.InstallerStatus("MSI (c) (10:24) [20:01:09:121]: Windows Installer installed the product. Installation success or error status: 1602.\r\nMSI (c) (10:24) [20:01:09:130]: MainEngineThread is returning 1602\r\n"));
        Assert.Equal(0, AppUpdates.InstallerStatus("MSI (s) (A4:B0) [20:01:09:121]: MainEngineThread is returning 1603\nMSI (s) (A4:B0) [20:02:09:121]: MainEngineThread is returning 0\n"));
        Assert.Null(AppUpdates.InstallerStatus("=== Logging started: 12.12.2026  20:00:00 ===\r\nProperty(S): 1603\r\n"));
        Assert.Null(AppUpdates.InstallerStatus(""));
    }

    [Fact]
    public void AsksGitHubWithAGenericUserAgent()
    {
        Assert.Equal($"Songless-Windows/{ProductInfo.Version}", AppUpdates.UserAgent);
        Assert.NotNull(AppVersion.Parse(ProductInfo.Version));
        Assert.Equal("https://api.github.com/repos/yourShika/songless/releases?per_page=100", AppUpdates.ReleasesUrl.ToString());
    }

    /// <summary>Progress that reports on the calling thread (Progress&lt;T&gt; posts to the pool).</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
