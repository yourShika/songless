using Android.Content;
using Android.Runtime;
using AndroidX.Media3.Common;
using AndroidX.Media3.DataSource;
using AndroidX.Media3.ExoPlayer;
using AndroidX.Media3.ExoPlayer.Source;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using MediaItem = AndroidX.Media3.Common.MediaItem;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

/// <summary><see cref="IPlaybackEngine"/> on two ExoPlayers that take turns, as the Windows app's MediaPlaybackEngine
/// does: the next song opens on the other one before this one ends, so it starts without a gap, fades in over it, or
/// (Flow) comes in on the beat. The controller's load of the next song then adopts what already plays. Everything on the
/// UI thread, where ExoPlayer lives too; the sound itself is <see cref="SongSound"/>'s, on ExoPlayer's threads.</summary>
public sealed partial class ExoEngine : IMixingEngine, IDurationReportingEngine, IPrepareReportingEngine
{
    private const int Ready = 3, Buffering = 2, Ended = 4; // Player.STATE_*

    private readonly Context _context;
    private readonly IStreamResolver _resolver;
    private readonly Deck[] _decks = new Deck[2];
    private readonly DispatcherTimer _ticker, _fader, _flowTimer;
    private int _active, _generation, _standbyGeneration;
    private Track? _track, _next, _standby, _standbyWanted;
    private bool _opened, _wants, _ended, _standbyReady;
    /// <summary><see cref="_next"/> is the playing song again because of Repeat One (<see cref="PrepareNext(Track?, bool)"/>),
    /// not a next queue entry that happens to be the same song.</summary>
    private bool _nextRepeats;
    private string? _handedOff;
    /// <summary>What took over was Repeat One's song itself (<see cref="_nextRepeats"/> at the handoff), a copy of the one that
    /// ended: <see cref="DropRepeat"/> stops only that.</summary>
    private bool _handedOffItself;
    private double? _pendingSeek;
    private DateTime _standbyRetry;
    private (string Id, DateTime At)? _recovered;
    private Fade? _fade;
    private float _volume = 1;
    private bool _normalize;
    private SilenceInfo? _silence;

    public ExoEngine(Context context, IStreamResolver resolver)
    {
        (_context, _resolver) = (context, resolver);
        for (var i = 0; i < 2; i++) _decks[i] = new Deck(this, context);
        _ticker = Timer(250, Tick);
        _fader = Timer(33, FadeStep);
        _flowTimer = Timer(33, FlowStep);
    }

