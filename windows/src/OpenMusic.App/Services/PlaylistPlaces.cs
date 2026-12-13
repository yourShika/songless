using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>A playlist (or a pinned album) as Library and the pane list it: a Songless one or a service's.</summary>
public sealed record ListedPlaylist(PlaylistRef Ref, Mix? Mix, MediaItem? Item)
{
    /// <summary>Shown from what is kept about it: whose it is and whether it is in a library isn't known.</summary>
    public bool IsKept { get; init; }

    public string Title => Mix?.Title ?? Item!.Title;

    /// <summary>For the menus: it is in its service's library, or that isn't known.</summary>
    public bool? InLibrary => IsKept && Item is MediaItem.PlaylistItem ? null : Item is MediaItem.PlaylistItem;

    /// <summary>What shows of it: another one, and it is drawn anew.</summary>
    public object Looks => (Mix, Title, Cover, InLibrary, (Item as MediaItem.PlaylistItem)?.Playlist is { } p ? (p.Owner, p.IsEditable) : default);

    /// <summary>What opens it (<see cref="ShellPage.Navigate"/>).</summary>
    public string Tag => Mix is { } mix ? "mix:" + mix.Id : Item switch
    {
        MediaItem.AlbumItem a => "album:" + AppServices.PageId(a.Album.Provider, a.Album.ProviderID),
        MediaItem.PlaylistItem p => "playlist:" + AppServices.PageId(p.Playlist.Provider, p.Playlist.ProviderID),
        _ => "library",
    };

    public string? Cover => Item?.Artwork?.Url(300)?.ToString();

    public static ListedPlaylist Of(Mix mix) => new(PlaylistRef.Mix(mix.Id), mix, null);
    public static ListedPlaylist Of(Playlist playlist) => new(PlaylistRef.Service(playlist.Provider, playlist.ProviderID), null, MediaItem.Of(playlist));
    public static ListedPlaylist Of(Album album) => new(PlaylistRef.Album(album.Provider, album.ProviderID), null, MediaItem.Of(album));
}

/// <summary>Folders and pins as the app shows and changes them (iOS: AppModel+Places.swift): what <see cref="PlaylistFolders"/>
/// and <see cref="MixStore"/> keep, put together.</summary>
public static class PlaylistPlaces
{
    private static PlaylistFolders Folders => App.Services.Folders;
    private static MixStore Mixes => App.Services.Mixes;

    /// <summary>The playlists where they belong. Pinned and filed ones that aren't in a library (an album, a playlist from
    /// Home) are shown from what is kept about them.</summary>
    /// <param name="library">The signed-in services' own playlists, as loaded.</param>
    public static PlaylistFolders.Shelf<ListedPlaylist> Arrange(IEnumerable<MediaItem.PlaylistItem> library)
    {
        var all = Mixes.Sorted.Select(ListedPlaylist.Of).Concat(library.Select(p => ListedPlaylist.Of(p.Playlist))).DistinctBy(p => p.Ref).ToList();
        var known = all.Select(p => p.Ref).ToHashSet();
        all.AddRange(Folders.Placed.Where(p => !known.Contains(p)).Select(Kept).OfType<ListedPlaylist>());
        return Folders.Arrange(all, p => p.Ref, p => p.Title, p => p.Mix?.Pinned?.ToUnixTimeMilliseconds());
    }

    /// <summary>What is kept about a playlist or album, while its service can open it.</summary>
    private static ListedPlaylist? Kept(PlaylistRef playlist)
    {
        if (Folders.PlaceOf(playlist)?.Title is not { Length: > 0 } title) return null;
        var (provider, id) = playlist.ServiceAlbum ?? playlist.ServicePlaylist ?? default;
        if (provider is null || ProviderIdExtensions.Parse(provider) is not { } service || !App.Services.Has(service)) return null;
        // Nothing on Spotify opens without its account.
        if (service == ProviderId.Spotify && !App.Services.ProviderFor(service).IsSignedIn) return null;
        var art = Uri.TryCreate(Folders.PlaceOf(playlist)?.Cover, UriKind.Absolute, out var url) ? Artwork.FromUrl(url) : null;
        if (playlist.ServiceAlbum is not null) return ListedPlaylist.Of(new Album { ProviderID = id, Provider = service, Title = title, Artwork = art });
        // The library may have been loaded before, and knows more.
        if (LibraryPlaylists.Known(service).FirstOrDefault(p => p.ProviderID == id) is { } real) return ListedPlaylist.Of(real);
        return ListedPlaylist.Of(new Playlist { ProviderID = id, Provider = service, Title = title, Artwork = art }) with { IsKept = true };
    }

    // MARK: Pins

    /// <summary>Every pin in its order, with its time (Unix ms).</summary>
    public static IReadOnlyList<(PlaylistRef Id, long At)> Pins =>
        [.. Mixes.Sorted.Where(m => m.Pinned is not null).Select(m => (PlaylistRef.Mix(m.Id), m.Pinned!.Value.ToUnixTimeMilliseconds()))
            .Concat(Folders.Pinned.Select(p => (p, Folders.PinnedAt(p) ?? 0))).OrderBy(p => p.Item2)];

    public static bool IsPinned(PlaylistRef playlist) => playlist.MixId is { } mix ? Mixes.Get(mix)?.Pinned is not null : Folders.PinnedAt(playlist) is not null;

    public static void SetPinned(ListedPlaylist playlist, bool on)
    {
        if (playlist.Mix is { } mix) Mixes.SetPinned(mix.Id, on);
        else Folders.SetPinned(playlist.Ref, on, playlist.Title, playlist.Cover, after: Pins is [.., var last] ? last.At : 0);
    }

