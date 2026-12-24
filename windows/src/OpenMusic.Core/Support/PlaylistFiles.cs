using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Support;

/// <summary>One song of a playlist file: what M3U8 and CSV export write and import reads back.</summary>
public sealed record PlaylistFileEntry
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    /// <summary>Seconds, when known.</summary>
    public double? Duration { get; init; }
    /// <summary>The service's display name ("YouTube Music"), when known.</summary>
    public string Service { get; init; } = "";
    /// <summary>The song's web link (or, in an M3U8 from another player, whatever the line named).</summary>
    public string Link { get; init; } = "";

    /// <summary>"Artist Title", the text a search on a service starts from.</summary>
    public string Query => string.Join(' ', new[] { Artist, Title }.Where(s => s.Length > 0));

    /// <summary>The service the link points at (music.youtube.com, open.spotify.com, soundcloud.com), else the
    /// <see cref="Service"/> column's.</summary>
    public ProviderId? LinkedService
    {
        get
        {
            if (Uri.TryCreate(Link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                var host = uri.Host.ToLowerInvariant();
                if (host.EndsWith("youtube.com", StringComparison.Ordinal) || host == "youtu.be") return ProviderId.YouTubeMusic;
                if (host.EndsWith("spotify.com", StringComparison.Ordinal)) return ProviderId.Spotify;
                if (host.EndsWith("soundcloud.com", StringComparison.Ordinal)) return ProviderId.SoundCloud;
            }
            foreach (var id in ProviderIdExtensions.Every)
                if (string.Equals(Service, id.DisplayName(), StringComparison.OrdinalIgnoreCase) || string.Equals(Service, id.RawValue(), StringComparison.OrdinalIgnoreCase))
                    return id;
            return null;
        }
    }

    /// <summary>The song as a search on <paramref name="service"/> should find it, for <c>SongMatcher</c>: title, the
    /// artists (split at commas and ampersands) and length.</summary>
    public Track Target(ProviderId service) => new()
    {
        ProviderID = "",
        Provider = service,
        Title = Title,
        Artists = Artist.Split([", ", " & ", "; "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(a => new ArtistRef(null, a)).ToList(),
        Album = Album.Length > 0 ? new AlbumRef(null, Album) : null,
        Duration = Duration,
    };

    /// <summary>For one of the listener's own files its <paramref name="match"/> is written instead, the service's song it stands
    /// for (<see cref="Library.OwnShare.Shared"/>). Without one there is only what the song is called: where a file is never leaves
    /// the device.</summary>
    public static PlaylistFileEntry Of(Track track, Track? match) => Of(track.IsOwn && match is { IsOwn: false } ? match : track);

    public static PlaylistFileEntry Of(Track track) => new()
    {
        Title = track.Title,
        Artist = track.ArtistLine,
        Album = track.Album?.Title ?? "",
        Duration = track.Duration,
        Service = track.IsOwn ? "" : track.Provider.DisplayName(),
        Link = WebLinks.For(MediaItem.Of(track))?.AbsoluteUri ?? "",
    };
}

/// <summary>
/// Playlists as files: M3U8 (UTF-8 M3U with <c>#EXTINF</c> lines and each song's web link) and CSV (title, artist,
/// album, duration, service, link; RFC 4180 quoting). Export writes both from any playlist; import reads them back, and
/// also reads the CSV other tools write (Exportify's "Track Name", "Artist Name(s)", "Duration (ms)") and M3U files of
/// local players (an <c>#EXTINF</c> "Artist - Title", or a file name).
/// </summary>
public static class PlaylistFiles
{
    public static readonly string[] CsvColumns = ["Title", "Artist", "Album", "Duration", "Service", "Link"];

    // MARK: Writing

    public static string WriteM3U8(string playlistName, IEnumerable<PlaylistFileEntry> entries)
    {
        var b = new StringBuilder();
        b.Append("#EXTM3U\n");
        if (playlistName.Trim().Length > 0) b.Append("#PLAYLIST:").Append(OneLine(playlistName)).Append('\n');
        foreach (var e in entries)
        {
            var seconds = e.Duration is { } d && d > 0 ? ((int)Math.Round(d)).ToString(CultureInfo.InvariantCulture) : "-1";
            var name = e.Artist.Length > 0 ? $"{OneLine(e.Artist)} - {OneLine(e.Title)}" : OneLine(e.Title);
            b.Append("#EXTINF:").Append(seconds).Append(',').Append(name).Append('\n');
            if (e.Album.Length > 0) b.Append("#EXTALB:").Append(OneLine(e.Album)).Append('\n');
            // A line without a link would read as the next song's: name the song instead (players skip it).
            b.Append(e.Link.Length > 0 ? OneLine(e.Link) : "# " + name).Append('\n');
        }
        return b.ToString();
    }

    public static string WriteCsv(IEnumerable<PlaylistFileEntry> entries)
    {
        var b = new StringBuilder();
        b.Append(string.Join(',', CsvColumns)).Append("\r\n");
        foreach (var e in entries)
        {
            var duration = e.Duration is { } d && d > 0 ? FormatDuration(d) : "";
            b.Append(string.Join(',', new[] { e.Title, e.Artist, e.Album, duration, e.Service, e.Link }.Select(Quote))).Append("\r\n");
        }
        return b.ToString();
    }

    /// <summary>"3:07", "1:02:03".</summary>
    public static string FormatDuration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1
            ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    /// <summary>"3:07", "1:02:03", "187" (seconds) or "187000" with <paramref name="milliseconds"/>.</summary>
    public static double? ParseDuration(string text, bool milliseconds = false)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (text.Contains(':'))
        {
            double total = 0;
            foreach (var part in text.Split(':'))
            {
                if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0) return null;
                total = total * 60 + v;
            }
            return Length(total);
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? Length(milliseconds ? n / 1000 : n) : null;
    }

    /// <summary>No song lasts weeks: a number like that isn't a length, and too large for what shows it.</summary>
    private static double? Length(double seconds) => seconds is > 0 and <= 1_000_000 ? seconds : null;

    private static string Quote(string field) =>
        field.IndexOfAny([',', '"', '\r', '\n']) >= 0 || field.StartsWith(' ') || field.EndsWith(' ')
            ? "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : field;

    private static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ').Trim();

    // MARK: Reading

    /// <summary>The largest list file read (as on Android).</summary>
    public const long MaxBytes = 16 * 1024 * 1024;

    /// <summary>A list file's text: UTF-16 with its byte order mark, UTF-8 (with or without one), else Windows' Western
    /// code page 1252, which older programs such as a German Excel's "CSV (comma delimited)" write (PlaylistFiles.swift
    /// falls back the same way). Polish CP1250 can't be told from 1252 safely and reads as 1252.</summary>
    public static string Decode(byte[] data)
    {
        if (data is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        var bom = data is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data, bom, data.Length - bom); }
        catch (DecoderFallbackException) { return (CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1).GetString(data); }
    }

    /// <summary>Reads a playlist file by its content: M3U/M3U8 when it starts with <c>#EXTM3U</c> or holds no commas
    /// on its first lines, CSV otherwise.</summary>
    /// <summary>The playlist's name: an M3U8's <c>#PLAYLIST:</c> line, else the file's name without extension.</summary>
    public static string NameIn(string text, string? fileName)
    {
        foreach (var raw in text.Split('\n').Take(50))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.StartsWith("#PLAYLIST:", StringComparison.OrdinalIgnoreCase) && line[10..].Trim() is { Length: > 0 } name) return name;
        }
        // Windows paths also where the tests run on Linux, whose Path doesn't know the backslash.
        return Path.GetFileNameWithoutExtension((fileName ?? "").Replace('\\', '/').Split('/').Last()) is { Length: > 0 } file ? file : "Imported Playlist";
    }

    public static IReadOnlyList<PlaylistFileEntry> Read(string text, string? fileName = null)
    {
        text = text.TrimStart('﻿');
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        if (ext is ".m3u" or ".m3u8" || text.TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase)) return ReadM3U(text);
        // A .txt is a table only with a heading row; otherwise it is lines as somebody wrote them ("Artist - Title"),
        // read like pasted text (audit 2026-12-20, BUG-27).
        if (ext is ".txt" && !HasCsvHeader(text)) return SongListText.Parse(text).Songs;
        if (ext is ".csv" or ".tsv" or ".txt") return ReadCsv(text);
        return text.Split('\n').Take(5).Any(l => l.Contains(',')) ? ReadCsv(text) : ReadM3U(text);
    }

    public static IReadOnlyList<PlaylistFileEntry> ReadM3U(string text)
    {
        var list = new List<PlaylistFileEntry>();
        string? info = null;
        string album = "";
        double? duration = null;
        foreach (var raw in text.TrimStart('﻿').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                var body = line["#EXTINF:".Length..];
                var comma = body.IndexOf(',');
                var head = comma >= 0 ? body[..comma] : body;
                // "#EXTINF:187 tvg-id=…,Name": the length is the first token.
                var lengthText = head.Split(' ', 2)[0];
                duration = double.TryParse(lengthText, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? Length(s) : null;
                info = comma >= 0 ? body[(comma + 1)..].Trim() : null;
                continue;
            }
            if (line.StartsWith("#EXTALB:", StringComparison.OrdinalIgnoreCase))
            {
                album = line["#EXTALB:".Length..].Trim();
                continue;
            }
            if (line.StartsWith('#'))
            {
                // "# Artist - Title": a song exported without a link.
                if (info is not null && line.Length > 2 && !line.StartsWith("#EXT", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(Entry(info, "", duration, album));
                    (info, album, duration) = (null, "", null);
                }
                continue;
            }
            list.Add(Entry(info ?? NameFromLocation(line), line, duration, album));
            (info, album, duration) = (null, "", null);
        }
        return list;
    }

    private static PlaylistFileEntry Entry(string name, string link, double? duration, string album)
    {
        var (artist, title) = SplitName(name);
        return new PlaylistFileEntry { Title = title, Artist = artist, Album = album, Duration = duration, Link = Uri.TryCreate(link, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? link : "" };
    }

    /// <summary>"Artist - Title" → (Artist, Title); a name without " - " is the title.</summary>
    public static (string Artist, string Title) SplitName(string name)
    {
        name = name.Trim();
        foreach (var separator in new[] { " - ", " – ", " — " })
        {
            var at = name.IndexOf(separator, StringComparison.Ordinal);
            if (at > 0) return (name[..at].Trim(), name[(at + separator.Length)..].Trim());
        }
        return ("", name);
    }

    /// <summary>A local file's name without folder, extension or a leading track number ("03 Artist - Title.mp3").</summary>
    private static string NameFromLocation(string location)
    {
        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") return "";
        var name = Path.GetFileNameWithoutExtension(location.Replace('\\', '/').Split('/').Last());
        var digits = 0;
        while (digits < name.Length && char.IsDigit(name[digits])) digits++;
        if (digits is > 0 and <= 3 && digits < name.Length && name[digits] is ' ' or '.' or '-' or '_')
            name = name[digits..].TrimStart(' ', '.', '-', '_');
        return name;
    }

    private static readonly string[] TitleHeads = ["title", "track name", "track", "name", "song", "titel", "tytuł"];

    private static bool HasCsvHeader(string text) =>
        ParseCsvRows(text) is [var first, ..] && first.Any(h => TitleHeads.Contains(h.Trim().ToLowerInvariant()));

    public static IReadOnlyList<PlaylistFileEntry> ReadCsv(string text)
    {
        var rows = ParseCsvRows(text.TrimStart('﻿'));
        if (rows.Count == 0) return [];
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Find(params string[] names)
        {
            foreach (var n in names)
                if (header.IndexOf(n) is var i and >= 0) return i;
            return -1;
        }
        var title = Find(TitleHeads);
        var artist = Find("artist", "artist name(s)", "artists", "artist name", "interpret", "wykonawca");
        var album = Find("album", "album name");
        var durationMs = Find("duration (ms)", "duration_ms");
        var duration = Find("duration", "length", "time", "dauer", "czas");
        var service = Find("service");
        var link = Find("link", "url", "web link", "spotify url", "track url");
        var hasHeader = title >= 0;
        if (!hasHeader)
        {
            // No header: title, artist, then whatever follows.
            (title, artist, album, duration) = (0, 1, 2, 3);
        }
        string At(List<string> row, int i) => i >= 0 && i < row.Count ? row[i].Trim() : "";
        var list = new List<PlaylistFileEntry>();
        foreach (var row in rows.Skip(hasHeader ? 1 : 0))
        {
            var t = At(row, title);
            if (t.Length == 0) continue;
            var seconds = durationMs >= 0 ? ParseDuration(At(row, durationMs), milliseconds: true) : ParseDuration(At(row, duration));
            // Exportify separates several artists with commas inside the field; a semicolon list too.
            var a = At(row, artist).Replace(";", ", ", StringComparison.Ordinal);
            list.Add(new PlaylistFileEntry { Title = t, Artist = a, Album = At(row, album), Duration = seconds, Service = At(row, service), Link = At(row, link) });
        }
        return list;
    }

    /// <summary>RFC 4180 rows: quoted fields may hold commas, quotes ("") and line breaks. A semicolon or tab file (as
    /// Excel writes in some locales) is read with that separator.</summary>
    public static List<List<string>> ParseCsvRows(string text)
    {
        var firstLine = text.Split('\n', 2)[0];
        var separator = firstLine.Contains('\t') && !firstLine.Contains(',') ? '\t'
            : firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var any = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else quoted = false;
                }
                else field.Append(c);
                continue;
            }
            if (c == '"' && field.Length == 0)
            {
                quoted = true;
                any = true;
            }
            else if (c == separator)
            {
                row.Add(field.ToString());
                field.Clear();
                any = true;
            }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (any || field.Length > 0)
                {
                    row.Add(field.ToString());
                    rows.Add(row);
                }
                row = [];
                field.Clear();
                any = false;
            }
            else
            {
                field.Append(c);
                any = true;
            }
        }
        if (any || field.Length > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>A file name for <paramref name="title"/>: characters Windows refuses become spaces.</summary>
    public static string SafeFileName(string title)
    {
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
        var name = new string(title.Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return name.Length == 0 ? "Playlist" : name.Length > 120 ? name[..120].Trim() : name;
    }
}
