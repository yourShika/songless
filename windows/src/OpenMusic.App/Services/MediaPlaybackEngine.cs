using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Dispatching;
using Windows.Devices.Enumeration;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;

namespace OpenMusic.App.Services;

/// <summary>
/// <see cref="IPlaybackEngine"/> on <see cref="MediaPlayer"/> (Windows.Media.Playback) for providers that resolve a
/// direct stream (<see cref="IStreamResolver"/>). The media keys, the Windows media flyout and the lock screen go
/// through <see cref="Player"/>'s <see cref="MediaPlayer.SystemMediaTransportControls"/>, driven by
/// <see cref="SystemMediaControls"/> (the players' own command managers are off).
/// <para>Crossfade (port of the iPhone's AVPlaybackEngine): two players take turns. Near the end of a song the next
/// one is opened on the other player; when the remaining time reaches the crossfade length the other player starts,
/// the two volumes follow the <see cref="CrossfadeCurve"/>, and the engine reports the song finished at once. The
/// controller's load of the next song then adopts what already plays (<c>_handedOffTrackId</c>) instead of loading it
/// again. Fade on Play &amp; Pause ramps the volume in 0.4 s and out 0.3 s.</para>
/// <para>Threading: called on the UI thread; MediaPlayer's events arrive on worker threads and are posted back to the
/// UI thread's DispatcherQueue before <see cref="OnEvent"/> fires. Time ticks come from a DispatcherQueueTimer that
/// runs only while playing, so a paused player costs no CPU.</para>
/// </summary>
public sealed partial class MediaPlaybackEngine : IConfigurableAudioEngine, IDurationReportingEngine, IPrepareReportingEngine, IDisposable
{
    private readonly MediaPlayer[] _players = new MediaPlayer[2];
    private int _active;
    private readonly DispatcherQueue _dispatcher;
    private readonly IStreamResolver _resolver;
    private readonly DispatcherQueueTimer _ticker;
    private readonly DispatcherQueueTimer _fadeTimer;
    /// <summary>Bumped by every load and stop; a load that finds a newer generation after an await gives up.</summary>
    private int _generation;
    /// <summary>The item playing now. The players' events are matched to the item they came from (read on the event's
    /// thread), so a late callback from a replaced item (or the song fading out) never lands on its successor.</summary>
    private MediaPlaybackItem? _item;
    /// <summary>True once <see cref="_item"/> has opened, until a stop, a new load or a failure.</summary>
    private bool _opened;
    /// <summary>Set when the item played to its end; the player's own state changes are ignored until Play or Seek.</summary>
    private bool _ended;
    /// <summary>What the controller last asked for: play or pause. A load in progress follows it when the item opens.</summary>
    private bool _wantsToPlay;
    /// <summary>The item reported Playing since the last Play, Seek or open: only then is a Paused from the player a pause
    /// from outside. Before it, a stream still filling its buffer (a quick skip) reports Paused too.</summary>
    private bool _heardPlaying;
    /// <summary>Where the song playing now is silent (Skip Silence), once known.</summary>
    private SilenceInfo? _silence;
    private string? _outputDeviceId;
    private float _volume = 1;
    /// <summary>How loud each player's song is (Sound Check), null when its service doesn't say.</summary>
    private readonly double?[] _loudness = new double?[2];
    private bool _normalizationEnabled = true;
    /// <summary>Where the listener went while the song was still loading: it starts there.</summary>
    private double? _pendingSeek;
    private Track? _track;

    // The next song, opened early on the other player for a crossfade.
    private Track? _next;
    /// <summary><see cref="_next"/> is the playing song again because of Repeat One (<see cref="PrepareNext(Track?, bool)"/>),
    /// not a next queue entry that happens to be the same song.</summary>
    private bool _nextRepeats;
    /// <summary>Looking up or opening <see cref="_next"/> failed. Final: not tried again until it is prepared anew.</summary>
    private (string TrackId, bool Final)? _nextFailed;
    private Standby? _standby;
    private int _standbyGeneration;
    /// <summary>The song being opened early (one try per song).</summary>
    private string? _standbyFor;
    /// <summary>The next song a new link was already asked for, after the service refused the remembered one.</summary>
    private string? _standbyRefreshed;
    /// <summary>The next song whose player failed after it had opened early.</summary>
    private string? _standbyDied;
    /// <summary>The song whose stream died while it played, and when it was loaded again for it.</summary>
    private (string TrackId, DateTime At)? _recovered;
    /// <summary>The song that took over in a crossfade: the controller's next load of it adopts it.</summary>
    private string? _handedOffTrackId;
    /// <summary>What took over was Repeat One's song itself (<see cref="_nextRepeats"/> at the handoff), a copy of the one that
    /// ended: <see cref="DropRepeat"/> stops only that.</summary>
    private bool _handedOffItself;

    // A fade in progress: the crossfade (two players) or a play/pause ramp (the active one).
    private Fade? _fade;

    private sealed record Standby(string TrackId, MediaPlaybackItem Item, MediaSource Source, double? Duration, Track Track)
    {
        public bool Ready { get; set; }
        /// <summary>The player failed before <see cref="Ready"/>.</summary>
        public bool Failed { get; set; }
        /// <summary>Opened from a file on this PC.</summary>
        public bool FromFile { get; init; }
    }

    private sealed class Fade
    {
        public required DateTime Start { get; set; }
        public required double Seconds { get; init; }
        /// <summary>The player fading out in a crossfade (null for a play/pause ramp).</summary>
        public MediaPlayer? Outgoing { get; init; }
        public MediaSource? OutgoingSource { get; init; }
        public CrossfadeCurve Curve { get; init; }
        /// <summary>A play/pause ramp: from and to gain of the active player.</summary>
        public double From { get; init; }
        public double To { get; init; } = 1;
        public Action? Done { get; init; }
        /// <summary>The soft Next: the new song's place before its first sound; the fade begins once it moves.</summary>
        public double? WaitsFrom { get; set; }
        /// <summary>The soft Next between two songs of Flow: through a filter (<see cref="TransitionMix.SoftNext"/>).</summary>
        public bool Filters { get; init; }
    }

    public Action<PlaybackEvent>? OnEvent { get; set; }
    /// <summary>Repeat One hands the playing song in as the next one: with a crossfade or Flow it comes in again like a next
    /// song, on the other player (<see cref="IntoItself"/>).</summary>
    public bool PreparesItself => true;
    public string? HandedOffTrackId => _handedOffTrackId;
    /// <summary>Measures silent starts and quiet endings (Skip Silence).</summary>
    public SilenceAnalyzer? Silence { get; set; }
    public Action<string, double>? OnDurationResolved { get; set; }
    public Action<string, Exception>? OnPrepareFailed { get; set; }

    /// <summary>The player the system media controls belong to (it doesn't change; which player sounds does).</summary>
    public MediaPlayer Player => _players[0];
    public MediaPlayer ActivePlayer => Active;
    private MediaPlayer Active => _players[_active];
    private MediaPlayer Other => _players[1 - _active];

