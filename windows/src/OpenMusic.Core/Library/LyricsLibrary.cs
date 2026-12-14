using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>
/// The lyrics of the songs heard last, kept on this PC: for Your Music's search, and so that a song heard again needs no
/// lookup. One small file a song; beyond <see cref="DefaultMaxSongs"/> those go that weren't used for longest. Only the listener's own devices are given them (<c>SongPacks</c>). Port of
/// Sources/SonglessLogic/LyricsLibrary.swift. Files are read and written off the caller's thread, one job after the other.
/// </summary>
public sealed class LyricsLibrary(string directory, int maxSongs = LyricsLibrary.DefaultMaxSongs, Func<DateTimeOffset>? now = null)
{
    /// <summary>About 4 KB a song.</summary>
    public const int DefaultMaxSongs = 1000;
    /// <summary>Synced lyrics are used again without a lookup for so long; others are asked for again, they may be better by
    /// now.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromDays(30);

    /// <summary>A song and its lyrics as the service has them (not moved).</summary>
    /// <param name="Choice">Which lyrics (<see cref="LyricsRecord.Choice"/>); null: the ones Songless found.</param>
    public sealed record Kept(Track Track, Lyrics Lyrics, string? Choice, [property: JsonConverter(typeof(SwiftDateConverter))] DateTimeOffset At);

