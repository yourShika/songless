using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenMusic.Core.Support;

/// <summary>
/// Songless's version, x.xx.xx = major . features . fixes (scripts/version.py), compared number by number: 1.135.07 is
/// newer than 1.35.01. A fourth field is ignored, as Windows Installer ignores it. The MSI's own ProductVersion is mapped
/// from this one by windows/scripts/build-msi.ps1 (1.35.00 → 1.100.3500) in the same order; the updater never reads it.
/// </summary>
public readonly record struct AppVersion(int Major, int Minor, int Build) : IComparable<AppVersion>
{
    /// <summary>"1.35.00", "1.2", "1.2.0", "v1.2.0" or "1.2.0.0"; null for anything else.</summary>
    public static AppVersion? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        var parts = t.Split('.');
        if (parts.Length is < 2 or > 4) return null;
        var numbers = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || !parts[i].All(char.IsAsciiDigit)
                || !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null;
            if (i < 3) numbers[i] = n;
        }
        return new AppVersion(numbers[0], numbers[1], numbers[2]);
    }

    public static AppVersion From(Version version) => new(version.Major, Math.Max(0, version.Minor), Math.Max(0, version.Build));

    public int CompareTo(AppVersion other) =>
        Major != other.Major ? Major.CompareTo(other.Major)
        : Minor != other.Minor ? Minor.CompareTo(other.Minor)
        : Build.CompareTo(other.Build);

    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(AppVersion a, AppVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(AppVersion a, AppVersion b) => a.CompareTo(b) >= 0;

    /// <summary>As Songless writes it, x.xx.xx: "1.35.00", the form of About, the MSI's name and the release tags.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor:00}.{Build:00}");
}

/// <summary>The Windows installer attached to a release: <c>Songless-&lt;version&gt;-x64.msi</c>.</summary>
/// <param name="Sha256">Lowercase hex, from the asset's <c>digest</c> ("sha256:…") when GitHub gives one.</param>
public sealed record UpdateAsset(string Name, long Size, Uri DownloadUrl, string? Sha256);

/// <summary>A GitHub release that carries a Windows installer. <see cref="Version"/> comes from the installer's
/// name, not the tag. Tags are "windows-v1.35.00" for Windows and "ios-v1.67.00" for the iPhone, whose releases share the
/// repository (older ones: "v1.2.0"); see docs/maintainers.md#releasing.</summary>
public sealed record UpdateRelease(AppVersion Version, string Tag, string Title, string Notes, bool Prerelease, UpdateAsset Asset);

/// <summary>Something about an update that went wrong: no answer, a refused address, a file that didn't match.</summary>
public sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// Updates from the public repository's GitHub releases: which release is newer, and downloading its installer with
/// the size and SHA-256 checked. The app (Services/AppUpdater.cs) decides when to check and runs the installer.
/// Only files from this repository's release assets are ever downloaded, over https.
/// </summary>
public static partial class AppUpdates
{
    public const string Owner = "yourShika";
    public const string Repository = "songless";
    /// <summary>The only installer there is (it runs on arm64 PCs too, emulated).</summary>
    public const string Architecture = "x64";

    /// <summary>The most GitHub gives at once. The iPhone's releases are in the same list, so a Windows one can be far down.</summary>
    internal const int PageSize = 100;
    /// <summary>Where looking for a Windows release ends: a thousand releases.</summary>
    internal const int MaxPages = 10;

    public static readonly Uri ReleasesUrl = new($"https://api.github.com/repos/{Owner}/{Repository}/releases?per_page={PageSize}");

