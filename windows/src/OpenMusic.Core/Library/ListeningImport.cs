using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/ListeningImport.swift (and the choice of files in ZipFiles.swift). Both must make the
// same plays of the same files: Fixtures/listening-import.json.

/// <summary>
/// Reads what Spotify and Google hand out when somebody asks for their data, and makes plays of it: Spotify's account
/// data (<c>StreamingHistory*.json</c>), Spotify's extended streaming history (<c>Streaming_History_Audio_*.json</c>,
/// <c>endsong_*.json</c>) and YouTube Music's history from Google Takeout (<c>watch-history.json</c> or <c>.html</c>).
/// What a file is shows in what it holds, not in its name. <see cref="Add"/> takes one file after the other,
/// <see cref="History"/> makes the import of them.
/// </summary>
public sealed partial class ListeningImport
{
    /// <summary>Plays shorter than this aren't counted, as Songless does it with its own.</summary>
    private const int Shortest = 30;
    /// <summary>YouTube doesn't say how long something played: three minutes, as for a song of unknown length, or less
    /// when the next one started sooner.</summary>
    private const int UnknownLength = 180;
    private const int Longest = 600;
    /// <summary>Nobody heard more than this; past it a file isn't what it says it is.</summary>
    public const int MaxPlays = 2_000_000;

    /// <summary>Entries left out: under 30 seconds, not a song (podcasts, audiobooks, videos on YouTube), heard in one of
    /// Spotify's or Songless' own private sessions, and ones that can't be read.</summary>
    public int Short { get; private set; }
    public int NotSongs { get; private set; }
    public int Hidden { get; private set; }
    public int Unreadable { get; private set; }
    /// <summary>Files that held a listening history.</summary>
    public int Files { get; private set; }
    /// <summary>There were more plays than <see cref="MaxPlays"/>.</summary>
    public bool IsFull { get; private set; }

    private readonly record struct Heard(int Song, long Start, int Seconds);
    /// <summary>Something seen on YouTube: a song's, or -1 for anything else (it still says when the song before it ended).</summary>
    private readonly record struct Watched(long At, int Song);

    private readonly List<ImportedSong> _songs = [];
    private readonly Dictionary<ImportedSong, int> _indexes = [];
    private readonly List<Heard> _heard = [];
    private readonly List<Watched> _watched = [];

    private readonly IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> _privateTimes;

