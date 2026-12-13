using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>A like, or something saved to the library or taken out of it here, for the lists already loaded
/// (ListOrder.swift).</summary>
public sealed record LibraryEdit(MediaItem Item, bool Added)
{
    /// <summary>The lists it shows in. Spotify's songs are its liked songs.</summary>
    public bool BelongsIn(LibraryKind kind) => (Item, kind) switch
    {
        (MediaItem.TrackItem, LibraryKind.LikedSongs) or (MediaItem.AlbumItem, LibraryKind.Albums) or (MediaItem.ArtistItem, LibraryKind.Artists)
            or (MediaItem.PlaylistItem, LibraryKind.Playlists) => true,
        (MediaItem.TrackItem, LibraryKind.Songs) => Item.Provider == ProviderId.Spotify,
        _ => false,
    };

    /// <summary>Makes the change in a list of each service's part after the other, newest first.</summary>
    public void ApplyTo(List<MediaItem> items)
    {
        if (!Added) items.RemoveAll(i => i.Id == Item.Id);
        else if (items.All(i => i.Id != Item.Id)) items.Insert(items.FindIndex(i => i.Provider == Item.Provider) is var first and >= 0 ? first : items.Count, Item);
    }
}

/// <summary>What is saved on the services: the changes made here, and the lists Search › Your Music looks through
/// (YourMusicSearch.swift).</summary>
public sealed partial class AppModel
{
    private readonly List<LibraryEdit> _edits = [];
    public IReadOnlyList<LibraryEdit> LibraryEdits => _edits;
    public event Action? LibraryEdited;

    private void NoteEdit(MediaItem item, bool added)
    {
        var edit = new LibraryEdit(item, added);
        _edits.Add(edit);
        foreach (var kind in SavedKinds)
        {
            if (!edit.BelongsIn(kind) || Provider(item.Provider) is not { } service) continue;
            if (_savedLists.TryGetValue(SavedKey(service, kind), out var read) && read is { IsCompletedSuccessfully: true, Result: var known }) edit.ApplyTo(known);
            else _savedLists.Remove(SavedKey(service, kind));
        }
        LibraryEdited?.Invoke();
    }

    /// <summary>These came from the library: their menus offer to take them out, and songs are known as liked.</summary>
    public void NoteSaved(IEnumerable<MediaItem> items)
    {
        foreach (var item in items)
            if (item is MediaItem.TrackItem { Track: var track }) _likes.TryAdd(LikeKey(track), true);
            else _saved.TryAdd(item.Id, true);
    }

    private static readonly LibraryKind[] SavedKinds = [LibraryKind.Playlists, LibraryKind.Albums, LibraryKind.Artists];
    /// <summary>Read once for each account, also for searches that come meanwhile.</summary>
    private readonly Dictionary<string, Task<List<MediaItem>>> _savedLists = [];

    private static string SavedKey(IMusicProvider service, LibraryKind kind) => $"{service.Id}:{kind}:{service.Session.Identity.AccountId}";

    /// <summary>The saved playlists, albums and artists that match, all services at once, and the services that didn't
    /// answer.</summary>
    public async Task<(IReadOnlyList<MediaItem> Items, IReadOnlyList<ProviderId> Unanswered)> YourSavedThingsAsync(string query)
    {
        await ReadyAsync();
        var words = YourMusicResults.Words(query);
        if (words.Count == 0) return ([], []);
        var found = await Task.WhenAll(LibraryProviders.ToList().Select(OfServiceAsync));
        return ([.. found.SelectMany(f => f.Items).Where(i => YourMusicResults.Matches(words, i switch
        {
            MediaItem.PlaylistItem { Playlist: var p } => $"{p.Title} {p.Owner}",
            MediaItem.AlbumItem { Album: var a } => $"{a.Title} {a.ArtistLine}",
            MediaItem.ArtistItem { Artist: var a } => a.Name,
            _ => "",
        }))], [.. found.Where(f => !f.Answered).Select(f => f.Service)]);

        // One list of a service after the other; a list that fails is asked for again at the next search.
        async Task<(ProviderId Service, List<MediaItem> Items, bool Answered)> OfServiceAsync(IMusicProvider service)
        {
            var (items, answered) = (new List<MediaItem>(), true);
            foreach (var kind in SavedKinds)
            {
                var key = SavedKey(service, kind);
                var reading = _savedLists.TryGetValue(key, out var known) && !known.IsFaulted && !known.IsCanceled ? known : _savedLists[key] = WholeLibraryAsync(service, kind, 10);
                try { items.AddRange(await reading); }
                catch (Exception e)
                {
                    Log.Error($"your music, {kind} on {service.Id.RawValue()}", e);
                    answered = false;
                }
            }
            return (service.Id, items, answered);
        }
    }
}
