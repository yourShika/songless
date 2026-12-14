using System.Globalization;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using H = Songless.Hub.Protocol;

namespace Songless.Devices;

/// <summary>
/// Playlists and albums as packs on disk (KeptPages.swift on the iPhone): opened again, also after a restart or on another
/// of the listener's devices, a page comes from there while it is young enough, and its service isn't asked.
/// </summary>
/// <param name="account">Who is signed in to a service, or null while that isn't known: a playlist is kept for an account.</param>
/// <param name="now">Unix ms (tests move it).</param>
internal sealed class KeptPages(string folder, Func<ProviderId, string?> account, Func<long>? now = null)
{
    /// <summary>As long as the pages of one run are kept; the listener's own playlists are changed elsewhere too, an album
    /// hardly ever is.</summary>
    public static readonly TimeSpan PlaylistAge = TimeSpan.FromMinutes(30), OwnPlaylistAge = TimeSpan.FromMinutes(10), AlbumAge = TimeSpan.FromDays(7);
    private const int MaxFiles = 300;

    private readonly Func<long> _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    private readonly Lock _lock = new();
    /// <summary>Which playlist goes on with a token.</summary>
    private readonly Dictionary<string, string> _next = new(StringComparer.Ordinal);

    /// <summary>The app's pages, once it has started. Null in the demo.</summary>
    public static KeptPages? Shared { get; set; }

    /// <summary>The way to the other devices; set by the app.</summary>
    public PackExchange? Packs { get; set; }
    /// <summary>False in a Private Session: nothing is kept then, nor looked up.</summary>
    public Func<bool> IsOn { get; set; } = () => true;

    public static string PlaylistKey(ProviderId provider, string id) => $"playlist:{provider.RawValue()}:{id}";
    public static string AlbumKey(ProviderId provider, string id) => $"album:{provider.RawValue()}:{id}";

    private static bool IsAlbum(string key) => key.StartsWith("album:", StringComparison.Ordinal);

    /// <summary>Not a list of the account's own (liked songs) and no mix a service makes anew each time.</summary>
    internal static bool IsLasting(string id) => id.Length > 0 && id is not ("LM" or "VLLM" or "LL" or "VLLL" or "SE" or "VLSE" or "collection") && !id.EndsWith(":collection", StringComparison.Ordinal)
        && !id.StartsWith("RD", StringComparison.Ordinal) && !id.StartsWith("VLRD", StringComparison.Ordinal);

    // MARK: Loading

    /// <param name="fresh">The listener wants it as it is now.</param>
    public async Task<PlaylistDetail> PlaylistAsync(IMusicProvider service, string id, bool fresh = false, CancellationToken ct = default)
    {
        Task<PlaylistDetail> Ask() => fresh ? service.UncachedPlaylistAsync(id, ct) : service.PlaylistAsync(id, ct);
        if (!IsOn() || !IsLasting(id) || account(service.Id) is null) return await Ask();
        var key = PlaylistKey(service.Id, id);
        if (!fresh)
        {
            if (await Task.Run(() => Read(key), ct) is { } own && ToPlaylist(own) is { } kept)
            {
                Remember(own, key);
                return kept;
            }
            PlaylistDetail? there = null;
            if (await ElsewhereAsync(key, p => (there = ToPlaylist(p)) is { Continuation: null }, ct) is { } other && there is not null)
            {
                await Task.Run(() => Write(other), ct);
                return there;
            }
        }
        var detail = await Ask();
        Keep(key, detail);
        return detail;
    }

    public async Task<AlbumDetail> AlbumAsync(IMusicProvider service, string id, bool fresh = false, CancellationToken ct = default)
    {
        if (!IsOn() || !IsLasting(id)) return await service.AlbumAsync(id, ct);
        var key = AlbumKey(service.Id, id);
        if (!fresh)
        {
            if (await Task.Run(() => Read(key), ct) is { } own && ToAlbum(own) is { } kept) return kept;
            AlbumDetail? there = null;
            if (await ElsewhereAsync(key, p => (there = ToAlbum(p)) is not null, ct) is { } other && there is not null)
            {
                await Task.Run(() => Write(other), ct);
                return there;
            }
        }
        var detail = await service.AlbumAsync(id, ct);
        if (detail.Tracks.Count > 0)
        {
            var at = _now();
            await Task.Run(() => Write(Pack(key, detail, at)), ct);
        }
        return detail;
    }

