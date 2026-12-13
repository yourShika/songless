using Android.Content;
using AndroidX.Media3.Common;
using AndroidX.Media3.DataSource;
using AndroidX.Media3.ExoPlayer;
using AndroidX.Media3.ExoPlayer.Source;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.App;
using MediaItem = AndroidX.Media3.Common.MediaItem;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

/// <summary><see cref="IPlaybackEngine"/> on two ExoPlayers that take turns, as the Windows app's MediaPlaybackEngine
/// does: the next song opens on the other one before this one ends, so it starts without a gap, or fades in over it. The
/// controller's load of the next song then adopts what already plays. Everything on the UI thread, where ExoPlayer lives
/// too.</summary>
public sealed partial class ExoEngine : IConfigurableAudioEngine, IDurationReportingEngine
{
    private const int Ready = 3, Buffering = 2, Ended = 4; // Player.STATE_*

    private readonly Context _context;
    private readonly IStreamResolver _resolver;
    private readonly Deck[] _decks = new Deck[2];
    private readonly DispatcherTimer _ticker, _fader;
    private int _active, _generation, _standbyGeneration;
    private Track? _track, _next, _standby, _standbyWanted;
    private bool _opened, _wants, _standbyReady;
    private string? _handedOff;
    private double? _pendingSeek;
    private DateTime _standbyRetry;
    private (string Id, DateTime At)? _recovered;
    private (DateTime Start, double Seconds)? _fade;
    private float _volume = 1;
    private bool _normalize;

