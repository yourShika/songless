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

    internal SoundCloudStreamResolver(SoundCloudClient client, LoopCheck loops, Action<string>? log)
    {
        _client = client;
        _loops = loops;
        _log = log;
    }

    public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
    {
        var id = track.ProviderID;
        if (!forceRefresh && _cache.TryGetValue(id, out var hit) && hit.ExpiresAt is { } expiry && expiry - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(1)) return hit;
        // The track itself, fresh: its authorization expires, and signed in with Go+ it lists the full song.
        var full = await _client.TrackAsync(id, ct).ConfigureAwait(false);
        // A long set lists its songs there: nothing more is asked for.
        TracklistStore.Note(full.Description, full.Duration / 1000.0, $"{ProviderId.SoundCloud.RawValue()}:{id}");
        if (Pick(full.Transcodings) is not { } pick)
        {
            _log?.Invoke($"soundcloud: no playable stream for {id}: {string.Join(", ", full.Transcodings.Select(t => $"{t.Protocol} {t.MimeType}"))}");
            throw ProviderException.Unplayable("SoundCloud has no stream this PC can play.");
        }
        if (pick.Snipped == true || (full.Policy == "SNIP" && pick.Snipped != false))
        {
            _log?.Invoke($"soundcloud: {id} is a Go+ preview only");
            throw ProviderException.Unplayable("SoundCloud only has a 30-second preview of this song (Go+).");
        }
        var looking = _loops.NowAsync(full, ct);
        var url = await _client.StreamUrlAsync(pick, full.TrackAuthorization, ct).ConfigureAwait(false);
        await looking.ConfigureAwait(false);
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

    /// <summary>The best encoding the MediaPlayer can play: AAC or MP3, as a plain file or unencrypted HLS. Opus (Ogg),
    /// the encrypted HLS variants and the adaptive master playlist are left out. A full song beats a preview.</summary>
    internal static SCTranscoding? Pick(IReadOnlyList<SCTranscoding> transcodings) => transcodings
        .Where(t => t.Protocol is "progressive" or "hls" && (t.MimeType.StartsWith("audio/mpeg", StringComparison.Ordinal) || t.MimeType.StartsWith("audio/mp4", StringComparison.Ordinal)))
        .MaxBy(Score);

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
        return t.MimeType.StartsWith("audio/mpeg", StringComparison.Ordinal) ? 128 : 96;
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