    private static DispatcherTimer Timer(int ms, Action step)
    {
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Normal, (_, _) => step());
        timer.Stop();
        return timer;
    }

    private Deck Active => _decks[_active];
    private Deck Other => _decks[1 - _active];

    public Action<PlaybackEvent>? OnEvent { get; set; }
    public Action<string, double>? OnDurationResolved { get; set; }
    public Action<string, Exception>? OnPrepareFailed { get; set; }
    /// <summary>Repeat One hands the playing song in as the next one: with a crossfade or Flow it comes in again like a next
    /// song, on the other player (<see cref="IntoItself"/>).</summary>
    public bool PreparesItself => true;
    public string? HandedOffTrackId => _handedOff;
    public double CrossfadeDuration { get; set; }
    public string? OutputDeviceId { get; set; }
    public double? Duration { get; private set; }
    public double CurrentTime => _opened ? Active.Seconds : _pendingSeek ?? 0;
    public bool NormalizationEnabled { get => _normalize; set { _normalize = value; Level(); } }
    public float Volume { get => _volume; set { _volume = Math.Clamp(value, 0, 1); Level(); } }

    /// <summary>As the listener set it; in sync with other devices every song plays plain.</summary>
    public CrossfadeStyle Style { get => _inTime ? Plain : _style; set => _style = value; }
    private static readonly CrossfadeStyle Plain = new();
    private CrossfadeStyle _style = new();
    public SilenceMeter? Silence { get; set; }

    private void Level()
    {
        // A crossfade by place has its volumes in the sound: the players stay at the song's level.
        if (_fade is null || _fade.ByPlace is not null) Active.Player.Volume = LevelOf(Active);
        if (_fade?.ByPlace is not null) Other.Player.Volume = LevelOf(Other);
        if (_flowRun is { Begun: true } run) run.A.Player.Volume = LevelOf(run.A);
    }

    /// <summary>How much louder the next song's player is than this one's (<see cref="FlowListener"/>). Flow Classic listens
    /// without it, as ever.</summary>
    private double Balance(Deck a, Deck b, FlowPlan plan) => plan.Score is null ? 1 : (double)LevelOf(b) / LevelOf(a);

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
        _timed?.Cancel();
        EndFade();
        AbortFlow();
        if (_track?.Id != track.Id) _repeatPlan.Clear();
        (_opened, _wants, _ended, _pendingSeek, _track, _pastOwnEnd) = (false, autoplay, false, null, track, false);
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
        Duration = Active.Length ?? track.Duration;
        Lasts(Active);
        _silence = Style.SkipSilence ? Silence?.Cached(AudioOf(track)) : null;
        if (_pendingSeek is { } moved) startAt = moved;
        // From its start: from where the listener lets it start, or from its first sound.
        else if (startAt <= 0 && !_inTime) startAt = OwnStart(track, Duration) ?? _silence?.IntroSkip ?? 0;
        _pendingSeek = null;
        ApplyTempo(Active, track);
        if (Math.Abs(Active.Seconds - startAt) > 0.05) Active.SeekTo(startAt);
        _opened = true;
        NoteOwnEnd(startAt);
        if (Style.SkipSilence && _silence is null) LateSilence(track, generation, startAt);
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
        !stream.IsLocal && e is HttpRequestException { StatusCode: not null } or ProviderException;

    /// <summary>What ExoPlayer couldn't do, as the kind of failure it is (<see cref="OpenMusic.Core.Support.LoadFailures"/>):
    /// only a file it can't read, or whose format the phone can't play, stays that way. The connection, a server's refusal
    /// and a decoder that was busy are about this moment.</summary>
    private static ProviderException Broke(PlaybackException? error)
    {
        var name = error?.ErrorCodeName ?? "?";
        return error?.ErrorCode switch
        {
            2001 or 2002 => ProviderException.Network(name),
            2004 => ProviderException.Server(0, name),
            >= 3000 and < 4000 or 4004 or 4005 or >= 6000 and < 7000 => ProviderException.Unplayable(name),
            _ => ProviderException.Decoding(name),
        };
    }

    // MARK: Transport

    public void Play()
    {
        var resuming = !_wants;
        _wants = true;
        // While loading only the wish changes; the load starts it.
        if (!_opened) return;
        _ended = false;
        if (_fade is { Outgoing: false } ramp)
        {
            // Play during a pause's fade: back up from where the volume is.
            var from = ramp.Gain;
            _fade = null;
            if (Style.FadeOnPause) Ramp(from, 1, 0.4, null);
            else Level();
        }
        else if (Style.FadeOnPause && resuming && _fade is null)
        {
            Active.Player.Volume = 0;
            Ramp(0, 1, 0.4, null);
        }
        // Played on before the pause's fade was over: it never stood, so nothing hid the way back to its own tempo.
        var stillBent = resuming && Active.Player.PlayWhenReady && HeardRate is not null && _flowRun is null;
        Active.Player.PlayWhenReady = true;
        _ticker.Start();
        Raise(new PlaybackEvent.StateChanged(PlaybackState.Playing));
        if (stillBent && _track is { } song)
        {
            _tempoFailed = 0;
            KeepTempo(Active, song, "played on within the pause's fade");
        }
        // It ended while paused (StateChanged): on with the next one now.
        if (Active.Player.PlaybackState == Ended) Over();
    }

    public void Pause()
    {
        _timed?.Cancel();
        _wants = false;
        if (!_opened) return;
        // A crossfade or transition ends now: the song leaving stops, the new one stays.
        if (_fade is { Outgoing: true }) EndFade(cut: true);
        var fades = Style.FadeOnPause && Active.Player.PlayWhenReady;
        StopFlowForTransport(fades);
        _ticker.Stop();
        Raise(new PlaybackEvent.Time(CurrentTime, Duration));
        Raise(new PlaybackEvent.StateChanged(PlaybackState.Paused));
        if (fades)
        {
            var deck = Active;
            Ramp(_fade is { Outgoing: false } now ? now.Gain : 1, 0, 0.3, () =>
            {
                if (deck != Active || _wants) return;
                deck.Player.PlayWhenReady = false;
                if (_opened) ApplyTempo(deck, _track);
            });
            return;
        }
        EndFade();
        Active.Player.PlayWhenReady = false;
    }

    public void Stop()
    {
        _timed?.Cancel();
        _generation++;
        (_handedOff, _track, _opened, _wants, _ended) = (null, null, false, false, false);
        EndFade();
        AbortFlow();
        DropStandby();
        _repeatPlan.Clear();
        _ticker.Stop();
        Active.Clear();
        Raise(new PlaybackEvent.StateChanged(PlaybackState.Idle));
    }

    /// <summary>Repeat One went into the song's own start by itself and the copy ended again at once
    /// (<see cref="RepeatTransition.EndedAtOnce"/>): the controller moves on, so the copy stops, as the song had stopped at its
    /// end, and nothing waits to be adopted (a next entry of the same song loads afresh).</summary>
    public void DropRepeat()
    {
        if (!_handedOffItself || _handedOff is not { } handed || _track is not { } song || song.Id != handed) return;
        Log.Info($"flow: {song.Title} (repeat) ended again at once: its copy stops, the next song follows");
        (_handedOff, _handedOffItself) = (null, false);
        _timed?.Cancel();
        _generation++;
        // A crossfade or Flow into it ends here (the song that ended goes), then the copy itself.
        EndFade();
        AbortFlow();
        (_track, _opened, _ended) = (null, false, false);
        _ticker.Stop();
        Active.Clear();
    }

    public void Seek(double seconds)
    {
        seconds = Math.Max(0, seconds);
        // Somewhere else in the song (or at its start again without a handover): what was missed before counts no more.
        (_flowEarliest, _flowRetries, _fadeSet) = (null, 0, null);
        if (!_opened) { _pendingSeek = seconds; return; }
        _ended = false;
        NoteOwnEnd(seconds);
        if (_fade is { Outgoing: true }) EndFade();
        StopFlowForTransport();
        Active.SeekTo(seconds);
        Raise(new PlaybackEvent.Time(seconds, Duration));
        ShowPlanInPause();
    }

    // MARK: The next song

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
            MeasurePlaces([]);
            if (_flowRun is null) FlowMarker.Mark = null;
            DropStandby();
            _openFailed = false;
        }
        _next = track;
        (_standbyRetry, _cannotPlay) = (default, false);
        ShowPlanInPause();
        // Measured ahead, so it starts at its first sound.
        if (track is not null && Style.SkipSilence) _ = Silence?.InfoAsync(track);
        // Sound Check: a SoundCloud song or a file says nothing of its loudness, so it is measured ahead (with Flow's pieces).
        if (track is { Provider: ProviderId.SoundCloud or ProviderId.Local } && _normalize && Beats?.Loudness(track) is null) _ = Beats?.InfoAsync(track, loudness: true);
    }

    /// <summary>The song ends at the end set for it, or where its long quiet ending starts.</summary>
    private double EndOf(double length) => SetEnd(length) ?? (Style.SkipSilence && _silence is { } silence ? silence.EndTime(length) ?? length : length);

    private void Tick()
    {
        if (!_opened || !_wants) return;
        var now = CurrentTime;
        if (LoopEnd is { } pass && Duration > pass) Duration = pass;
        Raise(new PlaybackEvent.Time(now, Duration));
        if (Duration is not { } length || _track is not { } current) return;
        var end = EndOf(length);
        if ((end < length - 0.3 || LoopEnd is not null) && now >= end && !_ended && _fade is not { Outgoing: true } && _flowRun is null)
        {
            Active.Player.PlayWhenReady = false;
            Over();
            return;
        }
        if (_next is not { } next)
        {
            if (_flowRun is null) FlowMarker.Mark = null;
            return;
        }
        // In seconds of listening.
        var rate = PaceOf(Active, current);
        var left = (end - now) / rate;
        EndOnTime(left);
        if (_nextRepeats && !IntoItself(current))
        {
            // Repeat One without a transition: the song starts over at its end (the controller's seek), as always. A copy
            // opened for a transition turned off since is let go (it would wait on the other player for nothing).
            if (_flowRun is null)
            {
                FlowMarker.Mark = null;
                if (_fade is not { Outgoing: true } && _standbyWanted is not null) DropStandby();
            }
            return;
        }
        if (InTime)
        {
            // Open early too, but started with the other devices.
            OpenStandbyIfDue(next, left, 30);
            return;
        }
        if (FlowTransition(current, next, _nextRepeats) is { } choice)
        {
            FlowTick(current, next, choice, end, left);
            return;
        }
        if (_flowRun is null) FlowMarker.Mark = null;
        OpenStandbyIfDue(next, left, OpenLead(Math.Max(30, CrossfadeDuration + 10)));
        if (left <= CrossfadeDuration && _fade is null && StandbyIs(next) && Style.Blends(current, next, CrossfadeDuration, (end - (OwnStart(current, length) ?? 0)) / rate, AlbumInOrder?.Invoke() == true, _nextRepeats))
            TakeOver(Math.Max(0.5, left));
    }

    private bool StandbyIs(Track track) => _standbyReady && _standby?.Id == track.Id;

    /// <summary>The last try to open <see cref="_next"/> failed; for good (<see cref="_cannotPlay"/>), nothing is planned for it
    /// and it isn't tried again until the controller says what comes instead.</summary>
    private bool _openFailed, _cannotPlay;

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

    private void OpenStandbyIfDue(Track next, double left, double lead)
    {
        if (left <= lead && _standbyWanted?.Id != next.Id && _fade is not { Outgoing: true } && _flowRun is null && _tempoReturn is null && _tempoAgain is null && !_cannotPlay && DateTime.UtcNow >= _standbyRetry) OpenStandby(next);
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
                PlayableStream stream;
                // In the background: it never takes the one try YouTube gets during a pause.
                using (YouTubeBotCheck.Background()) stream = await _resolver.ResolveStreamAsync(track, fresh, CancellationToken.None);
                if (generation != _standbyGeneration) return;
                if (stream.Duration is { } known) OnDurationResolved?.Invoke(track.Id, known);
                try { await deck.OpenAsync(stream, track, 0, CancellationToken.None); break; }
                catch (Exception e) when (!fresh && generation == _standbyGeneration && Refused(stream, e)) { }
            }
            if (generation != _standbyGeneration) return;
            (_standby, _standbyReady, _openFailed) = (track, true, false);
            Lasts(deck);
            CueStandby();
            MeasureForFlow(track, NextAudioOf(track), isOpen: true);
            ShowPlanInPause();
        }
        catch (Exception e)
        {
            if (generation != _standbyGeneration) return;
            StandbyFailed(track, e);
        }
    }

    /// <summary>The next song didn't open, or broke off while it waited: its transition is off, and the controller hears of it
    /// while this song still plays. What may be better in a moment is tried again.</summary>
    private void StandbyFailed(Track track, Exception why)
    {
        DropStandby();
        if (_next?.Id != track.Id) return;
        (_openFailed, _cannotPlay) = (true, OpenMusic.Core.Support.LoadFailures.IsFinal(why));
        _standbyRetry = DateTime.UtcNow.AddSeconds(15);
        Log.Info($"engine: couldn't open the next song early ({why.GetType().Name}{(_cannotPlay ? ", it can't play" : "")})");
        if (_flowRun is null)
        {
            (_flowPlan, _flowPlanReady) = (null, false);
            FlowMarker.Mark = null;
        }
        // Not from inside a tick that goes on with this song: the controller may prepare another one at once.
        Dispatcher.UIThread.Post(() => { if (_next?.Id == track.Id) OnPrepareFailed?.Invoke(track.Id, why); });
    }

    private void ForgetStandby()
    {
        _standbyGeneration++;
        (_standby, _standbyWanted, _standbyReady) = (null, null, false);
    }

    private void DropStandby()
    {
        CancelFlowStart();
        var had = _standbyWanted is not null;
        ForgetStandby();
        if (had && _fade is not { Outgoing: true } && _flowRun is null) Other.Clear();
    }

    /// <summary>The song opened early becomes the one that plays, on its player.</summary>
    private void TakeStandby()
    {
        _active = 1 - _active;
        _handedOffItself = _nextRepeats;
        if (!NextIsItself) _repeatPlan.Clear();
        _track = _next ?? _standby;
        _handedOff = _track!.Id;
        _next = null;
        _nextRepeats = false;
        ForgetStandby();
        (_ended, _pastOwnEnd) = (false, false);
        Duration = Active.Length ?? _track.Duration;
        _silence = Style.SkipSilence ? Silence?.Cached(AudioOf(_track)) : null;
    }

    /// <summary>The next song starts on the other player, over this one's last seconds or right where it ended.</summary>
    private void TakeOver(double seconds)
    {
        CancelFlowStart();
        CueStandby();
        var (from, repeats) = (_track, _nextRepeats);
        TakeStandby();
        Log.Info(FormattableString.Invariant($"engine: {(seconds > 0 ? $"crossfade {seconds:F1} s" : "handed over")}, {PairTitles(from, _track, repeats)}"));
        Active.Player.Volume = LevelOf(Active, seconds > 0 ? 0 : 1);
        if (seconds > 0)
        {
            // By the place in each song: the volumes in their sound, not by this app's timer.
            var curve = Style.Curve;
            StartFade(FadeByPlace(Other, Active, seconds, PaceOf(Other, from), RateOf(_track), p =>
            {
                var (incoming, outgoing) = curve.Gains(p);
                return (new FlowFX { Gain = (float)outgoing }, new FlowFX { Gain = (float)incoming });
            }, waits: false));
        }
        Active.Player.PlayWhenReady = true;
        if (seconds <= 0) Other.Clear();
        _ticker.Start();
        Raise(PlaybackEvent.Finished.Instance);
    }

    // MARK: Fades

    /// <summary>A crossfade (the song leaving is on the other player), or one song's volume going from one level to
    /// another.</summary>
    private sealed class Fade
    {
        public DateTime Start = DateTime.UtcNow;
        public double Seconds, From, To = 1;
        public bool Outgoing, Filters;
        /// <summary>The new song's place when it was started: the old one stays up until it moves.</summary>
        public double? WaitsFrom;
        public Action? Done;
        /// <summary>A crossfade worked out by the place in each song, inside their sound (not by this timer): where the
        /// leaving song begins to go (its place; until then it stays up), and where it is gone.</summary>
        public Leaving? ByPlace;
        public double Started => (DateTime.UtcNow - Start).TotalSeconds;
        public double Part => Math.Clamp((DateTime.UtcNow - Start).TotalSeconds / Seconds, 0, 1);
        public double Gain => From + (To - From) * Part;
    }

    private void StartFade(Fade fade)
    {
        _fade = fade;
        _fader.Start();
    }

    private void Ramp(double from, double to, double seconds, Action? done) => StartFade(new Fade { From = from, To = to, Seconds = seconds, Done = done });

    /// <summary>Where the song that leaves in a crossfade by place begins to go and is gone (its places, read by its
    /// sound on the audio thread).</summary>
    private sealed class Leaving
    {
        private double _from = double.PositiveInfinity;
        public double From { get => Volatile.Read(ref _from); set => Volatile.Write(ref _from, value); }
        public double Length;
        public double Part(double at) => Math.Clamp((at - From) / Length, 0, 1);
    }

    /// <summary>A crossfade into the song on the other player, worked out by the place in each song: the volumes (and
    /// for the soft Next its filters) are in the sound, where they keep to the song whatever the app is busy with.
    /// <paramref name="curve"/>: both gains over 0…1.</summary>
    private Fade FadeByPlace(Deck leaves, Deck comes, double seconds, double rateLeaves, double rateComes, Func<double, (FlowFX A, FlowFX B)> curve, bool waits)
    {
        var leaving = new Leaving { Length = seconds * rateLeaves };
        var from = comes.Seconds;
        leaves.Sound.Mix = at => curve(leaving.Part(at)).A;
        comes.Sound.Mix = at => curve(Math.Clamp((at - from) / (seconds * rateComes), 0, 1)).B;
        (leaves.Player.Volume, comes.Player.Volume) = (LevelOf(leaves), LevelOf(comes));
        // Not waiting for the new one's first sound: the leaving one goes from what it is working out now.
        if (!waits) leaving.From = leaves.Sound.Position;
        return new Fade { Seconds = seconds, Outgoing = true, ByPlace = leaving, WaitsFrom = waits ? from : null };
    }

    private void FadeStep()
    {
        if (_fade is not { } fade) { _fader.Stop(); return; }
        if (fade is { Outgoing: true, ByPlace: { } leaving })
        {
            if (fade.WaitsFrom is { } waits)
            {
                if (Active.Seconds <= waits + 0.01 && fade.Started < MaxBlendWait) return;
                // The new one is heard: the leaving one goes from what its sound works out now.
                (fade.WaitsFrom, fade.Start) = (null, DateTime.UtcNow);
                leaving.From = Other.Sound.Position;
            }
            // Over once it is heard to be gone (its sound works ahead of what is heard).
            if (Other.Seconds >= leaving.From + leaving.Length || !Other.IsPlaying || fade.Started > fade.Seconds + 3) EndFade();
            return;
        }
        if (fade.Outgoing)
        {
            if (fade.WaitsFrom is { } from)
            {
                if (Active.Seconds <= from + 0.01 && (DateTime.UtcNow - fade.Start).TotalSeconds < MaxBlendWait) return;
                (fade.WaitsFrom, fade.Start) = (null, DateTime.UtcNow);
            }
            var (incoming, outgoing) = fade.Filters ? (TransitionMix.SoftNext(fade.Part).B.Gain, TransitionMix.SoftNext(fade.Part).A.Gain) : Style.Curve.Gains(fade.Part);
            Active.Player.Volume = LevelOf(Active, incoming);
            Other.Player.Volume = LevelOf(Other, outgoing);
        }
        else Active.Player.Volume = LevelOf(Active, fade.Gain);
        if (fade.Part >= 1) EndFade();
    }

    /// <summary>The fade is over, or cut short: where it should end. <paramref name="cut"/>: by a pause or a move, when a
    /// crossfade by place has been worked out ahead into the new song (quieter, thinner): taken back with a jump in
    /// place, which the pause hides.</summary>
    private void EndFade(bool cut = false)
    {
        _fader.Stop();
        if (_fade is not { } fade) return;
        _fade = null;
        if (fade.Outgoing)
        {
            Other.Clear();
            var heard = Active.Seconds;
            if (cut && fade.ByPlace is not null && _opened)
            {
                Active.Sound.LetGo(heard);
                Active.SeekTo(heard);
            }
            else Active.Sound.Mix = null;
        }
        fade.Done?.Invoke();
        Level();
    }

    // MARK: What the players say

    /// <summary>The song is over: the next one, if it is open, or the controller's turn.</summary>
    private void Over()
    {
        if (_ended) return;
        _ended = true;
        _ticker.Stop();
        if (Duration is { } length) Raise(new PlaybackEvent.Time(length, length));
        if (!InTime && _next is { } next && StandbyIs(next) && !(_nextRepeats && _track is { } ending && !IntoItself(ending)))
            TakeOver(0);
        // Nothing open (or Repeat One's song with its transition turned off since it opened): the controller's turn.
        else Raise(PlaybackEvent.Finished.Instance);
    }

    private void StateChanged(Deck deck, int state)
    {
        if (deck != Active || !_opened) return;
        // Paused is paused: a song that ends in the pause's fade (or was moved to its end) goes into the next one with Play.
        if (state == Ended && !_wants) return;
        if (state == Ended) Over();
        else if (_wants) Raise(new PlaybackEvent.StateChanged(state == Buffering ? PlaybackState.Buffering : PlaybackState.Playing));
    }

    private async void Failed(Deck deck, PlaybackException? error)
    {
        var message = error?.ErrorCodeName ?? "unknown";
        // The editor's preview: its own song just stops.
        if (!_decks.Contains(deck)) return;
        if (deck != Active)
        {
            if (_tempoReturn is { } back && back.Fresh == deck)
            {
                CancelTempoReturn(apply: false);
                if (_track is { } song) KeepTempo(Active, song, "the second player broke off");
            }
            else if (_flowRun is { Begun: true }) FinishFlow("the last song broke off");
            else if (_fade is { Outgoing: true }) EndFade();
            else if (_standbyWanted is { } waiting) StandbyFailed(waiting, Broke(error));
            return;
        }
        if (!_opened || _track is not { } track) return;
        // Of the listener's own file only the kind of the error: its text has the file's address.
        Log.Info($"engine: {message} {(track.IsOwn ? error?.Cause?.GetType().Name : error?.Cause?.Message)}");
        var at = deck.Seconds;
        var network = error?.ErrorCode is 2001 or 2002;
        // Once a while: the same song again with a new link, from where it stopped.
        if (_recovered is not { } last || last.Id != track.Id || (DateTime.UtcNow - last.At).TotalSeconds > 30)
        {
            _recovered = (track.Id, DateTime.UtcNow);
            var wanted = _wants;
            // Paused, it only gets its new link: nothing plays (or shows as playing) meanwhile.
            if (wanted) Raise(new PlaybackEvent.StateChanged(PlaybackState.Buffering));
            try { await LoadAsync(track, at, wanted, true, CancellationToken.None); return; }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { (message, network) = (e.Message, OpenMusic.Core.Support.NetworkErrors.Is(e)); }
        }
        _ticker.Stop();
        _opened = false;
        Raise(new PlaybackEvent.Failed(message, network));
    }

    private void Raise(PlaybackEvent e) => OnEvent?.Invoke(e);

#if DEMO
    /// <summary>Both players for a test: where each song is, how much of it is on its way out, its tempo and volume.</summary>
    public string Probe() => string.Join(" | ", _decks.Select(d => FormattableString.Invariant(
        $"{(d == Active ? "*" : " ")}{d.Seconds:F3} s, {(d.Sound.Position - d.Seconds) * 1000,4:F0} ms ahead, ×{d.Rate:F3}, pitch {d.Pitch:F3}, vol {d.Player.Volume:F2}{(d.IsPlaying ? "" : " still")}")));
#endif

    /// <summary>One player and the song on it.</summary>
    /// <summary>How loud the song is: as its service says, else as measured here with Flow's pieces (a SoundCloud song).
    /// Not known yet with Sound Check on: measured now, for its next play.</summary>
    private double? LoudnessOf(Track track, PlayableStream stream)
    {
        if (stream.LoudnessDb is { } said) return said;
        var audio = stream.AudioId ?? track.Id;
        if (Beats?.Loudness(audio) is { } measured) return measured;
        // A download has it with it; a file of the listener's is measured like a stream.
        if (_normalize && (!stream.IsLocal || track.IsOwn)) _ = Beats?.InfoAsync(track, loudness: true, audioId: audio);
        return null;
    }

    private sealed class Deck
    {
        private readonly Context _context;
        private readonly ExoEngine _engine;
        private TaskCompletionSource? _opening;
        private HttpRangeStream? _stream;

        public Deck(ExoEngine engine, Context context)
        {
            (_context, _engine) = (context, engine);
            using var attributes = new AudioAttributes.Builder().SetUsage(1)!.SetContentType(2)!.Build(); // media, music
            // Focus is the app's, not each player's: two of them play during a crossfade.
            Player = new ExoPlayerBuilder(context).SetRenderersFactory(new SoundRenderers(context, Sound))!.SetAudioAttributes(attributes, false)!.SetWakeMode(2)!
                // Else it wakes up, and tells its place, four times a second only: far too coarse to meet on a beat.
                .ExperimentalSetDynamicSchedulingEnabled(false)!.Build()!;
            Player.AddListener(new Listener(
                state =>
                {
                    if (state == Ready) _opening?.TrySetResult();
                    engine.StateChanged(this, state);
                },
                error =>
                {
                    if (_opening is { Task.IsCompleted: false } opening) opening.TrySetException(Broke(error));
                    else engine.Failed(this, error);
                }));
        }

        public IExoPlayer Player { get; }
        public double? LoudnessDb { get; set; }
        public PlayableStream? Stream { get; private set; }
        /// <summary>The song that is open, and whose recording it plays; null after <see cref="Clear"/>.</summary>
        public string? SongId { get; private set; }
        public string? AudioId { get; private set; }
        public SongSound Sound { get; } = new();
        public bool IsPlaying => Player.IsPlaying;

        /// <summary>Silence put before the song counts for ExoPlayer too, until the song is sent elsewhere or its tempo
        /// changes: this much (s).</summary>
        private double _ahead;
        private double _lastRaw, _from;

        /// <summary>What ExoPlayer counts, that silence included.</summary>
        public double Raw => Player.CurrentPosition / 1000.0;

        /// <summary>Where the song is.</summary>
        public double Seconds
        {
            get
            {
                var raw = Raw;
                if (_ahead == 0) return raw;
                // From a new tempo on ExoPlayer counts by the song again.
                if (raw < _lastRaw - _ahead / 2)
                {
                    _ahead = 0;
                    return raw;
                }
                _lastRaw = raw;
                return Math.Max(_from, raw - _ahead);
            }
        }

        public void SeekTo(double seconds)
        {
            // (A start that was called off at once may have left its silence.)
            Sound.Disarm();
            Go(seconds);
        }

        private void Go(double seconds)
        {
            (_ahead, _lastRaw, _from) = (0, 0, seconds);
            Jump(seconds);
        }

        private void Jump(double seconds)
        {
            // Inside what is loaded it plays on in the same count, else it lands anew.
            if (seconds < Raw || seconds > Player.BufferedPosition / 1000.0) _jumped = seconds;
            Off = OffAfter(_jumped);
            Player.SeekTo((long)Math.Round(seconds * 1000));
        }

        private Mp3Header? _mp3;
        private double? _jumped;
        /// <summary>What the encoder put before the song (s), as far as the file says so: dropped at the song's start, but not
        /// after a jump. The song is that much late then.</summary>
        private double _lead;
        /// <summary>How far on the song is against <see cref="Seconds"/> (s): a few hundredths, and other ones from the start
        /// than after a jump. Counts where two songs or two devices meet.</summary>
        public double Off { get; private set; }
        /// <summary>And how far it will be once it was sent to <paramref name="seconds"/> behind silence.</summary>
        public double OffAt(double seconds) => OffAfter(seconds);
        private double OffAfter(double? jump) => _mp3 is { } mp3 ? mp3.AfterJump(jump) : -_lead;
        /// <summary>An MP3 with a varying bit rate: after a jump it is anywhere within a fifth of a second, so nothing in it can
        /// be met. (ExoPlayer goes by the file's own rough table.)</summary>
        public bool LandsRoughly => _mp3 is { IsVarying: true };
        /// <summary>And it did: sent somewhere since it was opened, not just to its first moments, which it meets.</summary>
        public bool LandedRoughly => LandsRoughly && _jumped > 0.1;

        /// <summary>AAC says it in samples; in Opus' own head it stands at the eleventh byte, in samples of 48 kHz.</summary>
        private static double LeadOf(Format? format)
        {
            if (format is { EncoderDelay: > 0, SampleRate: > 0 }) return (double)format.EncoderDelay / format.SampleRate;
            if (format?.SampleMimeType != Opus) return 0;
            try
            {
                if (format.InitializationData is not { Count: > 0 } data) return 0;
                // By hand: the binding knows no list of byte arrays, taking one out of it throws.
                var list = JNIEnv.FindClass("java/util/List");
                var first = JNIEnv.CallObjectMethod(((IJavaObject)data).Handle, JNIEnv.GetMethodID(list, "get", "(I)Ljava/lang/Object;"), new JValue(0));
                try
                {
                    var head = new byte[JNIEnv.GetArrayLength(first)];
                    JNIEnv.CopyArray(first, head);
                    return head.Length >= 12 ? (head[10] | head[11] << 8) / 48000.0 : 0;
                }
                finally
                {
                    JNIEnv.DeleteLocalRef(first);
                    JNIEnv.DeleteGlobalRef(list);
                }
            }
            catch (Exception error)
            {
                // A few milliseconds; the song plays without them.
                Log.Info($"engine: no lead read from Opus: {error.Message}");
                return 0;
            }
        }
        private const string Opus = "audio/opus";

        /// <summary>To <paramref name="seconds"/>, with silence before it (s of the song's time).</summary>
        public void CueBehindSilence(double seconds, double silence)
        {
            // ExoPlayer doesn't move when it is there already: by a detour, far enough that the silence isn't taken for it.
            if (Math.Abs(Raw - seconds) < 0.1) Jump(seconds < 1 ? seconds + 0.5 : seconds - 0.5);
            Sound.ArmSilence(silence, seconds);
            Go(seconds);
            (_ahead, _lastRaw) = (silence, seconds);
        }

        /// <summary>Another length for that silence. False: too late, it stays as it was.</summary>
        public bool SetSilence(double silence)
        {
            var set = Sound.SetSilence(silence);
            _ahead = Sound.Silence;
            return set;
        }

        private float _rate = 1, _pitch = 1;
        public double Rate => _rate;
        public double Pitch => _pitch;
        /// <summary>The tempo meant for its song when nothing bends it.</summary>
        public SongTempo Own { get; set; } = SongTempo.Normal;
        /// <summary>It goes on at the tempo a transition left it at (<see cref="KeepTempo"/>), until it is given one.</summary>
        public bool KeepsBend { get; set; }

        public void SetTempo(double rate, bool keepPitch = true)
        {
            KeepsBend = false;
            var (wanted, pitch) = ((float)rate, keepPitch ? 1f : (float)rate);
            if (wanted == _rate && pitch == _pitch) return;
            (_rate, _pitch) = (wanted, pitch);
            using var parameters = new PlaybackParameters(wanted, pitch);
            // With silence put before the song, ExoPlayer would stand from here until the song has caught up with it, and
            // count by the song from then on: the place would stand, then lag by that much. A jump in place ends it.
            double? at = _ahead > 0 ? Seconds : null;
            Player.PlaybackParameters = parameters;
            if (at is { } place) SeekTo(place);
        }

        /// <summary>Another tempo without the jump, in the pitch it has: the song sounds on without a gap, but where it is can't
        /// be told any more until it is sent somewhere.</summary>
        public void TurnTo(double rate)
        {
            (_pitch, _rate) = (_pitch == 1 ? 1 : (float)rate, (float)rate);
            using var parameters = new PlaybackParameters(_rate, _pitch);
            Player.PlaybackParameters = parameters;
        }

        /// <summary>Waits until it could play from where it was sent.</summary>
        public async Task ReadyAsync(TimeSpan most)
        {
            var until = DateTime.UtcNow + most;
            while (Player.PlaybackState != Ready && DateTime.UtcNow < until) await Task.Delay(15);
        }
        public double? Length { get; private set; }

        /// <summary>Puts the song on and waits until it could play. Asks the server itself first, so a link it refuses
        /// is known by its answer.</summary>
        public async Task OpenAsync(PlayableStream stream, Track track, double startAt, CancellationToken ct)
        {
            Clear();
            // (an address of Android's goes on exactly as it came: its escapes belong to it)
            var uri = Android.Net.Uri.Parse(stream.Url.Scheme == "content" ? stream.Url.OriginalString : stream.Url.AbsoluteUri)!;
            IMediaSource source;
            SongStart? start = null;
            if (stream.IsLocal)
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
                source = new ProgressiveMediaSource.Factory(new StreamSource.Factory(_stream, uri, start = new SongStart())).CreateMediaSource(MediaItem.FromUri(uri)!)!;
            }
            // There long before the song could play.
            var head = stream.IsLocal ? Task.Run(() => SongStart.Mp3(() => SongAudio.Read(stream.Url)), ct) : null;
            var opening = _opening = new TaskCompletionSource();
            (LoudnessDb, Stream, SongId, AudioId) = (_engine.LoudnessOf(track, stream), stream, track.Id, stream.AudioId ?? track.Id);
            Player.Volume = 0;
            Player.PlayWhenReady = false;
            if (startAt > 0) Player.SetMediaSource(source, (long)(startAt * 1000));
            else Player.SetMediaSource(source);
            Player.Prepare();
            using (ct.Register(() => opening.TrySetCanceled(ct))) await opening.Task;
            Length = Player.Duration > 0 ? Player.Duration / 1000.0 : stream.Duration ?? track.Duration;
            (_mp3, _lead) = (head is null ? start?.Mp3() : await head, LeadOf(Player.AudioFormat));
            _jumped = startAt > 0 ? startAt : null;
            // Opened further on, the player drops as much there as at the start; not in Opus, whose decoder does it.
            Off = startAt <= 0 ? _mp3?.FromStart ?? 0 : _mp3?.OpenedAt(startAt) ?? (Player.AudioFormat?.SampleMimeType == Opus ? -_lead : 0);
            if (OpenMusic.Core.Support.LoopedUploads.Shared.Pass(AudioId) is { } pass && pass < Length) Length = pass;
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
            Sound.Forget();
            (Length, LoudnessDb, SongId, AudioId, _ahead, _lastRaw, _from) = (null, null, null, null, 0, 0, 0);
            (_mp3, _lead, _jumped, Off) = (null, 0, null, 0);
        }
    }

    private sealed class Listener(Action<int> state, Action<PlaybackException?> failed) : Java.Lang.Object, IPlayerListener
    {
        public void OnPlaybackStateChanged(int playbackState) => state(playbackState);
        public void OnPlayerError(PlaybackException? error) => failed(error);
    }
}
