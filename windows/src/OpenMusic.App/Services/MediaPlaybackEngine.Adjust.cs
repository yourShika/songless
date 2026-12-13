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
    private double? LoopEnd => _track is { } track ? LoopedUploads.Shared.Pass(track.Id) : null;

    /// <summary>A song's length as the player opened it, without its further passes.</summary>
    private static double Once(Track? track, double natural) =>
        track is not null && LoopedUploads.Shared.Pass(track.Id) is { } pass && pass < natural ? pass : natural;

    /// <summary>The song's tempo on a player. A rate is only written when it changes: MediaPlayer holds the song up for a
    /// moment each time.</summary>
    private void ApplyTempo(int slot, Track? track)
    {
        var tempo = track is null ? SongTempo.Normal : AdjustmentOf(track).Tempo;
        PitchHost.Set(slot, tempo);
        var session = _players[slot].PlaybackSession;
        if (session.PlaybackRate != tempo.Rate) session.PlaybackRate = tempo.Rate;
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
            CancelTempoReturn(apply: false);
            if (_flowRun is null) ApplyTempo(_active, track);
        }
        CueStandby();
    }

    /// <summary>The song opened early waits at its start, at its tempo.</summary>
    private void CueStandby()
    {
        if (_standby is not { Ready: true } standby || _flowRun is not null) return;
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
        if (!KeepsNextReady) return lead;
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
