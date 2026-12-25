using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using Windows.Networking.Connectivity;
using Windows.Storage;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>
/// The whole music video as Canvas (the Canvas menu's Whole Music Video, <see cref="CanvasVideo"/>): fetches the video of
/// the song's Canvas once, lines its sound up with the song's (Flow's decoder, <see cref="CanvasVideoAlign"/>) and says
/// where the song starts in it. Not with Spotify's sound, not fetched on a metered connection; a video that doesn't line
/// up for sure leaves the loop. Now Playing and full screen ask at once and share one lookup.
/// </summary>
internal static class CanvasFullVideos
{
    /// <summary>The video to play along: video time = song time + <see cref="Offset"/> (the fine-tuning not included).</summary>
    public sealed record Ready(string Path, string VideoId, double Offset, double Length);

    /// <summary>What came of it: the video, or why the loop stays (a line for the Canvas menu).</summary>
    public sealed record Outcome(Ready? Video, string? Note);

    private sealed class Lookup(Task<Outcome> task, CancellationTokenSource cancel)
    {
        public Task<Outcome> Task => task;
        public CancellationTokenSource Cancel => cancel;
        public int Waiting;
    }

    private static readonly Dictionary<string, Lookup> Running = new(StringComparer.Ordinal);

    /// <summary>Whether the listener chose the whole video (and Canvas is on).</summary>
    public static bool Chosen => App.Services.Settings.Values is { Canvas: true, CanvasVideo: true };

    /// <summary>The fine-tuning key of a song, the copy heard and its video (another version has its own timing).</summary>
    public static string NudgeKey(Track playing, string videoId) => YouTubeMusicProvider.CanvasHeardKey(playing) + "|" + videoId;

    public static double Nudge(Track playing, string videoId) => App.Services.Settings.Values.CanvasVideoNudges.GetValueOrDefault(NudgeKey(playing, videoId));

    public static void SetNudge(Track playing, string videoId, double nudge)
    {
        var values = App.Services.Settings.Values;
        var nudges = values.CanvasVideoNudges;
        var key = NudgeKey(playing, videoId);
        nudges.Remove(key);
        if (Math.Abs(nudge) > 0.001) nudges[key] = nudge;
        // The newest last; old songs drop out.
        foreach (var old in nudges.Keys.Take(Math.Max(0, nudges.Count - 200)).ToList()) nudges.Remove(old);
        App.Services.Settings.Save();
    }

    /// <summary>A metered connection (a phone's hotspot, a data plan): no whole videos fetched.</summary>
    public static bool Metered
    {
        get
        {
            try
            {
                var cost = NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost();
                return cost is not null && (cost.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable || cost.Roaming || cost.OverDataLimit);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static Task<Outcome> PrepareAsync(Track playing, CancellationToken ct)
    {
        if (!CanvasVideo.Allowed(playing)) return Task.FromResult(new Outcome(null, T("The whole video doesn't play along with Spotify's sound.")));
        if (App.Services.CanvasVideos is not { } videos) return Task.FromResult(new Outcome(null, null));
        // One of the listener's files, and nobody may be asked now: only a video that is saved. (Matches are read here, on the
        // UI thread.)
        var asks = !OpenMusic.Core.Library.OwnShare.IsOwnOrFor(playing) || App.Services.OwnCanvasOf(playing) == OpenMusic.Core.Library.OwnCanvas.Look;
        return ShareAsync(videos, playing, asks, ct);
    }

    /// <summary>One lookup for all who ask; it goes on until the last of them stops waiting (the song changed).</summary>
    private static async Task<Outcome> ShareAsync(ICanvasVideos videos, Track playing, bool asks, CancellationToken ct)
    {
        var key = YouTubeMusicProvider.CanvasHeardKey(playing);
        Lookup? lookup;
        lock (Running)
        {
            if (!Running.TryGetValue(key, out lookup) || lookup.Cancel.IsCancellationRequested)
            {
                var cancel = new CancellationTokenSource();
                Running[key] = lookup = new Lookup(Task.Run(() => FindAsync(videos, playing, asks, cancel.Token), CancellationToken.None), cancel);
            }
            lookup.Waiting++;
        }
        try
        {
            return await lookup.Task.WaitAsync(ct);
        }
        finally
        {
            lock (Running)
            {
                if (--lookup.Waiting == 0)
                {
                    if (!lookup.Task.IsCompleted) lookup.Cancel.Cancel();
                    if (Running.GetValueOrDefault(key) == lookup) Running.Remove(key);
                }
            }
        }
    }

    private static async Task<Outcome> FindAsync(ICanvasVideos videos, Track playing, bool asks, CancellationToken ct)
    {
        try
        {
            var metered = Metered;
            if (await videos.FullVideoAsync(playing, !metered && asks, ct) is not { } full)
                return new(null, metered ? T("The whole video isn't loaded on a metered connection.") : T("There's no whole video for this song now."));
            if (full.KnownOffset is { } known)
                return known.Offset is { } offset
                    ? new(new Ready(full.Path, full.VideoId, offset, full.Length), null)
                    : new(null, T("The video doesn't line up with this song for sure, so the loop plays."));
            if (full.Audio is not { } sound)
            {
                Log.Info($"canvas: {playing.Title}: no sound of the video {full.VideoId} to line it up with");
                return new(null, T("The video doesn't line up with this song for sure, so the loop plays."));
            }
            var song = await new FlowDecoder(App.Services.Streams).DecodeAsync(playing, ct);
            if (song is null)
            {
                Log.Info($"canvas: {playing.Title}: the song's sound can't be decoded to line up its video");
                return new(null, T("The video doesn't line up with this song for sure, so the loop plays."));
            }
            var intro = await DecodeFileAsync(sound.Intro, ct);
            var tail = sound.Tail is { } t ? await DecodeFileAsync(t, ct) : null;
            var result = CanvasVideoAlign.Align(song, intro, tail, sound.TailStart, FlowAnalyzer.Rate);
            Log.Info($"canvas: {playing.Title}: lining up the whole video {full.VideoId}: {result.Why}");
            videos.RememberLineup(playing, full.VideoId, result.Offset);
            return result.Offset is { } found
                ? new(new Ready(full.Path, full.VideoId, found, full.Length), null)
                : new(null, T("The video doesn't line up with this song for sure, so the loop plays."));
        }
        catch (OperationCanceledException)
        {
            return new(null, null);
        }
        catch (Exception e)
        {
            Log.Info($"canvas: the whole video failed ({e.GetType().Name}: {e.Message})");
            return new(null, T("The whole video couldn't be loaded."));
        }
    }

    private static async Task<float[]> DecodeFileAsync(string path, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var input = await file.OpenReadAsync();
        return await FlowDecoder.TranscodeAsync(input, null, null, ct);
    }
}
