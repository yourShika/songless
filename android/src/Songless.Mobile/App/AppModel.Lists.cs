using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Mobile.Lists;
using Songless.Devices;

namespace Songless.Mobile.App;

/// <summary>The listener's own playlists beside their songs: smart and linked ones, the whole list behind an item, and
/// what adding and removing says (AppModel.swift, PlaylistLists.swift).</summary>
public sealed partial class AppModel
{
    /// <summary>Playlists that fill themselves.</summary>
    public SmartPlaylists Smart { get; private set; } = null!;
    /// <summary>Playlists that follow one on a service.</summary>
    public PlaylistLinks Links { get; private set; } = null!;

    private void OpenLists(string? directory)
    {
        _data = directory;
        OpenFolders();
        Smart = new SmartPlaylists(this, directory);
        Links = new PlaylistLinks(this, directory);
        Mixes.FillsItself = id => Smart.IsSmart(id) || Links.IsLinked(id);
    }

    /// <summary>What smart and linked playlists do by themselves, from a few minutes after the start on.</summary>
    private void StartLists()
    {
        Smart.Start();
        Links.Start();
    }

    /// <summary>Whether the listener puts songs into a Songless playlist and orders them. A smart one does that itself.</summary>
    public bool TakesSongs(Guid id) => !Smart.IsSmart(id);

    /// <summary>The Songless playlists songs can be added to.</summary>
    public IReadOnlyList<Mix> MixesToAddTo => [.. Mixes.Sorted.Where(m => TakesSongs(m.Id))];

    /// <summary>The songs behind a stand-in's copies: what a playlist keeps is the song the listener chose.</summary>
    private static IReadOnlyList<Track> Chosen(IEnumerable<Track> tracks) => [.. tracks.Select(SmartLibrary.Chosen)];

    // MARK: Whole lists

    /// <summary>The songs behind an item.</summary>
    /// <param name="IsPartial">Pages of a long playlist didn't load.</param>
    /// <param name="Total">The songs the service counts in it.</param>
    public sealed record TrackList(IReadOnlyList<Track> Tracks, PlaybackContext? Context = null, bool IsPartial = false, int? Total = null)
    {
        /// <summary>"Only 300 of 800 songs could be loaded."</summary>
        public string Note => Total is { } total && total > Tracks.Count ? L.F("Only %lld of %lld songs could be loaded.", Tracks.Count, total)
            : L.F("Only the first %lld songs could be loaded.", Tracks.Count);
    }

    /// <summary>Every song behind an item. Null when it couldn't be loaded (the listener is told).</summary>
    public async Task<TrackList?> AllTracksAsync(MediaItem item)
    {
        try
        {
            if (item is not MediaItem.PlaylistItem { Playlist: var playlist })
            {
                var (tracks, context) = await TracksAsync(item);
                return new TrackList(tracks, context);
            }
            var provider = Provider(playlist.Provider) ?? throw ProviderException.NotFound();
            var detail = await CachedAsync("playlist:" + playlist.Id, () => provider.KeptPlaylistAsync(playlist.ProviderID));
            var pager = new PlaylistPager(detail);
            await pager.LoadRestAsync((token, ct) => provider.KeptTracksAsync(token, ct));
            return new TrackList([.. pager.Tracks], PlaybackContext.ForPlaylist(detail.Playlist), pager.IsPartial, detail.Playlist.TrackCount ?? playlist.TrackCount);
        }
        catch (Exception e)
        {
            Report(e);
            return null;
        }
    }

    /// <summary>True when the list is whole, or the listener takes the part that loaded.</summary>
    public static Task<bool> ConfirmedAsync(TrackList list) => list.IsPartial
        ? Ask.YesNoAsync(L.T("The Whole Playlist Couldn't Be Loaded"), list.Note + " " + L.T("Continue with these anyway?"), L.T("Continue"))
        : Task.FromResult(true);