    /// <summary>The next page of a playlist. With the last one it is kept whole, and can go to another device.</summary>
    public async Task<Page<Track>> TracksAsync(IMusicProvider service, string token, CancellationToken ct = default)
    {
        var page = await service.PlaylistTracksAsync(token, ct);
        string? key;
        lock (_lock) _next.Remove(token, out key);
        if (key is null || !IsOn()) return page;
        await Task.Run(() =>
        {
            if (Read(key) is not { } pack || ToPlaylist(pack) is not { } detail || detail.Continuation != token) return;
            // Round in circles, or with places of its own: from the service again the next time.
            if (page.Positions is not null || page.UnlistedEntries is not null || page.Continuation == token || page.Items.Count == 0) Forget(key);
            else
                Keep(key, detail with
                {
                    Tracks = [.. detail.Tracks, .. page.Items], Continuation = page.Continuation,
                    EntryCount = (detail.EntryCount ?? detail.Tracks.Count) + (page.EntryCount ?? page.Items.Count),
                }, pack.Items[0].At);
        }, ct);
        return page;
    }

    private async Task<H.SongPack?> ElsewhereAsync(string key, Func<H.SongPack, bool> whole, CancellationToken ct) =>
        Packs is { } packs ? await packs.AskAsync(key, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(4), pack => IsYoung(pack) && whole(pack), ct) : null;

    // MARK: Keeping

    private void Keep(string key, PlaylistDetail detail, long? at = null)
    {
        // Places of songs that aren't listed are needed to change the playlist, and only the service knows them.
        if (detail.Tracks.Count == 0 || detail.Positions is not null || detail.UnlistedEntries is not null || detail.Playlist.IsLikedSongs) Forget(key);
        else
        {
            var pack = Pack(key, detail, at ?? _now());
            Write(pack);
            Remember(pack, key);
        }
    }

    private void Remember(H.SongPack pack, string key)
    {
        if (pack.Items[0].Info?.GetValueOrDefault("continuation") is not { } token) return;
        lock (_lock)
        {
            if (_next.Count > 200) _next.Clear();
            _next[token] = key;
        }
    }

    /// <summary>For another device: the page while it is young, and only with all its songs.</summary>
    public H.SongPack? Give(string key) => IsOn() && Read(key) is { } pack && pack.Items[0].Info?.ContainsKey("continuation") != true ? pack : null;

    /// <summary>The page was changed here.</summary>
    public void Forget(string key)
    {
        lock (_lock) if (PathOf(key) is { } path) Delete(path);
    }

    /// <summary>An album or playlist went into the library or out of it: its page says which.</summary>
    public void Forget(MediaItem item)
    {
        if (item is MediaItem.AlbumItem { Album: var album }) Forget(AlbumKey(album.Provider, album.ProviderID));
        else if (item is MediaItem.PlaylistItem { Playlist: var playlist }) Forget(PlaylistKey(playlist.Provider, playlist.ProviderID));
    }

    internal static H.SongPack Pack(string key, PlaylistDetail detail, long at)
    {
        var info = new Dictionary<string, string>();
        if (detail.Continuation is { } next) info["continuation"] = next;
        if (detail.Playlist.IsEditable) info["own"] = "1";
        if (detail.EntryCount is { } entries) info["entries"] = entries.ToString(CultureInfo.InvariantCulture);
        return new(key,
        [
            new(H.PackKinds.Playlist, JsonSerializer.SerializeToUtf8Bytes(detail.Playlist, OpenMusicJsonContext.Default.Playlist), info, at),
            new(H.PackKinds.Tracks, Songs(detail.Tracks)),
        ]);
    }

    internal static H.SongPack Pack(string key, AlbumDetail detail, long at)
    {
        var info = new Dictionary<string, string>();
        if (detail.Summary is { } summary) info["summary"] = summary;
        if (detail.Footnote is { } footnote) info["footnote"] = footnote;
        List<H.PackItem> items =
        [
            new(H.PackKinds.Album, JsonSerializer.SerializeToUtf8Bytes(detail.Album, OpenMusicJsonContext.Default.Album), info, at),
            new(H.PackKinds.Tracks, Songs(detail.Tracks)),
        ];
        if (detail.MoreByArtist.Count > 0) items.Add(new(H.PackKinds.More, JsonSerializer.SerializeToUtf8Bytes([.. detail.MoreByArtist], OpenMusicJsonContext.Default.ListAlbum)));
        return new(key, items);
    }

    private static byte[] Songs(IReadOnlyList<Track> tracks) => JsonSerializer.SerializeToUtf8Bytes([.. tracks], OpenMusicJsonContext.Default.ListTrack);

