using System.Globalization;
using System.Net;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube.InnerTube;

namespace OpenMusic.Providers.YouTube.Playback;

/// <summary>Which rendition of one client's answer is tried first.</summary>
public enum StreamPreference
{
    /// <summary>
    /// The progressive itag-140 AAC/MP4 URL, then the HLS audio rendition. The Windows default: Media Foundation plays
    /// progressive MP4 with range requests natively. (The Swift client prefers HLS only because AVFoundation reports
    /// twice the real length for YouTube's fragmented MP4s.)
    /// </summary>
    Direct,

    /// <summary>The HLS audio-only rendition (itag 234), then the direct URL: the Swift client's order.</summary>
    Hls,
}

/// <summary>A resolved stream and which client produced it.</summary>
public sealed record StreamResolution(PlayableStream Stream, string Client, int? Itag)
{
    /// <summary>What the uploader wrote under it, when YouTube said so with the stream.</summary>
    public string? Description { get; init; }
}

/// <summary>
/// Resolves a YouTube Music track to a playable audio stream (Swift: <c>YouTubeStreamResolver</c>).
/// Asks the InnerTube clients that still return playable googlevideo URLs without a PO token or player-JS deciphering,
/// in order, and verifies what they return before handing it out:
/// 1. VISIONOS: HLS manifest + direct itag 140 URLs.
/// 2. ANDROID_VR 1.60.19: direct itag 140 URLs (no HLS for VOD), also reports <c>loudnessDb</c>.
/// 3. IOS: HLS manifest only (its direct formats need a PO token).
/// The client that worked last is tried first next time. A "confirm you're not a bot" refusal from any client stops the
/// round (it is the network that is refused, not the client); it gets one retry with a fresh visitor id, at most once per
/// bot-check pause (<see cref="YouTubeBotCheck.MayRefreshVisitor"/>). Background lookups (<see cref="YouTubeBotCheck.Background"/>)
/// never take the pause's one try. No client reached at all is a network failure, not an unplayable song.
/// </summary>
public sealed class YouTubeStreamResolver : IStreamResolver
{
    public static readonly IReadOnlyList<(string Name, InnerTubeProfile Profile)> Order =
    [
        ("VISIONOS", InnerTubeProfile.VisionOS),
        ("ANDROID_VR", InnerTubeProfile.AndroidVR),
        ("IOS", InnerTubeProfile.IOS),
    ];

    public const string HlsMimeType = "application/vnd.apple.mpegurl";

    readonly InnerTubeClient _client;
    readonly Func<string, CancellationToken, Task<StreamResolution>>? _fetchOverride;
    readonly TimeProvider _time;
    readonly Lock _lock = new();
    readonly Dictionary<string, StreamResolution> _cache = new(StringComparer.Ordinal);
    /// <summary>Links from before this launch: the network may be another one now, which they don't hold on, so the first
    /// use tries them once (a range request to the file server, not to YouTube's player).</summary>
    readonly HashSet<string> _restored = new(StringComparer.Ordinal);
    const int CacheLimit = 200;
    readonly Dictionary<string, Task<StreamResolution>> _inFlight = new(StringComparer.Ordinal);
    string? _preferred;
    int _fetchCount;

    public StreamPreference Preference { get; }

    /// <summary>Uncached lookups performed. Tests and the probe.</summary>
    public int FetchCount { get { lock (_lock) return _fetchCount; } }

    /// <summary>The client tried first next time.</summary>
    public string? PreferredClient { get { lock (_lock) return _preferred; } }

    /// <param name="fetchOverride">Replaces the InnerTube lookup. Tests only.</param>
    public YouTubeStreamResolver(InnerTubeClient client, StreamPreference preference = StreamPreference.Direct,
        Func<string, CancellationToken, Task<StreamResolution>>? fetchOverride = null, TimeProvider? time = null)
    {
        _client = client;
        Preference = preference;
        _fetchOverride = fetchOverride;
        _time = time ?? TimeProvider.System;
    }

