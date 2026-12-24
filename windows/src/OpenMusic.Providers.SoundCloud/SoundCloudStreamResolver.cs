using System.Collections.Concurrent;
using System.Globalization;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.Providers.SoundCloud;

/// <summary>Turns a SoundCloud track into a URL the MediaPlayer plays (Swift: <c>SoundCloudStreamResolver</c>): the
/// track's <c>media.transcodings</c> list its encodings; asking one of them (with the track's <c>track_authorization</c>)
/// returns a short-lived HLS playlist or MP3 link.</summary>
public sealed class SoundCloudStreamResolver : IStreamResolver
{
    private readonly SoundCloudClient _client;
    private readonly LoopCheck _loops;
    private readonly Action<string>? _log;
    private readonly ConcurrentDictionary<string, PlayableStream> _cache = new(StringComparer.Ordinal);

    /// <summary>Encodings asked for one song at most.</summary>
    private const int MaxStreams = 4;

    /// <summary>The songs SoundCloud can't play at all.</summary>
    public SoundCloudUnavailable.Memory Unavailable { get; }

    internal SoundCloudStreamResolver(SoundCloudClient client, LoopCheck loops, Action<string>? log, SoundCloudUnavailable.Memory? unavailable = null)
    {
        _client = client;
        _loops = loops;
        _log = log;
        Unavailable = unavailable ?? new(null);
    }

    public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
    {
        var id = track.ProviderID;
        if (!forceRefresh && _cache.TryGetValue(id, out var hit) && hit.ExpiresAt is { } expiry && expiry - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(1)) return hit;
        var (full, pick, url) = await StreamAsync(id, ct).ConfigureAwait(false);
        var stream = new PlayableStream(url)
        {
            ExpiresAt = Expiry(url),
            MimeType = pick.Protocol == "hls" ? "application/vnd.apple.mpegurl" : pick.MimeType,
            Bitrate = Kbps(pick) * 1000,
            Duration = LoopCheck.LengthOf(full),
        };
        _cache[id] = stream;
        if (_cache.Count > 40)
            foreach (var (key, value) in _cache)
                if (value.ExpiresAt is not { } e || e < DateTimeOffset.UtcNow) _cache.TryRemove(key, out _);
        return stream;
    }

    /// <summary>The track, fresh (its authorization expires, and signed in with Go+ it lists the full song), its best stream
    /// that answers, and that stream's URL. Throws <see cref="SoundCloudUnavailable"/> (and remembers it) when SoundCloud has
    /// none for this device at all.</summary>
    private async Task<(SCTrack, SCTranscoding, Uri)> StreamAsync(string id, CancellationToken ct)
    {
        if (Unavailable.Remembered(id) is { } known)
        {
            _log?.Invoke($"soundcloud: {id} is {known.Reason.ToString().ToLowerInvariant()}, remembered");
            throw known;
        }
        SCTrack full;
        try
        {
            full = await _client.TrackAsync(id, ct).ConfigureAwait(false);
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotFound)
        {
            throw GivenUp(SoundCloudUnavailableReason.Missing, id, "the track answers 404");
        }
        // A long set lists its songs there: nothing more is asked for.
        TracklistStore.Note(full.Description, full.Duration / 1000.0, $"{ProviderId.SoundCloud.RawValue()}:{id}");
        var streams = Playable(full.Transcodings);
        if (streams.Count == 0)
        {
            if (full.Policy == "BLOCK") throw GivenUp(SoundCloudUnavailableReason.Blocked, id, "policy BLOCK");
            if (IsProtected(full.Transcodings)) throw GivenUp(SoundCloudUnavailableReason.Protected, id, "only encrypted streams");
            _log?.Invoke($"soundcloud: no playable stream for {id}: {string.Join(", ", full.Transcodings.Select(t => $"{t.Protocol} {t.MimeType}"))}");
            throw ProviderException.Unplayable("SoundCloud has no stream this PC can play.");
        }
        var best = streams[0];
        if (best.Snipped == true || (full.Policy == "SNIP" && best.Snipped != false))
        {
            _log?.Invoke($"soundcloud: {id} is a Go+ preview only");
            throw ProviderException.Unplayable("SoundCloud only has a 30-second preview of this song (Go+).");
        }
        var looking = _loops.NowAsync(full, ct);
        // One that answers 404 (some uploads list encodings that were never made): the next one, but never the preview.
        foreach (var pick in streams.Take(MaxStreams).Where(t => t.Snipped != true))
        {
            try
            {
                var url = await _client.StreamUrlAsync(pick, full.TrackAuthorization, ct).ConfigureAwait(false);
                await looking.ConfigureAwait(false);
                return (full, pick, url);
            }
            catch (ProviderException e) when (e.Kind == ProviderErrorKind.NotFound)
            {
                _log?.Invoke($"soundcloud: {id}: {pick.Preset ?? "?"} {pick.Protocol} answers 404, trying the next stream");
            }
        }
        throw GivenUp(full.Policy == "BLOCK" ? SoundCloudUnavailableReason.Blocked : SoundCloudUnavailableReason.Missing, id, "every stream answers 404");
    }

