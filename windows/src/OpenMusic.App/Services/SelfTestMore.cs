#if DEBUG
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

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
            case "play-link":
                // "play-link [late]": a shared link to the demo's second album; "late" starts a song while it loads, which stays.
                if (services.Mock is { } linked)
                {
                    var album = linked.Catalog.Albums[1];
                    shell.OpenLink(new ServiceLink.Item(ServiceLink.Kind.Album, linked.Id, album.ProviderID), play: true, words: album.Title);
                    if (arg == "late") services.Player.Play(linked.Catalog.AlbumTracks[linked.Catalog.Albums[0].ProviderID][3]);
                    await Task.Delay(2500);
                    Log.Info($"selftest: play-link {arg}: {album.Title} → {services.Player.Current?.Title} from {services.Player.Current?.Album?.Title}");
                }
                return true;
            case "versions":
                // "versions [mix|smart]": Other Versions of the demo's first song, some of them made up on every service; opened from a playlist or a smart one.
                if (services.Mock is { } versions)
                {
                    MirrorFirstArtist(versions);
                    var tracks = versions.Catalog.AlbumTracks[versions.Catalog.Albums[0].ProviderID];
                    var song = tracks[0];
                    foreach (var (service, n) in services.Providers.OfType<OpenMusic.Core.Mock.MockProvider>().Select((p, i) => (p, i)))
                        foreach (var (kind, i) in new[] { "Live", "Night Drive Remix", "Acoustic", "Sped Up", "Slowed + Reverb", "Instrumental", "Cover", "Radio Edit" }.Select((k, i) => (k, i)))
                            if (i % 3 != n)
                                service.Catalog.AlbumTracks.Values.First().Add(song with { Provider = service.Id, ProviderID = $"v{n}{i}", Title = $"{song.Title} ({kind})", Duration = (song.Duration ?? 200) + i * 9 + n * 5 });
                    Guid? mix = arg == "mix" ? services.Mixes.Create("Road Trip", tracks.Take(3)).Id
                        : arg == "smart" ? services.Mixes.Sorted.First(m => services.Smart.IsSmart(m.Id)).Id : null;
                    shell.Navigate("versions", new Pages.VersionsPage.Request(song, mix));
                    await Task.Delay(1200);
                    if (arg == "mix" && mix is { } id)
                    {
                        MediaMenus.ReplaceInMix(song, song with { ProviderID = "v01", Title = song.Title + " (Night Drive Remix)" }, id);
                        Log.Info($"selftest: versions: {string.Join(" | ", services.Mixes.Get(id)!.Tracks.Select(t => t.Title))}");
                        shell.Undo();
                        Log.Info($"selftest: versions undone: {string.Join(" | ", services.Mixes.Get(id)!.Tracks.Select(t => t.Title))}");
                    }
                }
                return true;
            case "smart-downloads":
            {
                // "smart-downloads on|off", "metered on|off|auto", "free <MB>|auto", "limit <GB>", "album", "playlist" (the demo's first two and a Songless one),
                // "fill <n>": the next n songs at once, "keep|remove" the newest one by hand; every one logs how it stands.
                var smart = DownloadCenter.Shared.Smart;
                var words = arg.Split(' ');
                switch (words[0])
                {
                    case "on": smart.IsOn = true; break;
                    case "off": smart.IsOn = false; break;
                    case "free": smart.ForceFree(words[1] == "auto" ? null : long.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture) * 1_000_000); break;
                    case "limit": smart.Limit = int.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture); break;
                    case "album" when services.Mock is { } songs:
                        // An album of which some songs saved themselves.
                        shell.Navigate("album", AppServices.PageId(ProviderId.YouTubeMusic, (DownloadCenter.Shared.Store.All.Select(s => s.Track).FirstOrDefault(smart.IsSmart)?.Album?.Id ?? songs.Catalog.Albums[0].ProviderID)));
                        await Task.Delay(1000);
                        break;
                    case "metered": smart.ForceMetered(words[1] == "auto" ? null : words[1] == "on"); break;
                    case "playlist" when services.Mock is { } mock:
                        smart.SetPlaylists([.. mock.Catalog.Playlists.Where(p => !p.IsLikedSongs).Take(2).Select(KeptCollection.Of),
                            KeptCollection.Of(services.Mixes.Create("Road Trip", mock.Catalog.AlbumTracks[mock.Catalog.Albums[0].ProviderID].Take(3)))]);
                        break;
                    case "fill":
                        for (var i = 0; i < int.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture) * 4; i++)
                        {
                            if (!DownloadCenter.Shared.IsLoadingSmart) smart.DebugHurry();
                            await Task.Delay(300);
                        }
                        break;
                    case "keep" when Newest() is { } kept: smart.Keep([kept]); break;
                    case "remove" when Newest() is { } removed: DownloadCenter.Shared.Remove(removed); break;
                    case "choose": _ = Pages.SettingsPage.ChooseSmartPlaylistsAsync(); break;
                }
                await Task.Delay(500);
                Log.Info($"selftest: smart downloads {arg}: {smart.DebugState}");
                return true;
                Track? Newest() => DownloadCenter.Shared.Store.All.Select(s => s.Track).FirstOrDefault(smart.IsSmart);
            }
            default: return false;
        }
    }
}
#endif
