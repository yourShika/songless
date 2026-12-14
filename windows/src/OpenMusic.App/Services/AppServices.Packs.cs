using OpenMusic.Core;
using Songless.Devices;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>What the listener's devices give each other before a service is asked (hub/PROTOCOL.md 7e): lyrics, Canvas clips,
/// playlists, albums and played songs.</summary>
public sealed partial class AppServices
{
    private PlayedElsewhere? _playedElsewhere;

    private void StartPacks()
    {
        Hub.PacksAllowed = () => !IsPrivateNow;
        Hub.FindPack = FindPack;
        Hub.PlayedSong = song => SongPacks.Played(Played, song);
        Lyrics.Packs = Hub.Packs;
        _playedElsewhere = new PlayedElsewhere(Played, Hub.Packs, HubService.SongFormats);
        Streams.Elsewhere = _playedElsewhere.StreamAsync;
        if (IsDemo) return;
        KeptPages.Shared = new KeptPages(Path.Combine(DataDirectory, "cache", "pages"), id => _providers.FirstOrDefault(p => p.Id == id).KeptAccount())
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
            "canvas" => Settings.Values.Canvas ? SongPacks.Canvas(YouTube, CanvasDirectory, id) : null,
            "playlist" or "album" => KeptPages.Shared?.Give(key),
            _ => null,
        };
    }
}