    public ExoEngine(Context context, IStreamResolver resolver)
    {
        (_context, _resolver) = (context, resolver);
        for (var i = 0; i < 2; i++) _decks[i] = new Deck(this, context);
        _ticker = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) => Tick());
        _ticker.Stop();
        _fader = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Normal, (_, _) => FadeStep());
        _fader.Stop();
    }

    private Deck Active => _decks[_active];
    private Deck Other => _decks[1 - _active];

    public Action<PlaybackEvent>? OnEvent { get; set; }
    public Action<string, double>? OnDurationResolved { get; set; }
    public double CrossfadeDuration { get; set; }
    public string? OutputDeviceId { get; set; }
    public double? Duration { get; private set; }
    public double CurrentTime => _opened ? Active.Seconds : _pendingSeek ?? 0;
    public bool NormalizationEnabled { get => _normalize; set { _normalize = value; Level(); } }
    public float Volume { get => _volume; set { _volume = Math.Clamp(value, 0, 1); Level(); } }

    private void Level()
    {
        if (_fade is null) Active.Player.Volume = LevelOf(Active);
    }

    private float LevelOf(Deck deck, double fade = 1) => (float)Loudness.PlayerVolume(_volume, deck.LoudnessDb, _normalize, fade);

    // MARK: Loading

    public async Task LoadAsync(Track track, double startAt, bool autoplay, CancellationToken ct)
    {
        // The song that took over already: it plays, only the controller catches up.
        if (_handedOff == track.Id && startAt <= 0 && _opened)
        {
            _handedOff = null;
            _track = track;
            Raise(new PlaybackEvent.Time(CurrentTime, Duration));
            if (autoplay) Raise(new PlaybackEvent.StateChanged(PlaybackState.Playing));
            else Pause();
            return;
        }
        await LoadAsync(track, startAt, autoplay, false, ct);
    }

    private async Task LoadAsync(Track track, double startAt, bool autoplay, bool fresh, CancellationToken ct)
    {
        var generation = ++_generation;
        _handedOff = null;
        EndFade();
        (_opened, _wants, _pendingSeek, _track) = (false, autoplay, null, track);
        _ticker.Stop();
        Active.Player.PlayWhenReady = false;

        if (_standbyReady && _standby?.Id == track.Id)
        {
            // Opened early for a song that was skipped to: use it.
            Active.Clear();
            _active = 1 - _active;
            ForgetStandby();
        }
        else
        {
            DropStandby();
            Active.Clear();
            while (true)
            {
                var stream = await _resolver.ResolveStreamAsync(track, fresh, ct);
                Check();
                if (stream.Duration is { } known) OnDurationResolved?.Invoke(track.Id, known);
                try
                {
                    await Active.OpenAsync(stream, track, startAt, ct);
                    break;
                }
                catch (Exception e) when (!fresh && generation == _generation && !ct.IsCancellationRequested && Refused(stream, e))
                {
                    // A remembered link can die before it says so: ask for a new one, once.
                    Log.Info($"engine: the stream was refused ({e.Message}), asking for a new link");
                    fresh = true;
                }
            }
        }
        Check();
        if (_pendingSeek is { } moved) startAt = moved;
        _pendingSeek = null;
        if (Math.Abs(Active.Seconds - startAt) > 0.3) Active.Player.SeekTo((long)(startAt * 1000));
        Duration = Active.Length ?? track.Duration;
        _opened = true;
        Active.Player.Volume = LevelOf(Active);
        Raise(new PlaybackEvent.Time(startAt, Duration));
        if (_wants) Play();
        else Raise(new PlaybackEvent.StateChanged(PlaybackState.Paused));

        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (generation != _generation) throw new OperationCanceledException();
        }
    }

    private static bool Refused(PlayableStream stream, Exception e) =>
        !stream.Url.IsFile && e is HttpRequestException { StatusCode: not null } or ProviderException { Kind: ProviderErrorKind.Unplayable };

    // MARK: Transport

    public void Play()
    {
        _wants = true;
        // While loading only the wish changes; the load starts it.
        if (!_opened) return;
        Active.Player.PlayWhenReady = true;
        _ticker.Start();
        Raise(new PlaybackEvent.StateChanged(PlaybackState.Playing));
    }

    public void Pause()
    {
        _wants = false;
        if (!_opened) return;
        EndFade();
        Active.Player.PlayWhenReady = false;
        _ticker.Stop();
        Raise(new PlaybackEvent.Time(CurrentTime, Duration));
        Raise(new PlaybackEvent.StateChanged(PlaybackState.Paused));
    }

    public void Stop()
    {
        _generation++;
        (_handedOff, _track, _opened, _wants) = (null, null, false, false);
        EndFade();
        DropStandby();
        _ticker.Stop();
        Active.Clear();
        Raise(new PlaybackEvent.StateChanged(PlaybackState.Idle));
    }

    public void Seek(double seconds)
    {
        seconds = Math.Max(0, seconds);
        if (!_opened) { _pendingSeek = seconds; return; }
        EndFade();
        Active.Player.SeekTo((long)(seconds * 1000));
        Raise(new PlaybackEvent.Time(seconds, Duration));
    }

    // MARK: The next song

    public void PrepareNext(Track? track)
    {
        if (_next?.Id != track?.Id) DropStandby();
        _next = track;
        _standbyRetry = default;
    }

    private void Tick()
    {
        if (!_opened || !_wants) return;
        Raise(new PlaybackEvent.Time(CurrentTime, Duration));
        if (Duration is not { } length || _next is not { } next) return;
        var left = length - CurrentTime;
        if (left <= Math.Max(30, CrossfadeDuration + 10) && _standbyWanted?.Id != next.Id && _fade is null && DateTime.UtcNow >= _standbyRetry) OpenStandby(next);
        if (CrossfadeDuration > 0 && left <= CrossfadeDuration && length > CrossfadeDuration * 2 && _fade is null && _standbyReady && _standby?.Id == next.Id)
            TakeOver(Math.Max(0.5, left));
    }

    private async void OpenStandby(Track track)
    {
        var generation = ++_standbyGeneration;
        _standbyWanted = track;
        var deck = Other;
        try
        {
            for (var fresh = false; ; fresh = true)
            {
                var stream = await _resolver.ResolveStreamAsync(track, fresh, CancellationToken.None);
                if (generation != _standbyGeneration) return;
                try { await deck.OpenAsync(stream, track, 0, CancellationToken.None); break; }
                catch (Exception e) when (!fresh && generation == _standbyGeneration && Refused(stream, e)) { }
            }
            if (generation != _standbyGeneration) return;
            (_standby, _standbyReady) = (track, true);
        }
        catch (Exception e)
        {
            if (generation != _standbyGeneration) return;
            Log.Info($"engine: couldn't open the next song early ({e.GetType().Name})");
            DropStandby();
            _standbyRetry = DateTime.UtcNow.AddSeconds(15);
        }
    }

    private void ForgetStandby()
    {
        _standbyGeneration++;
        (_standby, _standbyWanted, _standbyReady) = (null, null, false);
    }

    private void DropStandby()
    {
        var had = _standbyWanted is not null;
        ForgetStandby();
        if (had && _fade is null) Other.Clear();
    }

    /// <summary>The next song starts on the other player, over this one's last seconds or right where it ended.</summary>
    private void TakeOver(double fade)
    {
        _active = 1 - _active;
        _track = _standby;
        _handedOff = _track!.Id;
        _next = null;
        ForgetStandby();
        Duration = Active.Length ?? _track.Duration;
        Active.Player.Volume = LevelOf(Active, fade > 0 ? 0 : 1);
        Active.Player.PlayWhenReady = true;
        if (fade > 0)
        {
            _fade = (DateTime.UtcNow, fade);
            _fader.Start();
        }
        else Other.Clear();
        Raise(PlaybackEvent.Finished.Instance);
    }

    private void FadeStep()
    {
        if (_fade is not { } fade) { _fader.Stop(); return; }
        var p = (DateTime.UtcNow - fade.Start).TotalSeconds / fade.Seconds;
        if (p >= 1) { EndFade(); return; }
        var (incoming, outgoing) = CrossfadeCurve.Smooth.Gains(p);
        Active.Player.Volume = LevelOf(Active, incoming);
        Other.Player.Volume = LevelOf(Other, outgoing);
    }

    private void EndFade()
    {
        _fader.Stop();
        if (_fade is null) return;
        _fade = null;
        Other.Clear();
        Level();
    }

    // MARK: What the players say

    private void StateChanged(Deck deck, int state)
    {
        if (deck != Active || !_opened) return;
        if (state == Ended)
        {
            _ticker.Stop();
            if (Duration is { } length) Raise(new PlaybackEvent.Time(length, length));
            if (_standbyReady && _standby?.Id == _next?.Id && _next is not null)
            {
                TakeOver(0);
                _ticker.Start();
            }
            else Raise(PlaybackEvent.Finished.Instance);
        }
        else if (_wants) Raise(new PlaybackEvent.StateChanged(state == Buffering ? PlaybackState.Buffering : PlaybackState.Playing));
    }

    private async void Failed(Deck deck, PlaybackException? error)
    {
        var message = error?.ErrorCodeName ?? "unknown";
        if (deck != Active) { DropStandby(); _standbyRetry = DateTime.UtcNow.AddSeconds(15); return; }
        if (!_opened || _track is not { } track) return;
        Log.Info($"engine: {message} {error?.Cause?.Message}");
        var at = deck.Seconds;
        var network = error?.ErrorCode is 2001 or 2002;
        // Once a while: the same song again with a new link, from where it stopped.
        if (_recovered is not { } last || last.Id != track.Id || (DateTime.UtcNow - last.At).TotalSeconds > 30)
        {
            _recovered = (track.Id, DateTime.UtcNow);
            var wanted = _wants;
            Raise(new PlaybackEvent.StateChanged(PlaybackState.Buffering));
            try { await LoadAsync(track, at, wanted, true, CancellationToken.None); return; }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { (message, network) = (e.Message, e is ProviderException { Kind: ProviderErrorKind.Network } or HttpRequestException { StatusCode: null }); }
        }
        _ticker.Stop();
        _opened = false;
        Raise(new PlaybackEvent.Failed(message, network));
    }

    private void Raise(PlaybackEvent e) => OnEvent?.Invoke(e);

    /// <summary>One player and the song on it.</summary>
    private sealed class Deck
    {
        private readonly Context _context;
        private TaskCompletionSource? _opening;
        private HttpRangeStream? _stream;

        public Deck(ExoEngine engine, Context context)
        {
            _context = context;
            using var attributes = new AudioAttributes.Builder().SetUsage(1)!.SetContentType(2)!.Build(); // media, music
            // Focus is the app's, not each player's: two of them play during a crossfade.
            Player = new ExoPlayerBuilder(context).SetAudioAttributes(attributes, false)!.SetWakeMode(2)!.Build()!;
            Player.AddListener(new Listener(
                state =>
                {
                    if (state == Ready) _opening?.TrySetResult();
                    engine.StateChanged(this, state);
                },
                error =>
                {
                    if (_opening is { Task.IsCompleted: false } opening) opening.TrySetException(ProviderException.Unplayable(error?.ErrorCodeName ?? "?"));
                    else engine.Failed(this, error);
                }));
        }

        public IExoPlayer Player { get; }
        public double? LoudnessDb { get; private set; }
        public PlayableStream? Stream { get; private set; }
        public double Seconds => Player.CurrentPosition / 1000.0;
        public double? Length { get; private set; }

        /// <summary>Puts the song on and waits until it could play. Asks the server itself first, so a link it refuses
        /// is known by its answer.</summary>
        public async Task OpenAsync(PlayableStream stream, Track track, double startAt, CancellationToken ct)
        {
            Clear();
            var uri = Android.Net.Uri.Parse(stream.Url.AbsoluteUri)!;
            IMediaSource source;
            if (stream.Url.IsFile)
                source = new ProgressiveMediaSource.Factory(new DefaultDataSource.Factory(_context)).CreateMediaSource(MediaItem.FromUri(uri)!)!;
            else if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true)
            {
                var http = new DefaultHttpDataSource.Factory();
                http.SetDefaultRequestProperties(stream.HttpHeaders.ToDictionary());
                if (stream.HttpHeaders.FirstOrDefault(h => h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)).Value is { } agent) http.SetUserAgent(agent);
                using var item = new MediaItem.Builder().SetUri(uri)!.SetMimeType("application/x-mpegURL")!.Build();
                source = new DefaultMediaSourceFactory(http).CreateMediaSource(item)!;
            }
            else
            {
                _stream = await HttpRangeStream.OpenAsync(stream.Url, stream.HttpHeaders, ct);
                ct.ThrowIfCancellationRequested();
                source = new ProgressiveMediaSource.Factory(new StreamSource.Factory(_stream, uri)).CreateMediaSource(MediaItem.FromUri(uri)!)!;
            }
            var opening = _opening = new TaskCompletionSource();
            (LoudnessDb, Stream) = (stream.LoudnessDb, stream);
            Player.Volume = 0;
            Player.PlayWhenReady = false;
            if (startAt > 0) Player.SetMediaSource(source, (long)(startAt * 1000));
            else Player.SetMediaSource(source);
            Player.Prepare();
            using (ct.Register(() => opening.TrySetCanceled(ct))) await opening.Task;
            Length = Player.Duration > 0 ? Player.Duration / 1000.0 : stream.Duration ?? track.Duration;
        }

        public void Clear()
        {
            _opening?.TrySetCanceled();
            _opening = null;
            Player.PlayWhenReady = false;
            Player.Stop();
            Player.ClearMediaItems();
            _stream?.Dispose();
            _stream = null;
            (Length, LoudnessDb) = (null, null);
        }
    }

    private sealed class Listener(Action<int> state, Action<PlaybackException?> failed) : Java.Lang.Object, IPlayerListener
    {
        public void OnPlaybackStateChanged(int playbackState) => state(playbackState);
        public void OnPlayerError(PlaybackException? error) => failed(error);
    }
}
