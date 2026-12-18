using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>
/// Updates from the public repository's GitHub releases, with the Windows updater's rules (OpenMusic.Core's
/// <see cref="AppUpdates"/>): only <c>Songless-&lt;version&gt;-arm64.apk</c> from this repository's releases tagged
/// <c>android-v…</c>, over https, with the size and the SHA-256 GitHub gives. Then Android's own installer asks, and takes
/// only a file signed with the same key as this app. Asks at most every six hours while the app is opened.
/// </summary>
public sealed partial class Updates(AppModel model)
{
    private const string TagStart = "android-v";
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private Task<UpdateRelease?>? _checking;

    /// <summary>A file to read instead of GitHub, for tests (demo builds only).</summary>
    public static string? TestFeed { get; set; }

    public UpdateRelease? Available { get; private set; }
    /// <summary>0 to 1 while the update loads.</summary>
    public double? Progress { get; private set; }
    public bool IsChecking => _checking is { IsCompleted: false };
    public event Action? Changed;

    [GeneratedRegex(@"^Songless-(\d+\.\d+\.\d+)-arm64\.apk$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    private static AppVersion Current => AppVersion.Parse(Platform.Current.Version) ?? default;
    private static string UserAgent => $"Songless-Android/{Platform.Current.Version}";

    /// <summary>When the app is opened: asks if it is time, and offers what is new once in a while.</summary>
    public async void Opened()
    {
        var s = model.Settings;
        if (!s.CheckForUpdates || (model.IsDemo && TestFeed is null) || !AppUpdates.IsDue(s.LastUpdateCheck, DateTimeOffset.Now)) return;
        await Task.Delay(2500); // the first page comes first
        try
        {
            if (await CheckAsync() is { } found && (s.UpdateLater != found.Version.ToString() || s.UpdateLaterUntil < DateTimeOffset.Now)) model.ShowUpdate(found);
        }
        catch (Exception e)
        {
            Log.Error("update check", e);
        }
    }

    /// <summary>Asks GitHub. Null: this is the newest version.</summary>
    public Task<UpdateRelease?> CheckAsync()
    {
        if (IsChecking) return _checking!;
        _checking = FindAsync();
        Changed?.Invoke();
        return _checking;
    }

    private async Task<UpdateRelease?> FindAsync()
    {
        try
        {
            List<UpdateRelease> found = [];
            if (TestFeed is { } file) found = Parse(await File.ReadAllTextAsync(file));
            else
            {
                for (var page = 1; page <= 10 && found.Count == 0; page++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"{AppUpdates.ReleasesUrl}&page={page}");
                    request.Headers.UserAgent.ParseAdd(UserAgent);
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");
                    using var answer = await _http.SendAsync(request);
                    if (!answer.IsSuccessStatusCode) throw new UpdateException($"GitHub answered {(int)answer.StatusCode}.");
                    var json = await answer.Content.ReadAsStringAsync();
                    found = Parse(json);
                    if (json.Length < 10) break;
                }
            }
            model.Settings.LastUpdateCheck = DateTimeOffset.Now;
            model.Settings.Save();
            Known = found;
            return Available = AppUpdates.Newest(found, Current, model.Settings.UpdatePrereleases);
        }
        finally
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Changed?.Invoke());
        }
    }

    /// <summary>The Android releases in GitHub's answer whose file is this repository's and has a checksum.</summary>
    internal static List<UpdateRelease> Parse(string json)
    {
        var list = new List<UpdateRelease>();
        using var doc = JsonDocument.Parse(json);
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            var tag = Text(release, "tag_name") ?? "";
            if (!tag.StartsWith(TagStart, StringComparison.Ordinal) || release.GetProperty("draft").GetBoolean()) continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (Text(asset, "name") is not { } name || PackageName().Match(name) is not { Success: true } match || AppVersion.Parse(match.Groups[1].Value) is not { } version) continue;
                if (Text(asset, "state") is not (null or "uploaded") || asset.GetProperty("size").GetInt64() is not (> 0 and var size)) continue;
                if (!Uri.TryCreate(Text(asset, "browser_download_url"), UriKind.Absolute, out var url) || !(AppUpdates.IsReleaseAssetUrl(url, name) || (TestFeed is not null && url.IsFile))) continue;
                if (AppUpdates.Sha256(Text(asset, "digest")) is not { } sum) continue;
                list.Add(new UpdateRelease(version, tag, Text(release, "name") ?? tag, Text(release, "body") ?? "", release.GetProperty("prerelease").GetBoolean(), new UpdateAsset(name, size, url, sum)));
            }
        }
        return list;

        static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    /// <summary>Loads the update, checks it and hands it to Android's installer.</summary>
    public async Task InstallAsync(UpdateRelease update)
    {
        if (Progress is not null) return;
        try
        {
            Report(0);
            var path = await DownloadAsync(update.Asset);
            Report(1);
            Platform.Current.InstallUpdate(path);
        }
        finally
        {
            Report(null);
        }
    }

    private void Report(double? value) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { Progress = value; Changed?.Invoke(); });

    private async Task<string> DownloadAsync(UpdateAsset asset)
    {
        var folder = Path.Combine(Platform.Current.CacheDirectory, "updates");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, asset.Name);
        if (await Task.Run(() => AppUpdates.VerifyFile(path, asset))) return path;
        foreach (var old in Directory.GetFiles(folder)) File.Delete(old);
        var part = path + ".part";
        try
        {
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            await using (var source = await OpenAsync(asset))
            {
                var buffer = new byte[1 << 16];
                long total = 0, told = 0;
                int read;
                while ((read = await StallLimit.RunAsync(t => source.ReadAsync(buffer, t).AsTask(), CancellationToken.None)) > 0)
                {
                    if ((total += read) > asset.Size) throw new UpdateException("The download has the wrong size.");
                    await file.WriteAsync(buffer.AsMemory(0, read));
                    if (total - told < asset.Size / 100) continue;
                    told = total;
                    Report((double)total / asset.Size);
                }
            }
            if (!await Task.Run(() => AppUpdates.VerifyFile(part, asset))) throw new UpdateException("The download doesn't match the release's checksum.");
            File.Move(part, path, true);
            return path;
        }
        catch
        {
            try { File.Delete(part); } catch (IOException) { }
            throw;
        }
    }

    private async Task<Stream> OpenAsync(UpdateAsset asset)
    {
        if (asset.DownloadUrl.IsFile && TestFeed is not null) return File.OpenRead(asset.DownloadUrl.LocalPath);
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        var answer = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        // Redirects were followed: where they ended counts.
        if (!AppUpdates.IsDownloadHost(answer.RequestMessage?.RequestUri ?? asset.DownloadUrl)) throw new UpdateException("The download was sent somewhere else.");
        if (!answer.IsSuccessStatusCode) throw new UpdateException($"GitHub answered {(int)answer.StatusCode}.");
        return await answer.Content.ReadAsStreamAsync();
    }
}