    /// <param name="privateTimes">Songless' own private times (<see cref="PrivateSession.Windows"/>): what started in one
    /// isn't counted.</param>
    public ListeningImport(IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)>? privateTimes = null) => _privateTimes = privateTimes ?? [];

    private bool IsPrivate(long start)
    {
        if (_privateTimes.Count == 0) return false;
        var at = DateTimeOffset.FromUnixTimeSeconds(start);
        foreach (var (from, to) in _privateTimes)
            if (at >= from && at <= to) return true;
        return false;
    }

    private int Index(ImportedSong song)
    {
        ref var index = ref CollectionsMarshal.GetValueRefOrAddDefault(_indexes, song, out var known);
        if (known) return index;
        _songs.Add(song);
        return index = _songs.Count - 1;
    }

    /// <summary>Reads a file's plays. Returns whether it is a listening history at all.</summary>
    /// <param name="zone">For times whose zone the file names in a way Songless doesn't know (only in Takeout's HTML).</param>
    public bool Add(ReadOnlySpan<byte> data, TimeZoneInfo? zone = null)
    {
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[3..];
        var first = data.IndexOfAnyExceptInRange((byte)0, (byte)0x20);
        var found = first >= 0 && data[first] == '<' ? AddHtml(data, zone ?? TimeZoneInfo.Local) : AddJson(data);
        if (found) Files++;
        return found;
    }

    // MARK: JSON

    /// <summary>The values of one entry that matter, whichever of the files it is from.</summary>
    private struct Entry
    {
        public string? Ts, Track, Artist, Album, Uri;
        public double? Ms;
        public bool Incognito;
        public string? EndTime, ArtistName, TrackName;
        public double? MsPlayed;
        public string? Header, Title, TitleUrl, Channel, Time;
    }

    private bool AddJson(ReadOnlySpan<byte> data)
    {
        var found = false;
        var reader = new Utf8JsonReader(data, new JsonReaderOptions { MaxDepth = 512 });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return false;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    reader.Skip();
                    continue;
                }
                var entry = ReadEntry(ref reader);
                if (!Take(entry)) continue;
                found = true;
                if (_heard.Count + _watched.Count < MaxPlays) continue;
                IsFull = true;
                return true;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Cut off or damaged: what came before counts.
            if (found) Unreadable++;
        }
        return found;
    }

    private static Entry ReadEntry(ref Utf8JsonReader reader)
    {
        var e = new Entry();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("ts"u8)) e.Ts = Text(ref reader);
            else if (reader.ValueTextEquals("ms_played"u8)) e.Ms = Number(ref reader);
            else if (reader.ValueTextEquals("master_metadata_track_name"u8)) e.Track = Text(ref reader);
            else if (reader.ValueTextEquals("master_metadata_album_artist_name"u8)) e.Artist = Text(ref reader);
            else if (reader.ValueTextEquals("master_metadata_album_album_name"u8)) e.Album = Text(ref reader);
            else if (reader.ValueTextEquals("spotify_track_uri"u8)) e.Uri = Text(ref reader);
            else if (reader.ValueTextEquals("incognito_mode"u8)) e.Incognito = Skip(ref reader) == JsonTokenType.True;
            else if (reader.ValueTextEquals("endTime"u8)) e.EndTime = Text(ref reader);
            else if (reader.ValueTextEquals("msPlayed"u8)) e.MsPlayed = Number(ref reader);
            else if (reader.ValueTextEquals("artistName"u8)) e.ArtistName = Text(ref reader);
            else if (reader.ValueTextEquals("trackName"u8)) e.TrackName = Text(ref reader);
            else if (reader.ValueTextEquals("header"u8)) e.Header = Text(ref reader);
            else if (reader.ValueTextEquals("title"u8)) e.Title = Text(ref reader);
            else if (reader.ValueTextEquals("titleUrl"u8)) e.TitleUrl = Text(ref reader);
            else if (reader.ValueTextEquals("time"u8)) e.Time = Text(ref reader);
            else if (reader.ValueTextEquals("subtitles"u8)) e.Channel = FirstName(ref reader);
            else Skip(ref reader);
        }
        return e;
    }

    /// <summary>Goes behind the property's value; returns what kind it was.</summary>
    private static JsonTokenType Skip(ref Utf8JsonReader reader)
    {
        reader.Read();
        var kind = reader.TokenType;
        reader.Skip();
        return kind;
    }

    private static string? Text(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        reader.Skip();
        return null;
    }

    private static double? Number(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType == JsonTokenType.Number) return reader.TryGetDouble(out var value) && double.IsFinite(value) ? value : null;
        reader.Skip();
        return null;
    }

    /// <summary>The <c>name</c> of the first object in a list (Takeout's channel).</summary>
    private static string? FirstName(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.Skip();
            return null;
        }
        string? name = null;
        var first = true;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (first && reader.TokenType == JsonTokenType.StartObject)
            {
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.ValueTextEquals("name"u8)) name = Text(ref reader);
                    else Skip(ref reader);
                }
            }
            else
            {
                reader.Skip();
            }
            first = false;
        }
        return name;
    }

    /// <summary>Whether the entry is one of a listening history (also one that is left out).</summary>
    private bool Take(in Entry e)
    {
        if (e.Ts is { } ts && e.Ms is { } ms)
        {
            if (Seconds(ts) is not { } end) Unreadable++;
            else if (string.IsNullOrEmpty(e.Track) || string.IsNullOrEmpty(e.Artist)) NotSongs++;
            else if (e.Incognito) Hidden++;
            else AddPlay(e.Track, e.Artist, e.Album, SpotifyId(e.Uri), end, ms);
            return true;
        }
        if (e.EndTime is { } ended && e.MsPlayed is { } played)
        {
            if (Seconds(ended) is not { } end) Unreadable++;
            else if (string.IsNullOrEmpty(e.TrackName) || string.IsNullOrEmpty(e.ArtistName)) NotSongs++;
            else AddPlay(e.TrackName, e.ArtistName, null, null, end, played);
            return true;
        }
        if (e.Time is { } time && e.Title is { } title && (e.Header is not null || e.TitleUrl is not null))
        {
            if (Seconds(time) is not { } at) Unreadable++;
            else AddWatched(WithoutWatched(title), e.TitleUrl, e.Channel, e.Header, at);
            return true;
        }
        return false;
    }

    private void AddPlay(string title, string artist, string? album, string? id, long end, double ms)
    {
        // "Unknown Track" of "Unknown Artist" is what Spotify writes for a song it has no name for any more.
        if (title == "Unknown Track" && artist == "Unknown Artist")
        {
            Unreadable++;
            return;
        }
        if (ms < Shortest * 1000)
        {
            Short++;
            return;
        }
        var seconds = (int)Math.Min(ms / 1000, 86_400);
        if (IsPrivate(end - seconds))
        {
            Hidden++;
            return;
        }
        _heard.Add(new Heard(Index(new ImportedSong(ProviderId.Spotify, id, title, artist, album)), end - seconds, Math.Min(Longest, seconds)));
    }

    /// <summary>The id in <c>spotify:track:&lt;id&gt;</c>.</summary>
    internal static string? SpotifyId(string? uri)
    {
        const string start = "spotify:track:";
        if (uri is null || !uri.StartsWith(start, StringComparison.Ordinal)) return null;
        var id = uri[start.Length..];
        return id.Length == 22 && id.All(char.IsAsciiLetterOrDigit) ? id : null;
    }

    // MARK: Takeout

    private static readonly string[] ChannelEndings = [" - Topic", " - Thema", " - Temat"];

    private void AddWatched(string title, string? url, string? channel, string? header, long at)
    {
        var ending = channel is null ? null : ChannelEndings.FirstOrDefault(e => channel.EndsWith(e, StringComparison.Ordinal));
        var isMusic = header == "YouTube Music" || url?.Contains("://music.youtube.com/", StringComparison.Ordinal) == true || ending is not null;
        if (!isMusic || VideoId(url) is not { } id || string.IsNullOrEmpty(channel) || title.Length == 0 || title.StartsWith("http", StringComparison.Ordinal))
        {
            NotSongs++;
            _watched.Add(new Watched(at, -1));
            return;
        }
        if (IsPrivate(at))
        {
            Hidden++;
            _watched.Add(new Watched(at, -1));
            return;
        }
        var artist = ending is null ? channel : channel[..^ending.Length];
        _watched.Add(new Watched(at, Index(new ImportedSong(ProviderId.YouTubeMusic, id, title, artist, null))));
    }

    internal static string? VideoId(string? url)
    {
        var start = url?.IndexOf("watch?v=", StringComparison.Ordinal) ?? -1;
        if (url is null || start < 0) return null;
        var id = url[(start + 8)..];
        if (id.IndexOfAny(['&', '#']) is var end and >= 0) id = id[..end];
        return id.Length == 11 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? id : null;
    }

    /// <summary>The song's name in "Watched Song", "Song angesehen" and "Obejrzano: Song".</summary>
    internal static string WithoutWatched(string title)
    {
        foreach (var ending in (string[])[" wurde angesehen", " angesehen"])
            if (title.EndsWith(ending, StringComparison.Ordinal)) return title[..^ending.Length];
        foreach (var start in (string[])["Watched ", "Obejrzano: ", "Obejrzano "])
            if (title.StartsWith(start, StringComparison.Ordinal)) return title[start.Length..];
        return title;
    }

    /// <summary>Takeout's HTML: one <c>outer-cell</c> per entry with the service's name, the link to the song, the channel
    /// and the time in words.</summary>
    private bool AddHtml(ReadOnlySpan<byte> data, TimeZoneInfo zone)
    {
        var marker = "<div class=\"outer-cell"u8;
        var start = data.IndexOf(marker);
        if (start < 0) return false;
        data = data[start..];
        var found = false;
        while (data.Length > 0 && !IsFull)
        {
            var next = data[marker.Length..].IndexOf(marker);
            var length = next < 0 ? data.Length : next + marker.Length;
            if (length < 64 * 1024) found = TakeCell(Encoding.UTF8.GetString(data[..length]), zone) || found;
            data = data[length..];
            if (_watched.Count >= MaxPlays) IsFull = true;
        }
        return found;
    }

    private bool TakeCell(string cell, TimeZoneInfo zone)
    {
        if (Part(cell, "mdl-typography--body-1\">", "</div>") is not { } content) return false;
        var header = Part(cell, "mdl-typography--title\">", "</p>") is { } title ? Plain(title) : null;
        // "Watched <a href="…">Song</a><br><a href="…">Artist - Topic</a><br>Jan 5, 2022, 10:11:12 PM CET<br>"
        var lines = content.Split("<br>");
        if (lines.Length < 2) return false;
        long? time = null;
        foreach (var line in lines.Skip(1))
            if (Plain(line) is { Length: > 0 } words && (time = SecondsInWords(words, zone)) is not null) break;
        if (time is not { } at)
        {
            if (header is null) return false;
            Unreadable++;
            return true;
        }
        var url = Part(lines[0], "href=\"", "\"") is { } href ? Plain(href) : null;
        var link = Part(lines[0], "<a ", "</a>") is { } a && a.IndexOf('>') is var i and >= 0 ? a[(i + 1)..] : "";
        AddWatched(link.Length == 0 ? WithoutWatched(Plain(lines[0])) : Plain(link), url,
            lines[1].Contains("<a ", StringComparison.Ordinal) ? Plain(lines[1]) : null, header, at);
        return true;
    }

    private static string? Part(string text, string start, string end)
    {
        var a = text.IndexOf(start, StringComparison.Ordinal);
        if (a < 0) return null;
        a += start.Length;
        var b = text.IndexOf(end, a, StringComparison.Ordinal);
        return b < 0 ? null : text[a..b];
    }

    /// <summary>Without tags, with the characters that HTML writes as entities.</summary>
    internal static string Plain(string html)
    {
        var text = new StringBuilder(html.Length);
        var inTag = false;
        foreach (var c in html)
        {
            if (c == '<') inTag = true;
            else if (c == '>' && inTag) inTag = false;
            else if (!inTag) text.Append(c);
        }
        if (html.Contains('&'))
            foreach (var (entity, character) in ((string, string)[])[("&nbsp;", " "), ("&lt;", "<"), ("&gt;", ">"), ("&quot;", "\""), ("&#39;", "'"), ("&#x27;", "'"), ("&amp;", "&")])
                text.Replace(entity, character);
        return text.ToString().Trim();
    }

    // MARK: Times

    /// <summary>Unix seconds of "2021-03-04T05:06:07Z", "2021-03-04T05:06:07.123Z", "2021-03-04T05:06:07+01:00" and
    /// "2021-03-04 05:06" (UTC). Null for anything else, and before 2005 or after 2099.</summary>
    internal static long? Seconds(string c)
    {
        int? Number(int at, int count)
        {
            if (at + count > c.Length) return null;
            var value = 0;
            for (var i = at; i < at + count; i++)
            {
                if (!char.IsAsciiDigit(c[i])) return null;
                value = value * 10 + (c[i] - '0');
            }
            return value;
        }
        if (c.Length < 16 || c[4] != '-' || c[7] != '-' || c[10] is not ('T' or ' ') || c[13] != ':') return null;
        if (Number(0, 4) is not { } year || Number(5, 2) is not { } month || Number(8, 2) is not { } day || Number(11, 2) is not { } hour
            || Number(14, 2) is not { } minute) return null;
        int second = 0, i = 16;
        if (i < c.Length && c[i] == ':')
        {
            if (Number(17, 2) is not { } s) return null;
            second = s;
            i = 19;
            if (i < c.Length && c[i] == '.')
            {
                i++;
                while (i < c.Length && char.IsAsciiDigit(c[i])) i++;
            }
        }
        var offset = 0;
        if (i < c.Length && c[i] is '+' or '-')
        {
            if (Number(i + 1, 2) is not { } h) return null;
            offset = (h * 3600 + (Number(i + 4, 2) ?? 0) * 60) * (c[i] == '+' ? 1 : -1);
        }
        return Utc(year, month, day, hour, minute, second) - offset;
    }

    private static long? Utc(int year, int month, int day, int hour, int minute, int second)
    {
        if (year is < 2005 or > 2099 || month is < 1 or > 12 || day is < 1 or > 31 || hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0 or > 60) return null;
        // As on the iPhone, a 31st of a month with 30 days is the 1st of the next.
        return new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() + (day - 1) * 86_400L + hour * 3600 + minute * 60 + second;
    }

    /// <summary>The first three letters of the months in English, German and Polish.</summary>
    private static readonly Dictionary<string, int> Months = new(StringComparer.Ordinal)
    {
        ["jan"] = 1, ["feb"] = 2, ["mar"] = 3, ["apr"] = 4, ["may"] = 5, ["jun"] = 6, ["jul"] = 7, ["aug"] = 8, ["sep"] = 9, ["oct"] = 10, ["nov"] = 11, ["dec"] = 12,
        ["mär"] = 3, ["mrz"] = 3, ["mai"] = 5, ["okt"] = 10, ["dez"] = 12,
        ["sty"] = 1, ["lut"] = 2, ["kwi"] = 4, ["maj"] = 5, ["cze"] = 6, ["lip"] = 7, ["sie"] = 8, ["wrz"] = 9, ["paź"] = 10, ["lis"] = 11, ["gru"] = 12,
    };

    /// <summary>Minutes from UTC.</summary>
    private static readonly Dictionary<string, int> Zones = new(StringComparer.Ordinal)
    {
        ["UTC"] = 0, ["GMT"] = 0, ["WEZ"] = 0, ["WET"] = 0, ["BST"] = 60, ["WESZ"] = 60, ["WEST"] = 60, ["CET"] = 60, ["MEZ"] = 60, ["CEST"] = 120, ["MESZ"] = 120,
        ["EET"] = 120, ["OEZ"] = 120, ["EEST"] = 180, ["OESZ"] = 180, ["MSK"] = 180, ["IST"] = 330, ["JST"] = 540, ["KST"] = 540,
        ["EST"] = -300, ["EDT"] = -240, ["CST"] = -360, ["CDT"] = -300, ["MST"] = -420, ["MDT"] = -360, ["PST"] = -480, ["PDT"] = -420,
    };

    private static int? Whole(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Unix seconds of a time in words, as Takeout's HTML has them: "Jan 5, 2022, 10:11:12 PM CET",
    /// "05.01.2022, 22:11:12 MEZ", "5. Jan. 2022, 22:11:12 MEZ", "5 sty 2022, 22:11:12 CET".</summary>
    internal static long? SecondsInWords(string text, TimeZoneInfo zone)
    {
        var tokens = text.Split([' ', ' ', ' ', ',', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var clockAt = Array.FindIndex(tokens, t => t.Contains(':') && char.IsDigit(t[0]));
        if (clockAt < 1) return null;
        var clock = tokens[clockAt].Split(':').Select(Whole).ToArray();
        if (clock[0] is not { } hour || clock[1] is not { } minute) return null;
        var second = clock.Length > 2 ? clock[2] ?? 0 : 0;
        var rest = tokens.Skip(clockAt + 1).ToList();
        if (rest.FirstOrDefault()?.ToUpperInvariant() is "AM" or "PM")
        {
            if (hour is < 1 or > 12) return null;
            hour = hour % 12 + (rest[0].Equals("PM", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
            rest.RemoveAt(0);
        }
        int? year = null, month = null, day = null;
        if (clockAt == 1)
        {
            var parts = tokens[0].Split('.', StringSplitOptions.RemoveEmptyEntries).Select(Whole).ToArray();
            if (parts.Length == 3) (day, month, year) = (parts[0], parts[1], parts[2]);
        }
        else
        {
            foreach (var token in tokens.Take(clockAt))
            {
                if (Whole(token.EndsWith('.') ? token[..^1] : token) is { } number)
                {
                    if (number > 31) year = number;
                    else day = number;
                }
                else if (month is null && token.Length >= 3 && Months.TryGetValue(token[..3].ToLowerInvariant(), out var m))
                {
                    month = m;
                }
            }
        }
        if (year is not { } y || month is not { } mo || day is not { } d || Utc(y, mo, d, hour, minute, second) is not { } utc) return null;
        if (rest.FirstOrDefault() is { } name)
        {
            if (Zones.TryGetValue(name.ToUpperInvariant(), out var minutes)) return utc - minutes * 60;
            if (Offset(name) is { } offset) return utc - offset;
        }
        // As the device's own clock had it then.
        return utc - (long)zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(utc)).TotalSeconds;
    }

    /// <summary>Seconds in "GMT+2", "GMT+02:00", "UTC-3".</summary>
    private static int? Offset(string name)
    {
        if (GmtOffset().Match(name) is not { Success: true } match) return null;
        var hours = int.Parse(match.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
        if (hours > 14) return null;
        var minutes = match.Groups[3].Success ? int.Parse(match.Groups[3].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture) : 0;
        return (hours * 3600 + minutes * 60) * (match.Groups[1].Value == "+" ? 1 : -1);
    }

    [GeneratedRegex(@"^(?:GMT|UTC)([+\-−])([0-9]{1,2})(?::([0-9]{2}))?$")]
    private static partial Regex GmtOffset();

    // MARK: The import

    /// <summary>Everything read so far as one import, oldest first. The same song within 90 seconds is one play (two files
    /// with the same weeks in them). Null when there is no play at all.</summary>
    public ImportedHistory? History(string name, Guid? id = null, DateTimeOffset? added = null)
    {
        var all = new List<Heard>(_heard);
        all.AddRange(WatchedPlays());
        if (all.Count == 0) return null;
        all.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Song.CompareTo(b.Song));

        // One number per song, whether a file named its id or not: the one with an id stands for both.
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        var group = new int[_songs.Count];
        var best = new List<int>();
        for (var i = 0; i < _songs.Count; i++)
        {
            var key = _songs[i].Key;
            if (groups.TryGetValue(key, out var known))
            {
                group[i] = known;
                if (_songs[best[known]].TrackId is null && _songs[i].TrackId is not null) best[known] = i;
            }
            else
            {
                groups[key] = group[i] = best.Count;
                best.Add(i);
            }
        }
        var last = new long[best.Count];
        Array.Fill(last, long.MinValue / 2);
        var order = new Dictionary<int, int>();
        var used = new List<ImportedSong>();
        var plays = new List<ImportedPlay>(all.Count);
        foreach (var play in all)
        {
            var g = group[play.Song];
            if (play.Start - last[g] < (long)PlayLog.SamePlay.TotalSeconds) continue;
            last[g] = play.Start;
            var source = _songs[play.Song].TrackId is null ? best[g] : play.Song;
            if (!order.TryGetValue(source, out var song))
            {
                order[source] = song = used.Count;
                used.Add(_songs[source]);
            }
            plays.Add(new ImportedPlay(song, play.Start, play.Seconds));
        }
        return new ImportedHistory
        {
            Id = id ?? Guid.NewGuid(), Added = (added ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds(), Name = name, Songs = used, Plays = plays,
        };
    }

    /// <summary>Songs from YouTube with how long they played: up to whatever came next, at most three minutes.</summary>
    private List<Heard> WatchedPlays()
    {
        var list = new List<Watched>(_watched);
        list.Sort((a, b) => a.At != b.At ? a.At.CompareTo(b.At) : a.Song.CompareTo(b.Song));
        var plays = new List<Heard>();
        for (var i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            // Takeout lists some entries twice.
            if (entry.Song < 0 || (i > 0 && list[i - 1] == entry)) continue;
            var next = i + 1;
            while (next < list.Count && list[next].At == entry.At) next++;
            var gap = next < list.Count ? list[next].At - entry.At : UnknownLength;
            if (gap >= Shortest) plays.Add(new Heard(entry.Song, entry.At, (int)Math.Min(UnknownLength, gap)));
        }
        return plays;
    }

    /// <summary>Songs on YouTube that were skipped within 30 seconds, for the preview.</summary>
    public int SkippedSoon => _watched.Where(w => w.Song >= 0).Distinct().Count() - WatchedPlays().Count;

    // MARK: Files

    private static readonly string[] FileNames = ["streaminghistory", "streaming_history", "endsong", "watch-history", "wiedergabeverlauf", "historia-ogl", "historia ogl"];

    /// <summary>The files of a zip that can be a listening history, by name: what Spotify and Takeout call them in English,
    /// German and Polish. When none is called like that, every .json and .html that isn't too large.</summary>
    public static IReadOnlyList<T> Histories<T>(IEnumerable<T> all, Func<T, string> name, Func<T, long> size)
    {
        var readable = all.Where(f => name(f).ToLowerInvariant() is var n && (n.EndsWith(".json", StringComparison.Ordinal) || n.EndsWith(".html", StringComparison.Ordinal))
            && !n.Contains("__macosx", StringComparison.Ordinal)).ToList();
        var named = readable.Where(f => name(f).ToLowerInvariant().Split('/')[^1] is var last && FileNames.Any(start => last.StartsWith(start, StringComparison.Ordinal))).ToList();
        var chosen = named.Count == 0 ? readable.Where(f => size(f) <= 50 * 1024 * 1024) : named;
        return chosen.OrderBy(name, StringComparer.Ordinal).Take(named.Count == 0 ? 200 : 5000).ToList();
    }
}