    public double CurrentTime { get; private set; }
    public double? Duration { get; private set; }
    /// <summary>The start set for the song, else with Skip Silence the first sound, else 0.</summary>
    public double StartPosition => OwnStart(_track, Duration) ?? (Style.SkipSilence ? _silence?.IntroSkip ?? 0 : 0);
    /// <summary>Sound Check: songs play at a similar loudness (<see cref="Loudness"/>).</summary>
    public bool NormalizationEnabled
    {
        get => _normalizationEnabled;
        set
        {
            _normalizationEnabled = value;
            ApplyVolume();
        }
    }
    /// <summary>Asked when a file couldn't be played: whether it is a download, so the song streams instead (set by
    /// <see cref="DownloadCenter"/>, which then offers to download it again).</summary>
    public Func<Track, Uri, bool>? DownloadBroken { get; set; }
    /// <summary>Seconds of overlap between songs (0 = none).</summary>
    public double CrossfadeDuration { get; set; }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 1);
            ApplyVolume();
        }
    }

    /// <summary>The listener's volume or Sound Check changed. During a fade or a started Flow transition the next step sets
    /// both players' volumes from it.</summary>
    private void ApplyVolume()
    {
        if (_fade is null && _flowRun is not { Started: true } && _tempoReturn is not { Swapping: true }) Active.Volume = Level(_active);
    }

    /// <summary>A player's volume: the listener's, its song's loudness (Sound Check), the fade it is in, and lower while
    /// someone speaks (<see cref="DuckGain"/>).</summary>
    /// <summary>How loud the song is: as its service says, else as measured here with Flow's pieces (a SoundCloud song).
    /// Not known yet with Sound Check on: measured now, for its next play.</summary>
    private double? LoudnessOf(Track track, PlayableStream stream)
    {
        if (stream.LoudnessDb is { } said) return said;
        if (FlowAnalyzer?.Loudness(IdOf(track, stream)) is { } measured) return measured;
        if (_normalizationEnabled && (!stream.Url.IsFile || OwnAudio.IsOwn(stream))) _ = FlowAnalyzer?.InfoAsync(track, loudness: true, audioId: IdOf(track, stream));
        return null;
    }

    private double Level(int slot, double fade = 1) => Loudness.PlayerVolume(_volume, _loudness[slot], _normalizationEnabled, fade) * _duck;

    /// <summary>How much louder the next song's player is than this one's (<see cref="FlowListener"/>). Flow Classic listens
    /// without it, as ever.</summary>
    private double Balance(int slotA, int slotB, FlowPlan plan) => plan.Score is null ? 1 : Level(slotB) / Level(slotA);

    /// <summary>Where in its song a player's sound is: a Flow transition may have held it back behind the position
    /// (<see cref="FlowDelay"/>).</summary>
    private double Heard(int slot)
    {
        var at = _players[slot].PlaybackSession.Position.TotalSeconds;
        return Math.Max(0, at - FlowHost.Control(slot).DelayAt(at));
    }

    /// <summary>Where what is heard of the song really is, for the beat of two songs: a bent player is behind its place.</summary>
    private double Sounding(int slot) => Heard(slot) - FlowTempo.Behind(_players[slot].PlaybackSession.PlaybackRate);

    /// <summary>For the self-test: both players' volumes, the playing one first.</summary>
    internal string Levels => FormattableString.Invariant($"{Active.Volume:F3} {Other.Volume:F3} at {Active.PlaybackSession.Position.TotalSeconds:F2}s");

    private int SlotOf(MediaPlayer player) => ReferenceEquals(player, _players[0]) ? 0 : 1;

    public string? OutputDeviceId
    {
        get => _outputDeviceId;
        set
        {
            if (_outputDeviceId == value) return;
            _outputDeviceId = value;
            if (value is not null) OutputDevices.Watch();
            _ = ApplyOutputDeviceAsync();
        }
    }

    public MediaPlaybackEngine(IStreamResolver resolver, DispatcherQueue dispatcher)
    {
        _resolver = resolver;
        _dispatcher = dispatcher;
        for (var i = 0; i < 2; i++) _players[i] = MakePlayer(i);
        OutputDevices.Changed += OutputDevicesChanged;
        _ticker = dispatcher.CreateTimer();
        _ticker.Interval = TimeSpan.FromMilliseconds(250);
        _ticker.IsRepeating = true;
        _ticker.Tick += (_, _) => Tick();
        _fadeTimer = dispatcher.CreateTimer();
        _fadeTimer.Interval = TimeSpan.FromMilliseconds(33);
        _fadeTimer.IsRepeating = true;
        _fadeTimer.Tick += (_, _) => FadeStep();
        _flowTimer = dispatcher.CreateTimer();
        _flowTimer.Interval = TimeSpan.FromMilliseconds(16);
        _flowTimer.IsRepeating = true;
        _flowTimer.Tick += (_, _) => FlowStep();
    }

    private MediaPlayer MakePlayer(int slot)
    {
        var player = new MediaPlayer
        {
            AutoPlay = false,
            AudioCategory = MediaPlayerAudioCategory.Media,
            IsLoopingEnabled = false,
            IsMuted = AppOptions.Silent,
        };
        player.CommandManager.IsEnabled = false;
        // Settings › Equalizer (and Flow's effects): attached for good (MediaPlayer binds effects when it opens a
        // source); off, it passes the audio through untouched.
        EqualizerHost.Attach(player, slot);
        player.MediaEnded += (p, _) =>
        {
            var from = p.Source;
            _dispatcher.TryEnqueue(() => Ended(from));
        };
        player.MediaFailed += (p, e) =>
        {
            var from = p.Source;
            var message = string.IsNullOrEmpty(e.ErrorMessage) ? e.Error.ToString() : e.ErrorMessage;
            Log.Error($"engine: media failed: {e.Error} 0x{e.ExtendedErrorCode?.HResult:X8} {message}");
            var damaged = IsDamage(e.Error);
            _dispatcher.TryEnqueue(() => Failed(from, message, damaged));
        };
        player.PlaybackSession.PlaybackStateChanged += (s, _) =>
        {
            var state = s.PlaybackState;
            var from = s.MediaPlayer.Source;
            _dispatcher.TryEnqueue(() => SessionStateChanged(from, state));
        };
        return player;
    }

    public async Task LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct)
    {
        // The song a crossfade already started: it plays; only the controller catches up.
        if (_handedOffTrackId == track.Id && startAt <= 0 && _opened)
        {
            _handedOffTrackId = null;
            _track = track;
            OnEvent?.Invoke(new PlaybackEvent.Time(CurrentTime, Duration));
            if (!_wantsToPlay)
            {
                // Paused in the moment between the start and this: it stays paused.
                OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Paused));
                return;
            }
            OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Playing));
            if (!autoplay) Pause();
            return;
        }
        try
        {
            await LoadCoreAsync(track, startAt, autoplay, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"engine: load failed for {track.Title}", e);
            throw;
        }
    }

    /// <param name="fresh">Ask the service for a new link at once: the one it gave died while the song played.</param>
    private async Task LoadCoreAsync(Track track, double startAt, bool autoplay, CancellationToken ct, bool fresh = false)
    {
        var gen = ++_generation;
        Ran(startAt);
        _timedStart?.Cancel();
        _handedOffTrackId = null;
        EndFade();
        AbortFlow();
        _opened = false;
        _ended = false;
        _wantsToPlay = autoplay;
        _pendingSeek = null;
        _track = track;
        _ticker.Stop();
        Active.Pause();

        // The song opened early for a crossfade that didn't happen (a skip at the end): use it.
        if (_standby is { Ready: true } ready && ready.TrackId == track.Id)
        {
            _standby = null;
            // Opened again when it is the next song once more (Repeat One's song itself).
            _standbyFor = null;
            Active.Source = null;
            _active = 1 - _active;
            _item = ready.Item;
            ReplaceSource(ready.Source);
            Duration = ready.Duration ?? track.Duration;
            // It waited at the place chosen in it, for a transition that doesn't come.
            if (_cuedAt is not null) Active.PlaybackSession.Position = TimeSpan.Zero;
            _cuedAt = null;
            Opened(startAt);
            return;
        }
        DropStandby();

        PlayableStream stream;
        // Twice at most: a link the service refuses (a remembered one can die before it expires) is asked for anew once.
        // A downloaded file that can't be played comes before that: the song then streams.
        for (var brokenFile = false; ; fresh = fresh || !brokenFile, brokenFile = false)
        {
            stream = await _resolver.ResolveStreamAsync(track, fresh, ct);
            ct.ThrowIfCancellationRequested();
            if (gen != _generation) throw new OperationCanceledException();
            if (stream.Duration is { } known) OnDurationResolved?.Invoke(track.Id, known);
            try
            {
                var source = await CreateSourceAsync(stream, ct);
                if (gen != _generation)
                {
                    source.Dispose();
                    throw new OperationCanceledException();
                }
                ReplaceSource(source);
                _loudness[_active] = LoudnessOf(track, stream);
                _streams[_active] = (track.Id, stream);
                var item = new MediaPlaybackItem(source);
                _item = item;
                await OpenAsync(Active, item, ct);
                break;
            }
            catch (Exception e) when (!fresh && gen == _generation && !ct.IsCancellationRequested && LinkRefused(stream, e))
            {
                Log.Info($"engine: the stream for {track.Title} was refused ({e.Message}), asking for a new link");
            }
            catch (Exception e) when (gen == _generation && !ct.IsCancellationRequested && stream.Url.IsFile && e.Data.Contains(DamageKey)
                && DownloadBroken?.Invoke(track, stream.Url) == true)
            {
                brokenFile = true;
                Log.Info($"engine: the download of {track.Title} can't be played ({e.Message}), streaming it");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Another song (or this one again) was loaded meanwhile: nobody waits for this one.
                if (gen != _generation) throw new OperationCanceledException();
                Log.Error($"engine: couldn't open the stream for {track.Title}", e);
                if (track.IsOwn && OwnFailed is { } tell) await tell(track, e.Data.Contains(DamageKey));
                throw;
            }
        }
        // The open may have completed just before a cancellation arrived: the task can't be cancelled any more, so check.
        ct.ThrowIfCancellationRequested();
        if (gen != _generation) throw new OperationCanceledException();
        var natural = Active.PlaybackSession.NaturalDuration.TotalSeconds;
        Duration = natural > 0 ? Once(IdOf(track, stream), natural) : stream.Duration ?? track.Duration;
        Lasts(IdOf(track, stream), natural);
        Opened(startAt);
    }

    /// <summary>Whether a new link may help: the server turned this one away, or the player couldn't open it. Not for a
    /// file, nor without an answer at all (offline).</summary>
    private static bool LinkRefused(PlayableStream stream, Exception e) =>
        !stream.Url.IsFile && e is HttpRequestException { StatusCode: not null } or OpenMusic.Providers.YouTube.Playback.UnreachableServerException or ProviderException { Kind: ProviderErrorKind.Unplayable };

    /// <summary>One of the listener's files couldn't be played; true: because of what is in it. Awaited before the player is
    /// told, so that it knows whether the file is still there.</summary>
    public Func<Track, bool, Task>? OwnFailed { get; set; }

    /// <summary>Marks an open that failed because of what is in the file (not for want of an audio device).</summary>
    private const string DamageKey = "damaged";

    private static bool IsDamage(MediaPlayerError error) => error is MediaPlayerError.DecodingError or MediaPlayerError.SourceNotSupported;

    private void Opened(double startAt)
    {
        if (_pendingSeek is { } moved) startAt = moved;
        _pendingSeek = null;
        var session = Active.PlaybackSession;
        ApplyTempo(_active, _track);
        FlowHost.Control(_active).Clear();
        if (_track is { } playing)
        {
            MeasureForFlow(playing, AudioOf(playing), isOpen: true);
            var ownStart = startAt <= 0 ? OwnStart(playing, Duration) : null;
            startAt = ApplySilence(playing, ownStart ?? startAt);
        }
        NoteOwnEnd(startAt);
        _heardPlaying = false;
        if (startAt > 0) session.Position = TimeSpan.FromSeconds(startAt);
        CurrentTime = startAt;
        Active.Volume = Level(_active);
        _opened = true;
        OnEvent?.Invoke(new PlaybackEvent.Time(CurrentTime, Duration));
        if (_wantsToPlay) Play();
        else OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Paused));
    }

    /// <summary>An open that takes longer counts as failed: Media Foundation can try forever without a word.</summary>
    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(30);

    /// <summary>Sets <paramref name="item"/> on <paramref name="player"/> and waits until it opened (or failed).</summary>
    private static async Task OpenAsync(MediaPlayer player, MediaPlaybackItem item, CancellationToken ct)
    {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Only this item's open counts: the handlers see every item the player opens.
        void OnOpened(MediaPlayer p, object e)
        {
            if (ReferenceEquals(p.Source, item)) opened.TrySetResult();
        }
        void OnFailed(MediaPlayer p, MediaPlayerFailedEventArgs e)
        {
            if (!ReferenceEquals(p.Source, item)) return;
            var failure = ProviderException.Unplayable(string.IsNullOrEmpty(e.ErrorMessage) ? e.Error.ToString() : e.ErrorMessage);
            if (IsDamage(e.Error)) failure.Data[DamageKey] = true;
            opened.TrySetException(failure);
        }
        player.MediaOpened += OnOpened;
        player.MediaFailed += OnFailed;
        try
        {
            player.Source = item;
            await opened.Task.WaitAsync(OpenLimit, ct);
        }
        catch (TimeoutException)
        {
            throw ProviderException.Unplayable($"The song didn't open within {OpenLimit.TotalSeconds:0} seconds.");
        }
        finally
        {
            player.MediaOpened -= OnOpened;
            player.MediaFailed -= OnFailed;
        }
    }

    /// <summary>
    /// The MediaSource for a resolved stream. A stream that needs headers (YouTube: its client's User-Agent) is read
    /// through <see cref="HttpRangeStream"/>, or for HLS through an AdaptiveMediaSource whose HttpClient sends them; any
    /// other URL (files, the mock's WAVs) opens directly.
    /// </summary>
    internal static async Task<MediaSource> CreateSourceAsync(PlayableStream stream, CancellationToken ct)
    {
        if (OwnAudio.IsOwn(stream))
        {
            var file = await Task.Run(() => OwnAudio.Open(stream), ct);
            return MediaSource.CreateFromStream(file, file.ContentType);
        }
        if (stream.HttpHeaders.Count == 0 || stream.Url.IsFile || LaunchEnvironment.Get("OPENMUSIC_STREAM_MODE") == "uri") return MediaSource.CreateFromUri(stream.Url);
        if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true)
        {
            var http = new Windows.Web.Http.HttpClient();
            foreach (var (name, value) in stream.HttpHeaders) http.DefaultRequestHeaders.TryAppendWithoutValidation(name, value);
            var result = await AdaptiveMediaSource.CreateFromUriAsync(stream.Url, http).AsTask(ct);
            if (result.Status != AdaptiveMediaSourceCreationStatus.Success)
                throw ProviderException.Unplayable($"The stream couldn't be opened ({result.Status}).");
            HlsPieces.Give(result.MediaSource, stream.HttpHeaders);
            Log.Info($"engine: stream in pieces (HLS), {stream.Duration:F0}s");
            return MediaSource.CreateFromAdaptiveMediaSource(result.MediaSource);
        }
        var opened = await OpenHttpStreamAsync(stream, ct);
        return MediaSource.CreateFromStream(opened, opened.ContentType);
    }

    /// <summary>A direct network stream (not HLS) as a random-access stream: YouTube's fragmented MP4 as its flat view,
    /// anything else through <see cref="HttpRangeStream"/>. Flow's decoder reads its pieces through it too.</summary>
    internal static async Task<HttpRandomAccessStream> OpenHttpStreamAsync(PlayableStream stream, CancellationToken ct)
    {
        // YouTube's direct audio is a fragmented MP4, which Media Foundation's MP4 source ends at once: play its flat view.
        if (stream.MimeType?.StartsWith("audio/mp4", StringComparison.OrdinalIgnoreCase) == true)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            if (await RemuxedStream.OpenAsync(stream.Url, stream.HttpHeaders, ct) is { } flat)
            {
                Log.Info($"engine: fragmented MP4, {flat.Layout.Segments.Count} fragments, {flat.Length / 1024} kB, {flat.Layout.Seconds:F0}s, indexed in {started.ElapsedMilliseconds} ms");
                return new HttpRandomAccessStream(flat, "audio/mp4");
            }
        }
        var body = await HttpRangeStream.OpenAsync(stream.Url, stream.HttpHeaders, ct);
        Log.Info($"engine: stream {stream.MimeType ?? body.ContentType} {body.Length / 1024} kB, {stream.Duration:F0}s");
        var type = stream.MimeType ?? body.ContentType ?? "audio/mp4";
        var semicolon = type.IndexOf(';');
        var contentType = semicolon > 0 ? type[..semicolon] : type;
        return new HttpRandomAccessStream(body, contentType);
    }

    /// <summary>The source playing now; the one it replaces is closed (its HTTP stream with it).</summary>
    private MediaSource? _source;

    private void ReplaceSource(MediaSource? source)
    {
        var old = _source;
        _source = source;
        if (old is not null) Dispose(old);
    }

    private void Dispose(MediaSource source) => _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => source.Dispose());

    public void Play()
    {
        var resuming = !_wantsToPlay;
        _wantsToPlay = true;
        // While loading, only the intent changes: the load starts playback when the item opens.
        if (!_opened) return;
        _ended = false;
        Ran(Active.PlaybackSession.Position.TotalSeconds);
        if (resuming) _heardPlaying = false;
        if (_fade is { Outgoing: null } ramp)
        {
            // Play during a pause's fade-out: back up from where the volume is.
            var gain = CurrentGain(ramp);
            _fade = null;
            if (Style.FadeOnPause) Ramp(gain, 1, 0.4, null);
            else Active.Volume = Level(_active);
        }
        else if (Style.FadeOnPause && resuming && _fade is null)
        {
            Active.Volume = 0;
            Ramp(0, 1, 0.4, null);
        }
        if (resuming && _keptBend is { } kept)
        {
            // Played on before the pause's fade was over: it never stood, so nothing hides the way back to its own tempo.
            if (Active.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) EndKeptBend("paused");
            else if (_track is { } song && Math.Abs(kept.Rate / RateOf(song) - 1) >= KeptBend && !ReferenceEquals(_returnsLater, _item))
                KeepTempo(song, "played on within the pause's fade", 0);
        }
        Active.Play();
        _ticker.Start();
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Playing));
    }

    public void Pause()
    {
        _timedStart?.Cancel();
        _wantsToPlay = false;
        if (!_opened) return; // the load cues it paused when it opens
        // A crossfade in progress ends now: the song fading out stops, the new one stays.
        if (_fade?.Outgoing is not null) EndFade();
        // So does a Flow transition (the new song goes on alone); one that hasn't begun waits again.
        var low = _flowRun is { Begun: true, ByPlace: false };
        StopFlowForTransport();
        // Its volume was on the way up: the pause fades from there, not from full.
        var from = low && Level(_active) is > 0 and var full ? Math.Clamp(Active.Volume / full, 0, 1) : 1;
        _ticker.Stop();
        EmitTime();
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Paused));
        if (Style.FadeOnPause && Active.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            var item = _item;
            Ramp(_fade is { Outgoing: null } r ? CurrentGain(r) : from, 0, 0.3, () =>
            {
                if (ReferenceEquals(item, _item) && !_wantsToPlay)
                {
                    Active.Pause();
                    EndKeptBend("paused");
                }
                Active.Volume = Level(_active);
            });
            return;
        }
        EndFade();
        Active.Pause();
        EndKeptBend("paused");
    }

    public void Stop()
    {
        _timedStart?.Cancel();
        _generation++;
        _handedOffTrackId = null;
        EndFade();
        AbortFlow();
        DropStandby();
        _item = null;
        _track = null;
        Array.Clear(_streams);
        _opened = false;
        _ended = false;
        _wantsToPlay = false;
        _ticker.Stop();
        Active.Pause();
        Active.Source = null;
        ReplaceSource(null);
        CurrentTime = 0;
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Idle));
    }

    /// <summary>Repeat One went into the song's own start by itself and the copy ended again at once
    /// (<see cref="RepeatTransition.EndedAtOnce"/>): the controller moves on, so the copy stops, as the song had stopped at its
    /// end, and nothing waits to be adopted (a next entry of the same song loads afresh).</summary>
    public void DropRepeat()
    {
        if (!_handedOffItself || _handedOffTrackId is not { } handed || _track is not { } song || song.Id != handed) return;
        Log.Info($"flow: {song.Title} (repeat) ended again at once: its copy stops, the next song follows");
        _handedOffTrackId = null;
        _handedOffItself = false;
        _timedStart?.Cancel();
        _generation++;
        // A crossfade or Flow into it ends here (the song that ended goes), then the copy itself.
        EndFade();
        AbortFlow();
        _ticker.Stop();
        Active.Pause();
        Active.Source = null;
        ReplaceSource(null);
        _item = null;
        _track = null;
        _streams[_active] = null;
        _opened = false;
        _ended = false;
    }

    /// <summary>Where and when the song last started playing (a load, Play, a seek), to tell a real end from a jump to it.</summary>
    private double _ranFrom;
    private long _ranAt = Environment.TickCount64;

    private void Ran(double from) => (_ranFrom, _ranAt) = (from, Environment.TickCount64);

    public void Seek(double seconds)
    {
        Ran(seconds);
        EndKeptBend("moved");
        // A transition start missed before the seek may be on time again (seeking back); one seeked past is planned anew.
        (_flowRetries, _flowEarliest) = (0, null);
        _flowFallback.Clear();
        CurrentTime = seconds;
        NoteOwnEnd(seconds);
        if (!_opened)
        {
            // Still loading: the song starts there when it opens.
            _pendingSeek = Math.Max(0, seconds);
            return;
        }
        _ended = false;
        _heardPlaying = false;
        if (_fade?.Outgoing is not null) EndFade();
        // (a transition cut short here lets the new song glide back to itself, FlowFXControl.Glide)
        var cut = _flowRun is { Begun: true };
        StopFlowForTransport();
        if (!cut) FlowHost.Control(_active).Clear();
        if (Active.Source is not null) Active.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, seconds));
        ShowPlanInPause();
    }

    /// <summary>The song after this one: its length is resolved early (the queue row shows it), and with a crossfade it
    /// opens on the other player as the end comes near.</summary>
    public void PrepareNext(Track? track) => PrepareNext(track, repeating: false);

    /// <param name="repeating">The song is the playing one again (Repeat One): it goes into its own start only with a
    /// transition (<see cref="IntoItself"/>). Only that changing leaves what is open as it is: it is the same song.</param>
    public void PrepareNext(Track? track, bool repeating)
    {
        _nextRepeats = repeating && track is not null;
        if (_next?.Id != track?.Id)
        {
            CancelFlowStart();
            _flowPlanFor = null;
            // The mark was for the song that followed (as the iPhone's dropFlowPlan); a running transition keeps its own.
            if (_flowRun is null) FlowMarker.Clear();
            DropStandby();
            // The wait after a failed try was for that song.
            (_nextFailed, _standbyRetryAt) = (null, default);
        }
        // Prepared anew: tried again.
        else if (_nextFailed is { Final: true } failed) (_nextFailed, _standbyRetryAt) = (failed with { Final = false }, default);
        _next = track;
        ShowPlanInPause();
        // Skip Silence: the next song measured ahead, so it starts at its first sound.
        if (track is not null && Style.SkipSilence) _ = Silence?.InfoAsync(track);
        // Sound Check: a SoundCloud song or a file says nothing of its loudness, so it is measured ahead (with Flow's pieces).
        if (track is { Provider: ProviderId.SoundCloud or ProviderId.Local } && _normalizationEnabled && FlowAnalyzer?.Loudness(track) is null)
            _ = FlowAnalyzer?.InfoAsync(track, loudness: true);
        // Repeat One's song itself: its length is known.
        if (track is null || OnDurationResolved is null || _nextRepeats) return;
        _ = Prepare(track);
    }

    private async Task Prepare(Track track)
    {
        try
        {
            // Looked up ahead, in the background: it never takes YouTube's one try during a bot-check pause.
            PlayableStream stream;
            using (YouTubeBotCheck.Background()) stream = await _resolver.ResolveStreamAsync(track, false, CancellationToken.None);
            if (stream.Duration is { } d) OnDurationResolved?.Invoke(track.Id, d);
        }
        catch (Exception e)
        {
            NextFailed(track, e);
        }
    }

    /// <summary>The next song couldn't be looked up or opened: its transition isn't shown any more, and the controller is told
    /// (posted: it may prepare another song from there).</summary>
    private void NextFailed(Track track, Exception error) => _dispatcher.TryEnqueue(() =>
    {
        if (_next?.Id != track.Id || _nextRepeats) return;
        var final = LoadFailures.IsFinal(error);
        // Open by now all the same.
        if (_standby is { Ready: true } open && open.TrackId == track.Id) return;
        if (_nextFailed is not { Final: true })
        {
            _nextFailed = (track.Id, final);
            Log.Info($"engine: the next song ({track.Title}) can't be opened ({error.GetType().Name}: {error.Message}){(final ? ", not tried again" : "")}");
        }
        if (_flowRun is null)
        {
            // No fade into a song that doesn't come; one that may still open is planned on the next tick.
            if (final) (_flowPlan, _flowPlanReady) = (null, false);
            if (final || FlowMarker.Mark is { Begun: false }) FlowMarker.Clear();
        }
        OnPrepareFailed?.Invoke(track.Id, error);
    });

    // MARK: Crossfade

    private void Tick()
    {
        EmitTime();
        FeedPace();
        if (!_opened || !_wantsToPlay || Duration is not { } length) return;
        // Skip Silence: the song ends where its long quiet ending starts. Or at the end set for it.
        var duration = EndOf(length);
        if ((duration < length - 0.5 || LoopEnd is not null) && CurrentTime >= duration && !_ended && _fade?.Outgoing is null && _flowRun is null)
        {
            Log.Info(FormattableString.Invariant($"engine: the song ends at {duration:F1}s, next song"));
            Active.Pause();
            Ended(_item);
            return;
        }
        if (_next is not { } next || _track is not { } current)
        {
            // Nothing follows (Repeat One, the last song, the sleep timer at the song's end): no transition to mark.
            if (_flowRun is null) FlowMarker.Clear();
            return;
        }
        // In seconds of listening.
        var rate = PlayingRate(current);
        var remaining = (duration - CurrentTime) / rate;
        EndOnTime(remaining);
        if (_nextRepeats && !IntoItself(current))
        {
            // Repeat One without a transition: the song starts over at its end (the controller's seek), as always. A copy
            // opened for a transition turned off since is let go (it would wait on the other player for nothing).
            if (_flowRun is null)
            {
                FlowMarker.Clear();
                if (_fade?.Outgoing is null && (_standby is not null || _standbyFor is not null)) DropStandby();
            }
            return;
        }
        if (InTime)
        {
            // The next song opens early too, but starts with the other devices.
            OpenStandbyIfDue(next, remaining, 30);
            return;
        }
        // A Flow transition into the next song (instead of the crossfade, which then doesn't run).
        if (FlowTransition(current, next, _nextRepeats) is { } choice)
        {
            FlowTick(current, next, choice, duration, remaining);
            return;
        }
        // Flow was turned off while the next song runs up silently: that start goes on. (A crossfade would take the same
        // player, and the start called off then stopped it in the middle of its fade.)
        if (_flowRun is not null) return;
        FlowMarker.Clear();
        // Open the next song on the other player a while before it's needed (as the iPhone: 30 s, or the fade + 10 s), also
        // without a crossfade: it then starts the moment this one ends (HandOver).
        OpenStandbyIfDue(next, remaining, OpenLead(Math.Max(30, CrossfadeDuration + 10)));
        if (CrossfadeDuration <= 0) return;
        if (!Style.Blends(current, next, CrossfadeDuration, (duration - (OwnStart(current, length) ?? 0)) / rate, AlbumInOrder?.Invoke() == true, _nextRepeats)) return;
        if (remaining <= CrossfadeDuration && _standby is { Ready: true } standby && standby.TrackId == next.Id && _fade is null)
            StartCrossfade(standby, Math.Max(0.5, remaining));
    }

    /// <summary>Repeat One's song goes into its own start like into a next song only with a transition: Flow, or a
    /// crossfade (<see cref="RepeatTransition.GoesIntoItself"/>; never in sync, where the group starts it again). Whether
    /// it crossfades or goes in without a gap is decided as for a next song. Without one, nothing is opened for it and
    /// nothing is handed over.</summary>
    private bool IntoItself(Track current) =>
        !InTime && RepeatTransition.GoesIntoItself(FlowTransition(current, current, repeating: true) is not null, CrossfadeDuration);

    /// <summary>The two songs of a transition as the log names them: "Song → Song (repeat)" for Repeat One's
    /// (<paramref name="repeat"/>; the same song queued twice in a row is named plainly).</summary>
    private static string PairTitles(Track? from, Track? to, bool repeat) =>
        $"{from?.Title} → {RepeatTransition.Incoming(to?.Title ?? "", repeat)}";

    private async Task OpenStandby(Track track)
    {
        var gen = ++_standbyGeneration;
        var player = Other;
        Uri? file = null;
        // The service was asked (its no counts), or the player has the stream (a slow connection fails there too).
        var asking = true;
        try
        {
            // Opened ahead, in the background (the song's own load asks YouTube when it's due).
            PlayableStream stream;
            MediaSource source;
            using (YouTubeBotCheck.Background()) stream = await _resolver.ResolveStreamAsync(track, false, CancellationToken.None);
            if (gen != _standbyGeneration) return;
            asking = false;
            try
            {
                source = await CreateSourceAsync(stream, CancellationToken.None);
            }
            catch (Exception e) when (gen == _standbyGeneration && _standbyRefreshed != track.Id && LinkRefused(stream, e))
            {
                // A refused link: a new one, once per song (the retries after that use what is remembered).
                _standbyRefreshed = track.Id;
                Log.Info($"engine: the stream for {track.Title} was refused ({e.Message}), asking for a new link");
                asking = true;
                using (YouTubeBotCheck.Background()) stream = await _resolver.ResolveStreamAsync(track, true, CancellationToken.None);
                if (gen != _standbyGeneration) return;
                asking = false;
                source = await CreateSourceAsync(stream, CancellationToken.None);
            }
            if (gen != _standbyGeneration || !ReferenceEquals(player, Other) || _fade?.Outgoing is not null || _flowRun is not null)
            {
                source.Dispose();
                return;
            }
            if (stream.Url.IsFile) file = stream.Url;
            var item = new MediaPlaybackItem(source);
            var standby = new Standby(track.Id, item, source, stream.Duration, track) { FromFile = stream.Url.IsFile };
            _standby = standby;
            _loudness[SlotOf(player)] = LoudnessOf(track, stream);
            _streams[SlotOf(player)] = (track.Id, stream);
            FlowHost.Control(SlotOf(player)).Clear();
            player.Volume = 0;
            await OpenAsync(player, item, CancellationToken.None);
            if (!ReferenceEquals(_standby, standby)) return;
            if (standby.Failed) throw ProviderException.Unplayable("The player failed right after it opened the song.");
            var natural = player.PlaybackSession.NaturalDuration.TotalSeconds;
            FlowHost.Control(1 - _active).Set(FlowFX.Neutral);
            _standby = standby with { Duration = natural > 0 ? Once(IdOf(track, stream), natural) : stream.Duration ?? track.Duration, Ready = true };
            Lasts(IdOf(track, stream), natural);
            CueStandby();
            Log.Info($"engine: next song ready ({track.Title})");
            ShowPlanInPause();
            MeasureForFlow(track, IdOf(track, stream), isOpen: true);
        }
        catch (Exception e)
        {
            if (gen != _standbyGeneration) return;
            DropStandby();
            // Whether its file is there and sound is known when its turn comes; until then it isn't tried over and over.
            if (track.IsOwn && OwnFailed is { } tell) _ = tell(track, e.Data.Contains(DamageKey));
            // A damaged download: the next tick opens the song as a stream.
            if (file is not null && e.Data.Contains(DamageKey) && DownloadBroken?.Invoke(track, file) == true)
            {
                Log.Info($"engine: the download of {track.Title} can't be played ({e.Message}), opening it as a stream");
                return;
            }
            NextFailed(track, asking ? e : new IOException(e.Message, e));
            // No crossfade for now: tried again in a while, else the song loads as usual when its turn comes.
            if (!asking || !LoadFailures.IsFinal(e))
                Log.Info($"engine: couldn't open the next song early ({e.GetType().Name}), trying again in {StandbyRetry.TotalSeconds:F0} s");
            _standbyRetryAt = DateTime.UtcNow + StandbyRetry;
        }
    }

    private void DropStandby()
    {
        _standbyGeneration++;
        _standbyFor = null;
        if (_standby is not { } standby) return;
        _standby = null;
        CancelFlowStart();
        if (_fade?.Outgoing is null && _flowRun is null && ReferenceEquals(Other.Source, standby.Item)) Other.Source = null;
        Dispose(standby.Source);
    }

    /// <summary>The song ended and the next one is open on the other player: it starts at once, without a gap, and the
    /// controller adopts it as it does after a crossfade. False: nothing is ready, the controller loads the next song.</summary>
    private bool HandOver()
    {
        if (InTime || !_wantsToPlay || _next is not { } next || _standby is not { Ready: true } standby || standby.TrackId != next.Id || _fade?.Outgoing is not null)
            return false;
        // Repeat One's song only with a transition (one turned off since it opened: the controller starts it over).
        if (_nextRepeats && _track is { } ending && !IntoItself(ending))
            return false;
        var (from, repeats) = (_track, _nextRepeats);
        // A Flow start that was still to come is too late now.
        CancelFlowStart();
        EndFade();
        var outgoing = Active;
        var outgoingSource = _source;
        var length = Duration;
        TakeStandby(standby);
        Active.Volume = Level(_active);
        Active.Play();
        Log.Info($"engine: handed over, {PairTitles(from, _track, repeats)}");
        outgoing.Pause();
        outgoing.Source = null;
        outgoing.Volume = 0;
        if (outgoingSource is not null) Dispose(outgoingSource);
        if (Style.SkipSilence && _silence is null && Silence is { } analyzer && _track is { } incoming) _ = LateSilence(analyzer, incoming, _item);
        // The last moment of the song that ended, then the controller moves on (and adopts the new one in LoadAsync).
        if (length is { } d) OnEvent?.Invoke(new PlaybackEvent.Time(d, d));
        OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
        return true;
    }

    private void StartCrossfade(Standby standby, double seconds)
    {
        var outgoing = Active;
        var outgoingSource = _source;
        var (finishedTrack, repeats) = (_track, _nextRepeats);
        TakeStandby(standby);
        Active.Volume = 0;
        Active.Play();
        Log.Info($"engine: crossfade {seconds:F1}s ({Style.Curve.RawValue()}), {PairTitles(finishedTrack, _track, repeats)}");
        _fade = new Fade { Start = DateTime.UtcNow, Seconds = seconds, Outgoing = outgoing, OutgoingSource = outgoingSource, Curve = Style.Curve };
        _fadeTimer.Start();
        // The controller moves on to the next song (and adopts it in LoadAsync).
        OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
    }

    /// <summary>Makes the song opened early the current one, on its player, at its start.</summary>
    private void TakeStandby(Standby standby)
    {
        _standby = null;
        _active = 1 - _active;
        _source = standby.Source;
        _item = standby.Item;
        _handedOffItself = _nextRepeats;
        _track = _next;
        _next = null;
        _nextRepeats = false;
        ForgetRepeatFlowFailure();
        _handedOffTrackId = standby.TrackId;
        Duration = standby.Duration;
        CurrentTime = 0;
        _ended = false;
        _heardPlaying = false;
        // Skip Silence: the new song comes in at its first sound.
        _silence = Style.SkipSilence && _track is { } incoming ? Silence?.Cached(AudioOf(incoming)) : null;
        _pastOwnEnd = false;
        if (OwnStart(_track, Duration) is { } start)
        {
            // It waits there already (CueStandby), unless it was set just now.
            if (Math.Abs(Active.PlaybackSession.Position.TotalSeconds - start) > 0.05) Active.PlaybackSession.Position = TimeSpan.FromSeconds(start);
            CurrentTime = start;
        }
        else if (_silence?.IntroSkip is { } skip)
        {
            Active.PlaybackSession.Position = TimeSpan.FromSeconds(skip);
            CurrentTime = skip;
        }
        // It waited at the place chosen in it, and its transition didn't come.
        else if (_cuedAt is not null) Active.PlaybackSession.Position = TimeSpan.Zero;
        _cuedAt = null;
        // From here on a jump to its end is told from the end (Ended).
        Ran(CurrentTime);
    }

    private void Ramp(double from, double to, double seconds, Action? done)
    {
        _fade = new Fade { Start = DateTime.UtcNow, Seconds = seconds, From = from, To = to, Done = done };
        _fadeTimer.Start();
    }

    private double CurrentGain(Fade fade)
    {
        var p = Math.Clamp((DateTime.UtcNow - fade.Start).TotalSeconds / fade.Seconds, 0, 1);
        return fade.From + (fade.To - fade.From) * p;
    }

    private void FadeStep()
    {
        if (_fade is not { } fade)
        {
            _fadeTimer.Stop();
            return;
        }
        var p = Math.Clamp((DateTime.UtcNow - fade.Start).TotalSeconds / fade.Seconds, 0, 1);
        if (fade.Outgoing is { } outgoing)
        {
            if (StillWaits(fade)) p = 0;
            var (incoming, outgoingGain) = fade.Curve.Gains(p);
            if (fade.Filters)
            {
                var (left, next) = TransitionMix.SoftNext(p);
                (incoming, outgoingGain) = (next.Gain, left.Gain);
                // What the effect does now is heard more than a second from now.
                if (p > 0 && FlowHost.EffectsAvailable)
                {
                    var ahead = FlowHost.Control(_active).Ahead(Active.PlaybackSession.Position.TotalSeconds);
                    (left, next) = TransitionMix.SoftNext(Math.Min(1, p + ahead / fade.Seconds));
                }
                FlowHost.Control(1 - _active).Set(left);
                FlowHost.Control(_active).Set(next);
            }
            Active.Volume = Level(_active, incoming);
            outgoing.Volume = Level(1 - _active, outgoingGain);
        }
        else
        {
            Active.Volume = Level(_active, CurrentGain(fade));
        }
        if (p >= 1) EndFade();
    }

    /// <summary>Ends a fade where it should end: the outgoing song stops, the active player at full volume (or the ramp's
    /// own end).</summary>
    private void EndFade()
    {
        if (_fade is not { } fade) return;
        _fade = null;
        _fadeTimer.Stop();
        if (fade.Outgoing is { } outgoing)
        {
            outgoing.Pause();
            outgoing.Source = null;
            outgoing.Volume = 0;
            if (fade.OutgoingSource is { } source) Dispose(source);
            if (fade.Filters)
            {
                FlowHost.Control(1 - _active).Set(FlowFX.Neutral);
                FlowHost.Control(_active).Set(FlowFX.Neutral);
            }
            Active.Volume = Level(_active);
        }
        else
        {
            Active.Volume = Level(_active, fade.To);
            fade.Done?.Invoke();
            if (fade.Done is null) Active.Volume = Level(_active);
        }
    }

    // MARK: Events

    private void EmitTime()
    {
        if (Active.Source is null) return;
        var session = Active.PlaybackSession;
        CurrentTime = Heard(_active);
        var natural = session.NaturalDuration.TotalSeconds;
        if (natural > 0) Duration = Once(_track is { } now ? AudioOf(now) : null, natural);
        OnEvent?.Invoke(new PlaybackEvent.Time(CurrentTime, Duration));
    }

    private bool AtEnd()
    {
        var session = Active.PlaybackSession;
        var total = session.NaturalDuration.TotalSeconds;
        return total > 0 && session.Position.TotalSeconds >= total - 0.75;
    }

    private bool IsCurrent(object? from) => _opened && from is not null && ReferenceEquals(from, _item);

    private void Ended(object? from)
    {
        // The next song, still silent, is at its end already: its file can't be played. (Unless it is so short that it got
        // there: then only this start is over.)
        if (_standby is { Ready: true, FromFile: true } waiting && ReferenceEquals(from, waiting.Item))
        {
            var silent = _flowRun is { Started: true } started && ReferenceEquals(started.Standby.Item, from) ? started : null;
            if (silent is not null && !EndJump.Jumped(silent.StartedAt, waiting.Duration ?? 0, silent.Clock.Elapsed.TotalSeconds))
            {
                AbandonFlowStart(silent, "the next song was over before the mix");
                return;
            }
            Log.Info("engine: the next song jumped to its end before it was heard, a failure");
            Failed(from, "The song ended before it began.", damaged: true);
            return;
        }
        if (!IsCurrent(from) || _ended) return;
        var session = Active.PlaybackSession;
        Log.Info($"engine: ended at {session.Position.TotalSeconds:F1}s of {session.NaturalDuration.TotalSeconds:F1}s");
        // The player jumped to the end without playing there: a file it can't read on (a song from another device in 1.158.01)
        // or a stream that broke. A failure, not the song's end: Repeat One started such a song over and over, without a pause.
        var ran = (Environment.TickCount64 - _ranAt) / 1000.0;
        if (EndJump.Jumped(_ranFrom, session.Position.TotalSeconds, ran))
        {
            // It goes on from where it was heard, not from the end (a tick may have seen that already).
            if (EndJump.Jumped(_ranFrom, CurrentTime, ran)) CurrentTime = _ranFrom + ran;
            Log.Info(FormattableString.Invariant($"engine: jumped from {_ranFrom:F1}s to the end in {ran:F1}s, a failure"));
            Failed(from, "The song ended where it couldn't have got to.", damaged: true);
            return;
        }
        // This round of Repeat One's song is over, whatever comes now.
        ForgetRepeatFlowFailure();
        if (HandOver()) return;
        _ended = true;
        _ticker.Stop();
        if (Duration is { } d) OnEvent?.Invoke(new PlaybackEvent.Time(d, d));
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Ended));
        OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
    }

    private void Failed(object? from, string message, bool damaged)
    {
        if (_standby is { } standby && ReferenceEquals(from, standby.Item))
        {
            // While it opens, OpenStandby deals with it.
            if (!standby.Ready)
            {
                standby.Failed = true;
                return;
            }
            DropStandby();
            // A damaged file on this PC: the next tick opens the song as a stream.
            if (damaged && standby.FromFile && standby.Item.Source.Uri is { IsFile: true } broken && DownloadBroken?.Invoke(standby.Track, broken) == true) return;
            // Died after it opened: opened again at once, but not over and over.
            if (_standbyDied == standby.TrackId) _standbyRetryAt = DateTime.UtcNow + StandbyRetry;
            _standbyDied = standby.TrackId;
            return;
        }
        // A failure while opening is LoadAsync's to report; this is for a stream that dies mid-song.
        if (!IsCurrent(from)) return;
        _opened = false;
        _ticker.Stop();
        // A damaged download: the song goes on from here as a stream.
        var isOwn = _track is { IsOwn: true };
        if (damaged && _track is { } saved && _item?.Source.Uri is { IsFile: true } file && DownloadBroken?.Invoke(saved, file) == true)
        {
            _ = Recover(saved, CurrentTime, fresh: false);
            return;
        }
        // Once per song and minute: again from here with a new link (one of the listener's files is opened again).
        if (_track is { } track && _item?.Source.Uri?.IsFile != true
            && !(_recovered is { } last && last.TrackId == track.Id && DateTime.UtcNow - last.At < TimeSpan.FromMinutes(1)))
        {
            _recovered = (track.Id, DateTime.UtcNow);
            _ = Recover(track, CurrentTime);
            return;
        }
        // A stream that had already played and died a second time: as good as always the connection.
        if (isOwn) _ = OwnBroke(_track!, message, damaged);
        else ReportFailed(message, network: _item?.Source.Uri?.IsFile != true);
    }

    private async Task OwnBroke(Track track, string message, bool damaged)
    {
        var gen = _generation;
        if (OwnFailed is { } tell) await tell(track, damaged);
        if (gen == _generation) ReportFailed(message, network: false);
    }

    private void ReportFailed(string message, bool network)
    {
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Failed));
        OnEvent?.Invoke(new PlaybackEvent.Failed(message, network));
    }

    private async Task Recover(Track track, double at, bool fresh = true)
    {
        Log.Info(FormattableString.Invariant($"engine: the stream for {track.Title} died at {at:F1}s, loading it again"));
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Buffering));
        var load = LoadCoreAsync(track, at, _wantsToPlay, CancellationToken.None, fresh);
        var gen = _generation;
        try
        {
            await load;
        }
        catch (OperationCanceledException)
        {
            // Another song was loaded meanwhile, or playback stopped.
        }
        catch (Exception e)
        {
            if (gen == _generation) ReportFailed(e.Message, NetworkErrors.Is(e));
        }
    }

    private void SessionStateChanged(object? from, MediaPlaybackState state)
    {
        if (!IsCurrent(from) || _ended) return;
        switch (state)
        {
            // (paused, it may buffer too: that says nothing of playing, and no Paused would follow)
            case MediaPlaybackState.Buffering when _wantsToPlay:
                OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Buffering));
                break;
            case MediaPlaybackState.Playing when _wantsToPlay:
                _heardPlaying = true;
                _ticker.Start();
                OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Playing));
                break;
            case MediaPlaybackState.Paused when _wantsToPlay && !AtEnd():
                // Paused from outside (an audio device went away); our own Pause already said so. At the end of the
                // item MediaPlayer reports Paused just before MediaEnded: that one is the end, not a pause. A network
                // stream also reports a short Paused right after its first Buffering and then plays on, so only a pause
                // that lasts counts.
                var item = _item;
                _ = _heardPlaying ? ConfirmOutsidePause(item) : NudgeStalledStart(item);
                break;
        }
    }

    private async Task ConfirmOutsidePause(MediaPlaybackItem? item)
    {
        await Task.Delay(600);
        if (!ReferenceEquals(item, _item) || !_wantsToPlay || _ended || AtEnd()) return;
        if (Active.PlaybackSession.PlaybackState != MediaPlaybackState.Paused) return;
        Log.Info("engine: paused from outside");
        _wantsToPlay = false;
        // As in Pause: a transition, or the way back from one to the song's own tempo, would wait here for ever.
        StopFlowForTransport();
        EndKeptBend("paused");
        _ticker.Stop();
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Paused));
    }

    /// <summary>A song that was told to play but sits paused before it ever played (a stream still loading after quick
    /// skips): asked to play again, instead of being taken for a pause from outside.</summary>
    private async Task NudgeStalledStart(MediaPlaybackItem? item)
    {
        await Task.Delay(900);
        if (!ReferenceEquals(item, _item) || !_wantsToPlay || _ended || _heardPlaying) return;
        if (Active.PlaybackSession.PlaybackState != MediaPlaybackState.Paused) return;
        Log.Info("engine: start stalled paused, playing again");
        Active.Play();
    }

    // MARK: Skip Silence

    /// <summary>Where the song playing now ends: where the listener set it, else its length, or earlier where a long quiet
    /// ending starts.</summary>
    private double EndOf(double length) =>
        SetEnd(length) ?? (Style.SkipSilence && _silence?.EndTime(length) is { } end ? Math.Min(length, end) : length);

    /// <summary>The song's silence, known or measured now: a song played from its start begins at its first sound (the
    /// returned start). Measured after it started, it jumps over the silence it is still in.</summary>
    private double ApplySilence(Track track, double startAt)
    {
        _silence = null;
        if (!Style.SkipSilence || Silence is not { } analyzer) return startAt;
        if (analyzer.Cached(AudioOf(track)) is { } known)
        {
            _silence = known;
            return startAt <= 0 && known.IntroSkip is { } skip ? skip : startAt;
        }
        _ = LateSilence(analyzer, track, _item);
        return startAt;
    }

    private async Task LateSilence(SilenceAnalyzer analyzer, Track track, MediaPlaybackItem? item)
    {
        var info = await analyzer.InfoAsync(track, AudioOf(track));
        if (info is null || !_opened || !ReferenceEquals(item, _item)) return;
        _silence = info;
        if (info.IntroSkip is { } skip && CurrentTime < skip - 0.3 && _fade?.Outgoing is null && _flowRun is null && OwnStart(track, Duration) is null)
        {
            Log.Info(FormattableString.Invariant($"engine: silent start, from {skip:F2}s"));
            Active.PlaybackSession.Position = TimeSpan.FromSeconds(skip);
            CurrentTime = skip;
            Ran(skip);
            EmitTime();
        }
    }

    /// <summary>A player changing its output twice in a moment gives up its song (DecodingError), so changes keep apart:
    /// the first goes through at once, and of those that follow right after (arrow keys through the list) only the last.</summary>
    private static readonly TimeSpan OutputPause = TimeSpan.FromSeconds(1);
    private bool _changingOutput, _outputChangedAgain;
    /// <summary>The device both players are set to, null for Windows' default.</summary>
    private string? _playsOn;

    /// <summary>The picked one may have gone, or be back.</summary>
    private void OutputDevicesChanged()
    {
        if (_outputDeviceId is not null) _ = ApplyOutputDeviceAsync();
    }

    /// <summary>Puts both players on the picked device, or on Windows' default while that one isn't there.</summary>
    private async Task ApplyOutputDeviceAsync()
    {
        _outputChangedAgain = true;
        if (_changingOutput) return;
        _changingOutput = true;
        try
        {
            while (_outputChangedAgain)
            {
                _outputChangedAgain = false;
                var device = await OutputDevices.FindAsync(_outputDeviceId);
                if (device?.Id == _playsOn) continue;
                _playsOn = device?.Id;
                Log.Info($"engine: plays on {(device is not null ? "the picked output" : _outputDeviceId is null ? "Windows' default output" : "Windows' default output, the picked one isn't there")}");
                foreach (var p in _players) p.AudioDevice = device;
                await Task.Delay(OutputPause);
            }
        }
        catch (Exception e)
        {
            Log.Error($"engine: output device: {e.GetType().Name}");
        }
        finally
        {
            _changingOutput = false;
        }
    }

    public void Dispose()
    {
        _ticker.Stop();
        _fadeTimer.Stop();
        _flowTimer.Stop();
        OutputDevices.Changed -= OutputDevicesChanged;
        foreach (var p in _players) p.Dispose();
    }
}
