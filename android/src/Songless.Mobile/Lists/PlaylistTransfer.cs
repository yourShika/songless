using System.Text;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Lists;

/// <summary>Songs from a file or a text that aren't on a service yet: Convert Playlist's session looks them up.</summary>
public sealed record SongList(string Name, IReadOnlyList<PlaylistFileEntry> Entries)
{
    public ConvertSource Source => ConvertSource.Of(Name, service => [.. Entries.Select(e => ListedSongs.Of(e, service))]);
}

/// <summary>Playlists in and out as files: <c>.songless</c> (docs/songless-file.md), M3U8 and CSV, the same as on the iPhone
/// and on Windows (PlaylistTransfer.swift).</summary>
public static class PlaylistTransfer
{
    /// <summary>Larger isn't a list of songs.</summary>
    private const long MaxListBytes = 16 * 1024 * 1024;

    // MARK: Out

    public enum Kind { Songless, M3U8, Csv }

    /// <summary>The file types, as Android's share sheet wants them. It has none for a Songless playlist.</summary>
    public static string TypeOf(Kind kind) => kind switch { Kind.M3U8 => "audio/x-mpegurl", Kind.Csv => "text/csv", _ => "application/octet-stream" };

    /// <summary>Writes all three into a folder of their own (the share sheet hands a file on by its name). What earlier
    /// exports left is cleared first, once it is an hour old: an app may still be reading it.</summary>
    public static IReadOnlyDictionary<Kind, string> Write(string directory, Mix mix, FlowSettings flow, DateTimeOffset now, Func<Track, Track?>? matchOf = null)
    {
        var all = Path.Combine(directory, "playlists");
        if (Directory.Exists(all))
            foreach (var old in Directory.GetDirectories(all))
            {
                if (now.UtcDateTime - Directory.GetLastWriteTimeUtc(old) < TimeSpan.FromHours(1)) continue;
                try { Directory.Delete(old, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        var folder = Directory.CreateDirectory(Path.Combine(all, Guid.NewGuid().ToString("N"))).FullName;
        var entries = mix.Tracks.Select(t => PlaylistFileEntry.Of(t, matchOf?.Invoke(t))).ToList();
        var name = Path.Combine(folder, PlaylistFiles.SafeFileName(mix.Title));
        var files = new Dictionary<Kind, string>
        {
            [Kind.Songless] = name + SharedPlaylist.FileExtension, [Kind.M3U8] = name + ".m3u8", [Kind.Csv] = name + ".csv",
        };
        File.WriteAllBytes(files[Kind.Songless], SharedPlaylist.Of(mix, flow, matchOf: matchOf).Encode(now));
        File.WriteAllText(files[Kind.M3U8], PlaylistFiles.WriteM3U8(mix.Title, entries), new UTF8Encoding(false));
        // Excel takes a CSV for UTF-8 only with the mark in front.
        File.WriteAllText(files[Kind.Csv], PlaylistFiles.WriteCsv(entries), new UTF8Encoding(true));
        return files;
    }

    // MARK: In

    /// <summary>What a file holds: a Songless playlist, a list of songs, or what is wrong with it.</summary>
    public sealed record Found(SharedPlaylist? Playlist = null, SongList? List = null, string Problem = "");

    /// <summary>Reads a playlist file off the UI thread. Anything may be in it: it never throws.</summary>
    public static Task<Found> ReadAsync(string path) => Task.Run(() => Read(path));

    private static Found Read(string path)
    {
        var name = Path.GetFileName(path);
        try
        {
            var ending = Path.GetExtension(path).ToLowerInvariant();
            if (new FileInfo(path).Length > (ending == SharedPlaylist.FileExtension ? SharedPlaylist.MaxBytes : MaxListBytes)) return new(Problem: L.T("This file is too large."));
            var data = File.ReadAllBytes(path);
            var isList = ending is ".m3u" or ".m3u8" or ".csv" or ".tsv" or ".txt";
            var text = ending == SharedPlaylist.FileExtension ? "" : TextOf(data);
            // Messengers rename files they don't know, so what is in it decides when the ending says nothing.
            if (!isList && !text.TrimStart('\uFEFF').StartsWith("#EXTM3U", StringComparison.Ordinal)) return new(Playlist: SharedPlaylist.Read(data));
            if (text.Contains('\0')) return new(Problem: L.F("No songs found in %@.", name));
            var songs = PlaylistFiles.Read(text, name).Where(e => e.Title.Length > 0).ToList();
            return songs.Count == 0 ? new(Problem: L.F("No songs found in %@.", name)) : new(List: new SongList(PlaylistFiles.NameIn(text, name), songs));
        }
        catch (SharedPlaylistException e)
        {
            return new(Problem: L.T(e.Reason switch
            {
                SharedPlaylistError.TooLarge => "This file is too large.",
                SharedPlaylistError.NewerVersion => "This playlist was made with a newer Songless. Update Songless to open it.",
                SharedPlaylistError.NoSongs => "This playlist has no songs Songless can use.",
                _ => "This file isn't a Songless playlist.",
            }));
        }
        catch (Exception e)
        {
            Log.Error("playlist file", e);
            return new(Problem: L.F("Couldn't read %@.", name));
        }
    }

    private static string TextOf(byte[] data)
    {
        if (data is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data); }
        // Older programs on Windows write their own code page.
        catch (DecoderFallbackException) { return (CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1).GetString(data); }
    }
}
