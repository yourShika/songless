using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube.InnerTube;

namespace OpenMusic.Providers.YouTube.Playback;

internal sealed record RememberedStream(string Id, string Url, Dictionary<string, string> Headers, DateTimeOffset Expires, double? Loudness, string? Mime,
    int? Bitrate, double? Duration, string Client, int? Itag);

internal sealed record RememberedYouTube(int Version, string? Visitor, YouTubeBotCheck.Saved? Pause, List<RememberedStream>? Streams);

/// <summary>Made at build time: the phone's build drops what is only found by reflection.</summary>
[JsonSerializable(typeof(RememberedYouTube))]
internal sealed partial class YouTubeMemoryJson : JsonSerializerContext;

/// <summary>
/// What Songless remembers of YouTube from one launch to the next, so that starting the app again asks nothing twice: the
/// visitor id it was given, the stream links that still hold (about six hours), and the pause after the bot check. A file
/// in the app's cache; without it everything is asked for again.
/// </summary>
internal sealed class YouTubeMemory
{
    const int Current = 1;
    const int MaxStreams = 150;

    readonly string _path;
    readonly InnerTubeClient _client;
    readonly YouTubeStreamResolver _resolver;
    readonly TimeProvider _time;
    readonly TimeSpan _delay;
    readonly Lock _writing = new();
    int _scheduled;

    public YouTubeMemory(string path, InnerTubeClient client, YouTubeStreamResolver resolver, TimeProvider? time = null, TimeSpan? delay = null)
    {
        (_path, _client, _resolver, _time, _delay) = (path, client, resolver, time ?? TimeProvider.System, delay ?? TimeSpan.FromSeconds(2));
        Load();
        client.VisitorChanged = Schedule;
        resolver.Remembered = Schedule;
        YouTubeBotCheck.Changed = Schedule;
    }

    void Load()
    {
        try
        {
            if (!File.Exists(_path) || JsonSerializer.Deserialize(File.ReadAllBytes(_path), YouTubeMemoryJson.Default.RememberedYouTube) is not { Version: Current } saved) return;
            if (saved.Visitor is { Length: > 10 } visitor) _client.RestoreVisitor(visitor);
            if (saved.Pause is { } pause) YouTubeBotCheck.Restore(pause);
            foreach (var s in saved.Streams ?? [])
            {
                // Only what YouTube's own servers hand out: the file is no place to name another one.
                if (s.Expires - _time.GetUtcNow() <= TimeSpan.FromMinutes(10) || !Uri.TryCreate(s.Url, UriKind.Absolute, out var url)
                    || url.Scheme != Uri.UriSchemeHttps || !IsYouTube(url.Host)) continue;
                var stream = new PlayableStream(url)
                {
                    HttpHeaders = s.Headers, ExpiresAt = s.Expires, LoudnessDb = s.Loudness, MimeType = s.Mime, Bitrate = s.Bitrate, Duration = s.Duration,
                    MayComeAsFile = s.Mime == YouTubeStreamResolver.HlsMimeType, // why it was in pieces isn't kept
                };
                _resolver.Restore(s.Id, new StreamResolution(stream, s.Client, s.Itag));
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            YouTubeBotCheck.Log?.Invoke($"youtube: couldn't read what was remembered ({e.GetType().Name})");
        }
    }

    static bool IsYouTube(string host) =>
        host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase);

    void Schedule()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(_delay).ConfigureAwait(false);
            Interlocked.Exchange(ref _scheduled, 0);
            Save();
        });
    }

    internal void Save()
    {
        // An upload whose text names a version is asked about again: the text isn't kept, and it decides whether the upload may stand in.
        var streams = _resolver.Known().Where(k => StandInRules.SaidBy(k.Resolution.Description).Count == 0).Select(k => new RememberedStream(k.Id, k.Resolution.Stream.Url.AbsoluteUri, new(k.Resolution.Stream.HttpHeaders),
            k.Resolution.Stream.ExpiresAt!.Value, k.Resolution.Stream.LoudnessDb, k.Resolution.Stream.MimeType, k.Resolution.Stream.Bitrate,
            k.Resolution.Stream.Duration, k.Resolution.Client, k.Resolution.Itag)).OrderByDescending(s => s.Expires).Take(MaxStreams).ToList();
        var content = new RememberedYouTube(Current, _client.VisitorData, YouTubeBotCheck.State, streams);
        lock (_writing)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temp = _path + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(content, YouTubeMemoryJson.Default.RememberedYouTube));
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                YouTubeBotCheck.Log?.Invoke($"youtube: couldn't save what is remembered ({e.GetType().Name})");
            }
        }
    }
}
