using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using OpenMusic.Providers.YouTube.Playback;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace Songless.Devices;

/// <summary>What is in the packs of a song (hub/PROTOCOL.md 7e; SongPacks.swift on the iPhone): its lyrics, its Canvas, and
/// its audio when it was played. Any thread.</summary>
internal static class SongPacks
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(1.5);

    // MARK: Lyrics

    public static string LyricsKey(string song) => "lyrics:" + song;

    public static H.SongPack? Lyrics(LyricsLibrary library, string song)
    {
        if (library.LyricsAsync(song).GetAwaiter().GetResult() is not { } kept) return null;
        // Word times are read on the iPhone only: it finds these lyrics better by itself.
        if (kept.Lyrics.Lines.Any(l => LrcLibClient.HasWordTimes(l.Text))) return null;
        return new(LyricsKey(song), [new(H.PackKinds.Lyrics, JsonSerializer.SerializeToUtf8Bytes(kept.Lyrics, OpenMusicJsonContext.Default.Lyrics),
            kept.Choice is { } choice ? new Dictionary<string, string> { ["choice"] = choice } : null, kept.At.ToUnixTimeMilliseconds())]);
    }

    /// <summary>Another device's lyrics of the song, when they'd be good enough if they were kept here: the same choice, or
    /// found ones that are synced and not old. And when they were found.</summary>
    public static async Task<(Lyrics Lyrics, DateTimeOffset At)?> AskLyricsAsync(PackExchange? packs, string song, string? choice, CancellationToken ct = default)
    {
        if (packs is null) return null;
        (Lyrics, DateTimeOffset)? found = null;
        await packs.AskAsync(LyricsKey(song), Soon, TimeSpan.FromSeconds(3), pack => (found = Read(pack, choice, DateTimeOffset.UtcNow)) is not null, ct).ConfigureAwait(false);
        return found;
    }

    internal static (Lyrics Lyrics, DateTimeOffset At)? Read(H.SongPack pack, string? choice, DateTimeOffset now)
    {
        if (pack.Item(H.PackKinds.Lyrics) is not { At: { } at } item || item.Info?.GetValueOrDefault("choice") != choice) return null;
        // With word times, which only an iPhone reads: kept here and given back, they'd be gone.
        if (item.Info?.ContainsKey("words") == true) return null;
        try
        {
            if (JsonSerializer.Deserialize(item.Bytes, OpenMusicJsonContext.Default.Lyrics) is not { Lines.Count: > 0 } lyrics) return null;
            var found = DateTimeOffset.FromUnixTimeMilliseconds(at);
            if (found > now) found = now;
            return choice is not null || lyrics.IsSynced && now - found < LyricsLibrary.Fresh ? (lyrics, found) : null;
        }
        catch (Exception e) when (e is JsonException or ArgumentOutOfRangeException) { return null; }
    }

    // MARK: Canvas

    public static string CanvasKey(string song) => "canvas:" + song;

    /// <param name="stretch">The part of a saved file that plays, when the app keeps more than that around it.</param>
    public static H.SongPack? Canvas(YouTubeMusicProvider? youtube, string folder, string song, Func<string, (double Start, double Length)?>? stretch = null)
    {
        if (youtube?.SavedCanvas(song, folder) is not { } saved) return null;
        try
        {
            if (new FileInfo(saved.Path).Length > YouTubeMusicProvider.MaxCanvasBytes) return null;
            var info = new Dictionary<string, string> { ["video"] = saved.VideoId };
            if (saved.Choice is { } choice)
            {
                info["choice"] = choice;
                if (stretch?.Invoke(saved.Path) is { } part)
                {
                    info["start"] = part.Start.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    info["length"] = part.Length.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            return new(CanvasKey(song), [new(H.PackKinds.Canvas, File.ReadAllBytes(saved.Path), info)]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>For <see cref="YouTubeMusicProvider.CanvasElsewhere"/>.</summary>
    public static async Task<CanvasPiece?> AskCanvasAsync(PackExchange? packs, string song, string? choice, CancellationToken ct)
    {
        if (packs is null) return null;
        CanvasPiece? piece = null;
        await packs.AskAsync(CanvasKey(song), Soon, TimeSpan.FromSeconds(15), pack => (piece = Read(pack, choice)) is not null, ct).ConfigureAwait(false);
        return piece;
    }

    internal static CanvasPiece? Read(H.SongPack pack, string? choice)
    {
        if (pack.Item(H.PackKinds.Canvas) is not { Info: { } info } item || info.GetValueOrDefault("choice") != choice || !info.TryGetValue("video", out var video)) return null;
        // An iPhone's chosen clip is already cut to a phone's width.
        if (info.ContainsKey("cropped")) return null;
        double? Number(string name) => double.TryParse(info.GetValueOrDefault(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
            && value is >= 0 and < 600 ? value : null;
        return new CanvasPiece(video, item.Bytes, Number("start"), Number("length"));
    }

    // MARK: Audio

    /// <summary>A played song's audio for another device.</summary>
    public static GivenSong? Played(PlayedSongs songs, string song) => songs.Giving(song) is not { } kept ? null
        : new GivenSong(kept.Path, Path.GetExtension(kept.Path).TrimStart('.').ToLowerInvariant(), null, kept.Entry.Duration is { } seconds ? (long)(seconds * 1000) : null, kept.Entry.LoudnessDb);
}

/// <summary>A song that was played or downloaded on another device comes from there before YouTube is asked for it, and is
/// kept with this one's played songs (<see cref="PlayedSongs"/>). Any thread.</summary>
/// <param name="formats">File extensions this device plays.</param>
internal sealed class PlayedElsewhere(PlayedSongs songs, PackExchange packs, IReadOnlyList<string> formats)
{
    /// <summary>The player waits for it so long: YouTube takes about a second.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    /// <summary>A song nobody had isn't asked for again so soon (the player, Flow and the silence ask one after the other).</summary>
    private const long MissMs = 300_000;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Task<bool>> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _missed = new(StringComparer.Ordinal);

    /// <summary>The song from another device as a stream, or null: its service is asked.</summary>
    public async Task<PlayableStream?> StreamAsync(Track track, CancellationToken ct = default)
    {
        try { return await FetchAsync(track).WaitAsync(Patience, ct).ConfigureAwait(false) ? songs.StreamOf(track) : null; }
        catch (TimeoutException) { return null; }
    }

    /// <summary>Whether the song is kept here now.</summary>
    public Task<bool> FetchAsync(Track track)
    {
        lock (_lock)
        {
            if (_running.TryGetValue(track.Id, out var running)) return running;
            if (!songs.Wants(track) || !packs.HasSongGivers || _missed.TryGetValue(track.Id, out var at) && Environment.TickCount64 - at < MissMs) return Task.FromResult(false);
            return _running[track.Id] = Task.Run(() => RunAsync(track));
        }
    }

    private async Task<bool> RunAsync(Track track)
    {
        var kept = false;
        try
        {
            return kept = await songs.KeepAsync(track, async ct =>
            {
                var fetched = default(PlayedSongs.Fetched);
                await packs.AskSongAsync(track.Id, formats, (got, path) =>
                {
                    // Another song's audio (the copy of one the service can't play) isn't this one.
                    if (got.Source is not null) return Task.FromResult(false);
                    // The iPhone keeps YouTube's files in fragments, as they come: written flat before anything plays it.
                    if (got.Format == "m4a" && !FragmentedMp4File.Settle(path)) return Task.FromResult(false);
                    var name = PackExchange.NameOf(track.Id) + "." + got.Format;
                    var bytes = new FileInfo(path).Length;
                    File.Move(path, Path.Combine(songs.Folder, name), overwrite: true);
                    fetched = new(name, bytes, got.DurationMs is { } ms ? ms / 1000.0 : null, got.LoudnessDb);
                    return Task.FromResult(true);
                }, ct).ConfigureAwait(false);
                return fetched;
            }, waits: false).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                if (!kept)
                {
                    if (_missed.Count > 500) _missed.Clear();
                    _missed[track.Id] = Environment.TickCount64;
                }
                _running.Remove(track.Id);
            }
        }
    }
}
