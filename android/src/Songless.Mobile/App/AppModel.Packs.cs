using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Devices;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.App;

/// <summary>What the listener's devices give each other before a service is asked (hub/PROTOCOL.md 7e): lyrics, Canvas clips,
/// playlists, albums and played songs. AppServices.Packs.cs on Windows.</summary>
public sealed partial class AppModel
{
    private PlayedElsewhere? _playedElsewhere;

    private void StartPacks(string data)
    {
        if (IsDemo) return;
        Hub.FindPack = FindPack;
        Hub.PlayedSong = song => SongPacks.Played(Played, song);
        Lyrics.Packs = Canvases.Packs = Hub.Packs;
        _playedElsewhere = new PlayedElsewhere(Played, Hub.Packs, DownloadCenter.SongFormats);
        Streams.Elsewhere = _playedElsewhere.StreamAsync;
        KeptPages.Shared = new KeptPages(Path.Combine(Platform.Current.CacheDirectory, "pages"), id => Providers.FirstOrDefault(p => p.Id == id).KeptAccount())
        {
            Packs = Hub.Packs, IsOn = () => !IsPrivateNow,
        };
    }

    /// <summary>For another device. On the thread pool.</summary>
    private H.SongPack? FindPack(string key)
    {
        if (key.Split(':', 2) is not [var kind, { Length: > 0 } id]) return null;
        return kind switch
        {
            "lyrics" => SongPacks.Lyrics(Lyrics.Library, id),
            "canvas" => Settings.Canvas ? SongPacks.Canvas(YouTube, CanvasCenter.Folder, id, CanvasStretch.Read) : null,
            "playlist" or "album" => KeptPages.Shared?.Give(key),
            _ => null,
        };
    }
}
