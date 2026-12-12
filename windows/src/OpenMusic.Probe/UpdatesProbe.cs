using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.Probe;

/// <summary><c>openmusic-probe updates</c>: asks GitHub for the releases the way the Windows app does and prints what
/// it would offer. Reads only; downloads nothing.</summary>
internal static class UpdatesProbe
{
    public static async Task<int> RunAsync(string[] args)
    {
        var prereleases = args.Contains("--prereleases");
        var current = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).Select(a => AppVersion.Parse(a)).FirstOrDefault(v => v is not null)
            ?? AppVersion.Parse(ProductInfo.Version) ?? default;
        using var http = new HttpClient();
        Console.WriteLine($"GET {AppUpdates.ReleasesUrl} as {AppUpdates.UserAgent}");
        var releases = await AppUpdates.FetchAsync(http, AppUpdates.ReleasesUrl);
        foreach (var r in releases)
            Console.WriteLine($"  {r.Version,-8} {r.Tag,-16} {(r.Prerelease ? "prerelease " : "")}{r.Asset.Name} {r.Asset.Size} bytes, {(r.Asset.Sha256 is null ? "no digest" : "sha256 " + r.Asset.Sha256[..12] + "…")}");
        var newest = AppUpdates.Newest(releases, current, prereleases);
        Console.WriteLine(newest is null
            ? $"this is {current}: up to date"
            : $"this is {current}: {newest.Version} available ({newest.Tag}, {newest.Asset.DownloadUrl})");
        return 0;
    }
}
