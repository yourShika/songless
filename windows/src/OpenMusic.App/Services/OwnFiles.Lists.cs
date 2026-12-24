using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>The listener's files as lists that play: all of them, an album, an artist; and what rows and pages say of a song.</summary>
public sealed partial class OwnFiles
{
    /// <summary>What the lists of Your Files are played from starts with this (<see cref="PlaybackContext.Id"/>).</summary>
    public const string ContextId = "songless-own";

    internal static CultureInfo Culture => CultureInfo.CurrentUICulture;

    public static PlaybackContext ContextOfAll => new(PlaybackContextKind.Playlist, Strings.T("Your Files"), ContextId);
    /// <summary>An album stays in its order without a transition where Gapless Albums says so, as a service's does.</summary>
    public static PlaybackContext ContextOf(OwnAlbum album) => new(PlaybackContextKind.Album, album.Title, $"{ContextId}:album:{album.Key}");
    public static PlaybackContext ContextOf(OwnArtist artist) => new(PlaybackContextKind.Artist, artist.Name, $"{ContextId}:artist:{artist.Key}");

    /// <summary>The songs a list played from has now.</summary>
    public IReadOnlyList<Track> SongsOf(string context)
    {
        var key = context[(context.LastIndexOf(':') + 1)..];
        var songs = context.StartsWith(ContextId + ":album:", StringComparison.Ordinal) ? Album(key)?.Songs
            : context.StartsWith(ContextId + ":artist:", StringComparison.Ordinal) ? Artist(key)?.Songs
            : OwnShelves.Sorted(Library.Shown, OwnSort.Added, Culture);
        return [.. (songs ?? []).Select(s => s.Track)];
    }

    /// <summary>Until the next change: several places ask for one page.</summary>
    private IReadOnlyList<OwnAlbum>? _albums;
    private IReadOnlyList<OwnArtist>? _artists;
    private IReadOnlyList<OwnAlbum> Albums => _albums ??= OwnShelves.Albums(Library.Shown, Culture);
    private IReadOnlyList<OwnArtist> Artists => _artists ??= OwnShelves.Artists(Library.Shown, Culture);

    public OwnAlbum? Album(string key) => Albums.FirstOrDefault(a => a.Key == key);
    public OwnArtist? Artist(string key) => Artists.FirstOrDefault(a => a.Key == key);

    /// <summary>The album among the files that has this song; null for one this PC doesn't know.</summary>
    public OwnAlbum? AlbumOf(Track track) => Known(track) is { Album: { Length: > 0 } } song ? Albums.FirstOrDefault(a => a.Songs.Any(s => s.Id == song.Id)) : null;

    /// <param name="name">Null: the first one the song names.</param>
    public OwnArtist? ArtistOf(Track track, string? name = null) => Known(track) is { } song && (name ?? song.ShownArtists.FirstOrDefault()) is { Length: > 0 } wanted
        ? Artists.FirstOrDefault(a => Core.Support.SongMatching.Fold(a.Name) == Core.Support.SongMatching.Fold(wanted)) : null;

    private OwnSong? Known(Track track) => track.IsOwn && Library.Song(track.Id) is { } song && !Library.IsHidden(song.Id) ? song : null;

    /// <summary>What a row says before the artist.</summary>
    /// <param name="From">The service it plays from, as its file isn't here.</param>
    /// <param name="Trouble">Why it doesn't play from its file, where nothing else plays for it.</param>
    public sealed record Mark(ProviderId? From, string? Trouble)
    {
        /// <summary>It plays from its file. Not null: a row's binding isn't asked again for a value that became null.</summary>
        public static readonly Mark None = new(null, null);
    }

    public Mark? MarkOf(Track track)
    {
        if (!track.IsOwn || IsHere(track)) return null;
        NoteCover(track);
        if (MatchOf(track) is { } match) return new Mark(match.Provider, null);
        return new Mark(null, Library.Song(track.Id)?.State switch
        {
            OwnState.Damaged => Strings.T("This file is damaged."),
            OwnState.Protected => Strings.T("This file is copy-protected. Songless can't play it."),
            OwnState.Unsupported => Strings.T("This device can't play this format."),
            _ => Strings.T("File not found."),
        });
    }

    /// <summary>The match in one line: its title and artist, how it came about, or that there is none.</summary>
    public string MatchLine(Track track)
    {
        if (Links.Of(track) is { } link)
            return string.Join(" · ", new[] { link.Song is { } song ? $"{song.DisplayTitle}, {song.ArtistLine}" : Strings.T("None"), link.Song?.Provider.DisplayName(), HowMatched(link) }.Where(s => !string.IsNullOrEmpty(s)));
        return Library.Song(track.Id) is { Looked: not null } ? Strings.T("Nothing found") : Strings.T("Not searched yet");
    }

    internal static string HowMatched(OwnMatch link) => link.ByHand ? Strings.T("Chosen by you") : Strings.T("Found automatically");

    /// <summary>Remove from Songless: the songs leave Your Files, with Undo. Their files stay, and so do playlists.</summary>
    public void Remove(IReadOnlyList<Track> tracks)
    {
        var ids = tracks.Where(t => Known(t) is not null).Select(t => t.Id).Distinct().ToList();
        if (ids.Count == 0) return;
        Library.Hide(ids);
        _services.Undo.Register(Strings.T("Remove from Songless"), () => Library.Show(ids));
        var said = ids.Count == 1 ? Strings.T("Removed from Your Files") + ". " + Strings.T("The file stays where it is.") : Strings.F("{0} songs removed from Your Files", ids.Count);
        ShellPage.Current.ShowNotice(said, InfoBarSeverity.Success, Strings.T("Undo"), () => ShellPage.Current.Undo());
    }

    // MARK: Pickers

    /// <summary>The endings of the files picked and dropped.</summary>
    internal static async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary };
        foreach (var ending in OwnScan.Endings) picker.FileTypeFilter.Add("." + ending);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWindow?.Hwnd ?? 0);
        return [.. (await picker.PickMultipleFilesAsync()).Select(f => f.Path).Where(p => p.Length > 0)];
    }

    internal static async Task<string?> PickFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWindow?.Hwnd ?? 0);
        return (await picker.PickSingleFolderAsync())?.Path is { Length: > 0 } path ? path : null;
    }
}