    private SoundCloudUnavailable GivenUp(SoundCloudUnavailableReason reason, string id, string why)
    {
        _log?.Invoke($"soundcloud: {id} is {reason.ToString().ToLowerInvariant()}: {why}");
        Unavailable.Remember(reason, id);
        _cache.TryRemove(id, out _);
        return new(reason);
    }

    /// <summary>The encodings the MediaPlayer can play, best first: AAC or MP3, as a plain file or unencrypted HLS. Opus (Ogg),
    /// the encrypted HLS variants and the adaptive master playlist (<c>abr_sq</c>, "audio/mpegurl": its URL answers 404) are
    /// left out. A full song beats a preview.</summary>
    internal static List<SCTranscoding> Playable(IReadOnlyList<SCTranscoding> transcodings) =>
        [.. transcodings.Where(t => t.Protocol is "progressive" or "hls" && MediaType(t) is "audio/mpeg" or "audio/mp4").OrderByDescending(Score)];

    internal static SCTranscoding? Pick(IReadOnlyList<SCTranscoding> transcodings) => Playable(transcodings).FirstOrDefault();

    /// <summary>"audio/mp4; codecs=\"mp4a.40.2\"" → "audio/mp4". Compared whole: "audio/mpegurl" is no "audio/mpeg".</summary>
    internal static string MediaType(SCTranscoding t) => t.MimeType.Split(';')[0].Trim().ToLowerInvariant();

    /// <summary>Only DRM-encrypted streams (Swift: <c>isProtected</c>). Never decrypted here.</summary>
    internal static bool IsProtected(IReadOnlyList<SCTranscoding>? transcodings) =>
        transcodings is { Count: > 0 } && Pick(transcodings) is null && transcodings.Any(t => t.Protocol.Contains("encrypted", StringComparison.Ordinal));

    private static int Score(SCTranscoding t) => (t.Snipped == true ? 0 : 10_000) + Kbps(t) * 2 + (t.Protocol == "progressive" ? 1 : 0);

    /// <summary>"aac_160k" → 160, "aac_96k" → 96; MP3 presets ("mp3_1_0") are 128 kbit/s.</summary>
    internal static int Kbps(SCTranscoding t)
    {
        var preset = t.Preset ?? "";
        if (preset.StartsWith("aac_", StringComparison.Ordinal))
        {
            var digits = new string(preset[4..].TakeWhile(char.IsAsciiDigit).ToArray());
            if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return n;
        }
        return MediaType(t) == "audio/mpeg" ? 128 : 96;
    }

    /// <summary>The link's own <c>expires=</c> (Unix time) when it has one; the signed MP3 links last about as long.</summary>
    internal static DateTimeOffset Expiry(Uri url)
    {
        foreach (var part in url.Query.TrimStart('?').Split('&'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "expires" && long.TryParse(kv[1], NumberStyles.None, CultureInfo.InvariantCulture, out var unix))
                return DateTimeOffset.FromUnixTimeSeconds(unix - 60);
        }
        return DateTimeOffset.UtcNow.AddMinutes(20);
    }
}
