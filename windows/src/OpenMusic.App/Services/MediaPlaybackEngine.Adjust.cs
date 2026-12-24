using System.Diagnostics;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Windows.Media.Playback;

namespace OpenMusic.App.Services;

/// <summary>
/// A song's own tempo, start and end, and the soft Next (<see cref="ISongAdjustingEngine"/>). Nothing here does anything
/// for a song without settings of its own: its rate is 1, and <see cref="StartPosition"/> and <see cref="EndOf"/> are as
/// with Skip Silence alone.
/// <para>Tempo: MediaPlayer stretches and keeps the pitch; for "pitch follows" the player's effect moves it
/// (<see cref="PitchHost"/>). Everything measured against the song (the crossfade, Flow, when the next song opens) is
/// counted in seconds of listening. Start and end: as Skip Silence's, and before it.</para>
/// </summary>
public sealed partial class MediaPlaybackEngine : ISongAdjustingEngine
{
    public Func<Track, SongAdjustment>? Adjustment { get; set; }
    public bool CanFollowPitch => PitchHost.IsAvailable;
    public bool KeepsNextReady { get; set; }

    /// <summary>This time the song plays on past its own end: the listener went there, or set the end behind the place it
    /// was at.</summary>
    private bool _pastOwnEnd;

    /// <summary>The soft Next waits at most this long (s) for the next song's first sound before the current one fades.</summary>
    private const double MaxBlendWait = 1.0;
    /// <summary>With <see cref="KeepsNextReady"/> the next song is opened once this one has played this long (s): not for
    /// every song skipped through.</summary>
    private const double SettledAfter = 5;

    private SongAdjustment AdjustmentOf(Track track) => Adjustment?.Invoke(track) ?? SongAdjustment.None;
    private double RateOf(Track? track) => track is null ? 1 : AdjustmentOf(track).Tempo.Rate;
    private double? OwnStart(Track? track, double? length) => track is null ? null : AdjustmentOf(track).Trim.FittedTo(length).Start;

    /// <summary>The end set for the song playing now, unless it plays on past it.</summary>
    private double? OwnEnd(double? length) => SetEnd(length) ?? LoopEnd;

    /// <summary>The end the listener set.</summary>
    private double? SetEnd(double? length) => _pastOwnEnd || _track is null ? null : AdjustmentOf(_track).Trim.FittedTo(length).End;

    /// <summary>The file holds the song several times (<see cref="LoopedUploads"/>): it ends after the first. Never played
    /// past, unlike an end the listener set.</summary>
    private double? LoopEnd => _track is { } track ? LoopedUploads.Shared.Pass(AudioOf(track)) : null;

    /// <summary>A song's length as the player opened it, without its further passes.</summary>
    private static double Once(string? audioId, double natural) =>
        audioId is not null && LoopedUploads.Shared.Pass(audioId) is { } pass && pass < natural ? pass : natural;

    /// <summary>What a player opened is that long: the transition editor plans with the same end then
    /// (<see cref="PairFor"/>).</summary>
    private void Lasts(string audioId, double natural)
    {
        if (natural > 0 && LoopedUploads.Shared.Pass(audioId) is null) FlowAnalyzer?.Lasts(audioId, natural);
    }

    /// <summary>The song's tempo on a player. A rate is only written when it changes: MediaPlayer holds the song up for a
    /// moment each time. A bend kept from a transition (<see cref="_keptBend"/>) ends with it.</summary>
    private void ApplyTempo(int slot, Track? track)
    {
        var tempo = track is null ? SongTempo.Normal : AdjustmentOf(track).Tempo;
        PitchHost.Set(slot, tempo);
        _meant[slot] = tempo;
        if (_keptBend?.Slot == slot)
        {
            _keptBend = null;
            // (it waited with its sound behind for another way back, see KeepTempo)
            FlowHost.Control(slot).LetDelayFall();
        }
        var session = _players[slot].PlaybackSession;
        if (session.PlaybackRate == tempo.Rate) return;
        if (slot == _active && _opened && FlowHost.Control(slot).Delay > 0.3)
        {
            // It came in with a transition and lies far behind its player still: the new rate would drop what is held back
            // and leave that much silence (as in CancelTempoReturn). It goes on from where it is heard.
            var here = Heard(slot);
            FlowHost.Control(slot).HoldBack(0);
            session.Position = TimeSpan.FromSeconds(here);
        }
        session.PlaybackRate = tempo.Rate;
    }

    /// <summary>The tempo each player's song was last given as its own, whatever a transition bent it to.</summary>
    private readonly SongTempo[] _meant = [SongTempo.Normal, SongTempo.Normal];

