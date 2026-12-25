using OpenMusic.Core;
using OpenMusic.Core.Discord;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Mobile.Pages;

namespace Songless.Mobile.App;

/// <summary>Your Files among everything else: where a song of the listener's plays from, and what stands for it elsewhere.</summary>
public sealed partial class AppModel
{
    public OwnFiles Own { get; private set; } = null!;
    private OwnSkips OwnSkips { get; set; } = null!;

    /// <summary>Before the parts that hold own songs (the queue, the hub) come.</summary>
    private void StartOwnFiles(string data, Streams streams)
    {
        ProviderIdExtensions.YourFiles = () => L.T("Your Files");
        Own = new OwnFiles(this, data);
        streams.With(ProviderId.Local, Own);
        // Not among Providers: nobody signs in to it, searches it or asks it for anything.
        Player.Register(new OwnFilesProvider(Engine));
        Player.MatchOf = Own.MatchOf;
        Player.OnAutoplayWithoutMatch = track => Show(L.T("There's no Autoplay after files without a match."), "infinity", L.T("Change Match…"), () => ChangeMatch(track));
        ArtworkLoader.Own = Own.CoverOf;
        OwnGroups.FolderOf = Own.FolderOf;
        Own.Changed += ArtworkLoader.TellOwn;
        Own.Links.Changed += id =>
        {
            Lyrics.MatchChanged(id);
            Canvases.MatchChanged(id);
            // Entries of the queue that hold the match before.
            if (Player.UpNext.FirstOrDefault(e => SongKey.Of(e.Track) == id) is { } entry) Player.ChooseCopy(null, OwnOf(entry.PlaysFor ?? entry.Track)!);
        };
        OwnSkips = new OwnSkips(Player, Own.IsHere, Own.MatchOf);
        Own.Changed += OwnSkips.LookAgain;
        if (Mixes.OwnProblem is { } problem) Log.Info("own songs in playlists: " + problem.Error);
        if (Beats is { } beats) beats.Measured += (id, info) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Own.Heard(id, info.Loudness));
    }

    /// <summary>Once the queue is back and the page shows.</summary>
    private void CheckOwnFiles()
    {
        Own.CheckNowAndThen();
        Own.ResumeRun();
    }

    /// <summary>The song of the listener's a track is or stands in for; null for every other.</summary>
    public Track? OwnOf(Track track)
    {
        if (track.IsOwn) return track;
        if (!OwnShare.IsOwnOrFor(track)) return null;
        var id = track.Extra["substituteFor"];
        return Own.Library.Track(id) ?? track.Chosen();
    }

    public void ChangeMatch(Track track)
    {
        if (OwnOf(track) is { } own) ShowSheet(new OwnMatchSheet(own));
    }

    private DateTime _toldNotHere;

    /// <summary>What plays for a song of the listener's: its match, never something searched for. Null: it has none.</summary>
    /// <param name="tells">Says so now and then, not with every song.</param>
    private async Task<Track?> OwnStandInAsync(Track song, bool tells = true)
    {
        if (Own.MatchOf(song) is not { } match) return null;
        var copy = await OwnCopyAsync(song, match);
        if (copy is not null && tells) TellNotHere(song, copy);
        return copy;
    }

    private void TellNotHere(Track song, Track copy)
    {
        if (Own.IsHere(song) || DateTime.UtcNow - _toldNotHere < TimeSpan.FromMinutes(10)) return;
        _toldNotHere = DateTime.UtcNow;
        Show(L.F("The file isn't on this device. Playing from %@.", copy.Provider.DisplayName()), "arrow.triangle.swap");
    }

    /// <summary>The match with the listener's title and cover. One that its service can't play here goes the way every such song
    /// goes: over YouTube Music, or the Main Service.</summary>
    private async Task<Track?> OwnCopyAsync(Track song, Track match)
    {
        var plays = Downloads.StandInFor(match);
        // Another version of the match was picked since it was saved: that one, unless there is no connection.
        if (plays is not null && !IsOffline && Choices.Choice(match.Id, Player.RefusedCopies) is { } picked && picked.Id != plays.Id) plays = StandIns.StandIn(picked, match);
        if (plays is null && !Downloads.PlaysOffline(match))
        {
            if (PlaysFrom(match) is { } from) plays = await CopyElsewhereAsync(match, from);
            else if (match.Provider == ProviderId.Spotify && (!SpotifyPlaysItself || Provider(ProviderId.Spotify) is not { IsSignedIn: true })) plays = await YouTubeCopyAsync(match);
        }
        // Another copy's title is the match's here, not a version of its own.
        plays = plays is null ? match : plays with { Extra = plays.Extra.Where(p => !p.Key.StartsWith("substitute", StringComparison.Ordinal)).ToDictionary() };
        return OwnShare.StandIn(Own.Now(song), plays, match);
    }

    /// <summary>Play from … in a song's menu: its match, this once.</summary>
    public async void PlayMatch(Track song)
    {
        if (Own.MatchOf(song) is not { } match) return;
        try
        {
            if (await OwnCopyAsync(song, match) is not { } copy) return;
            if (NeedsConnection([copy], 0)) return;
            Player.Play([copy], 0, null, null);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    /// <summary>It plays without a connection: a file that is here, or a song (or a file's match) that was downloaded.</summary>
    public bool PlaysOffline(Track track) => !track.IsOwn ? Downloads.PlaysOffline(track)
        : Own.IsHere(track) || Own.MatchOf(track) is { } match && (Downloads.PlaysOffline(match) || Played.Has(match));

    /// <summary>A tapped song that can't play at all: says why.</summary>
    private bool IsLost(Track track)
    {
        if (!Own.IsLost(track)) return false;
        TellLost(track);
        return true;
    }

    private void TellLost(Track track) =>
        Show(!Own.IsJustGone(track) ? Own.WhyNot(track) : L.T("The file isn't on this device, and it has no match."),
            "questionmark.circle", L.T("Change Match…"), () => ChangeMatch(track));

    /// <summary>What a note says about a song of the listener's that failed.</summary>
    private void TellOwnFailure(OpenMusic.Core.PlayerController.LoadFailure failure)
    {
        var own = OwnOf(failure.Track)!;
        // Its match couldn't be reached: neither the file nor the match is why.
        if (failure.IsNetwork && !YouTubeBotCheck.IsBotCheck(failure.Message) && !Own.IsLost(own))
        {
            Show(L.F(failure.Skipped ? "Skipped %@: %@" : "Couldn't play %@: %@", own.DisplayTitle, WhyNot(failure)), "wifi.slash");
            return;
        }
        // It may be the next song: which one is said.
        if (failure.Skipped) Show(L.F("Skipped %@: %@", own.DisplayTitle, Own.WhyNot(own)), "nosign", L.T("Change Match…"), () => ChangeMatch(own));
        else if (Own.IsLost(own)) TellLost(own);
        else Show(Own.WhyNot(own), "exclamationmark.triangle");
    }

    /// <summary>The album or the artist of a song of the listener's, inside Your Files. Nobody is asked.</summary>
    private void GoInsideOwn(Track track, bool album)
    {
        if (Own.Library.Song(track.Id) is { } song && (album ? OwnGroups.AlbumOf(song, Own.Library.Shown) : (MediaItem?)OwnGroups.ArtistOf(song)) is { } group) Open(new OwnGroupPage(group));
        else Show(L.T(album ? "No album for this song" : "No artist page for this song"), album ? "square.stack" : "music.mic");
    }

    /// <summary>The songs of an album or artist of Your Files.</summary>
    private (IReadOnlyList<Track>, PlaybackContext?) OwnTracks(MediaItem item) => ([.. OwnGroups.Of(item, Own.Library.Shown).Select(s => s.Track)], OwnGroups.ContextOf(item, Own.Library.Shown));

    /// <summary>The song a pasted link leads to; null when it leads to none.</summary>
    public async Task<Track?> TrackOfLinkAsync(string text)
    {
        if (ServiceLink.Find(text) is not { } link || await FollowedAsync(link) is not { } found) return null;
        if (found is ServiceLink.Item { What: ServiceLink.Kind.Track } track && Provider(track.Service) is { } provider) return await provider.TrackAsync(track.Id);
        return found is ServiceLink.SoundCloudPage { Url: var url } && SoundCloud is { } soundcloud && await soundcloud.ResolveLinkAsync(url) is MediaItem.TrackItem item ? item.Track : null;
    }
}

/// <summary>Your Files by album and by artist, as the files' own tags have it.</summary>
public static class OwnGroups
{
    /// <summary>The lists of Your Files are told apart by ids, as on Windows: an album may be called like its artist, or like
    /// another one.</summary>
    private const string ContextId = "songless-own";

    /// <summary>What plays when a list of Your Files does.</summary>
    public static PlaybackContext Context => new(PlaybackContextKind.Library, L.T("Your Files"), ContextId);
    /// <param name="songs">The songs of Your Files: an album opened from one of its artists is the album all of them are on.</param>
    public static PlaybackContext ContextOf(MediaItem group, IEnumerable<OwnSong> songs) => new(PlaybackContextKind.Library, group.Title,
        group is MediaItem.AlbumItem { Album: var album } ? $"{ContextId}:album:{Now(album, songs)?.Key ?? album.ProviderID}"
        : group is MediaItem.ArtistItem { Artist: var artist } ? $"{ContextId}:artist:{artist.ProviderID}" : null);

    public static bool HasPicture(OwnSong song) => song.Cover is not null || song.Link?.Song?.Artwork is not null;

    /// <summary>The album lists of the core, as on Windows: a sampler is one album.</summary>
    private static IReadOnlyList<OwnAlbum> Shelves(IEnumerable<OwnSong> songs) => OwnShelves.Albums(songs, L.Culture, FolderOf);
    /// <summary>Android's own folder of a song, as far as it is known (<see cref="OwnFiles.FolderOf"/>).</summary>
    public static Func<OwnSong, string?>? FolderOf { get; set; }
    private static IEnumerable<string> Names(OwnSong song) => song.ShownArtists.Append(song.AlbumArtist ?? "").Where(a => a.Trim().Length > 0);

    public static bool HasAlbum(OwnSong song) => !string.IsNullOrWhiteSpace(song.Album);
    /// <param name="all">The songs of Your Files: whose album it is, the others in it say too.</param>
    public static MediaItem? AlbumOf(OwnSong song, IEnumerable<OwnSong> all) => HasAlbum(song) && Named(song.Album!, all).FirstOrDefault(a => a.Songs.Any(s => s.Id == song.Id)) is { } album ? MediaItem.Of(Album(album)) : null;
    private static IReadOnlyList<OwnAlbum> Named(string title, IEnumerable<OwnSong> songs)
    {
        var name = SongMatching.Fold(title.Trim());
        return Shelves(songs.Where(s => HasAlbum(s) && SongMatching.Fold(s.Album!.Trim()) == name));
    }

    public static MediaItem? ArtistOf(OwnSong song) => Names(song).FirstOrDefault() is { } name ? MediaItem.Of(new Artist { ProviderID = YourMusicResults.Fold(name), Provider = ProviderId.Local, Name = name }) : null;

    private static Album Album(OwnAlbum album) => new()
    {
        ProviderID = album.Key, Provider = ProviderId.Local, Title = album.Title, Artists = album.Artist.Length > 0 ? [new ArtistRef(null, album.Artist)] : [],
        Year = album.Year, Artwork = (album.Songs.FirstOrDefault(HasPicture) ?? album.Songs[0]).Track.Artwork,
    };

    public static List<Album> Albums(IEnumerable<OwnSong> songs) => [.. Shelves(songs).Select(Album)];

    public static List<Artist> Artists(IEnumerable<OwnSong> songs) =>
        [.. songs.SelectMany(s => Names(s).Select(n => (Key: YourMusicResults.Fold(n), Name: n, Song: s))).GroupBy(n => n.Key)
            .Select(g => new Artist { ProviderID = g.Key, Provider = ProviderId.Local, Name = g.First().Name, Artwork = g.Select(n => n.Song).FirstOrDefault(HasPicture)?.Track.Artwork })];

    /// <summary>The album as the files have it now.</summary>
    private static OwnAlbum? Now(Album album, IEnumerable<OwnSong> songs)
    {
        var named = Named(album.Title, songs);
        // The first check may have told the folders since the page was opened: then it is the album of the same people.
        var whose = SongMatching.Fold(album.ArtistLine);
        return named.FirstOrDefault(a => a.Key == album.ProviderID) ?? named.FirstOrDefault(a => a.Songs.Any(s => Names(s).Any(n => whose.Contains(SongMatching.Fold(n), StringComparison.Ordinal))));
    }

    /// <summary>An album's songs in its order; an artist's by album.</summary>
    public static List<OwnSong> Of(MediaItem group, IEnumerable<OwnSong> songs)
    {
        if (group is MediaItem.AlbumItem { Album: var album }) return [.. Now(album, songs)?.Songs ?? []];
        var key = group is MediaItem.ArtistItem { Artist: var artist } ? artist.ProviderID : "";
        return [.. songs.Where(s => Names(s).Any(n => YourMusicResults.Fold(n) == key)).OrderBy(s => s.Album is null).ThenBy(s => s.Year ?? 0).ThenBy(s => s.Album, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.Disc ?? 0).ThenBy(s => s.Number ?? 0).ThenBy(s => s.ShownTitle, StringComparer.CurrentCultureIgnoreCase)];
    }
}
