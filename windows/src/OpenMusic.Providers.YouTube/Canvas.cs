using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube.InnerTube;

namespace OpenMusic.Providers.YouTube;

/// <summary>A short, muted loop of a song's music video, shown behind Now Playing like Spotify's Canvas (Swift:
/// <c>CanvasClip</c>).</summary>
public abstract record CanvasClip
{
    private CanvasClip() { }

    /// <summary>Cut once and kept on disk: loops without using the network again.</summary>
    public sealed record File(string Path) : CanvasClip;

    /// <summary>Cutting failed: loop this range of the remote video instead.</summary>
    public sealed record Stream(Uri Url, double Start, double Length) : CanvasClip;
}

public sealed partial class YouTubeMusicProvider
{
    public const double CanvasLength = 8;

    /// <summary>Reads a cut clip (its path) and says why it makes no Canvas (a lyric video: the words burnt into the
    /// picture), or null. Set by the app, which can read text in pictures; without it clips aren't checked.</summary>
    public Func<string, CancellationToken, Task<string?>>? CanvasCheck { get; set; }

    /// <summary>A title that says it's a lyric video (the picture is the words).</summary>
    public static bool IsLyricTitle(string title) =>
        System.Text.RegularExpressions.Regex.IsMatch(title, @"\b(lyrics?|lyric video|lyricvideo|letra|paroles|songtext|tekst|текст|lirik)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The song's official music video on YouTube, if it has one (not a lyric video, nor one turned down before).</summary>
    public async Task<string?> MusicVideoIdAsync(Track track, CancellationToken ct = default) =>
        await MusicVideoIdAsync(track, null, ct).ConfigureAwait(false) is { Length: > 0 } id ? id : null;

    /// <summary>The music video's id; null when the search found none, "" when the search itself failed.</summary>

    private async Task<string?> MusicVideoIdAsync(Track track, CanvasIndex? turnedDown, CancellationToken ct)
    {
        if (track.Provider == ProviderId.YouTubeMusic && track.Extra.GetValueOrDefault("musicVideoType") == "MUSIC_VIDEO_TYPE_OMV"
            && !IsLyricTitle(track.Title) && turnedDown?.VideoId(track.ProviderID) != "lyrics") return track.ProviderID;
        var query = string.Join(' ', new[] { track.Artists.FirstOrDefault()?.Name, track.Title }.Where(s => !string.IsNullOrEmpty(s)));
        IReadOnlyList<Track> found;
        try
        {
            found = await Client.SearchVideosAsync(query, ct).ConfigureAwait(false);
        }
        catch (ProviderException e)
        {
            YouTubeBotCheck.Note(e.Detail);
            return "";
        }
        var videos = found.Where(t => t.Extra.GetValueOrDefault("musicVideoType") == "MUSIC_VIDEO_TYPE_OMV" && !IsLyricTitle(t.Title)
                                      && turnedDown?.VideoId(t.ProviderID) != "lyrics");
        // Videos run longer than the song (intros, outros), so length only weighs in loosely.
        return SongMatcher.Best(videos, track, 90, minimum: 5)?.ProviderID;
    }

    /// <summary>
    /// A short loop from the song's music video, or null when it has none (Swift: <c>canvasClip</c>). Cut clips are kept
    /// in <paramref name="folder"/> by video id (the newest 60), with an index of which song had which video, so a song
    /// played before shows its Canvas without searching again. Only the few DASH segments needed are downloaded
    /// (1080p H.264 when there is one); when that fails, the remote video is looped instead.
    /// </summary>
    public async Task<CanvasClip?> CanvasClipAsync(Track track, string folder, CancellationToken ct = default)
    {
        var key = CanvasKey(track);
        // The listener's own choice: none at all, or their stretch of a video (cut again when the cache lost it).
        switch (CanvasChoices?.Choice(key))
        {
            case CanvasChoice.Off:
                Diag($"{track.Title}: no Canvas (chosen)");
                return null;
            case CanvasChoice.Video video:
                var chosen = ChosenFile(folder, video);
                if (System.IO.File.Exists(chosen)) return new CanvasClip.File(chosen);
                try
                {
                    return new CanvasClip.File(await CutChosenCanvasAsync(video, folder, null, ct).ConfigureAwait(false));
                }
                catch (Exception e) when (e is ProviderException or HttpRequestException or IOException or InvalidDataException)
                {
                    Diag($"{track.Title}: cutting the chosen Canvas {video.Id} again failed ({e.Message})");
                    return null;
                }
        }
        var index = new CanvasIndex(Path.Combine(folder, "index.json"));
        // Video id → "ok" or "lyrics": clips read for burnt-in lyrics.
        var checkedText = new CanvasIndex(Path.Combine(folder, "text-checked.json"));
        if (index.VideoId(key) is { } known && System.IO.File.Exists(Path.Combine(folder, known + ".mp4")))
        {
            // Saved before lyric videos were told by their picture: read once.
            if (await TurnedDownAsync(known, Path.Combine(folder, known + ".mp4"), track, checkedText, ct).ConfigureAwait(false))
                index.Forget(key);
            else
            {
                Diag($"{track.Title}: saved clip of {known}");
                return new CanvasClip.File(Path.Combine(folder, known + ".mp4"));
            }
        }
        // A song found to have no Canvas isn't searched again for 3 days (as on the iPhone), and nothing is asked
        // while YouTube's bot-check pause runs.
        var misses = new CanvasIndex(Path.Combine(folder, "misses.json"));
        if (misses.VideoId(key) is { } missed && DateTimeOffset.TryParse(missed, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var at) && DateTimeOffset.UtcNow - at < TimeSpan.FromDays(3))
            return null;
        if (YouTubeBotCheck.IsPaused) return null;
        void Missed() => misses.Remember(DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), key);
        var found = await MusicVideoIdAsync(track, checkedText, ct).ConfigureAwait(false);
        if (found is not { Length: > 0 } videoId)
        {
            Diag($"no music video for {track.Title}");
            if (found is null && !ct.IsCancellationRequested) Missed();
            return null;
        }
        var file = Path.Combine(folder, videoId + ".mp4");
        if (System.IO.File.Exists(file) && !await TurnedDownAsync(videoId, file, track, checkedText, ct).ConfigureAwait(false))
        {
            index.Remember(videoId, key);
            return new CanvasClip.File(file);
        }
        Playback.PlayerInfo info;
        try
        {
            info = await Client.PlayerAsync(videoId, InnerTubeProfile.VisionOS, ct).ConfigureAwait(false);
        }
        catch (ProviderException)
        {
            return null;
        }
        if (info.Status != "OK")
        {
            if (!YouTubeBotCheck.Note(info.Reason)) Missed();
            return null;
        }
        // H.264 at 1080p, else 720p, else the sharpest H.264 there is.
        var videos = info.Formats.Where(f => f.MimeType.StartsWith("video/mp4", StringComparison.Ordinal) && f.MimeType.Contains("avc1", StringComparison.Ordinal)
                                             && f.Url is not null && !f.IsCiphered).ToList();
        var format = new[] { 137, 136 }.Select(itag => videos.FirstOrDefault(v => v.Itag == itag)).FirstOrDefault(v => v is not null)
                     ?? videos.OrderByDescending(v => v.Bitrate).FirstOrDefault();
        if (format?.Url is not { } url)
        {
            // No H.264 video with a plain link in this answer: nothing to cut, and asking every play wouldn't change it
            // soon. The song rests 3 days, as on the iPhone.
            Diag($"{track.Title}: {videoId} has no H.264 video; not looking again for 3 days");
            Missed();
            return null;
        }
        var length = info.LengthSeconds ?? track.Duration ?? 180;
        // Past the intro, where most videos are in full swing.
        var start = Math.Max(0, Math.Min(length * 0.35, length - CanvasLength - 5));
        var partial = Path.Combine(folder, videoId + ".part.mp4");
        try
        {
            if (format.InitRange is not { } init || format.IndexRange is not { } sidx) throw new InvalidDataException("no segment index");
            Directory.CreateDirectory(folder);
            // Not tied to Now Playing: skipping on while it cuts still leaves the clip saved for later.
            await Task.Run(async () =>
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await CanvasSegments.SaveAsync(url, InnerTubeProfile.VisionOS.UserAgent, init, sidx, start, CanvasLength, partial, CancellationToken.None).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception e) when (attempt < 3 && e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
                    {
                        await Task.Delay(3000, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                System.IO.File.Move(partial, file, overwrite: true);
                Trim(folder);
                index.Remember(videoId, key);
            }, CancellationToken.None).WaitAsync(ct).ConfigureAwait(false);
            Diag($"{track.Title}: cut {videoId} itag {format.Itag} from {(int)start} s");
            if (await TurnedDownAsync(videoId, file, track, checkedText, ct).ConfigureAwait(false))
            {
                index.Forget(key);
                return null;
            }
            return new CanvasClip.File(file);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            Diag($"{track.Title}: cutting {videoId} failed ({e.Message}), streaming instead");
            try { System.IO.File.Delete(partial); } catch (IOException) { }
            return new CanvasClip.Stream(url, start, CanvasLength);
        }
    }

    /// <summary>Whether the clip at <paramref name="file"/> makes no Canvas (<see cref="CanvasCheck"/>), read once per
    /// video; a turned-down clip is deleted and its video never picked again.</summary>
    private async Task<bool> TurnedDownAsync(string videoId, string file, Track track, CanvasIndex checkedText, CancellationToken ct)
    {
        var known = checkedText.VideoId(videoId);
        if (known == "ok" || CanvasCheck is not { } check) return false;
        var why = known == "lyrics" ? "is a lyric video (found before)" : await check(file, ct).ConfigureAwait(false);
        if (why is null)
        {
            checkedText.Remember("ok", videoId);
            return false;
        }
        checkedText.Remember("lyrics", videoId);
        Diag($"{track.Title}: {videoId} {why}, not used");
        try { System.IO.File.Delete(file); } catch (IOException) { }
        return true;
    }

    /// <summary>Keeps the newest 60 clips (8 s of 1080p is about 4 MB, so about 250 MB).</summary>
    private static void Trim(string folder)
    {
        var files = new DirectoryInfo(folder).GetFiles("*.mp4").Where(f => !f.Name.EndsWith(".part.mp4", StringComparison.Ordinal)).ToList();
        foreach (var old in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(60))
        {
            try { old.Delete(); } catch (IOException) { }
        }
    }

    /// <summary>Canvas steps go to the diagnostics log (Settings › Diagnostics Log).</summary>
    public Action<string>? CanvasLog { get; set; }

    private void Diag(string text) => CanvasLog?.Invoke("canvas: " + text);
}

/// <summary>Which music video's clip belongs to which song, kept across launches (Swift: <c>CanvasIndex</c>).</summary>
internal sealed class CanvasIndex(string path)
{
    private static readonly Lock Gate = new();