    /// <summary>Puts a pin at another place among the pins.</summary>
    public static void MovePin(PlaylistRef playlist, int to)
    {
        var pins = Pins;
        var times = PlaylistFolders.PinOrder(pins, pins.ToList().FindIndex(p => p.Id == playlist), to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Mixes.SetPinTimes(times.Where(t => t.Key.MixId is not null).ToDictionary(t => t.Key.MixId!.Value, t => DateTimeOffset.FromUnixTimeMilliseconds(t.Value)));
        Folders.SetPinTimes(times);
    }

    // MARK: Folders

    /// <summary>Moves playlists into a folder, or out of theirs (null). Returns what undoes it; null when there was no room.</summary>
    public static Action? Put(IReadOnlyList<ListedPlaylist> playlists, string? folder)
    {
        var before = playlists.Select(p => (Playlist: p, Folder: Folders.FolderOf(p.Ref))).ToList();
        if (!Folders.Put([.. playlists.Select(p => p.Ref)], folder, About(playlists))) return null;
        if (folder is not null) SetOpen(folder, true);
        return () =>
        {
            foreach (var group in before.GroupBy(b => b.Folder)) Folders.Put([.. group.Select(b => b.Playlist.Ref)], group.Key, About(group.Select(b => b.Playlist)));
        };

        static Dictionary<PlaylistRef, (string, string?)> About(IEnumerable<ListedPlaylist> some) =>
            some.Where(p => p.Mix is null).DistinctBy(p => p.Ref).ToDictionary(p => p.Ref, p => (p.Title, p.Cover));
    }

    private static List<string> Opened => App.Services.Settings.Values.OpenFolders;

    /// <summary>Whether the folder shows what's in it, on this PC.</summary>
    public static bool IsOpen(string folder) => Opened.Contains(folder);

    /// <summary>A folder was opened or closed.</summary>
    public static event Action? OpenChanged;

    public static void SetOpen(string folder, bool open, bool quiet = false)
    {
        if (IsOpen(folder) == open) return;
        // Folders that are gone are forgotten on the way.
        Opened.RemoveAll(id => id == folder || Folders.Get(id) is null);
        if (open) Opened.Add(folder);
        App.Services.Settings.Save();
        if (!quiet) OpenChanged?.Invoke();
    }
}

/// <summary>The playlist or folder being dragged, from the pane or Library (as <see cref="Controls.TrackList.Dragged"/> for
/// songs).</summary>
public static class PlaylistDrag
{
    public static ListedPlaylist? Playlist { get; private set; }
    public static string? Folder { get; private set; }

    /// <summary>Lets <paramref name="element"/> be dragged as what it lists now.</summary>
    public static void Source(Microsoft.UI.Xaml.UIElement element, Func<(ListedPlaylist? Playlist, PlaylistFolder? Folder)> what)
    {
        element.CanDrag = true;
        element.DragStarting += (_, e) =>
        {
            (Playlist, var folder) = what();
            Folder = folder?.Id;
            if ((Playlist?.Title ?? folder?.Name) is not { } title)
            {
                e.Cancel = true;
                return;
            }
            e.Data.SetText(title);
            e.AllowedOperations = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        };
        element.DropCompleted += (_, _) => (Playlist, Folder) = (null, null);
    }

    /// <summary>What dropping it on <paramref name="onto"/> does, with the words for it; null: nothing.</summary>
    /// <param name="onto">A folder's id, a listed playlist, or neither (the list itself).</param>
    public static (string Caption, Action Run)? Drop(string? folder, ListedPlaylist? onto)
    {
        var folders = App.Services.Folders;
        if (Folder is { } moved)
        {
            if (folder is null || folder == moved) return null;
            var to = folders.All.ToList().FindIndex(f => f.Id == folder);
            return (Strings.T("Move Here"), () => folders.Move(moved, to));
        }
        if (Playlist is not { } playlist) return null;
        var now = folders.FolderOf(playlist.Ref);
        if (folder is not null)
        {
            if (playlist.Ref.ServiceAlbum is not null || now == folder || folders.Get(folder) is not { } target) return null;
            return (Strings.F("Move to {0}", target.Name), () => MediaMenus.MoveToFolder(playlist, folder));
        }
        if (onto is not null && onto.Ref != playlist.Ref && PlaylistPlaces.IsPinned(onto.Ref) && PlaylistPlaces.IsPinned(playlist.Ref))
        {
            var to = PlaylistPlaces.Pins.ToList().FindIndex(p => p.Id == onto.Ref);
            return (Strings.T("Move Here"), () => PlaylistPlaces.MovePin(playlist.Ref, to));
        }
        if (now is not null && (onto is null || folders.FolderOf(onto.Ref) is null)) return (Strings.T("Take Out of Folder"), () => MediaMenus.MoveToFolder(playlist, null));
        return null;
    }

    /// <summary>Takes drops on <paramref name="element"/>.</summary>
    public static void Accept(Microsoft.UI.Xaml.UIElement element, Func<(string? Folder, ListedPlaylist? Onto)> what)
    {
        element.AllowDrop = true;
        element.DragOver += (_, e) =>
        {
            var (folder, onto) = what();
            if (Drop(folder, onto) is not { } drop) return;
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            e.DragUIOverride.Caption = drop.Caption;
            e.Handled = true;
        };
        element.Drop += (_, e) =>
        {
            var (folder, onto) = what();
            if (Drop(folder, onto) is not { } drop) return;
            e.Handled = true;
            drop.Run();
        };
    }
}
