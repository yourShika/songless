using OpenMusic.Core.Support;

namespace OpenMusic.Core;

// The player's part of a song's own tempo, its own start and end, and the soft Next. Port of
// Sources/OpenMusicCore/Playback/SongAdjustments.swift.

public sealed partial class PlayerController
{
    /// <summary>How long the soft Next takes, seconds.</summary>
    public const double SoftNextSeconds = 2;

    private SongRecords<SongTempo> _tempos = new();
    private SongRecords<SongTrim> _trims = new();
    private SongTempo _sessionTempo = SongTempo.Normal;
    private bool _softNext;
    /// <summary>An engine that can't keep to a song's own end (Spotify): the song plays on past it this time.</summary>
    private bool _pastOwnEnd;
    /// <summary>Where such an engine was last sent, and when: it may go on telling the old place for a moment.</summary>
    private (double To, DateTimeOffset At)? _sentTo;
    /// <summary>For how long (s), at most: Spotify is asked where it is every few seconds only.</summary>
    private const double SeekSettles = 8;

    /// <summary>Told after the tempos, or the starts and ends, remembered per song changed: the app saves them.</summary>
    public Action<SongRecords<SongTempo>>? OnTemposChanged { get; set; }
    /// <inheritdoc cref="OnTemposChanged"/>
    public Action<SongRecords<SongTrim>>? OnTrimsChanged { get; set; }

    public SongRecords<SongTempo> Tempos => _tempos;
    public SongRecords<SongTrim> Trims => _trims;

    /// <summary>What was saved, at launch (or after another device changed it).</summary>
    public void SetSongRecords(SongRecords<SongTempo>? tempos, SongRecords<SongTrim>? trims)
    {
        if (tempos is not null) _tempos = tempos;
        if (trims is not null) _trims = trims;
        AdjustmentsChanged();
    }

    private void WireAdjustments(IPlaybackEngine engine)
    {
        if (engine is not ISongAdjustingEngine adjusting) return;
        adjusting.Adjustment = AdjustmentOf;
        adjusting.KeepsNextReady = _softNext;
    }

    private SongAdjustment AdjustmentOf(Track track)
    {
        // Every device plays the song as it is.
        if (_sync is not null) return SongAdjustment.None;
        var key = SongKey.Of(track);
        var tempo = _tempos[key] ?? _sessionTempo;
        var trim = _trims[key];
        return tempo == SongTempo.Normal && trim is null ? SongAdjustment.None : new SongAdjustment(tempo, trim ?? SongTrim.None);
    }

    private ISongAdjustingEngine? AdjustingEngine(Track? track) =>
        track is not null && _providers.TryGetValue(track.Provider, out var provider) ? provider.PlaybackEngine as ISongAdjustingEngine : null;

    private void AdjustmentsChanged()
    {
        foreach (var engine in _providers.Values.Select(p => p.PlaybackEngine).OfType<ISongAdjustingEngine>().Distinct()) engine.AdjustmentsChanged();
        NoteOwnEnd(_currentTime);
        Raise(nameof(Tempo));
        Raise(nameof(Rate));
        FollowHeardRate();
        Raise(nameof(RemembersTempo));
        Raise(nameof(CurrentTrim));
        Notify(PlayerChange.Timing);
    }

    private long Now => _scheduler.Now.ToUnixTimeMilliseconds();

    // MARK: Tempo

    /// <summary>The song playing now can play at another tempo (not on Spotify Connect, where Spotify's own app plays).</summary>
    public bool CanSetTempo => _sync is null && AdjustingEngine(Current) is not null;

    /// <summary>Its pitch can go with the tempo.</summary>
    public bool CanFollowPitch => AdjustingEngine(Current) is { CanFollowPitch: true };

    /// <summary>The tempo of the song playing now: the one remembered for it, else the one set for now, which holds for
    /// every song until it is reset or the app is closed.</summary>
    public SongTempo Tempo => Current is { } track && CanSetTempo ? AdjustmentOf(track).Tempo : SongTempo.Normal;