    private Dictionary<string, string> Read()
    {
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllBytes(path));
            return doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new(StringComparer.Ordinal);
        }
    }

    public string? VideoId(string song)
    {
        lock (Gate) return Read().GetValueOrDefault(song);
    }

    public void Forget(string song)
    {
        lock (Gate)
        {
            var all = Read();
            if (all.Remove(song)) Write(all);
        }
    }

    public void Remember(string videoId, string song)
    {
        lock (Gate)
        {
            var all = Read();
            all[song] = videoId;
            // Plenty for the 60 clips kept; old songs drop out, which is fine (their lookup just runs again).
            foreach (var extra in all.Keys.Take(Math.Max(0, all.Count - 400)).ToList()) all.Remove(extra);
            Write(all);
        }
    }

    private void Write(Dictionary<string, string> all)
    {
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                foreach (var (k, v) in all) w.WriteString(k, v);
                w.WriteEndObject();
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                System.IO.File.WriteAllBytes(path, stream.ToArray());
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>
/// Saves a few seconds of a YouTube DASH video by downloading only the segments that cover them (Swift:
/// <c>CanvasSegments</c>): the header and segment index (sidx) first, then the byte range of the needed fragments. The
/// fragments' decode times are moved to start at 0, so the file plays from its first frame. A few MB in a second or two,
/// instead of the whole video.
/// </summary>
public static class CanvasSegments
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    /// <summary>Returns the seconds the saved file covers.</summary>
    public static async Task<double> SaveAsync(Uri url, string userAgent, (long Start, long End) initRange, (long Start, long End) indexRange,
        double start, double length, string file, CancellationToken ct) =>
        (await SaveRangeAsync(url, userAgent, initRange, indexRange, start, length, file, ct).ConfigureAwait(false)).Covered;

    /// <summary>Like <see cref="SaveAsync"/>; also says where <paramref name="start"/> falls in the saved file (it begins at
    /// the first segment's start, a little before).</summary>
    public static async Task<(double Covered, double Offset)> SaveRangeAsync(Uri url, string userAgent, (long Start, long End) initRange, (long Start, long End) indexRange,
        double start, double length, string file, CancellationToken ct)
    {
        var head = await FetchAsync(url, userAgent, 0, indexRange.End, ct).ConfigureAwait(false);
        if (head.Length <= indexRange.End) throw new InvalidDataException("short header");
        var sidx = ParseIndex(head, (int)indexRange.Start);
        var time = sidx.Earliest;
        var offset = indexRange.End + 1 + sidx.FirstOffset;
        long? first = null;
        var firstTime = 0.0;
        var end = offset;
        var covered = 0.0;
        foreach (var (size, duration) in sidx.References)
        {
            var segStart = time;
            var segEnd = time + duration;
            if (first is null && segEnd > start)
            {
                first = offset;
                firstTime = segStart;
            }
            if (first is not null)
            {
                end = offset + size;
                covered = segEnd - firstTime;
                if (segEnd >= start + length) break;
            }
            time = segEnd;
            offset += size;
        }
        if (first is not { } from || covered <= 1) throw new InvalidDataException($"no segments at {(int)start} s");
        var body = await FetchAsync(url, userAgent, from, end - 1, ct).ConfigureAwait(false);
        if (body.Length != end - from) throw new InvalidDataException("short segments");
        Rebase(body);
        SetDuration(head.AsSpan(0, (int)initRange.End + 1), covered);
        // A plain MP4: Media Foundation won't play the fragments on their own.
        var progressive = Mp4Remux.ToProgressive(head.AsSpan(0, (int)initRange.End + 1), body);
        await System.IO.File.WriteAllBytesAsync(file, progressive, ct).ConfigureAwait(false);
        return (covered, Math.Max(0, start - firstTime));
    }

    private static async Task<byte[]> FetchAsync(Uri url, string userAgent, long from, long to, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        if (response.StatusCode is not (HttpStatusCode.PartialContent or HttpStatusCode.OK)) throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        var data = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        // A server that ignored the range sent the whole file: take the part asked for.
        if (response.StatusCode == HttpStatusCode.OK && data.Length > to) return data[(int)from..(int)(to + 1)];
        return data;
    }

    public sealed record Index(double Earliest, long FirstOffset, IReadOnlyList<(long Size, double Duration)> References);

    public static Index ParseIndex(byte[] data, int position)
    {
        var r = new Reader(data, position);
        var size = r.U32();
        if (r.FourCC() != "sidx" || size == 0) throw new InvalidDataException("no sidx");
        var version = r.U8();
        r.Skip(3); // flags
        r.Skip(4); // reference_ID
        double timescale = r.U32();
        if (timescale <= 0) throw new InvalidDataException("bad sidx timescale");
        double earliest = version == 0 ? r.U32() : r.U64();
        var firstOffset = version == 0 ? (long)r.U32() : (long)r.U64();
        r.Skip(2);
        var count = r.U16();
        var refs = new List<(long, double)>(count);
        for (var i = 0; i < count; i++)
        {
            var word = r.U32();
            double duration = r.U32();
            r.Skip(4);
            refs.Add((word & 0x7FFF_FFFF, duration / timescale));
        }
        return new Index(earliest / timescale, firstOffset, refs);
    }

    /// <summary>Moves every fragment's decode time (tfdt) back by the first one's, so the clip starts at 0.</summary>
    public static void Rebase(byte[] data)
    {
        ulong? baseTime = null;
        var pos = 0;
        while (pos + 8 <= data.Length)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
            if (size < 8 || pos + size > data.Length) break;
            if (FourCC(data, pos + 4) == "moof")
            {
                for (var child = pos + 8; child + 8 <= pos + size;)
                {
                    var childSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(child));
                    if (childSize < 8) break;
                    if (FourCC(data, child + 4) == "traf")
                    {
                        for (var leaf = child + 8; leaf + 8 <= child + childSize;)
                        {
                            var leafSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(leaf));
                            if (leafSize < 8) break;
                            if (FourCC(data, leaf + 4) == "tfdt")
                            {
                                var version = data[leaf + 8];
                                var at = leaf + 12;
                                var value = version == 1 ? BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
                                baseTime ??= value;
                                var moved = value >= baseTime.Value ? value - baseTime.Value : 0;
                                if (version == 1) BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(at), moved);
                                else BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), (uint)moved);
                            }
                            leaf += leafSize;
                        }
                    }
                    child += childSize;
                }
            }
            pos += size;
        }
        if (baseTime is null) throw new InvalidDataException("no fragments");
    }

    /// <summary>
    /// Writes the clip's own length into the header (mvhd, tkhd, mdhd, the edit list and the fragments' mehd), which
    /// still give the whole video's, so players see an 8-second clip and loop it.
    /// </summary>
    public static void SetDuration(Span<byte> init, double seconds)
    {
        uint movieScale = 0;
        Walk(init, 0, init.Length, ref movieScale, seconds);
    }

    private static readonly HashSet<string> Containers = ["moov", "trak", "mdia", "mvex", "edts"];

    private static void Walk(Span<byte> d, int from, int to, ref uint movieScale, double seconds)
    {
        for (var pos = from; pos + 8 <= to;)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(d[pos..]);
            if (size < 8 || pos + size > to) return;
            var type = Encoding.ASCII.GetString(d.Slice(pos + 4, 4));
            var version = size > 8 ? d[pos + 8] : (byte)0;
            switch (type)
            {
                case var c when Containers.Contains(c):
                    Walk(d, pos + 8, pos + size, ref movieScale, seconds);
                    break;
                case "mvhd":
                    movieScale = BinaryPrimitives.ReadUInt32BigEndian(d[(pos + (version == 1 ? 28 : 20))..]);
                    Write(d, pos + (version == 1 ? 32 : 24), version, seconds * movieScale);
                    break;
                case "tkhd" when movieScale > 0:
                    Write(d, pos + (version == 1 ? 36 : 28), version, seconds * movieScale);
                    break;
                case "mdhd":
                    var scale = BinaryPrimitives.ReadUInt32BigEndian(d[(pos + (version == 1 ? 28 : 20))..]);
                    Write(d, pos + (version == 1 ? 32 : 24), version, seconds * scale);
                    break;
                case "elst" when movieScale > 0 && size >= 24:
                    // The first edit's length (the media start offset stays).
                    if ((version == 1 ? BinaryPrimitives.ReadUInt64BigEndian(d[(pos + 16)..]) : BinaryPrimitives.ReadUInt32BigEndian(d[(pos + 16)..])) != 0)
                        Write(d, pos + 16, version, seconds * movieScale);
                    break;
                case "mehd" when movieScale > 0:
                    Write(d, pos + 12, version, seconds * movieScale);
                    break;
            }
            pos += size;
        }
    }

    private static void Write(Span<byte> d, int at, byte version, double value)
    {
        if (version == 1) BinaryPrimitives.WriteUInt64BigEndian(d[at..], (ulong)Math.Round(value));
        else BinaryPrimitives.WriteUInt32BigEndian(d[at..], (uint)Math.Min(uint.MaxValue, Math.Round(value)));
    }

    private static string FourCC(byte[] d, int i) => Encoding.ASCII.GetString(d, i, 4);

    private ref struct Reader(byte[] data, int position)
    {
        private int _pos = position;

        private ReadOnlySpan<byte> Take(int n)
        {
            if (_pos + n > data.Length) throw new InvalidDataException("sidx cut short");
            var span = data.AsSpan(_pos, n);
            _pos += n;
            return span;
        }

        public byte U8() => Take(1)[0];
        public ushort U16() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(Take(4));
        public ulong U64() => BinaryPrimitives.ReadUInt64BigEndian(Take(8));
        public string FourCC() => Encoding.ASCII.GetString(Take(4));
        public void Skip(int n) => Take(n);
    }
}
