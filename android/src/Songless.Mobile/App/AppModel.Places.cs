using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>A playlist (or a pinned album) as Library lists it: a Songless one or a service's.</summary>
public sealed record ListedPlaylist(PlaylistRef Ref, Mix? Mix, MediaItem? Item)
{
    public string Title => Mix?.Title ?? Item!.Title;
    public string? Cover => ArtworkLoader.AddressOf(Item?.Artwork, 300)?.ToString();

    public static ListedPlaylist Of(Mix mix) => new(PlaylistRef.Mix(mix.Id), mix, null);

    /// <summary>Null for a song or an artist.</summary>
    public static ListedPlaylist? Of(MediaItem item) => item switch
    {
        MediaItem.PlaylistItem { Playlist: var p } => new(PlaylistRef.Service(p.Provider, p.ProviderID), null, item),
        MediaItem.AlbumItem { Album: var a } => new(PlaylistRef.Album(a.Provider, a.ProviderID), null, item),
        _ => null,
    };
}

/// <summary>Folders and pins as Library shows and changes them: what <see cref="PlaylistFolders"/> and
/// <see cref="MixStore"/> keep, put together (AppModel+Places.swift).</summary>
public sealed partial class AppModel
{
    /// <summary>Folders in Library and pinned service playlists.</summary>
    public PlaylistFolders Folders { get; private set; } = null!;

    /// <summary>A folder was opened or closed.</summary>
    public event Action? FoldersOpened;

    private void OpenFolders()
    {
        Folders = new PlaylistFolders(SharedRecords);
    }

    /// <summary>The Songless playlists where they belong, with the services' playlists and albums that are pinned or in a
    /// folder.</summary>
    public PlaylistFolders.Shelf<ListedPlaylist> Shelf() =>
        Folders.Arrange(Mixes.Sorted.Select(ListedPlaylist.Of).Concat(Folders.Placed.Select(Kept).OfType<ListedPlaylist>()), p => p.Ref, p => p.Title, p => p.Mix?.Pinned?.ToUnixTimeMilliseconds());

    /// <summary>What is kept about a service's playlist or album, while the service can open it; newer from the service's
    /// own list when that was loaded.</summary>
    private ListedPlaylist? Kept(PlaylistRef playlist)
    {
        var (name, id) = playlist.ServiceAlbum ?? playlist.ServicePlaylist ?? default;
        if (name is null || ProviderIdExtensions.Parse(name) is not { } service || Folders.PlaceOf(playlist) is not { } place) return null;
        // Nothing on Spotify opens without its account.
        if (Provider(service) is not { } provider || (service == ProviderId.Spotify && !provider.IsSignedIn)) return null;
        var art = Uri.TryCreate(place.Cover, UriKind.Absolute, out var url) ? Artwork.FromUrl(url) : null;
        var title = place.Title ?? "";
        if (playlist.ServiceAlbum is not null)
            return title.Length == 0 ? null : ListedPlaylist.Of(MediaItem.Of(new Album { ProviderID = id, Provider = service, Title = title, Artwork = art }));
        if (KnownPlaylists(service).FirstOrDefault(p => p.ProviderID == id) is { } own) return ListedPlaylist.Of(MediaItem.Of(own));
        return title.Length == 0 ? null : ListedPlaylist.Of(MediaItem.Of(new Playlist { ProviderID = id, Provider = service, Title = title, Artwork = art }));
    }