    /// <summary>The automatic check runs at most this often (launches in between don't ask).</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    /// <summary>Hosts an installer may come from after GitHub's redirect (the asset URL itself is on github.com).</summary>
    private static readonly string[] DownloadHosts = ["github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    /// <summary>What GitHub sees: the app and its version, nothing about the listener.</summary>
    public static string UserAgent => $"{ProductInfo.Name}-Windows/{ProductInfo.Version}";

    [GeneratedRegex(@"^Songless-(\d+\.\d+(?:\.\d+)?)-(x64|arm64)\.msi$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstallerName();

    /// <summary>The version in an installer's name for this architecture ("Songless-1.2.0-x64.msi" → 1.2.0).</summary>
    public static AppVersion? InstallerVersion(string name, string architecture = Architecture)
    {
        var m = InstallerName().Match(name);
        return m.Success && string.Equals(m.Groups[2].Value, architecture, StringComparison.OrdinalIgnoreCase) ? AppVersion.Parse(m.Groups[1].Value) : null;
    }

    /// <summary>The installer's name for a version, as windows/scripts/build-msi.ps1 writes it.</summary>
    public static string InstallerFileName(AppVersion version, string architecture = Architecture) => $"{ProductInfo.Name}-{version}-{architecture}.msi";

    /// <summary>
    /// The releases in the API's answer (<c>GET /repos/…/releases</c>) that carry an installer for
    /// <paramref name="architecture"/>: drafts, releases without one, the iPhone's (tagged <c>ios-v…</c>, even with an
    /// MSI attached by mistake), assets still uploading and assets whose address isn't this repository's are left out.
    /// </summary>
    public static IReadOnlyList<UpdateRelease> ParseReleases(string json, string architecture = Architecture)
    {
        var list = new List<UpdateRelease>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new UpdateException("The releases answer isn't a list.");
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object || Bool(release, "draft")) continue;
            if (IsOtherAppsTag(Text(release, "tag_name"))) continue;
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
            UpdateAsset? best = null;
            AppVersion bestVersion = default;
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object) continue;
                var name = Text(asset, "name");
                if (name is null || InstallerVersion(name, architecture) is not { } version) continue;
                if (Text(asset, "state") is { } state && state != "uploaded") continue;
                if (!asset.TryGetProperty("size", out var sizeElement) || !sizeElement.TryGetInt64(out var size) || size <= 0) continue;
                if (Text(asset, "browser_download_url") is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsReleaseAssetUrl(uri, name)) continue;
                if (best is null || version > bestVersion)
                {
                    best = new UpdateAsset(name, size, uri, Sha256(Text(asset, "digest")));
                    bestVersion = version;
                }
            }
            if (best is null) continue;
            var tag = Text(release, "tag_name") ?? "";
            list.Add(new UpdateRelease(bestVersion, tag, Text(release, "name") is { Length: > 0 } title ? title : tag,
                Text(release, "body") ?? "", Bool(release, "prerelease"), best));
        }
        return list;
    }

    /// <summary>A tag of the iPhone app's releases ("ios-v1.67.00"): never a Windows update.</summary>
    public static bool IsOtherAppsTag(string? tag) =>
        tag is not null && tag.TrimStart().StartsWith("ios-", StringComparison.OrdinalIgnoreCase);

    /// <summary>The newest release newer than <paramref name="current"/>; prereleases only when allowed.</summary>
    public static UpdateRelease? Newest(IEnumerable<UpdateRelease> releases, AppVersion current, bool includePrereleases)
    {
        UpdateRelease? newest = null;
        foreach (var r in releases)
        {
            if (r.Prerelease && !includePrereleases) continue;
            if (r.Version <= current) continue;
            if (newest is null || r.Version > newest.Version) newest = r;
        }
        return newest;
    }

    /// <summary>What Update installs: the newest release of a check made right before it, or, when that check failed
    /// (<paramref name="fresh"/> null), the release remembered from an earlier one. Null when the fresh check found
    /// nothing newer than <paramref name="current"/> (the remembered release was withdrawn).</summary>
    public static UpdateRelease? ToInstall(UpdateRelease remembered, IEnumerable<UpdateRelease>? fresh, AppVersion current, bool includePrereleases) =>
        fresh is null ? remembered : Newest(fresh, current, includePrereleases);

    /// <summary>Whether the automatic check is due: never checked, <see cref="CheckInterval"/> passed, or the clock went
    /// back since.</summary>
    public static bool IsDue(DateTimeOffset? lastCheck, DateTimeOffset now) =>
        lastCheck is not { } last || now - last >= CheckInterval || last - now > TimeSpan.FromMinutes(5);

    /// <summary>An asset's <c>browser_download_url</c>: https://github.com/yourShika/songless/releases/download/&lt;tag&gt;/&lt;name&gt;.</summary>
    public static bool IsReleaseAssetUrl(Uri url, string? name = null)
    {
        if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || !string.Equals(url.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
        if (url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0) return false;
        var segments = url.AbsolutePath.Split('/');
        // "", owner, repo, "releases", "download", tag, name
        return segments.Length == 7
            && string.Equals(segments[1], Owner, StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[2], Repository, StringComparison.OrdinalIgnoreCase)
            && segments[3] == "releases" && segments[4] == "download"
            && segments[5].Length > 0 && !segments[5].Contains("..", StringComparison.Ordinal)
            && (name is null ? segments[6].Length > 0 : Uri.UnescapeDataString(segments[6]) == name);
    }

    /// <summary>Where a download may end up after redirects: https on GitHub's own hosts.</summary>
    public static bool IsDownloadHost(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort
        && DownloadHosts.Any(h => string.Equals(url.Host, h, StringComparison.OrdinalIgnoreCase));

    /// <summary>The hex of a "sha256:…" digest (lowercase); null when missing or another algorithm.</summary>
    public static string? Sha256(string? digest)
    {
        if (digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
        var hex = digest["sha256:".Length..].Trim();
        return hex.Length == 64 && hex.All(char.IsAsciiHexDigit) ? hex.ToLowerInvariant() : null;
    }

    /// <summary>Whether a computed hash is the one expected (any case of hex).</summary>
    public static bool DigestMatches(string expectedHex, ReadOnlySpan<byte> hash) =>
        string.Equals(Convert.ToHexStringLower(hash), expectedHex, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the file on disk is the asset: its size, and its SHA-256 when the release gives one.</summary>
    public static bool VerifyFile(string path, UpdateAsset asset)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != asset.Size) return false;
        if (asset.Sha256 is null) return true;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return DigestMatches(asset.Sha256, SHA256.HashData(stream));
    }

    /// <summary>Release notes (GitHub Markdown) as plain text for a dialog: headings, emphasis, code marks and link
    /// targets dropped, list items as bullets.</summary>
    public static string PlainNotes(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();
            var indent = line.Length - trimmed.Length;
            if (trimmed.StartsWith('#')) trimmed = trimmed.TrimStart('#').TrimStart();
            else if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal) || trimmed.StartsWith("+ ", StringComparison.Ordinal))
                trimmed = new string(' ', Math.Min(indent, 8)) + "• " + trimmed[2..];
            trimmed = MarkdownLink().Replace(trimmed, "$1");
            trimmed = trimmed.Replace("**", "", StringComparison.Ordinal).Replace("__", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal);
            trimmed = Emphasis().Replace(trimmed, "$1");
            sb.Append(trimmed).Append('\n');
        }
        return MultipleBlankLines().Replace(sb.ToString(), "\n\n").Trim();
    }

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    /// <summary>*italic* (not a lone asterisk, not inside a word).</summary>
    [GeneratedRegex(@"(?<![\w*])\*(?=\S)([^*\n]*?\S)\*(?![\w*])")]
    private static partial Regex Emphasis();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultipleBlankLines();

    /// <summary>
    /// Reads the releases list, page after page until one has a Windows release that could be offered (not only
    /// prereleases, unless <paramref name="includePrereleases"/>). Throws when the whole list has no Windows release: that
    /// says nothing about whether this version is the newest. <paramref name="feed"/> is the API (or, for tests, a
    /// <c>file:</c> URL).
    /// </summary>
    public static async Task<IReadOnlyList<UpdateRelease>> FetchAsync(HttpClient http, Uri feed, bool includePrereleases = false, CancellationToken cancellationToken = default)
    {
        var found = new List<UpdateRelease>();
        if (feed.IsFile) found.AddRange(ParseReleases(await File.ReadAllTextAsync(feed.LocalPath, cancellationToken).ConfigureAwait(false)));
        else
        {
            for (var page = 1; page <= MaxPages; page++)
            {
                var url = page == 1 ? feed : new Uri($"{feed}{(feed.Query.Length > 0 ? "&" : "?")}page={page}");
                var json = await FetchPageAsync(http, url, cancellationToken).ConfigureAwait(false);
                found.AddRange(ParseReleases(json));
                if (found.Any(r => includePrereleases || !r.Prerelease) || EntryCount(json) < PageSize) break;
            }
        }
        return found.Count > 0 ? found : throw new UpdateException("No Windows release in the list.");
    }

    private static int EntryCount(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.GetArrayLength() : 0;
    }

    private static async Task<string> FetchPageAsync(HttpClient http, Uri feed, CancellationToken cancellationToken)
    {
        if (feed.Scheme != Uri.UriSchemeHttps) throw new UpdateException("Updates are only read over https.");
        using var request = new HttpRequestMessage(HttpMethod.Get, feed);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new UpdateException($"GitHub answered {(int)response.StatusCode}.");
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    // An install that was started

    /// <summary>What became of an update the installer was started for.</summary>
    public enum InstallOutcome { None, Installed, Cancelled, Failed }

    /// <summary>
    /// At the next launch: whether the update to <paramref name="target"/> (remembered before the installer started) went
    /// through, from the version running now; if not, the installer's exit status
    /// (<see cref="InstallerStatus"/>) tells a cancelled one from a failed one.
    /// </summary>
    public static InstallOutcome Outcome(string? target, AppVersion current, int? status) =>
        AppVersion.Parse(target) is not { } version ? InstallOutcome.None
        : version <= current ? InstallOutcome.Installed
        : status == InstallerCancelled ? InstallOutcome.Cancelled
        : InstallOutcome.Failed;

    /// <summary>ERROR_INSTALL_USEREXIT: Cancel in the installer's window.</summary>
    internal const int InstallerCancelled = 1602;

    /// <summary>The status Windows Installer ended with, from its log (<c>/l*</c>): 0, 3010 (restart needed) or an error from
    /// 1600 on; null when the log has none. Its sentences are in Windows's language, so only the number at a line's end
    /// counts.</summary>
    public static int? InstallerStatus(string log)
    {
        int? status = null;
        foreach (Match m in InstallerStatusLine().Matches(log))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is 0 or 3010 or >= 1600 and < 1660) status = n;
        }
        return status;
    }

    [GeneratedRegex(@"^(?:MSI \([cs]\)|===).*\s(\d{1,4})\.?(?: ===)?[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex InstallerStatusLine();

    /// <summary>
    /// Downloads the installer into <paramref name="directory"/> (as <c>name.part</c>, renamed when complete) and
    /// checks it on the way: only from this repository's asset URL and GitHub's download hosts, over https, exactly
    /// <see cref="UpdateAsset.Size"/> bytes, and the SHA-256 when the release gives one. A file that fails is deleted.
    /// An installer already there that checks out is used as it is. Returns the file's path.
    /// </summary>
    public static async Task<string> DownloadAsync(HttpClient http, UpdateAsset asset, string directory, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (InstallerVersion(asset.Name) is null || !IsReleaseAssetUrl(asset.DownloadUrl, asset.Name))
            throw new UpdateException("The update isn't one of this app's release files.");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, asset.Name);
        if (File.Exists(path) && VerifyFile(path, asset))
        {
            progress?.Report(1);
            return path;
        }
        var part = path + ".part";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd("application/octet-stream");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            // Redirects are followed by the handler; where they ended counts.
            var final = response.RequestMessage?.RequestUri ?? asset.DownloadUrl;
            if (!IsDownloadHost(final)) throw new UpdateException("The download was sent somewhere else.");
            if (!response.IsSuccessStatusCode) throw new UpdateException($"GitHub answered {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength is { } length && length != asset.Size) throw new UpdateException("The download has the wrong size.");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                var lastReport = -1.0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > asset.Size) throw new UpdateException("The download has the wrong size.");
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    var fraction = (double)total / asset.Size;
                    if (fraction - lastReport >= 0.01 || total == asset.Size)
                    {
                        lastReport = fraction;
                        progress?.Report(fraction);
                    }
                }
            }
            if (total != asset.Size) throw new UpdateException("The download has the wrong size.");
            if (asset.Sha256 is { } expected && !DigestMatches(expected, hash.GetHashAndReset()))
                throw new UpdateException("The download doesn't match the release's checksum.");
            File.Move(part, path, overwrite: true);
            return path;
        }
        catch
        {
            try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