    /// <summary>A song found by a line of its lyrics.</summary>
    /// <param name="Time">When the line is sung, as the source times it. Null when the lyrics have no times.</param>
    public sealed record Found(Track Track, string Text, double? Time);

    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.Now);
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>The search's entries, once something was searched.</summary>
    private Dictionary<string, LyricsSearchEntry>? _index;
    /// <summary>Newest first.</summary>
    private readonly List<string> _order = [];
    private int _saved;

    private async Task<T> Run<T>(Func<CancellationToken, Task<T>> job, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await Task.Run(() => job(ct), ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private Task<T> Run<T>(Func<T> job) => Run(_ => Task.FromResult(job()));

    private string FilePath(string id) => Path.Combine(directory, FileName(id) + ".json");

    /// <summary>A file name for any id. Upper and lower case count in YouTube's ids, not on Windows: the number at the end
    /// tells them apart.</summary>
    internal static string FileName(string id)
    {
        var safe = string.Concat(id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '.'));
        var hash = 0xcbf2_9ce4_8422_2325UL;
        foreach (var b in Encoding.UTF8.GetBytes(id)) hash = unchecked((hash ^ b) * 0x100_0000_01b3UL);
        return (safe.Length > 80 ? safe[..80] : safe) + "-" + hash.ToString("x", CultureInfo.InvariantCulture);
    }

    // MARK: Keeping

    /// <summary>Keeps a song's lyrics; the ones it had go. Lyrics without any text aren't worth it.</summary>
    /// <param name="at">When they were found, when another device did it.</param>
    public Task KeepAsync(Track track, Lyrics lyrics, string? choice = null, DateTimeOffset? at = null) => Run(() =>
    {
        if (!lyrics.Lines.Any(l => LyricsTranslation.Key(l.Text) is not null))
        {
            Forget(track.Id);
            return false;
        }
        // What plays it (a download, a stand-in) is found out again.
        var kept = new Kept(track with { Extra = new Dictionary<string, string>() }, lyrics, choice, at ?? _now());
        try
        {
            Directory.CreateDirectory(directory);
            var path = FilePath(track.Id);
            File.WriteAllBytes(path + ".new", JsonSerializer.SerializeToUtf8Bytes(kept, LyricsLibraryJson.Default.Kept));
            File.Move(path + ".new", path, overwrite: true);
            Stamp(track.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        Put(track.Id, lyrics);
        // Not on every song: counting the files costs more than one too many.
        if (_saved++ % 20 == 0) Trim();
        return true;
    });

    /// <summary>The file's date says when the song was heard last: the order of the search, and what goes first.</summary>
    private void Stamp(string id)
    {
        try { File.SetLastWriteTimeUtc(FilePath(id), _now().UtcDateTime); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Use(string id)
    {
        Stamp(id);
        if (_order.Remove(id)) _order.Insert(0, id);
    }

    public Task RemoveAsync(string id) => Run(() => Forget(id));

    private bool Forget(string id)
    {
        Delete(FilePath(id));
        _order.Remove(id);
        return _index?.Remove(id) ?? false;
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The kept lyrics of a song, whatever their age.</summary>
    public Task<Kept?> LyricsAsync(string id) => Run(() => Read(FilePath(id)));

    /// <summary>The lyrics to show without asking anyone: the ones chosen by hand whenever they were kept, else found ones
    /// that are synced and not older than <see cref="Fresh"/>.</summary>
    /// <param name="renews">The song plays, so it counts among the last ones again (not in a Private Session).</param>
    public Task<Lyrics?> UsableAsync(string id, string? choice, bool renews = true) => Run(() =>
    {
        if (Read(FilePath(id)) is not { } kept || kept.Choice != choice) return null;
        var age = _now() - kept.At;
        if (choice is null && !(kept.Lyrics.IsSynced && age >= TimeSpan.Zero && age < Fresh)) return null;
        if (renews) Use(id);
        return kept.Lyrics;
    });

    /// <summary>When nobody can be asked: whatever is kept of the song, of any age, with or without times.</summary>
    public Task<Lyrics?> StandInAsync(string id, bool renews = true) => Run(() =>
    {
        if (Read(FilePath(id)) is not { } kept) return null;
        if (renews) Use(id);
        return kept.Lyrics;
    });

    private static Kept? Read(string path)
    {
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllBytes(path), LyricsLibraryJson.Default.Kept) is { Track: not null, Lyrics: not null } kept ? kept : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>How many songs, and their size.</summary>
    public Task<(int Songs, long Bytes)> SizeAsync() => Run(() =>
    {
        var files = Files();
        return (files.Count, files.Sum(f => f.Length));
    });

    /// <summary>Everything goes.</summary>
    public Task ClearAsync() => Run(() =>
    {
        foreach (var file in Files()) Delete(file.FullName);
        _index = null;
        _order.Clear();
        return true;
    });

    private List<FileInfo> Files()
    {
        try { return Directory.Exists(directory) ? [.. new DirectoryInfo(directory).EnumerateFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc)] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private void Trim()
    {
        foreach (var old in Files().Skip(maxSongs))
        {
            if (_index is not null && Read(old.FullName)?.Track.Id is { } id)
            {
                _index.Remove(id);
                _order.Remove(id);
            }
            Delete(old.FullName);
        }
    }

    // MARK: Searching

    private void Put(string id, Lyrics lyrics)
    {
        if (_index is null) return;
        _order.Remove(id);
        _index.Remove(id);
        if (LyricsSearchEntry.Make(id, lyrics) is not { } entry) return;
        _index[id] = entry;
        _order.Insert(0, id);
    }

    /// <summary>Reads what is kept, newest first, with a pause after every few files, so nothing else waits. Nothing the
    /// second time. Stops when the search was cancelled, and starts over with the next.</summary>
    private async Task BuildIndexAsync(CancellationToken ct)
    {
        if (_index is not null) return;
        var entries = new Dictionary<string, LyricsSearchEntry>(StringComparer.Ordinal);
        var ids = new List<string>();
        var at = 0;
        foreach (var file in Files())
        {
            if (at++ % 25 == 24) await Task.Delay(4, ct).ConfigureAwait(false);
            if (Read(file.FullName) is not { } kept || LyricsSearchEntry.Make(kept.Track.Id, kept.Lyrics) is not { } entry || !entries.TryAdd(entry.Id, entry)) continue;
            ids.Add(entry.Id);
        }
        _index = entries;
        _order.Clear();
        _order.AddRange(ids);
    }

    /// <summary>The search was left.</summary>
    public Task ForgetIndexAsync() => Run(() =>
    {
        _index = null;
        _order.Clear();
        return true;
    });

    /// <summary>The songs whose lyrics hold <paramref name="query"/>, the ones heard last first.</summary>
    public Task<IReadOnlyList<Found>> SearchAsync(string query, CancellationToken ct = default)
    {
        if (!LyricsSearch.IsWorthIt(query)) return Task.FromResult<IReadOnlyList<Found>>([]);
        return Run<IReadOnlyList<Found>>(async stop =>
        {
            await BuildIndexAsync(stop).ConfigureAwait(false);
            var found = new List<Found>();
            foreach (var hit in LyricsSearch.Hits(query, _order.Select(id => _index![id])))
            {
                if (Read(FilePath(hit.Id)) is not { } kept || hit.Line >= kept.Lyrics.Lines.Count) continue;
                var line = kept.Lyrics.Lines[hit.Line];
                found.Add(new Found(kept.Track, line.Text.Trim(), line.Time));
            }
            return found;
        }, ct);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LyricsLibrary.Kept))]
internal sealed partial class LyricsLibraryJson : JsonSerializerContext;