    /// <summary>The listener's playlists on a service, as far as they were loaded.</summary>
    public IReadOnlyList<Playlist> KnownPlaylists(ProviderId service) =>
        [.. Cached<OpenMusic.Core.Page<MediaItem>>("library:playlists:" + service.RawValue())?.Items.OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist) ?? []];

    public void Open(ListedPlaylist playlist)
    {
        if (playlist.Mix is { } mix) Open(new Pages.MixPage(mix.Id));
        else if (playlist.Item is { } item) Open(item);
    }

    // MARK: Pins

    /// <summary>Every pin in its order, with its time (Unix ms).</summary>
    public IReadOnlyList<(PlaylistRef Id, long At)> Pins =>
        [.. Mixes.All.Where(m => m.Pinned is not null).Select(m => (PlaylistRef.Mix(m.Id), m.Pinned!.Value.ToUnixTimeMilliseconds()))
            .Concat(Folders.Pinned.Select(p => (p, Folders.PinnedAt(p) ?? 0))).OrderBy(p => p.Item2)];

    public bool IsPinned(ListedPlaylist playlist) => playlist.Mix is { } mix ? Mixes.Get(mix.Id)?.Pinned is not null : Folders.PinnedAt(playlist.Ref) is not null;

    public void SetPinned(ListedPlaylist playlist, bool on)
    {
        if (playlist.Mix is { } mix) Mixes.SetPinned(mix.Id, on);
        else Folders.SetPinned(playlist.Ref, on, playlist.Title, playlist.Cover, after: Pins is [.., var last] ? last.At : 0);
    }

    /// <summary>Puts a pin at the place of another one. The rows shown may lack a pin whose service isn't signed in:
    /// places are looked up among all pins.</summary>
    public void MovePin(PlaylistRef playlist, PlaylistRef onto)
    {
        var pins = Pins;
        int from = pins.ToList().FindIndex(p => p.Id == playlist), to = pins.ToList().FindIndex(p => p.Id == onto);
        if (from < 0 || to < 0 || from == to) return;
        var times = PlaylistFolders.PinOrder(pins, from, to, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Mixes.SetPinTimes(times.Where(t => t.Key.MixId is not null).ToDictionary(t => t.Key.MixId!.Value, t => DateTimeOffset.FromUnixTimeMilliseconds(t.Value)));
        Folders.SetPinTimes(times);
    }

    // MARK: Folders

    /// <summary>Into a folder, or out of its own (null), with Undo.</summary>
    public void MoveToFolder(ListedPlaylist playlist, string? folder)
    {
        var before = Folders.FolderOf(playlist.Ref);
        if (before == folder) return;
        if (!Put(folder))
        {
            Show(L.T("There is no room for more playlists in folders."), "exclamationmark.triangle.fill");
            return;
        }
        if (folder is not null) SetFolderOpen(folder, true);
        Show(folder is not null && Folders.Get(folder) is { } now ? L.F("Moved “%@” to %@", playlist.Title, now.Name) : L.F("Took “%@” out of its folder", playlist.Title), "folder", () => Put(before));

        bool Put(string? into) => playlist.Mix is null ? Folders.Put(playlist.Ref, into, playlist.Title, playlist.Cover) : Folders.Put(playlist.Ref, into);
    }

    /// <summary>New Folder: the playlist goes into it right away.</summary>
    public void CreateFolder(string name, ListedPlaylist? playlist)
    {
        if (Folders.Create(name) is not { } folder)
        {
            if (!Folders.CanCreate) Show(L.T("There is no room for more folders."), "exclamationmark.triangle.fill");
            return;
        }
        SetFolderOpen(folder.Id, true);
        if (playlist is not null) MoveToFolder(playlist, folder.Id);
    }

    /// <summary>Only the folder goes; its playlists stay in Library. Undo brings it back with everything in it.</summary>
    public void DeleteFolder(string id)
    {
        if (Folders.Delete(id) is { } folder)
            Show(L.F("Deleted the folder “%@”. Its playlists are still in Library.", folder.Name), "trash", () => Folders.Restore(folder));
    }

    /// <summary>Whether the folder shows what's in it, on this phone.</summary>
    public bool IsFolderOpen(string id) => Settings.OpenFolders.Contains(id);

    public void SetFolderOpen(string id, bool open)
    {
        if (IsFolderOpen(id) == open) return;
        // Folders that are gone are forgotten on the way.
        Settings.OpenFolders.RemoveAll(f => f == id || Folders.Get(f) is null);
        if (open) Settings.OpenFolders.Add(id);
        Settings.Save();
        FoldersOpened?.Invoke();
    }
}
