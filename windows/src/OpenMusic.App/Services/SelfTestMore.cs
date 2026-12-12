#if DEBUG
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>The self-test's commands for Share Links, Other Versions and Smart Downloads (demo runs).</summary>
internal static class SelfTestMore
{
    /// <summary>The demo's first artist on the other services too.</summary>
    private static void MirrorFirstArtist(OpenMusic.Core.Mock.MockProvider from)
    {
        foreach (var other in App.Services.Providers.OfType<OpenMusic.Core.Mock.MockProvider>().Where(p => p != from))
            other.MirrorArtists(from, [.. from.Catalog.Albums[0].Artists.Select(a => a.Name)]);
    }

    public static async Task<bool> Run(string command, string arg)
    {
        var services = App.Services;
        var shell = ShellPage.Current;
        switch (command)
        {
            case "share-links":
                // "share-links song|album|playlist": Links for All Services for the demo's first one.
                if (services.Mock is { } shared)
                {
                    var album = shared.Catalog.Albums[0];
                    MirrorFirstArtist(shared);
                    MediaItem about = arg switch
                    {
                        "playlist" => MediaItem.Of(shared.Catalog.Playlists[1]),
                        "album" => MediaItem.Of(album),
                        _ => MediaItem.Of(shared.Catalog.AlbumTracks[album.ProviderID][0]),
                    };
                    _ = Controls.ShareLinksDialog.ShowAsync(about);
                    await Task.Delay(1500);
                }
                return true;
            case "versions":
                // "versions [mix]": Other Versions of the demo's first song, some of them made up on every service.
                if (services.Mock is { } versions)
                {
                    MirrorFirstArtist(versions);
                    var tracks = versions.Catalog.AlbumTracks[versions.Catalog.Albums[0].ProviderID];
                    var song = tracks[0];
                    foreach (var (service, n) in services.Providers.OfType<OpenMusic.Core.Mock.MockProvider>().Select((p, i) => (p, i)))
                        foreach (var (kind, i) in new[] { "Live", "Night Drive Remix", "Acoustic", "Sped Up", "Slowed + Reverb", "Instrumental", "Cover", "Radio Edit" }.Select((k, i) => (k, i)))
                            if (i % 3 != n)
                                service.Catalog.AlbumTracks.Values.First().Add(song with { Provider = service.Id, ProviderID = $"v{n}{i}", Title = $"{song.Title} ({kind})", Duration = (song.Duration ?? 200) + i * 9 + n * 5 });
                    Guid? mix = arg == "mix" ? services.Mixes.Create("Road Trip", tracks.Take(3)).Id : null;
                    shell.Navigate("versions", new Pages.VersionsPage.Request(song, mix));
                    await Task.Delay(1200);
                    if (mix is { } id)
                    {
                        MediaMenus.ReplaceInMix(song, song with { ProviderID = "v01", Title = song.Title + " (Night Drive Remix)" }, id);
                        Log.Info($"selftest: versions: {string.Join(" | ", services.Mixes.Get(id)!.Tracks.Select(t => t.Title))}");
                        shell.Undo();
                        Log.Info($"selftest: versions undone: {string.Join(" | ", services.Mixes.Get(id)!.Tracks.Select(t => t.Title))}");
                    }
                }
                return true;
            default: return false;
        }
    }
}
#endif
