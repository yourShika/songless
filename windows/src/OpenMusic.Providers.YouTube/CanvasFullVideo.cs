using System.Globalization;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube.InnerTube;

namespace OpenMusic.Providers.YouTube;

/// <summary>
/// The whole music video a song's Canvas loop is cut from, saved for playing along with the song (<see cref="CanvasVideo"/>).
/// <see cref="Audio"/> is set when the song doesn't play from this very video: the first and last 90 s of the video's own
/// sound, to line the two up (<see cref="CanvasVideoAlign"/>), unless that was done before (<see cref="KnownOffset"/>).
/// </summary>
public sealed record CanvasFullVideo(string Path, string VideoId, double Length, bool SameAsSong, CanvasFullVideo.Sound? Audio, CanvasFullVideo.Lineup? KnownOffset)
{
    /// <summary>The video's sound for the comparison: its first 90 s, and its last 90 s from <see cref="TailStart"/>.</summary>
    public sealed record Sound(string Intro, string? Tail, double TailStart);

    /// <summary>What an earlier comparison found: the offset, or null when it wasn't sure.</summary>
    public sealed record Lineup(double? Offset);
}

public sealed partial class YouTubeMusicProvider
{
    /// <summary>Whole videos kept: about 50 to 150 MB each at 1080p.</summary>
    private const int FullVideosKept = 3;

    /// <summary>A long video comes in the sharpest size below this: it is held in memory while it is saved, for a
    /// moment twice.</summary>
    private const long FullVideoMost = 250_000_000;

    /// <summary>The video the song's Canvas comes from: the listener's chosen one, or the one its loop was cut from (null:
    /// none yet, or no Canvas chosen).</summary>
    public string? CanvasVideoId(Track track, string folder)
    {
        var key = CanvasKey(track);
        return CanvasChoices?.Choice(key) switch
        {
            CanvasChoice.Off => null,
            CanvasChoice.Video video => video.Id,
            _ => new CanvasIndex(Path.Combine(folder, "index.json")).VideoId(key),
        };
    }

    private static string FullFolder(string folder) => Path.Combine(folder, "full");

    /// <summary>By song, the copy heard and video: another version of a stand-in is lined up anew.</summary>
    private static string LineupKey(Track track, string videoId) => CanvasHeardKey(track) + "|" + videoId;

    /// <summary>Remembers what lining up the song (the copy heard) with its video found (null: not sure), so it is done
    /// once.</summary>
    public static void RememberCanvasLineup(Track track, string videoId, string folder, double? offset) =>
        new CanvasIndex(Path.Combine(FullFolder(folder), "lineups.json"))
            .Remember(offset is { } o ? o.ToString("0.000", CultureInfo.InvariantCulture) : "unsure", LineupKey(track, videoId));