    /// <summary>A list of a service's library from its first page to its last, at most <paramref name="pages"/> pages. A page that fails throws:
    /// a part isn't the whole.</summary>
    public static async Task<List<MediaItem>> WholeLibraryAsync(IMusicProvider service, LibraryKind kind, int pages = 50)
    {
        var items = new List<MediaItem>();
        var used = new HashSet<string>();
        string? token = null;
        do
        {
            var page = await service.LibraryAsync(kind, token);
            items.AddRange(page.Items);
            token = page.Continuation;
        }
        while (token is not null && used.Add(token) && used.Count < pages);
        return items;
    }

    public async Task<IReadOnlyList<Track>> WholeLikedSongsAsync(IMusicProvider service) =>
        [.. (await WholeLibraryAsync(service, LibraryKind.LikedSongs)).OfType<MediaItem.TrackItem>().Select(t => t.Track)];

    // MARK: Adding and removing

    /// <summary>Adds a song, or everything behind an album, playlist or artist, to one of the listener's own playlists.</summary>
    public async void Add(MediaItem item, Guid mix)
    {
        if (await AllTracksAsync(item) is { } list && await ConfirmedAsync(list)) Add(list.Tracks, mix);
    }

    public void Add(IReadOnlyList<Track> tracks, Guid id)
    {
        if (tracks.Count == 0 || Mixes.Get(id) is not { } mix) return;
        LastPlaylist = "mix:" + id;
        var added = Mixes.Add(Chosen(tracks), id);
        Suggestions.Added(tracks);
        if (added == 0) Show(L.F(tracks.Count == 1 ? "Already in %@" : "Already all in %@", mix.Title), "checkmark.circle");
        else Show(added == 1 ? L.F("Added to %@", mix.Title) : L.F("Added %lld songs to %@", added, mix.Title), "text.badge.plus");
    }

    /// <summary>From a list whose rows show by themselves what is in.</summary>
    public void AddQuietly(Track track, Guid id)
    {
        if (Mixes.Add(Chosen([track]), id) > 0) LastPlaylist = "mix:" + id;
    }

    /// <summary>The listener's playlists, files and songs that match, from what is on this phone: asks no service anything.</summary>
    public async Task<YourMusicResults> YourSongsAsync(string query)
    {
        var (mixes, plays, recent, liked) = (Mixes.All.ToList(), await SongFacts.Plays(), Player.RecentlyPlayed.ToList(), await Smart.LikedSongsAsync(read: false));
        var own = Own.Library.Search(query).Take(500).Select(s => s.Track).ToList();
        // Thousands of songs: off the UI thread.
        return await Task.Run(() => YourMusicResults.Search(query, mixes, plays, recent, liked.Select(MediaItem.Of), SongFacts.Downloads().Select(d => d.Track), own: own));
    }

    /// <summary>Adds the item's songs to one of the listener's playlists on its own service.</summary>
    public async void Add(MediaItem item, Playlist playlist)
    {
        if (await AllTracksAsync(item) is { Tracks.Count: > 0 } list && await ConfirmedAsync(list)) await AddAsync(list.Tracks, playlist);
    }

    /// <summary>Returns whether they went in.</summary>
    public async Task<bool> AddAsync(IReadOnlyList<Track> tracks, Playlist playlist)
    {
        if (Provider(playlist.Provider) is not { } provider || tracks.Count == 0) return false;
        try
        {
            // In batches; after a write that may have landed anyway the playlist is read again, so nothing goes in twice
            // (audit 2026-12-20, BUG-11).
            await PlaylistAdds.Shared.AddAsync(provider, Chosen(tracks), playlist.ProviderID, null);
            Suggestions.Added(tracks);
            LastPlaylist = "service:" + playlist.Id;
            Forget("playlist:" + playlist.Id);
            Show(tracks.Count == 1 ? L.F("Added to %@", playlist.Title) : L.F("Added %lld songs to %@", tracks.Count, playlist.Title), "text.badge.plus");
            return true;
        }
        catch (PlaylistAddException e)
        {
            Forget("playlist:" + playlist.Id);
            Show(L.F("Added %lld of %lld songs to %@. %@", e.Added, e.Total, playlist.Title, e.Message), "exclamationmark.triangle");
            return false;
        }
        catch (Exception e)
        {
            Report(e);
            return false;
        }
    }