    /// <summary>A song that came in with a transition less than 1 % off its own tempo keeps the tempo it came in at until
    /// it ends, is paused or moved: nobody hears the difference, and one step back makes MediaPlayer go silent for a moment.
    /// So does one whose way back to its own tempo didn't work (<see cref="KeepTempo"/>).</summary>
    private (int Slot, string TrackId, double Rate)? _keptBend;

    /// <summary>The longest bend that is kept (a share of the song's own tempo).</summary>
    internal const double KeptBend = 0.01;

    /// <summary>The rate a song plays at on the player that sounds it: its own, or a bend it kept.</summary>
    private double PlayingRate(Track? track) =>
        track is not null && _keptBend is { } kept && kept.Slot == _active && kept.TrackId == track.Id ? kept.Rate : RateOf(track);

    /// <summary>The rate the player that sounds was told, when it isn't the song's own: the next song's bend while a
    /// transition plays it (<see cref="FlowPlan.Rate"/>, as much off as this player was measured), a bend kept after it
    /// (<see cref="_keptBend"/>), and the bent player of a return to the song's own tempo until the sound has moved over.
    /// What MediaPlayer is told is what it plays: when it keeps another rate, <see cref="CheckPace"/> tells it again
    /// within seconds. Not in sync, where the group's clock keeps the place.</summary>
    public double? HeardRate
    {
        get
        {
            if (!_opened || InTime || Active.Source is null) return null;
            var rate = Active.PlaybackSession.PlaybackRate;
            return Math.Abs(rate - RateOf(_track)) > 0.0005 ? rate : null;
        }
    }

    /// <summary>Paused or moved: a kept bend gives way to the song's own tempo (the pause or the seek hides the step).</summary>
    private void EndKeptBend(string why)
    {
        if (_keptBend is not { } kept) return;
        Log.Info(FormattableString.Invariant($"flow: back to the song's own tempo from ×{kept.Rate:F4} ({why})"));
        ApplyTempo(kept.Slot, kept.Slot == _active ? _track : null);
    }

    // MARK: How fast the players really go

    private readonly PaceMeter[] _pace = [new(), new()];
    private readonly Stopwatch _paceClock = Stopwatch.StartNew();

    /// <summary>Each player that plays tells where it is (a few times a second).</summary>
    private void FeedPace()
    {
        for (var slot = 0; slot < 2; slot++)
        {
            var session = _players[slot].PlaybackSession;
            if (session.PlaybackState == MediaPlaybackState.Playing && _wantsToPlay)
                _pace[slot].Add(_paceClock.Elapsed.TotalSeconds, session.Position.TotalSeconds, session.PlaybackRate);
            else _pace[slot].Clear();
        }
    }

    /// <summary>How much faster than it was told the player in <paramref name="slot"/> really plays (1 when it plays as
    /// told, or that isn't known yet).</summary>
    private double PaceOff(int slot) =>
        _pace[slot] is { } meter && meter.IsOff() && meter.Rate is { } rate && !double.IsNaN(meter.Told) && meter.Told > 0 ? rate / meter.Told : 1;

    private CancellationTokenSource? _paceCheck;

