using System.Text.Json.Serialization;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessHubKit/PlaylistFolders.swift: folders in Library and where playlists stand (collections "folder"
// and "place", hub/PROTOCOL.md 7a). The same rules; no UI here.

/// <summary>A folder as the hub and the backup carry it; its id is a UUID in uppercase.</summary>
public sealed record FolderRecord
{
    public required string Name { get; init; }
    /// <summary>Unix ms.</summary>
    [JsonConverter(typeof(SharedTime))]
    public long Created { get; init; }
    /// <summary>Its place among the folders, once one was moved: the same scale as <see cref="Created"/>, which counts until
    /// then.</summary>
    [JsonConverter(typeof(SharedNumber))]
    public double? Order { get; init; }
}

/// <summary>Where a playlist stands; its id is a <see cref="PlaylistRef"/>. One that is in no folder and not pinned has no
/// record. An album can be pinned too.</summary>
public sealed record PlaceRecord
{
    /// <summary>The folder's id. A folder that isn't there (deleted on another device) counts as none.</summary>
    public string? Folder { get; init; }
    /// <summary>When a service's playlist was pinned to the top of Library, Unix ms. A Songless playlist's pin is the
    /// playlist's own (<see cref="Mix.Pinned"/>).</summary>
    [JsonConverter(typeof(SharedTimeOrNull))]
    public long? Pinned { get; init; }
    /// <summary>A service playlist's title and cover address when it was put here, for a device that can't ask the
    /// service.</summary>
    public string? Title { get; init; }
    public string? Cover { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(FolderRecord))]
[JsonSerializable(typeof(PlaceRecord))]
internal sealed partial class PlaylistFoldersJson : JsonSerializerContext;

/// <summary>A playlist of any kind: <c>mix:&lt;UUID&gt;</c> for a Songless one, <c>&lt;provider&gt;:&lt;playlistId&gt;</c>
/// for a service's. And an album, which can only be pinned: <c>&lt;provider&gt;:album:&lt;albumId&gt;</c>.</summary>
public readonly record struct PlaylistRef(string Id)
{
    /// <summary>A Songless playlist.</summary>
    public static PlaylistRef Mix(Guid id) => new("mix:" + SharedRecords.MixId(id));

    /// <summary>A service's playlist.</summary>
    public static PlaylistRef Service(ProviderId provider, string playlistId) => new(provider.RawValue() + ":" + playlistId);

    /// <summary>A service's album.</summary>
    public static PlaylistRef Album(ProviderId provider, string albumId) => new(provider.RawValue() + ":" + AlbumPart + albumId);

    private const string AlbumPart = "album:";

    public Guid? MixId => Id.StartsWith("mix:", StringComparison.Ordinal) && Guid.TryParse(Id.AsSpan(4), out var id) ? id : null;

    /// <summary>The service (as in <c>Track</c>: <c>youtubeMusic</c>, <c>spotify</c>, <c>soundcloud</c>) and its playlist id.
    /// Null for a Songless playlist and for an album.</summary>
    public (string Provider, string PlaylistId)? ServicePlaylist => Parts is var (provider, rest) && !rest.StartsWith(AlbumPart, StringComparison.Ordinal) ? (provider, rest) : null;

    /// <summary>The service and its album id. Null for a playlist.</summary>
    public (string Provider, string AlbumId)? ServiceAlbum =>
        Parts is var (provider, rest) && rest.StartsWith(AlbumPart, StringComparison.Ordinal) && rest.Length > AlbumPart.Length ? (provider, rest[AlbumPart.Length..]) : null;

    private (string Provider, string After)? Parts =>
        Id.IndexOf(':', StringComparison.Ordinal) is > 0 and var colon && colon < Id.Length - 1 && !Id.StartsWith("mix:", StringComparison.Ordinal)
            ? (Id[..colon], Id[(colon + 1)..]) : null;

    public override string ToString() => Id;
}

/// <summary>A folder to show.</summary>
public sealed record PlaylistFolder(string Id, string Name, long Created, double? Order = null)
{
    /// <summary>Folders are listed by this, then by id.</summary>
    internal double Position => Order ?? Created;
    internal FolderRecord Record => new() { Name = Name, Created = Created, Order = Order };
}

/// <summary>
/// Folders and places. Every device sees the same after the hub carried the changes; each record's newest change wins.
/// <list type="bullet">
/// <item>Deleting a folder deletes only the folder. Its playlists stay where they are in Library, in no folder. Their records
/// keep the folder's id, so Undo (<see cref="Restore"/>) and a later change of the folder on another device (a rename made
/// after the deletion wins) bring it back with everything in it.</item>
/// <item>A playlist put into a folder that was deleted on another device meanwhile is in no folder: it is never lost.</item>
/// <item>Deleting a playlist doesn't touch its place: restored from Recently Deleted, it is in its folder again.</item>
/// </list>
/// Single-threaded: use from the UI thread.
/// </summary>
public sealed class PlaylistFolders
{
    public static SharedSpec<FolderRecord> Folders { get; } = new("folder", PlaylistFoldersJson.Default.FolderRecord, Cap: 500, WhenFull.Refuse);
    public static SharedSpec<PlaceRecord> Places { get; } = new("place", PlaylistFoldersJson.Default.PlaceRecord, Cap: 5000, WhenFull.Refuse);

    public const int MaxNameLength = 200;

    private readonly SharedRecordStore _store;
    private readonly SharedCollection<FolderRecord> _folders;
    private readonly SharedCollection<PlaceRecord> _places;

    public PlaylistFolders(SharedRecordStore store)
    {
        _store = store;
        _folders = store.Get(Folders);
        _places = store.Get(Places);
        _folders.Changed += _ => Changed?.Invoke();
        _places.Changed += _ => Changed?.Invoke();
    }

    /// <summary>Folders, what is in them, or pins changed, here or on another device.</summary>
    public event Action? Changed;

    // MARK: Folders

    /// <summary>In their order; new ones come last.</summary>
    public IReadOnlyList<PlaylistFolder> All =>
        [.. _folders.All.Select(p => Shown(p.Key, p.Value)).OrderBy(f => f.Position).ThenBy(f => f.Id, StringComparer.Ordinal)];

    public PlaylistFolder? Get(string id) => _folders.Get(id) is { } record ? Shown(id, record) : null;

    private static PlaylistFolder Shown(string id, FolderRecord record) => new(id, record.Name, record.Created, record.Order);

    /// <summary>No more than 500 folders.</summary>
    public bool CanCreate => _folders.Count < _folders.Cap;

    /// <summary>Null when the name is empty or there are too many folders.</summary>
    public PlaylistFolder? Create(string name)
    {
        if (Clean(name) is not { } clean) return null;
        var now = _store.Now();
        // After the folders here, also when one of them came from a clock that is ahead.
        var last = All is [.., var end] ? (long)Math.Ceiling(end.Position) + 1 : 0;
        var id = Guid.NewGuid().ToString().ToUpperInvariant();
        return _folders.Set(id, new FolderRecord { Name = clean, Created = now, Order = last > now ? last : null }).IsDone() ? Get(id) : null;
    }

    /// <summary>False when the name is empty or the folder isn't there.</summary>
    public bool Rename(string id, string name) =>
        Clean(name) is { } clean && _folders.Get(id) is { } record && _folders.Set(id, record with { Name = clean }).IsDone();

    /// <summary>Deletes a folder, not the playlists in it. The result is for <see cref="Restore"/> (Undo).</summary>
    public PlaylistFolder? Delete(string id) => Get(id) is { } folder && _folders.Remove(id) ? folder : null;

    /// <summary>Undo of <see cref="Delete"/>: the folder, with the playlists that were in it and weren't put elsewhere since.</summary>
    public bool Restore(PlaylistFolder folder) => _folders.Set(folder.Id, folder.Record).IsDone();

    /// <summary>Moves a folder to a place in the list (0: first). Only its own record changes, so folders moved on two devices
    /// at once both end up where they were put; all are numbered again when there is no room between two.</summary>
    public bool Move(string id, int index)
    {
        var list = All.ToList();
        var from = list.FindIndex(f => f.Id == id);
        if (from < 0) return false;
        var moved = list[from];
        list.RemoveAt(from);
        var to = Math.Clamp(index, 0, list.Count);
        if (to == from) return true;
        if (OrderBetween(to > 0 ? list[to - 1].Position : null, to < list.Count ? list[to].Position : null) is { } order)
            return _folders.Set(id, moved.Record with { Order = order }).IsDone();
        list.Insert(to, moved);
        // All before now, so the next new folder still comes last.
        var first = _store.Now() - list.Count * 1000L;
        return _folders.Set(list.Select((f, i) => KeyValuePair.Create(f.Id, f.Record with { Order = first + i * 1000L }))).Values.All(w => w.IsDone());
    }

    /// <summary>Null: no room between the two.</summary>
    private static double? OrderBetween(double? before, double? after) => (before, after) switch
    {
        (null, { } next) => next - 1000,
        ({ } last, null) => last + 1000,
        ({ } last, { } next) when next - last > 0.01 => (last + next) / 2,
        _ => null,
    };

    private static string? Clean(string name)
    {
        name = name.Trim();
        if (name.Length > MaxNameLength) name = name[..(char.IsHighSurrogate(name[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)];
        return name.Length == 0 ? null : name;
    }

    // MARK: What is in them

    /// <summary>The folder a playlist is in. Null: in none.</summary>
    public string? FolderOf(PlaylistRef playlist) => _places.Get(playlist.Id)?.Folder is { } folder && _folders.Contains(folder) ? folder : null;

    /// <summary>The playlists in a folder, by title, then by id (a Songless playlist's title is in the playlist). It may name
    /// playlists that aren't on this PC: deleted ones, or of a service that isn't signed in (<see cref="PlaceOf"/> has their
    /// title).</summary>
    public IReadOnlyList<PlaylistRef> PlaylistsIn(string folder) => !_folders.Contains(folder) ? [] :
    [
        .. _places.All.Where(p => p.Value.Folder == folder)
            .OrderBy(p => (p.Value.Title ?? "").ToLowerInvariant(), StringComparer.Ordinal).ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new PlaylistRef(p.Key)),
    ];

    /// <summary>Puts playlists into a folder, or takes them out of theirs (null). A playlist is in one folder at a time.</summary>
    /// <param name="about">Title and cover address, for a service's playlists.</param>
    /// <returns>False when the folder isn't there or there is no room.</returns>
    public bool Put(IReadOnlyCollection<PlaylistRef> playlists, string? folder, IReadOnlyDictionary<PlaylistRef, (string Title, string? Cover)>? about = null) =>
        (folder is null || _folders.Contains(folder)) && Write(playlists, about, place => place with { Folder = folder });

    /// <inheritdoc cref="Put(IReadOnlyCollection{PlaylistRef}, string?, IReadOnlyDictionary{PlaylistRef, ValueTuple{string, string?}}?)"/>
    public bool Put(PlaylistRef playlist, string? folder, string? title = null, string? cover = null) => Put([playlist], folder, About(playlist, title, cover));

    private static Dictionary<PlaylistRef, (string, string?)>? About(PlaylistRef playlist, string? title, string? cover) =>
        title is null ? null : new() { [playlist] = (title, cover) };

    // MARK: Pins

    /// <summary>A service's playlists and albums that are pinned, in the order they were pinned. (Songless playlists:
    /// <see cref="Mix.Pinned"/>.)</summary>
    public IReadOnlyList<PlaylistRef> Pinned =>
    [
        .. _places.All.Where(p => p.Value.Pinned is not null && new PlaylistRef(p.Key).MixId is null)
            .OrderBy(p => p.Value.Pinned).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => new PlaylistRef(p.Key)),
    ];

    /// <summary>When a service's playlist was pinned (Unix ms), to sort it among the pinned Songless playlists. Null: it
    /// isn't.</summary>
    public long? PinnedAt(PlaylistRef playlist) => playlist.MixId is null ? _places.Get(playlist.Id)?.Pinned : null;

    /// <summary>Pins a service's playlist or album to the top of Library, after the ones that are pinned, or unpins it. False for a
    /// Songless playlist (<see cref="MixStore.SetPinned"/>) and when there is no room.</summary>
    /// <param name="after">The last pin of a Songless playlist (Unix ms): it goes behind that too.</param>
    public bool SetPinned(PlaylistRef playlist, bool on, string? title = null, string? cover = null, long after = 0)
    {
        if (playlist.ServicePlaylist is null && playlist.ServiceAlbum is null) return false;
        if (_places.Get(playlist.Id)?.Pinned is not null == on) return true;
        var last = Math.Max(after, _places.All.Values.Max(p => p.Pinned) ?? 0);
        var at = Math.Max(_store.Now(), last + 1);
        return Write([playlist], About(playlist, title, cover), place => place with { Pinned = on ? at : null });
    }

    /// <summary>The order of the pins, moved by hand (<see cref="PinOrder"/>): the pins of a service's playlists and albums get
    /// these times.</summary>
    public void SetPinTimes(IReadOnlyDictionary<PlaylistRef, long> times) =>
        _places.Set([.. times.Where(t => t.Key.MixId is null && _places.Get(t.Key.Id) is { Pinned: { } at } && at != t.Value)
            .Select(t => KeyValuePair.Create(t.Key.Id, _places.Get(t.Key.Id)! with { Pinned = t.Value }))]);

    /// <summary>Moves one of the pins (<paramref name="pins"/>: in their order, with their times, Songless playlists and the
    /// rest together) to another place: the times that make it so, only for those whose time changes. Whole seconds, which is
    /// all a Songless playlist keeps; all get new times when there is no room between two.</summary>
    public static IReadOnlyDictionary<PlaylistRef, long> PinOrder(IReadOnlyList<(PlaylistRef Id, long At)> pins, int from, int to, long now)
    {
        var times = new Dictionary<PlaylistRef, long>();
        if (from < 0 || from >= pins.Count) return times;
        var list = pins.ToList();
        var moved = list[from];
        list.RemoveAt(from);
        to = Math.Clamp(to, 0, list.Count);
        if (to == from) return times;
        var before = to > 0 ? list[to - 1].At : (long?)null;
        var after = to < list.Count ? list[to].At : (long?)null;
        var at = before is { } b ? (b / 1000 + 1) * 1000 : after is { } a ? (a - 1) / 1000 * 1000 : now;
        if (at > 0 && (before is null || before < at) && (after is null || at < after))
        {
            times[moved.Id] = at;
            return times;
        }
        list.Insert(to, moved);
        // All before now, so the next one that is pinned still comes last.
        var first = now / 1000 - list.Count;
        for (var i = 0; i < list.Count; i++)
            if (list[i].At != (first + i) * 1000) times[list[i].Id] = (first + i) * 1000;
        return times;
    }

    /// <summary>What is kept about a playlist: its title and cover when it was put into a folder or pinned.</summary>
    public PlaceRecord? PlaceOf(PlaylistRef playlist) => _places.Get(playlist.Id);

    // MARK: Showing

    /// <summary>Playlists as Library shows them: the pinned ones, the folders with theirs, then the rest.</summary>
    public sealed record Shelf<T>(IReadOnlyList<T> Pinned, IReadOnlyList<(PlaylistFolder Folder, IReadOnlyList<T> Playlists)> Folders, IReadOnlyList<T> Rest);

    /// <summary>Puts <paramref name="items"/> where they belong. A pinned one that is in a folder is in both places; in a
    /// folder they go by title, the rest stays as it came.</summary>
    /// <param name="mixPin">When a Songless playlist was pinned, Unix ms (<see cref="Mix.Pinned"/>).</param>
    public Shelf<T> Arrange<T>(IEnumerable<T> items, Func<T, PlaylistRef> id, Func<T, string> title, Func<T, long?> mixPin)
    {
        var pinned = new List<(T Item, long At)>();
        var rest = new List<T>();
        var inFolder = new Dictionary<string, List<T>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var playlist = id(item);
            var folder = FolderOf(playlist);
            var pin = playlist.MixId is null ? PinnedAt(playlist) : mixPin(item);
            if (pin is { } at) pinned.Add((item, at));
            if (folder is not null)
            {
                if (!inFolder.TryGetValue(folder, out var list)) inFolder[folder] = list = [];
                list.Add(item);
            }
            if (pin is null && folder is null) rest.Add(item);
        }
        return new Shelf<T>([.. pinned.OrderBy(p => p.At).Select(p => p.Item)],
            [.. All.Select(f => (f, (IReadOnlyList<T>)[.. inFolder.GetValueOrDefault(f.Id, []).OrderBy(title, StringComparer.CurrentCultureIgnoreCase)]))], rest);
    }

    /// <summary>A service's playlists and albums that are pinned or in a folder, for those that aren't in the listener's library
    /// there: what is kept about them (<see cref="PlaceOf"/>) is enough to show them.</summary>
    public IReadOnlyList<PlaylistRef> Placed
    {
        get
        {
            var folders = All.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
            return [.. _places.All.Where(p => p.Value.Pinned is not null || p.Value.Folder is { } folder && folders.Contains(folder))
                .Select(p => new PlaylistRef(p.Key)).Where(p => p.MixId is null).OrderBy(p => p.Id, StringComparer.Ordinal)];
        }
    }

    // MARK: Writing

    private bool Write(IReadOnlyCollection<PlaylistRef> playlists, IReadOnlyDictionary<PlaylistRef, (string Title, string? Cover)>? about,
        Func<PlaceRecord, PlaceRecord> change)
    {
        var records = new Dictionary<string, PlaceRecord>(StringComparer.Ordinal);
        var empty = new List<string>();
        foreach (var playlist in playlists)
        {
            var old = _places.Get(playlist.Id);
            var place = change(old ?? new PlaceRecord());
            if (place is { Folder: null, Pinned: null })
            {
                if (old is not null) empty.Add(playlist.Id);
                continue;
            }
            if (playlist.MixId is null && about is not null && about.TryGetValue(playlist, out var known))
            {
                place = place with
                {
                    Title = known.Title.Length > 500 ? known.Title[..500] : known.Title,
                    // Only an address: pictures don't go into a record.
                    Cover = known.Cover is { Length: <= 2048 } cover && cover.StartsWith("http", StringComparison.Ordinal) ? cover : null,
                };
            }
            records[playlist.Id] = place;
        }
        if (_places.Count + records.Count - empty.Count > _places.Cap) Tidy(records);
        _places.Remove(empty);
        return _places.Set(records).Values.All(w => w.IsDone());
    }

    /// <summary>Full: places of folders that were deleted go, unless the playlist is pinned.</summary>
    private void Tidy(Dictionary<string, PlaceRecord> keeping) =>
        _places.Remove([.. _places.All.Where(p => p.Value is { Folder: { } folder, Pinned: null } && !keeping.ContainsKey(p.Key) && _folders.RemovedAt(folder) is not null)
            .Select(p => p.Key)]);
}