    internal static PlaylistDetail? ToPlaylist(H.SongPack pack)
    {
        if (pack.Item(H.PackKinds.Playlist) is not { } head) return null;
        try
        {
            return JsonSerializer.Deserialize(head.Bytes, OpenMusicJsonContext.Default.Playlist) is { } playlist && Tracks(pack) is { Count: > 0 } tracks
                ? new PlaylistDetail(playlist, tracks)
                {
                    Continuation = head.Info?.GetValueOrDefault("continuation"),
                    EntryCount = int.TryParse(head.Info?.GetValueOrDefault("entries"), NumberStyles.None, CultureInfo.InvariantCulture, out var entries) ? entries : null,
                } : null;
        }
        catch (JsonException) { return null; }
    }

    internal static AlbumDetail? ToAlbum(H.SongPack pack)
    {
        if (pack.Item(H.PackKinds.Album) is not { } head) return null;
        try
        {
            return JsonSerializer.Deserialize(head.Bytes, OpenMusicJsonContext.Default.Album) is { } album && Tracks(pack) is { Count: > 0 } tracks
                ? new AlbumDetail(album, tracks, head.Info?.GetValueOrDefault("summary"), head.Info?.GetValueOrDefault("footnote"),
                    pack.Item(H.PackKinds.More) is { } more ? JsonSerializer.Deserialize(more.Bytes, OpenMusicJsonContext.Default.ListAlbum) : null) : null;
        }
        catch (JsonException) { return null; }
    }

    private static List<Track>? Tracks(H.SongPack pack) =>
        pack.Item(H.PackKinds.Tracks) is { } songs ? JsonSerializer.Deserialize(songs.Bytes, OpenMusicJsonContext.Default.ListTrack) : null;

    private bool IsYoung(H.SongPack pack)
    {
        if (pack.Items is not [{ At: { } at } head, ..]) return false;
        var age = _now() - at;
        // Two devices' clocks are never quite the same.
        return age >= -60_000 && age < (IsAlbum(pack.Key) ? AlbumAge : head.Info?.ContainsKey("own") == true ? OwnPlaylistAge : PlaylistAge).TotalMilliseconds;
    }

    private H.SongPack? Read(string key)
    {
        lock (_lock)
        {
            if (PathOf(key) is not { } path) return null;
            try { return File.Exists(path) && H.SongPack.Read(File.ReadAllBytes(path)) is { } pack && pack.Key == key && IsYoung(pack) ? pack : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    private void Write(H.SongPack pack)
    {
        lock (_lock)
        {
            if (PathOf(pack.Key) is not { } path) return;
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(path + ".new", pack.ToBytes());
                File.Move(path + ".new", path, overwrite: true);
                var files = new DirectoryInfo(folder).GetFiles("*." + H.SongPack.Format);
                if (files.Length > MaxFiles)
                    foreach (var old in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - MaxFiles * 9 / 10)) Delete(old.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Null: nobody knows whose playlist it would be.</summary>
    private string? PathOf(string key)
    {
        var whose = "";
        if (!IsAlbum(key))
        {
            if (key.Split(':', 3) is not [_, var raw, _] || ProviderIdExtensions.Parse(raw) is not { } provider || account(provider) is not { } name) return null;
            whose = "|" + name;
        }
        return Path.Combine(folder, $"{PackExchange.NameOf(key + whose)}.{H.SongPack.Format}");
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

internal static class KeptPagesExtensions
{
    /// <summary>The playlist as it was kept a moment ago, here or on another device, or else from the service.</summary>
    /// <param name="fresh">As the service has it now.</param>
    public static Task<PlaylistDetail> KeptPlaylistAsync(this IMusicProvider service, string id, bool fresh = false, CancellationToken ct = default) =>
        KeptPages.Shared?.PlaylistAsync(service, id, fresh, ct) ?? (fresh ? service.UncachedPlaylistAsync(id, ct) : service.PlaylistAsync(id, ct));

    /// <inheritdoc cref="KeptPages.TracksAsync"/>
    public static Task<Page<Track>> KeptTracksAsync(this IMusicProvider service, string token, CancellationToken ct = default) =>
        KeptPages.Shared?.TracksAsync(service, token, ct) ?? service.PlaylistTracksAsync(token, ct);

    public static Task<AlbumDetail> KeptAlbumAsync(this IMusicProvider service, string id, bool fresh = false, CancellationToken ct = default) =>
        KeptPages.Shared?.AlbumAsync(service, id, fresh, ct) ?? service.AlbumAsync(id, ct);

    /// <summary>Who is signed in, for <see cref="KeptPages"/>: "" for nobody, null while it isn't known.</summary>
    public static string? KeptAccount(this IMusicProvider? service) => service?.Session.Identity switch
    {
        null or { Kind: SessionIdentityKind.Changing } => null,
        { Kind: SessionIdentityKind.SignedOut } => "",
        { AccountId: { Length: > 0 } id } => id,
        // Signed in, and the service didn't say as whom.
        _ => null,
    };
}