    private static CanvasFullVideo.Lineup? KnownLineup(Track track, string videoId, string folder) =>
        new CanvasIndex(Path.Combine(FullFolder(folder), "lineups.json")).VideoId(LineupKey(track, videoId)) switch
        {
            null => null,
            "unsure" => new CanvasFullVideo.Lineup(null),
            var text => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var offset) ? new CanvasFullVideo.Lineup(offset) : null,
        };

    /// <summary>
    /// The whole video of the song's Canvas (<paramref name="playing"/> is what is heard, a stand-in included), saved in
    /// <paramref name="folder"/>/full (the newest three), as sharp as the loop (<see cref="PickFullVideo"/>). Asks YouTube once for the
    /// video (from the Canvas budget, unless its answer is still fresh), then fetches the file itself. Null when there is no
    /// video, nothing may be asked now, or it failed; without <paramref name="mayFetch"/> only a saved one. One saved at 480p
    /// by an earlier Songless is fetched anew, and plays when that doesn't work out.
    /// </summary>
    public async Task<CanvasFullVideo?> CanvasFullVideoAsync(Track playing, string folder, bool mayFetch, CancellationToken ct)
    {
        if (CanvasVideoId(playing, folder) is not { } videoId) return null;
        var full = FullFolder(folder);
        var file = Path.Combine(full, videoId + ".mp4");
        var same = playing.Provider == ProviderId.YouTubeMusic && playing.ProviderID == videoId;
        var known = same ? new CanvasFullVideo.Lineup(0) : KnownLineup(playing, videoId, folder);
        if (known is { Offset: null })
        {
            Diag($"{playing.Title}: its video {videoId} didn't line up before, keeping the loop");
            return new CanvasFullVideo(file, videoId, 0, same, null, known);
        }
        var intro = Path.Combine(full, videoId + ".intro.mp4");
        var tail = Path.Combine(full, videoId + ".tail.mp4");
        var tailStartFile = Path.Combine(full, videoId + ".tail.txt");
        // Says which size was saved; earlier ones, always 480p, don't have it.
        var sizeFile = Path.Combine(full, videoId + ".itag.txt");
        CanvasFullVideo? saved = null;
        if (System.IO.File.Exists(file) && (known is not null || System.IO.File.Exists(intro)))
        {
            System.IO.File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            saved = new CanvasFullVideo(file, videoId, LengthOf(full, videoId), same, known is null ? SavedSound(intro, tail, tailStartFile) : null, known);
            if (System.IO.File.Exists(sizeFile)) return saved;
        }
        if (!mayFetch || YouTubeBotCheck.IsPaused || YouTubeBotCheck.ExtrasAreResting || !await StillMayAskAsync(playing, ct).ConfigureAwait(false)) return saved;
        // Playing in the other of Now Playing and full screen: it can't be replaced now.
        if (saved is not null && InUse(file)) return saved;
        // YouTube has nothing sharper to give: the saved one is it, and isn't asked about at every play.
        void KeepSaved()
        {
            if (saved is null) return;
            try { System.IO.File.WriteAllText(sizeFile, "135"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Playback.PlayerInfo info;
        try
        {
            if (Client.RecentPlayer(videoId, InnerTubeProfile.VisionOS) is { } recent) info = recent;
            else if (!YouTubeRequests.TryExtra(YouTubeExtra.Canvas))
            {
                Diag($"{playing.Title}: not asking YouTube for the whole video now ({YouTubeRequests.Summary()})");
                return saved;
            }
            else info = await Client.PlayerAsync(videoId, InnerTubeProfile.VisionOS, ct).ConfigureAwait(false);
        }
        catch (ProviderException e)
        {
            YouTubeBotCheck.Note(e.Detail);
            Diag($"{playing.Title}: asking for the whole video {videoId} failed ({e.Message})");
            return saved;
        }
        if (info.Status != "OK")
        {
            if (!YouTubeBotCheck.Note(info.Reason)) KeepSaved();
            Diag($"{playing.Title}: the whole video {videoId} isn't given ({info.Reason ?? info.Status})");
            return saved;
        }
        var length = info.LengthSeconds ?? playing.Duration ?? 0;
        var video = PickFullVideo(info.Formats, length);
        if (video is not { Url: { } url, InitRange: { } init, IndexRange: { } sidx } || length <= 0)
        {
            Diag($"{playing.Title}: {videoId} has no H.264 video to play along");
            KeepSaved();
            return saved;
        }
        if (saved is not null && video.Itag is not (137 or 299 or 136 or 298))
        {
            KeepSaved();
            return saved;
        }
        if (!await StillMayAskAsync(playing, ct).ConfigureAwait(false)) return saved;
        var ua = InnerTubeProfile.VisionOS.UserAgent;
        Directory.CreateDirectory(full);
        var partial = Path.Combine(full, $"{videoId}.{Guid.NewGuid():N}.part.mp4");
        try
        {
            var covered = await CanvasSegments.SaveAsync(url, ua, init, sidx, 0, length + 30, partial, ct).ConfigureAwait(false);
            System.IO.File.Move(partial, file, overwrite: true);
            // At once, and not given up with the song: without it the file would be fetched again.
            System.IO.File.WriteAllText(sizeFile, video.Itag.ToString(CultureInfo.InvariantCulture));
            await System.IO.File.WriteAllTextAsync(Path.Combine(full, videoId + ".length.txt"), covered.ToString("0.###", CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
            Diag($"{playing.Title}: saved the whole video {videoId} itag {video.Itag} ({new FileInfo(file).Length / 1_000_000} MB, {(int)covered} s)");
            CanvasFullVideo.Sound? sound = null;
            if (known is null && !await StillMayAskAsync(playing, ct).ConfigureAwait(false)) return null;
            if (known is null && info.BestDirectAudio is { Url: { } audio, InitRange: { } aInit, IndexRange: { } aSidx })
            {
                await CanvasSegments.SaveAsync(audio, ua, aInit, aSidx, 0, CanvasVideoAlign.VideoPiece, intro, ct).ConfigureAwait(false);
                string? tailFile = null;
                var tailStart = 0.0;
                if (length > CanvasVideoAlign.VideoPiece + 5)
                {
                    var (_, at) = await CanvasSegments.SaveRangeAsync(audio, ua, aInit, aSidx, length - CanvasVideoAlign.VideoPiece, CanvasVideoAlign.VideoPiece + 5, tail, ct).ConfigureAwait(false);
                    // The piece begins at its first segment, a little before what was asked.
                    tailStart = length - CanvasVideoAlign.VideoPiece - at;
                    tailFile = tail;
                    await System.IO.File.WriteAllTextAsync(tailStartFile, tailStart.ToString("0.###", CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                }
                sound = new CanvasFullVideo.Sound(intro, tailFile, tailStart);
            }
            TrimFull(full);
            return new CanvasFullVideo(file, videoId, covered, same, sound, known);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            try { System.IO.File.Delete(partial); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            ct.ThrowIfCancellationRequested();
            Diag($"{playing.Title}: saving the whole video {videoId} failed ({e.Message})");
            return saved;
        }
    }

    /// <summary>H.264 at 1080p like the loop, else the next smaller one (each with its 60 fps twin), as far as
    /// <paramref name="length"/> seconds of it stay below <see cref="FullVideoMost"/>; else the smallest there is.</summary>
    internal static Playback.PlayerInfo.Format? PickFullVideo(IReadOnlyList<Playback.PlayerInfo.Format> formats, double length)
    {
        var videos = formats.Where(f => f.MimeType.StartsWith("video/mp4", StringComparison.Ordinal) && f.MimeType.Contains("avc1", StringComparison.Ordinal)
                                        && f.Url is not null && !f.IsCiphered && f.InitRange is not null && f.IndexRange is not null).ToList();
        return new[] { 137, 299, 136, 298, 135, 134 }.Select(itag => videos.FirstOrDefault(v => v.Itag == itag))
                   .FirstOrDefault(v => v is not null && (v.ContentLength ?? v.Bitrate / 8.0 * length) <= FullVideoMost)
               ?? videos.OrderBy(v => v.Bitrate).FirstOrDefault();
    }

    private static bool InUse(string file)
    {
        try
        {
            using var _ = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static double LengthOf(string full, string videoId)
    {
        try
        {
            return double.TryParse(System.IO.File.ReadAllText(Path.Combine(full, videoId + ".length.txt")), NumberStyles.Float, CultureInfo.InvariantCulture, out var l) ? l : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static CanvasFullVideo.Sound? SavedSound(string intro, string tail, string tailStartFile)
    {
        if (!System.IO.File.Exists(intro)) return null;
        double start = 0;
        try
        {
            if (System.IO.File.Exists(tailStartFile)) double.TryParse(System.IO.File.ReadAllText(tailStartFile), NumberStyles.Float, CultureInfo.InvariantCulture, out start);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return new CanvasFullVideo.Sound(intro, System.IO.File.Exists(tail) ? tail : null, start);
    }

    /// <summary>The newest three videos with their pieces; unfinished files from a day ago.</summary>
    private static void TrimFull(string full)
    {
        var files = new DirectoryInfo(full).GetFiles();
        foreach (var left in files.Where(f => f.Name.EndsWith(".part.mp4", StringComparison.Ordinal) && DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromDays(1)))
        {
            try { left.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var videos = files.Where(f => f.Name.EndsWith(".mp4", StringComparison.Ordinal) && f.Name.Count(c => c == '.') == 1).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        foreach (var old in videos.Skip(FullVideosKept))
        {
            var id = Path.GetFileNameWithoutExtension(old.Name);
            foreach (var piece in files.Where(f => f.Name.StartsWith(id + ".", StringComparison.Ordinal) && !f.Name.EndsWith(".part.mp4", StringComparison.Ordinal)))
            {
                try { piece.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