    /// <summary>A new playlist with everything behind an item.</summary>
    public async void CreateMix(string title, MediaItem item)
    {
        if (await AllTracksAsync(item) is { } list && await ConfirmedAsync(list)) NewMix(title, list.Tracks);
    }

    public Mix NewMix(string title, IReadOnlyList<Track> tracks)
    {
        var mix = Mixes.Create(title, Chosen(tracks));
        if (tracks.Count > 0) LastPlaylist = "mix:" + mix.Id;
        Show(L.F(tracks.Count == 0 ? "Created %@" : "Added to %@", mix.Title), "text.badge.plus");
        return mix;
    }

    /// <summary>Takes songs out of a Songless playlist, with Undo. A smart playlist doesn't find them again.</summary>
    public void Remove(IReadOnlyList<Track> tracks, Guid id)
    {
        if (Mixes.Get(id) is not { } mix) return;
        var ids = tracks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var gone = mix.Tracks.Select((track, at) => (track, at)).Where(t => ids.Contains(t.track.Id)).ToList();
        if (gone.Count == 0) return;
        Mixes.SetTracks(id, mix.Tracks.Where(t => !ids.Contains(t.Id)), keep: gone.Count > 1);
        var takeBack = Smart.LeaveOut(id, [.. ids]);
        Show(L.F("Removed from %@", mix.Title), "minus.circle", () =>
        {
            takeBack();
            if (Mixes.Get(id) is not { } now) return;
            var list = now.Tracks.ToList();
            foreach (var (track, at) in gone)
                if (list.All(t => t.Id != track.Id)) list.Insert(Math.Min(at, list.Count), track);
            Mixes.SetTracks(id, list);
        });
    }

    /// <summary>Other songs, or another order, for a Songless playlist, with Undo.</summary>
    /// <param name="exactly">These songs and no others. Else songs that came in meanwhile stay, at the end, and songs that
    /// went meanwhile stay out.</param>
    public void Rearrange(Guid id, IReadOnlyList<Track> tracks, string said, string symbol, bool exactly = false)
    {
        if (Mixes.Get(id) is not { } mix) return;
        var before = mix.Tracks;
        if (!exactly)
        {
            var here = before.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            var listed = tracks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            tracks = [.. tracks.Where(t => here.Contains(t.Id)), .. before.Where(t => !listed.Contains(t.Id))];
        }
        if (!Mixes.SetTracks(id, tracks, keep: true)) return;
        Show(said, symbol, () => Mixes.SetTracks(id, before));
    }

    /// <summary>A service's playlist in an order for Flow, as a new playlist.</summary>
    public async void SortForFlow(Playlist playlist)
    {
        if (await AllTracksAsync(MediaItem.Of(playlist)) is { Tracks.Count: > 1 } list && await ConfirmedAsync(list)) ShowSheet(new Lists.FlowOrderSheet(playlist.Title, list.Tracks, null));
    }

    public void Delete(Mix mix)
    {
        if (Mixes.Delete(mix.Id) is not { } gone) return;
        Show(L.F("Deleted “%@”", mix.Title), "trash", () => Mixes.Reinsert(gone.Mix, gone.Index));
    }

    /// <summary>The playlist keeps the songs it has and no longer fills itself.</summary>
    public void MakeNormal(Mix mix) => Show(L.F("“%@” is a normal playlist now and keeps its songs.", mix.Title), "music.note.list", Smart.MakeNormal(mix.Id));

    // MARK: The playlist last added to

    /// <summary>Where songs were added last, offered first in every menu: "mix:" and a Songless playlist's id, or
    /// "service:" and a service playlist's.</summary>
    public string? LastPlaylist
    {
        get => Settings.LastPlaylist;
        private set
        {
            if (Settings.LastPlaylist == value) return;
            Settings.LastPlaylist = value;
            Settings.Save();
        }
    }
}

public sealed partial class MobileSettings
{
    public string? LastPlaylist { get; set; }
    /// <summary>Folders in Library that show what is in them.</summary>
    public List<string> OpenFolders { get; set; } = [];
}