    /// <summary>The tempo set for the song playing now (Tempo &amp; Pitch), 1 at its own: what the listener chose. How fast the
    /// position really moves is <see cref="HeardRate"/>.</summary>
    public double Rate => Tempo.Rate;

    private double _heardRate = 1;

    /// <summary>How fast the position moves while it plays, as it is heard: <see cref="Rate"/>, or the tempo a Flow
    /// transition plays the song at for now (<see cref="IPlaybackEngine.HeardRate"/>). Everything that carries the position
    /// on by the clock (the hub's state, the Canvas video, the lyrics) goes by this one (audit 2026-12-20, merge).</summary>
    public double HeardRate => _heardRate;

    /// <summary>Takes the rate the engine plays at now, and tells it when it changed.</summary>
    private void FollowHeardRate()
    {
        var rate = _activeEngine?.HeardRate ?? Rate;
        if (rate.Equals(_heardRate)) return;
        _heardRate = rate;
        Raise(nameof(HeardRate));
    }

    /// <summary>The tempo is remembered for the song playing now.</summary>
    public bool RemembersTempo => Current is { } track && _tempos[SongKey.Of(track)] is not null;

    /// <summary>Plays at <paramref name="tempo"/> from now on; for a song whose tempo is remembered, that one changes.</summary>
    public void SetTempo(SongTempo tempo)
    {
        if (Current is not { } track || !CanSetTempo || tempo == Tempo) return;
        if (RemembersTempo)
        {
            _tempos.Set(SongKey.Of(track), tempo, Now);
            OnTemposChanged?.Invoke(_tempos.Copy());
        }
        else _sessionTempo = tempo;
        AdjustmentsChanged();
    }

    /// <summary>Keeps the current tempo for the song playing now alone (the others are back at their own), or stops doing so
    /// (it then holds for now, as if just set).</summary>
    public void RememberTempo(bool remember)
    {
        if (Current is not { } track || !CanSetTempo || remember == RemembersTempo) return;
        var tempo = Tempo;
        _tempos.Set(SongKey.Of(track), remember ? tempo : null, Now);
        _sessionTempo = remember ? SongTempo.Normal : tempo;
        OnTemposChanged?.Invoke(_tempos.Copy());
        AdjustmentsChanged();
    }

    /// <summary>One tap back to 1x: for now, and for the song playing now for good. How the pitch was set stays for the next
    /// time.</summary>
    public void ResetTempo()
    {
        var keepPitch = Tempo.KeepPitch;
        _sessionTempo = new SongTempo(1, keepPitch);
        if (Current is { } track && _tempos.Set(SongKey.Of(track), null, Now)) OnTemposChanged?.Invoke(_tempos.Copy());
        AdjustmentsChanged();
    }

    // MARK: Start and end

    /// <summary>The start and end set for a song (its length known or not).</summary>
    public SongTrim TrimOf(Track track) => _trims[SongKey.Of(track)] ?? SongTrim.None;

    /// <summary>The song playing now can get a start and end here. Not in sync: there it plays in full, on every
    /// device.</summary>
    public bool CanSetTrim => _sync is null && Current is not null;

    /// <summary>The start and end of the song playing now, as far as they hold for its length.</summary>
    public SongTrim CurrentTrim => _sync is null && Current is { } track ? TrimOf(track).FittedTo(_duration) : SongTrim.None;

    /// <summary>Sets a song's start and end; an empty one removes both. False when they are already so.</summary>
    public bool SetTrim(Track track, SongTrim trim)
    {
        if (!_trims.Set(SongKey.Of(track), trim.IsEmpty ? null : trim, Now)) return false;
        OnTrimsChanged?.Invoke(_trims.Copy());
        AdjustmentsChanged();
        return true;
    }

    /// <summary>The song playing now starts where it is (or at <paramref name="seconds"/>) from now on. It plays on as it
    /// is.</summary>
    /// <returns>Where it starts now (the end may be too close for exactly there); null when nothing changed.</returns>
    public double? StartHere(double? seconds = null)
    {
        if (Current is not { } track) return null;
        var trim = SavedTrim(track).StartingHere(seconds ?? _currentTime, _duration);
        return SetTrim(track, trim) ? trim.Start ?? 0 : null;
    }