    public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh = false, CancellationToken ct = default)
    {
        var resolution = await ResolveAsync(track.ProviderID, forceRefresh, ct).ConfigureAwait(false);
        // Somebody's upload found as a stand-in may say only in its text that it is an 8D edit: another recording is no
        // stand-in. What the listener chose plays as it is, and so does the match of one of their files.
        if (track.Extra.ContainsKey("substituteFor") && !OwnShare.IsOwnOrFor(track) && StandInRules.IsUpload(track) && IsChosen?.Invoke(track) != true
            && StandInRules.SaysAnother(resolution.Description, track))
            throw ProviderException.Unplayable("this upload says it is another version of the song.");
        return resolution.Stream;
    }

    /// <summary>Whether the listener chose this copy for the song it stands in for.</summary>
    internal Func<Track, bool>? IsChosen { get; set; }

    /// <summary>
    /// Resolve (or reuse a cached resolution with more than 10 minutes left) and report which client produced it.
    /// <paramref name="forceRefresh"/> drops the cached entry first: googlevideo can revoke a URL before it expires. A
    /// direct URL it refused is followed by the HLS rendition (with the direct one behind it): googlevideo at times serves
    /// only the start of every direct file of a session and answers 403 further in, so another direct URL would fail too.
    /// Not when its second server is out of reach (<see cref="StreamServers"/>): a new direct URL may name another one.
    /// </summary>
    public async Task<StreamResolution> ResolveAsync(string videoId, bool forceRefresh = false, CancellationToken ct = default)
    {
        Task<StreamResolution> task;
        TaskCompletionSource<StreamResolution>? started = null;
        var userInitiated = !YouTubeBotCheck.InBackground;
        var preference = Preference;
        lock (_lock)
        {
            if (forceRefresh)
            {
                _cache.Remove(videoId, out var refused);
                _restored.Remove(videoId);
                if (refused is null || refused.Stream.MimeType != HlsMimeType && !StreamServers.HasUnreachable(refused.Stream.Url)) preference = StreamPreference.Hls;
            }
            else if (Valid(videoId) is { } hit && !_restored.Contains(videoId))
            {
                return hit;
            }
            // Background work waits out the bot-check pause without asking, and without a lookup a played song could join.
            if (!userInitiated && _fetchOverride == null && YouTubeBotCheck.IsPaused && !_restored.Contains(videoId)) throw ProviderException.Unplayable(YouTubeBotCheck.QuietMessage);
            // An in-flight lookup is a new request to InnerTube, not the cached URL, so joining it is fine.
            if (!_inFlight.TryGetValue(videoId, out task!))
            {
                started = new TaskCompletionSource<StreamResolution>(TaskCreationOptions.RunContinuationsAsynchronously);
                task = started.Task;
                _inFlight[videoId] = task;
            }
        }
        // The lookup starts outside the lock: nothing that can post to a synchronization context or block runs while
        // it's held.
        if (started is not null) _ = RunAsync(videoId, userInitiated, preference, started);
        return await task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The remembered link with more than ten minutes left. Under the lock.</summary>
    StreamResolution? Valid(string videoId) =>
        _cache.TryGetValue(videoId, out var hit) && hit.Stream.ExpiresAt is { } expiry && expiry - _time.GetUtcNow() > TimeSpan.FromSeconds(600) ? hit : null;

    /// <summary>A link was found or dropped (outside the lock): <see cref="YouTubeMemory"/> keeps them.</summary>
    internal Action? Remembered { get; set; }

    /// <summary>A link of the last launch.</summary>
    internal void Restore(string videoId, StreamResolution resolution)
    {
        lock (_lock)
        {
            if (_cache.TryAdd(videoId, resolution)) _restored.Add(videoId);
        }
    }

    /// <summary>The links that still hold.</summary>
    internal List<(string Id, StreamResolution Resolution)> Known()
    {
        lock (_lock) return [.. _cache.Keys.ToList().Select(id => (id, Valid(id))).Where(k => k.Item2 is { Stream.Url.IsFile: false }).Select(k => (k.id, k.Item2!))];
    }

    /// <summary>A link of the last launch that still serves the song here, or null (dropped then).</summary>
    async Task<StreamResolution?> RestoredAsync(string videoId, CancellationToken ct)
    {
        StreamResolution? known;
        lock (_lock)
        {
            if (!_restored.Remove(videoId)) return null;
            known = Valid(videoId);
        }
        if (known is null) return null;
        Exception? lost = null;
        if (await ProbeAsync(known.Stream.Url, null, known.Stream.HttpHeaders, e => lost = e, ct).ConfigureAwait(false)) return known;
        lock (_lock)
        {
            // No answer says nothing about the link: kept, tried again next time.
            if (lost is null) _cache.Remove(videoId);
            else _restored.Add(videoId);
        }
        return null;
    }

    async Task RunAsync(string videoId, bool userInitiated, StreamPreference preference, TaskCompletionSource<StreamResolution> done)
    {
        try
        {
            var result = await Task.Run(async () => await RestoredAsync(videoId, CancellationToken.None).ConfigureAwait(false)
                ?? await ResolveUncachedAsync(videoId, userInitiated, preference, CancellationToken.None).ConfigureAwait(false)).ConfigureAwait(false);
            lock (_lock)
            {
                _cache[videoId] = result;
                if (_cache.Count > CacheLimit)
                {
                    var oldest = _cache.MinBy(kv => kv.Value.Stream.ExpiresAt ?? DateTimeOffset.MinValue).Key;
                    _cache.Remove(oldest);
                    _restored.Remove(oldest);
                }
                _inFlight.Remove(videoId);
            }
            Remembered?.Invoke();
            done.TrySetResult(result);
        }
        catch (Exception e)
        {
            lock (_lock) _inFlight.Remove(videoId);
            if (e is OperationCanceledException oce) done.TrySetCanceled(oce.CancellationToken);
            else done.TrySetException(e);
        }
    }

    /// <summary>Warms the cache for the next track so next-track starts don't wait on InnerTube. Background work: nothing
    /// is asked while YouTube's bot-check pause runs.</summary>
    public void Prefetch(string videoId)
    {
        if (YouTubeBotCheck.IsPaused) return;
        Task<StreamResolution> task;
        using (YouTubeBotCheck.Background()) task = ResolveAsync(videoId);
        _ = task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
    }

    public void Invalidate(string videoId)
    {
        lock (_lock)
        {
            _cache.Remove(videoId);
            _restored.Remove(videoId);
        }
        Remembered?.Invoke();
    }

    async Task<StreamResolution> ResolveUncachedAsync(string videoId, bool userInitiated, StreamPreference preference, CancellationToken ct)
    {
        lock (_lock) _fetchCount++;
        if (_fetchOverride != null) return await _fetchOverride(videoId, ct).ConfigureAwait(false);
        // YouTube refused this network a little while ago and this isn't the one try per few minutes (or it is, but
        // this is background work, which never takes it): don't ask.
        if (!YouTubeBotCheck.MayAskPlayer(userInitiated)) throw ProviderException.Unplayable(YouTubeBotCheck.QuietMessage);
        var probing = YouTubeBotCheck.IsPaused;
        try
        {
            var resolution = await ResolveOnceAsync(videoId, preference, ct).ConfigureAwait(false);
            YouTubeBotCheck.NoteAnswered();
            return resolution;
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.Unplayable && YouTubeBotCheck.IsBotCheck(e.Detail))
        {
            // The one try while paused, or a fresh visitor id was tried in the last half hour: still refused. No fresh
            // visitor id now, that's another round of requests.
            if (probing || !YouTubeBotCheck.MayRefreshVisitor())
            {
                YouTubeBotCheck.Note(e.Detail);
                throw;
            }
            // The visitor id got flagged; a fresh one usually clears it (tried once per pause).
            await _client.RefreshVisitorAsync().ConfigureAwait(false);
            try
            {
                var resolution = await ResolveOnceAsync(videoId, preference, ct).ConfigureAwait(false);
                YouTubeBotCheck.NoteAnswered();
                // Cleared this time; whatever no song needs stays quiet for a while all the same.
                YouTubeBotCheck.NoteWarning();
                return resolution;
            }
            catch (ProviderException again) when (YouTubeBotCheck.Note(again.Detail))
            {
                // Still refused with a fresh visitor id: this network is flagged for a while.
                throw;
            }
        }
    }

    /// <summary>The clients in the order they are tried now: the last one that worked first.</summary>
    internal List<(string Name, InnerTubeProfile Profile)> ClientsInOrder()
    {
        var clients = Order.ToList();
        if (LaunchEnvironment.Get("OPENMUSIC_YTM_CLIENT") is { Length: > 0 } only) // testing: force one client
        {
            clients = clients.Where(c => c.Name == only).ToList();
        }
        string? preferred;
        lock (_lock) preferred = _preferred;
        var i = clients.FindIndex(c => c.Name == preferred);
        if (i > 0)
        {
            var p = clients[i];
            clients.RemoveAt(i);
            clients.Insert(0, p);
        }
        return clients;
    }

    async Task<StreamResolution> ResolveOnceAsync(string videoId, StreamPreference preference, CancellationToken ct)
    {
        var failures = new List<string>();
        // What the connection did to the clients, and whether any of them said something about the song.
        Exception? lost = null;
        var answered = false;
        // One more question to the player for the whole song at most, when a file's second server is out of reach (audit
        // 2026-12-20, BUG-32): YouTube counts every one of them.
        var asking = new Asking();
        foreach (var (name, profile) in ClientsInOrder())
        {
            try
            {
                var info = await _client.PlayerAsync(videoId, profile, ct).ConfigureAwait(false);
                if (info.Status != "OK")
                {
                    answered = true;
                    // LOGIN_REQUIRED ("confirm you're not a bot"), age gates and "made for kids" differ per client.
                    failures.Add($"{name}: {info.Reason ?? info.Status}");
                    // The bot check for one client is the bot check for all (the network is refused): stop asking.
                    if (YouTubeBotCheck.IsBotCheck(info.Reason)) break;
                    continue;
                }
                if (await UsableAsync(videoId, info, name, profile, preference, asking, ct).ConfigureAwait(false) is { } resolution)
                {
                    lock (_lock) _preferred = name;
                    return resolution with { Description = info.Description };
                }
                answered = true;
                asking.FileFailed |= HasFile(name, info);
                failures.Add($"{name}: no playable audio");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failures.Add($"{name}: {e.Message}");
                asking.FileFailed |= name != "IOS";
                if (IsConnection(e)) lost ??= e;
                else answered = true;
            }
        }
        if (lost is not null && !answered) throw ProviderException.Network((lost as ProviderException)?.Detail ?? lost.Message, lost);
        throw ProviderException.Unplayable(string.Join("; ", failures));
    }

    sealed class Asking
    {
        /// <summary>Whether the player was asked again for this song already.</summary>
        public bool Again;
        /// <summary>A client before had the song as a file that couldn't be read, or gave no answer
        /// (<see cref="PlayableStream.MayComeAsFile"/>).</summary>
        public bool FileFailed;
    }

    /// <summary>The client offers the song as a file. Not IOS: its files need a PO token.</summary>
    static bool HasFile(string name, PlayerInfo info) => name != "IOS" && info.BestDirectAudio is { Url: not null };

    static bool IsConnection(Exception e) => e is ProviderException { Kind: ProviderErrorKind.Network } or HttpRequestException or IOException;

    /// <summary>The stream of a client's answer that can be played, or null. Throws a network failure when that is why none can.</summary>
    async Task<StreamResolution?> UsableAsync(string videoId, PlayerInfo info, string name, InnerTubeProfile profile, StreamPreference preference, Asking asking, CancellationToken ct)
    {
        var expires = _time.GetUtcNow() + TimeSpan.FromSeconds(info.ExpiresIn ?? 6 * 3600);
        var headers = new Dictionary<string, string> { ["User-Agent"] = profile.UserAgent };
        var mode = LaunchEnvironment.Get("OPENMUSIC_YTM_STREAM"); // "hls" | "direct" (testing)
        var duration = info.LengthSeconds;
        Exception? lost = null;

        async Task<StreamResolution?> Hls()
        {
            if (mode == "direct" || info.HlsManifestUrl is not { } manifest) return null;
            HlsRendition? audio;
            try { audio = await AudioRenditionAsync(manifest, headers, ct).ConfigureAwait(false); }
            catch (Exception e) when (!ct.IsCancellationRequested) // Swift: try?
            {
                lost ??= e;
                audio = null;
            }
            if (audio == null) return null;
            var stream = new PlayableStream(audio.Url)
            {
                HttpHeaders = headers, ExpiresAt = expires, LoudnessDb = audio.LoudnessDb ?? info.BestDirectAudio?.LoudnessDb ?? info.LoudnessDb,
                MimeType = HlsMimeType, Bitrate = audio.Bitrate, Duration = duration,
                MayComeAsFile = asking.FileFailed || HasFile(name, info),
            };
            return new StreamResolution(stream, name + " HLS", audio.Itag);
        }

        async Task<StreamResolution?> Direct()
        {
            // Not from IOS: its direct formats need a PO token.
            if (name == "IOS" || mode == "hls" || info.BestDirectAudio is not { Url: { } url } format) return null;
            // With a second server out of reach the file may stop anywhere: the next answer often names another one.
            for (var asked = 1; ; asked++)
            {
                if (asked > 1 || !StreamServers.HasUnreachable(url))
                {
                    lost = null;
                    if (await ProbeAsync(url, format.ContentLength, headers, e => lost = e, ct).ConfigureAwait(false)) break;
                    if (lost is not UnreachableServerException || asked > 1) return null;
                }
                if (asking.Again) return null;
                asking.Again = true;
                var next = await _client.PlayerAsync(videoId, profile, ct).ConfigureAwait(false);
                if (next.Status != "OK" && YouTubeBotCheck.IsBotCheck(next.Reason))
                {
                    // The first answer was good, so the song still plays (by HLS); whatever no song needs rests, and
                    // nothing more is asked for this one (AGENTS.md: the bot check for one client is the bot check for all).
                    YouTubeBotCheck.NoteWarning();
                    return null;
                }
                if (next.Status != "OK" || next.BestDirectAudio is not { Url: { } other } again) return null;
                (info, url, format) = (next, other, again);
            }
            var stream = new PlayableStream(url)
            {
                HttpHeaders = headers, ExpiresAt = expires, LoudnessDb = format.LoudnessDb ?? info.LoudnessDb, MimeType = format.MimeType,
                Bitrate = format.Bitrate, Duration = duration,
            };
            return new StreamResolution(stream, name, format.Itag);
        }

        var usable = preference == StreamPreference.Hls
            ? await Hls().ConfigureAwait(false) ?? await Direct().ConfigureAwait(false)
            : await Direct().ConfigureAwait(false) ?? await Hls().ConfigureAwait(false);
        if (usable is null && lost is not null)
            throw ProviderException.Network(lost is OperationCanceledException ? "The request timed out." : lost.Message, lost);
        return usable;
    }

    /// <summary>A 2-byte range request: googlevideo answers 403 when a URL needs a PO token or is bound elsewhere. The
    /// file's last two bytes when its length is known: a refused file often still serves its start. Without an answer
    /// <paramref name="lost"/> is told why. No answer in time is asked for once more: the server may point to another
    /// one that is out of reach, and a moment later answer itself.</summary>
    async Task<bool> ProbeAsync(Uri url, long? length, IReadOnlyDictionary<string, string> headers, Action<Exception> lost, CancellationToken ct)
    {
        var from = length is > 2 ? length.Value - 2 : 0;
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (k, v) in headers) request.Headers.TryAddWithoutValidation(k, v);
            request.Options.Set(StreamServers.Patience, TimeSpan.FromSeconds(2));
            request.Headers.TryAddWithoutValidation("Range", string.Create(CultureInfo.InvariantCulture, $"bytes={from}-{from + 1}"));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(ProbeLimits[attempt]);
            try
            {
                using var response = await _client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                return response.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.OK;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && attempt < ProbeLimits.Count - 1)
            {
            }
            catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                lost(e);
                return false;
            }
        }
    }

    /// <summary>How long each try of <see cref="ProbeAsync"/> waits. Tests set their own.</summary>
    internal IReadOnlyList<TimeSpan> ProbeLimits { get; init; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(8)];

    public sealed record HlsRendition(Uri Url, int? Itag, int? Bitrate, double? LoudnessDb);

    /// <summary>Picks the AAC audio-only media playlist out of a YouTube HLS master playlist and checks it loads.</summary>
    async Task<HlsRendition?> AudioRenditionAsync(Uri manifest, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        if (await FetchTextAsync(manifest, headers, ct).ConfigureAwait(false) is not { } master ||
            AudioRenditionFromMaster(master) is not { } rendition ||
            await FetchTextAsync(rendition.Url, headers, ct).ConfigureAwait(false) is not { } media ||
            !media.Contains("#EXTINF", StringComparison.Ordinal))
        {
            return null;
        }
        return rendition;
    }

    async Task<string?> FetchTextAsync(Uri url, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var (k, v) in headers) request.Headers.TryAddWithoutValidation(k, v);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await _client.Http.SendAsync(request, cts.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) return null;
        return await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    /// <summary>itag 234 is AAC ~128 kbps, 233 is AAC ~48 kbps.</summary>
    public static HlsRendition? AudioRenditionFromMaster(string text)
    {
        HlsRendition? best = null;
        foreach (var raw in text.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!raw.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal) || !raw.Contains("TYPE=AUDIO", StringComparison.Ordinal)) continue;
            var attrs = ParseAttributes(raw["#EXT-X-MEDIA:".Length..]);
            if (!attrs.TryGetValue("URI", out var uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var url)) continue;
            int? itag = attrs.TryGetValue("GROUP-ID", out var g) && int.TryParse(g, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;
            // YT-EXT-ABSOLUTE-LOUDNESS is LUFS; YouTube's loudnessDb is relative to -14 LUFS.
            double? loudness = attrs.TryGetValue("YT-EXT-ABSOLUTE-LOUDNESS", out var l) && double.TryParse(l, NumberStyles.Float, CultureInfo.InvariantCulture, out var lufs) ? lufs + 14 : null;
            var rank = itag == 234 ? 2 : itag == 233 ? 1 : 0;
            var bestRank = best?.Itag == 234 ? 2 : best?.Itag == 233 ? 1 : best == null ? -1 : 0;
            if (rank > bestRank) best = new HlsRendition(url, itag, itag == 234 ? 128_000 : itag == 233 ? 48_000 : null, loudness);
        }
        return best;
    }

    public static Dictionary<string, string> ParseAttributes(string text)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        var key = new System.Text.StringBuilder();
        var value = new System.Text.StringBuilder();
        var inKey = true;
        var quoted = false;
        void Flush()
        {
            if (key.Length > 0) output[key.ToString()] = value.ToString();
            key.Clear();
            value.Clear();
            inKey = true;
        }
        foreach (var ch in text)
        {
            if (inKey)
            {
                if (ch == '=') inKey = false; else key.Append(ch);
            }
            else if (ch == '"') quoted = !quoted;
            else if (ch == ',' && !quoted) Flush();
            else value.Append(ch);
        }
        Flush();
        return output;
    }
}
