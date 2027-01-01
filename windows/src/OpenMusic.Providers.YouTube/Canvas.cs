using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Support;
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

    /// <summary>Looks at a cut clip (its path, and whether it is of an official music video) and says why it makes no Canvas
    /// (a lyric video: the words burnt into the picture; a still picture), or null. Set by the app, which can read pictures;
    /// without it clips aren't checked.</summary>
    public Func<string, bool, CancellationToken, Task<string?>>? CanvasCheck { get; set; }

    /// <summary>Looks at an uploaded video's scrub thumbnails before anything is cut and says why it makes no Canvas (one
    /// picture all along), or null. Set by the app.</summary>
    public Func<CanvasStoryboard, CancellationToken, Task<string?>>? CanvasStoryboardCheck { get; set; }

    /// <summary>At most this many videos are asked for per song and play: each is a player request.</summary>
    private const int CanvasTries = 2;

    /// <summary>How long a song has to stay on before YouTube is asked for its Canvas. Set by the app: clicking through ten
    /// songs otherwise asks for ten Canvases in half a minute, which is how YouTube comes to ask back (the bot check).
    /// A clip that is saved already shows at once.</summary>
    public TimeSpan CanvasAfter { get; set; }

    /// <summary>Whether YouTube and the listener's other devices may (still) be asked about a song (<see cref="CanvasKey"/>):
    /// asked after the wait and before every request, so a Private Session that begins meanwhile ends the lookup, and nothing
    /// is noted. Set by the app, which is asked on any thread; without it every song may be looked for.</summary>
    public Func<string, Task<bool>>? CanvasMayAsk { get; set; }

    private async Task<bool> StillMayAskAsync(Track track, CancellationToken ct)
    {
        if (CanvasMayAsk is not { } may || await may(CanvasKey(track)).WaitAsync(ct).ConfigureAwait(false)) return true;
        Diag("nobody may be asked about this song now");
        return false;
    }

    /// <summary>The wait before the first request, then one request from the Canvas budget; false when nothing may be asked
    /// now (YouTube's bot check, enough was asked lately, or <see cref="CanvasMayAsk"/> says no).</summary>
    private async Task<bool> MayAskForCanvasAsync(Track track, bool first, CancellationToken ct)
    {
        if (YouTubeBotCheck.IsPaused || YouTubeBotCheck.ExtrasAreResting) return false;
        if (first && CanvasAfter > TimeSpan.Zero) await Task.Delay(CanvasAfter, ct).ConfigureAwait(false);
        if (!await StillMayAskAsync(track, ct).ConfigureAwait(false)) return false;
        if (YouTubeRequests.TryExtra(YouTubeExtra.Canvas)) return true;
        Diag($"{track.Title}: not asking YouTube now ({YouTubeRequests.Summary()})");
        return false;
    }

    /// <summary>The videos YouTube has for the song's Canvas, best first (<see cref="CanvasMatching"/>); null when the search
    /// itself failed, or when it found nothing and the song has another wording left: one search per play, the next play
    /// goes on with that one (<paramref name="searches"/> remembers which).</summary>
    private async Task<IReadOnlyList<CanvasMatching.Pick>?> CanvasCandidatesAsync(Track track, CanvasIndex searches, CancellationToken ct)
    {
        var key = CanvasKey(track);
        var queries = CanvasMatching.Queries(track);
        var at = int.TryParse(searches.VideoId(key), out var next) && next < queries.Count ? next : 0;
        if (queries.Count > 0)
        {
            var query = queries[at];
            IReadOnlyList<Track> found;
            try
            {
                found = await Client.SearchVideosAsync(query, ct).ConfigureAwait(false);
            }
            catch (ProviderException e)
            {
                YouTubeBotCheck.Note(e.Detail);
                Diag($"{track.Title}: video search failed ({e.Message})");
                return null;
            }
            var (picks, rejected) = CanvasMatching.Rank(found.Where(t => t.IsPlayable), track);
            var summary = string.Join(", ", rejected.GroupBy(r => r.Why.Split(" (")[0]).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}"));
            Diag($"{track.Title}: \"{query}\" gave {found.Count} videos, {picks.Count} usable" + (summary.Length == 0 ? "" : $"; turned down: {summary}"));
            foreach (var pick in picks.Take(3)) Diag($"  candidate {pick.Video.ProviderID} {pick.Video.Title} – {pick.Video.ArtistLine} ({pick.Why})");
            if (picks.Count > 0) return picks;
            if (at + 1 < queries.Count)
            {
                searches.Remember((at + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), key);
                return null;
            }
            searches.Forget(key);
        }
        return [];
    }

    private sealed class CanvasLookup(Task<CanvasClip?> task, CancellationTokenSource cancel)
    {
        public Task<CanvasClip?> Task => task;
        public CancellationTokenSource Cancel => cancel;
        public int Waiting;
    }

    private readonly Dictionary<string, CanvasLookup> _canvasLookups = new(StringComparer.Ordinal);

    /// <summary>The song's Canvas (<see cref="FindCanvasAsync"/>). Now Playing, full screen and a download may ask for the same
    /// song at once: they share one lookup, which goes on until the last of them stops waiting. (Two at once cut the same
    /// file, and one of them found it in use.)</summary>
    public async Task<CanvasClip?> CanvasClipAsync(Track track, string folder, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var key = CanvasKey(track) + "|" + CanvasChoices?.Choice(CanvasKey(track));
        CanvasLookup? lookup;
        lock (_canvasLookups)
        {
            if (!_canvasLookups.TryGetValue(key, out lookup) || lookup.Cancel.IsCancellationRequested)
            {
                var cancel = new CancellationTokenSource();
                _canvasLookups[key] = lookup = new CanvasLookup(Task.Run(() => FindCanvasAsync(track, folder, cancel.Token), CancellationToken.None), cancel);
            }
            lookup.Waiting++;
        }
        try
        {
            return await lookup.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_canvasLookups)
            {
                if (--lookup.Waiting == 0)
                {
                    if (!lookup.Task.IsCompleted) lookup.Cancel.Cancel();
                    if (_canvasLookups.GetValueOrDefault(key) == lookup) _canvasLookups.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// A short loop from the song's video, or null when it has none worth showing (Swift: <c>canvasClip</c>). Cut clips are kept
    /// in <paramref name="folder"/> by video id (the newest 60), with an index of which song had which video, so a song
    /// played before shows its Canvas without searching again. Only the few DASH segments needed are downloaded
    /// (1080p H.264 when there is one); when that fails, the remote video is looped instead.
    /// </summary>
    private async Task<CanvasClip?> FindCanvasAsync(Track track, string folder, CancellationToken ct)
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
                if (await CanvasFromElsewhereAsync(track, key, video, folder, ct).ConfigureAwait(false) is { } cutThere) return cutThere;
                if (!await MayAskForCanvasAsync(track, true, ct).ConfigureAwait(false)) return null;
                try
                {
                    var source = System.IO.File.Exists(chosen) ? null : await CanvasSourceAsync(video.Id, ct).ConfigureAwait(false);
                    if (!await StillMayAskAsync(track, ct).ConfigureAwait(false)) return null;
                    return new CanvasClip.File(await CutChosenCanvasAsync(video, folder, source, ct).ConfigureAwait(false));
                }
                catch (Exception e) when (e is ProviderException or HttpRequestException or IOException or InvalidDataException)
                {
                    Diag($"{track.Title}: cutting the chosen Canvas {video.Id} again failed ({e.Message})");
                    return null;
                }
        }
        var index = new CanvasIndex(Path.Combine(folder, "index.json"));
        // Video id → "ok", or why it is never used: "lyrics" (burnt into the picture), "still", "refused" (age gate, removed).
        var checkedText = new CanvasIndex(Path.Combine(folder, "text-checked.json"));
        if (index.VideoId(key) is { } known && System.IO.File.Exists(Path.Combine(folder, known + ".mp4")))
        {
            // Saved before lyric videos were told by their picture: read once.
            if (await TurnedDownAsync(known, true, Path.Combine(folder, known + ".mp4"), track, checkedText, ct).ConfigureAwait(false))
                index.Forget(key);
            else
            {
                Diag($"{track.Title}: saved clip of {known}");
                return new CanvasClip.File(Path.Combine(folder, known + ".mp4"));
            }
        }
        // A song found to have no Canvas isn't searched again for 3 days (as on the iPhone), and nothing is asked
        // while YouTube's bot-check pause runs.
        var misses = CanvasMisses(folder);
        if (misses.VideoId(key) is { } missed && DateTimeOffset.TryParse(missed, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var at) && DateTimeOffset.UtcNow - at < TimeSpan.FromDays(3))
            return null;
        if (await CanvasFromElsewhereAsync(track, key, null, folder, ct).ConfigureAwait(false) is { } found) return found;
        var tried = 0;
        var asked = false;
        // The song's own video first, when it is one: no search needed.
        if (CanvasMatching.OwnVideoProblem(track) is not { } problem)
        {
            if (checkedText.VideoId(track.ProviderID) is null or "ok")
            {
                // The song plays from this very video more often than not, and then nothing is asked again.
                if (!System.IO.File.Exists(Path.Combine(folder, track.ProviderID + ".mp4")) && Client.RecentPlayer(track.ProviderID, InnerTubeProfile.VisionOS) is null)
                {
                    if (!await MayAskForCanvasAsync(track, true, ct).ConfigureAwait(false)) return null;
                    asked = true;
                }
                tried++;
                var (own, why) = await CutCanvasAsync(track, track, folder, index, checkedText, ct).ConfigureAwait(false);
                if (why is NoClip.None or NoClip.Failed) return own;
            }
        }
        else if (problem is not ("not a video" or "song without video")) Diag($"{track.Title}: its own video is a {problem}, looking for another");
        if (!await MayAskForCanvasAsync(track, !asked, ct).ConfigureAwait(false)) return null;
        if (await CanvasCandidatesAsync(track, new CanvasIndex(Path.Combine(folder, "searches-2.json")), ct).ConfigureAwait(false) is not { } candidates) return null;
        var untried = candidates.Where(c => checkedText.VideoId(c.Video.ProviderID) is null or "ok").ToList();
        // More than that are left: the next play goes on with them.
        var rests = untried.Count <= CanvasTries - tried;
        foreach (var pick in untried.Take(CanvasTries - tried))
        {
            if (!System.IO.File.Exists(Path.Combine(folder, pick.Video.ProviderID + ".mp4")) && Client.RecentPlayer(pick.Video.ProviderID, InnerTubeProfile.VisionOS) is null
                && !await MayAskForCanvasAsync(track, false, ct).ConfigureAwait(false)) return null;
            var (clip, why) = await CutCanvasAsync(pick.Video, track, folder, index, checkedText, ct).ConfigureAwait(false);
            if (why is NoClip.None or NoClip.Failed) return clip;
            // Depends on YouTube's answer more than the video, so it isn't turned down, but the song rests.
            if (why == NoClip.Empty) rests = true;
        }
        if (!rests) return null;
        ct.ThrowIfCancellationRequested();
        Diag($"no music video for {track.Title} ({candidates.Count} candidates); not looking again for 3 days");
        misses.Remember(DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), key);
        return null;
    }

    /// <summary>Songs without a Canvas, and when that was found. (A new file whenever the rules got wider, last when titles
    /// that begin with the artist were read right: what was missed before is looked for again, once and only when the song
    /// plays, from the same budget. Which search is due (<c>searches-2.json</c>) starts anew with it. The old files stay where
    /// they are; they are small.)</summary>
    private static CanvasIndex CanvasMisses(string folder) => new(Path.Combine(folder, "misses-4.json"));

    private enum NoClip
    {
        /// <summary>There is a clip.</summary>
        None,
        /// <summary>The video makes no Canvas (remembered): the next one is worth a try.</summary>
        Unfit,
        /// <summary>The answer had no video to cut.</summary>
        Empty,
        /// <summary>The network, the bot check, or nobody may be asked any more: worth trying again on a later play.</summary>
        Failed,
    }

    /// <summary>Cuts the loop out of <paramref name="video"/> and remembers it for the song.</summary>
    private async Task<(CanvasClip? Clip, NoClip Why)> CutCanvasAsync(Track video, Track track, string folder, CanvasIndex index, CanvasIndex checkedText, CancellationToken ct)
    {
        var key = CanvasKey(track);
        var videoId = video.ProviderID;
        var official = CanvasMatching.IsOfficial(video);
        var file = Path.Combine(folder, videoId + ".mp4");
        if (System.IO.File.Exists(file))
        {
            if (await TurnedDownAsync(videoId, official, file, track, checkedText, ct).ConfigureAwait(false)) return (null, NoClip.Unfit);
            index.Remember(videoId, key);
            return (new CanvasClip.File(file), NoClip.None);
        }
        Playback.PlayerInfo info;
        try
        {
            info = Client.RecentPlayer(videoId, InnerTubeProfile.VisionOS) ?? await Client.PlayerAsync(videoId, InnerTubeProfile.VisionOS, ct).ConfigureAwait(false);
        }
        catch (ProviderException e)
        {
            Diag($"{track.Title}: asking for {videoId} failed ({e.Message})");
            return (null, NoClip.Failed);
        }
        if (info.Status != "OK")
        {
            if (YouTubeBotCheck.Note(info.Reason)) return (null, NoClip.Failed);
            Diag($"{track.Title}: {videoId} isn't given by YouTube ({info.Reason ?? info.Status})");
            checkedText.Remember("refused", videoId);
            return (null, NoClip.Unfit);
        }
        if (!await StillMayAskAsync(track, ct).ConfigureAwait(false)) return (null, NoClip.Failed);
        if (!official && CanvasStoryboardCheck is { } look && info.StoryboardSpec is { } spec
            && CanvasStoryboard.Parse(spec, info.LengthSeconds ?? track.Duration ?? 180, maxSheets: 1) is { } board
            && await look(board, ct).ConfigureAwait(false) is { } still)
        {
            checkedText.Remember("still", videoId);
            Diag($"{track.Title}: {videoId} {still}, not used");
            return (null, NoClip.Unfit);
        }
        // H.264 at 1080p, else 720p, else the sharpest H.264 there is.
        var videos = info.Formats.Where(f => f.MimeType.StartsWith("video/mp4", StringComparison.Ordinal) && f.MimeType.Contains("avc1", StringComparison.Ordinal)
                                             && f.Url is not null && !f.IsCiphered).ToList();
        var format = new[] { 137, 136 }.Select(itag => videos.FirstOrDefault(v => v.Itag == itag)).FirstOrDefault(v => v is not null)
                     ?? videos.OrderByDescending(v => v.Bitrate).FirstOrDefault();
        if (format?.Url is not { } url)
        {
            // No H.264 video with a plain link in this answer: nothing to cut now. The video isn't turned down for good.
            Diag($"{track.Title}: {videoId} has no H.264 video");
            return (null, NoClip.Empty);
        }
        // The thumbnails took a moment.
        if (!await StillMayAskAsync(track, ct).ConfigureAwait(false)) return (null, NoClip.Failed);
        var length = info.LengthSeconds ?? track.Duration ?? 180;
        // Past the intro, where most videos are in full swing.
        var start = Math.Max(0, Math.Min(length * 0.35, length - CanvasLength - 5));
        // Its own name: the song skipped and played again may still have the first cut running.
        var partial = Path.Combine(folder, $"{videoId}.{Guid.NewGuid():N}.part.mp4");
        try
        {
            if (format.InitRange is not { } init || format.IndexRange is not { } sidx) throw new InvalidDataException("no segment index");
            Directory.CreateDirectory(folder);
            // Not tied to Now Playing: skipping on while it cuts still leaves the clip saved for later.
            var failure = await CanvasCut.RunAsync(async () =>
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await CanvasSegments.SaveAsync(url, InnerTubeProfile.VisionOS.UserAgent, init, sidx, start, CanvasLength, partial, CancellationToken.None).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception e) when (attempt < 3 && e is (HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or TaskCanceledException))
                    {
                        await Task.Delay(3000, CancellationToken.None).ConfigureAwait(false);
                        if (!await StillMayAskAsync(track, CancellationToken.None).ConfigureAwait(false)) throw;
                    }
                }
                try
                {
                    System.IO.File.Move(partial, file, overwrite: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && System.IO.File.Exists(file))
                {
                    // Cut meanwhile by another lookup, and playing already: that one is as good.
                    System.IO.File.Delete(partial);
                }
                Trim(folder);
                index.Remember(videoId, key);
            }, partial, e => Diag($"{track.Title}: cutting {videoId} failed after the skip ({e.Message})"), ct).ConfigureAwait(false);
            if (failure is not null) return await StreamedAsync(failure).ConfigureAwait(false);
            Diag($"{track.Title}: cut {videoId} itag {format.Itag} from {(int)start} s");
            if (await TurnedDownAsync(videoId, official, file, track, checkedText, ct).ConfigureAwait(false))
            {
                index.Forget(key);
                return (null, NoClip.Unfit);
            }
            return (new CanvasClip.File(file), NoClip.None);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is (HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or TaskCanceledException))
        {
            return await StreamedAsync(e).ConfigureAwait(false);
        }

        async Task<(CanvasClip? Clip, NoClip Why)> StreamedAsync(Exception failure)
        {
            // Streaming it would ask YouTube anew.
            var may = await StillMayAskAsync(track, ct).ConfigureAwait(false);
            Diag($"{track.Title}: cutting {videoId} failed ({failure.Message}){(may ? ", streaming instead" : "")}");
            return may ? (new CanvasClip.Stream(url, start, CanvasLength), NoClip.None) : (null, NoClip.Failed);
        }
    }

    /// <summary>Whether the clip at <paramref name="file"/> makes no Canvas (<see cref="CanvasCheck"/>), read once per
    /// video; a turned-down clip is deleted and its video never picked again.</summary>
    private async Task<bool> TurnedDownAsync(string videoId, bool official, string file, Track track, CanvasIndex checkedText, CancellationToken ct)
    {
        var known = checkedText.VideoId(videoId);
        if (known == "ok" || CanvasCheck is not { } check) return false;
        var why = known is not null ? $"was turned down before ({known})" : await check(file, official, ct).ConfigureAwait(false);
        if (why is null)
        {
            checkedText.Remember("ok", videoId);
            return false;
        }
        if (known is null) checkedText.Remember(why.Contains("lyric", StringComparison.Ordinal) ? "lyrics" : "still", videoId);
        Diag($"{track.Title}: {videoId} {why}, not used");
        try { System.IO.File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return true;
    }

    /// <summary>Keeps the newest 60 clips (8 s of 1080p is about 4 MB, so about 250 MB).</summary>
    private static void Trim(string folder)
    {
        var all = new DirectoryInfo(folder).GetFiles("*.mp4");
        // Cuts the app was closed in the middle of.
        foreach (var left in all.Where(f => f.Name.EndsWith(".part.mp4", StringComparison.Ordinal) && DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromDays(1)))
        {
            try { left.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var files = all.Where(f => !f.Name.EndsWith(".part.mp4", StringComparison.Ordinal)).ToList();
        foreach (var old in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(60))
        {
            try { old.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Canvas steps go to the diagnostics log (Settings › Diagnostics Log).</summary>
    public Action<string>? CanvasLog { get; set; }

    private void Diag(string text) => CanvasLog?.Invoke("canvas: " + text);
}

/// <summary>A cut that goes on when its song is skipped. Nobody waits for it then, so it deals with its own failure: an
/// exception nobody looks at would end up in the log as an error of the app.</summary>
internal static class CanvasCut
{
    /// <summary>The cut's failure, or null when it's done. Throws only when <paramref name="ct"/> stops the waiting; the
    /// cut then finishes by itself, and <paramref name="abandoned"/> hears of a failure.</summary>
    /// <param name="partial">The unfinished file, deleted after a failure.</param>
    public static Task<Exception?> RunAsync(Func<Task> cut, string partial, Action<Exception> abandoned, CancellationToken ct) =>
        Task.Run<Exception?>(async () =>
        {
            try
            {
                await cut().ConfigureAwait(false);
                return null;
            }
            catch (Exception e)
            {
                try { System.IO.File.Delete(partial); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                if (ct.IsCancellationRequested) abandoned(e);
                return e;
            }
        }, CancellationToken.None).WaitAsync(ct);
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
    private static readonly HttpClient Http = new(Playback.StreamServers.Over(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }))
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

    /// <summary>Asked for in pieces of this size, as playback does: a whole music video in one request would have 30 s
    /// for 100 MB, and long ranges are what a server cuts off first. A connection dropped at one piece doesn't lose the
    /// pieces before it: that one is asked for once more.</summary>
    private const long Piece = 4 << 20;

    internal static async Task<byte[]> FetchAsync(Uri url, string userAgent, long from, long to, CancellationToken ct)
    {
        if (to - from + 1 <= Piece) return await FetchPieceAsync(url, userAgent, from, to, ct).ConfigureAwait(false);
        // Filled in place: a whole video would be in memory once more otherwise.
        var all = new byte[to - from + 1];
        for (var at = from; at <= to; at += Piece)
        {
            byte[] piece;
            try
            {
                piece = await FetchPieceAsync(url, userAgent, at, Math.Min(to, at + Piece - 1), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or TaskCanceledException or HttpRequestException { HttpRequestError: not HttpRequestError.Unknown } or HttpRequestException { InnerException: IOException })
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                piece = await FetchPieceAsync(url, userAgent, at, Math.Min(to, at + Piece - 1), ct).ConfigureAwait(false);
            }
            if (piece.Length > Math.Min(Piece, to - at + 1)) throw new InvalidDataException("more than asked for");
            piece.CopyTo(all, at - from);
            if (piece.Length < Math.Min(Piece, to - at + 1)) return all[..(int)(at - from + piece.Length)];
        }
        return all;
    }

    private static async Task<byte[]> FetchPieceAsync(Uri url, string userAgent, long from, long to, CancellationToken ct)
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