    /// <summary>The song playing now ends where it is (or at <paramref name="seconds"/>) from the next time on. This time it
    /// plays on.</summary>
    /// <returns>Where it ends now (at least <see cref="SongTrim.MinLength"/> after its start); null when nothing
    /// changed.</returns>
    public double? EndHere(double? seconds = null)
    {
        if (Current is not { } track) return null;
        var trim = SavedTrim(track).EndingHere(seconds ?? _currentTime, _duration);
        return SetTrim(track, trim) ? trim.End ?? _duration : null;
    }

    /// <summary>What is set for the song playing now, also while it rests in sync: changing one side keeps the other.</summary>
    private SongTrim SavedTrim(Track track) => TrimOf(track).FittedTo(_duration);

    /// <summary>Where a song starts when it is played from its start, without what the engine knows (Skip Silence).</summary>
    private double OwnStart => CurrentTrim.Start ?? 0;

    private void NoteOwnEnd(double seconds)
    {
        _pastOwnEnd = CurrentTrim.End is { } end && seconds >= end - 0.5;
    }

    /// <summary>An engine that doesn't know about starts and ends is started at the song's own.</summary>
    private double StartFor(IPlaybackEngine engine, Track track, double startAt) =>
        startAt <= 0 && engine is not ISongAdjustingEngine ? TrimOf(track).FittedTo(track.Duration).Start ?? startAt : startAt;

    /// <summary>On such an engine the song is over at its own end, as if it had finished there.</summary>
    private bool ReachedOwnEnd(double seconds)
    {
        if (_activeEngine is ISongAdjustingEngine or null || _pastOwnEnd || _isLoading || !IsPlaying) return false;
        if (CurrentTrim.End is not { } end || seconds < end || IsFromBeforeSeek(seconds)) return false;
        // Not again for the same song while the next one is still looked for.
        _pastOwnEnd = true;
        return true;
    }

    /// <summary>The song can't be there yet: Spotify still tells where it was before the last jump.</summary>
    private bool IsFromBeforeSeek(double seconds)
    {
        if (_sentTo is not { } sent) return false;
        var since = (_scheduler.Now - sent.At).TotalSeconds;
        return since is >= 0 and <= SeekSettles && seconds > sent.To + since + 1.5;
    }

    /// <summary>How long a song of <paramref name="length"/> seconds is listened to from its start to its end.</summary>
    private double? HeardLength(double? length)
    {
        var trim = CurrentTrim;
        if (trim.IsEmpty && Rate == 1) return length;
        return ((trim.End ?? length) - (trim.Start ?? 0)) / Rate;
    }

    // MARK: Soft Next

    /// <summary>Next fades the next song in under the one playing, instead of cutting to it. Off: as ever.</summary>
    public bool SoftNext
    {
        get => _softNext;
        set
        {
            if (_softNext == value) return;
            _softNext = value;
            foreach (var engine in _providers.Values.Select(p => p.PlaybackEngine).OfType<ISongAdjustingEngine>()) engine.KeepsNextReady = value;
            Raise();
        }
    }

    /// <summary>Asks the engine to blend into the next song, which <see cref="StartEntry"/> then adopts. Nothing happens
    /// (and Next is instant, as ever) when it isn't on, nothing plays, or the next song isn't ready.</summary>
    private void BlendIntoNext()
    {
        if (_sync is not null || !_softNext || _state != PlaybackState.Playing || _isLoading || _needsLoad || _activeEngine is not ISongAdjustingEngine engine) return;
        if (NextIndex(_repeatMode == RepeatMode.All) is not { } next) return;
        var track = _queue[next].Track;
        if (_providers.TryGetValue(track.Provider, out var provider) && ReferenceEquals(provider.PlaybackEngine, engine)) engine.BlendInto(track, SoftNextSeconds);
    }
}