    /// <summary>After a tempo was written: a few seconds later the player is checked for really playing at it, and told
    /// again if not (seen once: after a transition MediaPlayer kept ×1.004 although it said ×1.000, and the next
    /// transition, timed by what it said, drifted 37 ms off the beat).</summary>
    private async void CheckPace(int slot, Track? track)
    {
        _paceCheck?.Cancel();
        var check = _paceCheck = new CancellationTokenSource();
        var item = _players[slot].Source;
        try
        {
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(PaceMeter.Least + 2), check.Token);
                if (!ReferenceEquals(_players[slot].Source, item) || !_wantsToPlay || _flowRun is not null) return;
                var meter = _pace[slot];
                if (meter.Rate is not { } rate) continue;
                var session = _players[slot].PlaybackSession;
                Log.Info(FormattableString.Invariant($"flow: the player plays at ×{rate:F4}, told ×{session.PlaybackRate:F4}"));
                if (!meter.IsOff()) return;
                if (!meter.StaysOff()) continue;
                // Nobody hears that little, the next transition goes by the measured rate (PaceOff), and a rate written on
                // the player that sounds makes it silent for a moment.
                if (Math.Abs(rate / meter.Told - 1) < KeptBend) return;
                // Told the same rate again it may do nothing: a rate a hair off it is written instead (0.001 %).
                var wanted = _keptBend is { } kept && kept.Slot == slot ? kept.Rate : track is null ? 1 : AdjustmentOf(track).Tempo.Rate;
                session.PlaybackRate = session.PlaybackRate == wanted ? wanted * 1.00001 : wanted;
                meter.Clear();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>How far the pitch of the song playing is moved (the self-test).</summary>
    internal double ActivePitch => PitchHost.Factor(_active);

    private MediaPlaybackItem? _endsSoon;

    /// <summary>The end set for a song is met to a few milliseconds, not only at the next tick.</summary>
    private async void EndOnTime(double remaining)
    {
        if (remaining is <= 0 or > 0.3 || ReferenceEquals(_endsSoon, _item) || OwnEnd(Duration) is null) return;
        var item = _endsSoon = _item;
        await Task.Delay(TimeSpan.FromSeconds(remaining + 0.005));
        _endsSoon = null;
        if (ReferenceEquals(item, _item) && _opened && _wantsToPlay) Tick();
    }

    /// <summary>The listener went to <paramref name="seconds"/>: past the song's own end it plays on.</summary>
    private void NoteOwnEnd(double seconds)
    {
        _pastOwnEnd = false;
        if (SetEnd(Duration) is { } end) _pastOwnEnd = seconds >= end - 0.5;
    }

    public void AdjustmentsChanged()
    {
        if (_opened && _track is { } track)
        {
            NoteOwnEnd(CurrentTime);
            // A transition that waits for its beat is planned anew; one that runs keeps its tempo until it is over.
            CancelFlowStart();
            // Its tempo only when that is what changed: this comes for another song's settings too (and from other devices),
            // and a song that keeps a transition's tempo would go silent for a moment.
            var tempo = AdjustmentOf(track).Tempo;
            if (tempo != _meant[_active])
            {
                CancelTempoReturn(apply: false);
                if (_flowRun is null) ApplyTempo(_active, track);
                else _meant[_active] = tempo;
            }
        }
        CueStandby();
        ShowPlanInPause();
    }

    /// <summary>The song opened early waits at its start, at its tempo.</summary>
    private void CueStandby()
    {
        if (_standby is not { Ready: true } standby || _flowRun is not null) return;
        _cuedAt = null;
        var slot = 1 - _active;
        ApplyTempo(slot, standby.Track);
        var start = OwnStart(standby.Track, standby.Duration) ?? 0;
        var session = _players[slot].PlaybackSession;
        if (Math.Abs(session.Position.TotalSeconds - start) > 0.05) session.Position = TimeSpan.FromSeconds(start);
    }

    // MARK: Soft Next

    private MediaPlaybackItem? _settling;
    private DateTime _settlingSince;

    /// <summary>How long before the end the next song opens: as ever, or with the soft Next as soon as this one has
    /// settled.</summary>
    private double OpenLead(double lead)
    {
        if (!KeepsNextReady || _keptBend is not null && _returnsLater is { } waits && ReferenceEquals(waits, _item)) return lead;
        if (!ReferenceEquals(_settling, _item)) (_settling, _settlingSince) = (_item, DateTime.UtcNow);
        return (DateTime.UtcNow - _settlingSince).TotalSeconds >= SettledAfter ? double.PositiveInfinity : lead;
    }

    public bool BlendInto(Track next, double seconds)
    {
        if (!_opened || !_wantsToPlay || _ended || seconds <= 0 || _next?.Id != next.Id || _fade?.Outgoing is not null || _flowRun is { Begun: true }
            || _standby is not { Ready: true } standby || standby.TrackId != next.Id
            || Active.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) return false;
        CancelFlowStart();
        EndFade();
        var outgoing = Active;
        var outgoingSource = _source;
        var from = _track;
        // Flow joins these two songs: as a DJ's, through a filter.
        var filters = FlowHost.EffectsAvailable && from is not null && FlowTransition(from, next) is not null;
        if (filters) FlowHost.Control(1 - _active).Set(TransitionMix.SoftNext(0).B);
        TakeStandby(standby);
        Active.Volume = 0;
        Active.Play();
        Log.Info(FormattableString.Invariant($"engine: soft next, {seconds:F1}s from {from?.Title} to {_track?.Title}{(filters ? ", through a filter" : "")}"));
        _fade = new Fade
        {
            Start = DateTime.UtcNow, Seconds = seconds, Outgoing = outgoing, OutgoingSource = outgoingSource, Curve = Style.Curve,
            WaitsFrom = CurrentTime, Filters = filters,
        };
        _fadeTimer.Start();
        return true;
    }

    /// <summary>The song fading out stays up until the new one moves (MediaPlayer says Playing before anything sounds), a
    /// second at most.</summary>
    private bool StillWaits(Fade fade)
    {
        if (fade.WaitsFrom is not { } from) return false;
        if (Active.PlaybackSession.Position.TotalSeconds <= from + 0.01 && (DateTime.UtcNow - fade.Start).TotalSeconds < MaxBlendWait) return true;
        fade.WaitsFrom = null;
        fade.Start = DateTime.UtcNow;
        return false;
    }
}
