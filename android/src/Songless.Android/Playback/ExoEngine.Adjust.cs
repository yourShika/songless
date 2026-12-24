using OpenMusic.Core;
using Songless.Mobile.App;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

// A song's own tempo, start and end, and the soft Next. A song without settings of its own plays as ever: its rate is 1.
public sealed partial class ExoEngine
{
    /// <summary>The soft Next waits at most this long (s) for the next song's first sound.</summary>
    private const double MaxBlendWait = 1;
    /// <summary>With the soft Next, the next song opens once this one has played this long (s): not for every song
    /// skipped through.</summary>
    private const double SettledAfter = 5;

    public Func<Track, SongAdjustment>? Adjustment { get; set; }
    public bool CanFollowPitch => true;
    public bool KeepsNextReady { get; set; }

    /// <summary>This time the song plays on past its own end: the listener went there.</summary>
    private bool _pastOwnEnd;

    private SongAdjustment AdjustmentOf(Track track) => Adjustment?.Invoke(track) ?? SongAdjustment.None;
    private double RateOf(Track? track) => track is null ? 1 : AdjustmentOf(track).Tempo.Rate;
    private double? OwnStart(Track? track, double? length) => track is null ? null : AdjustmentOf(track).Trim.FittedTo(length).Start;
    private double? OwnEnd(double? length) => SetEnd(length) ?? LoopEnd;

    /// <summary>The end the listener set.</summary>
    private double? SetEnd(double? length) => _pastOwnEnd || _track is null ? null : AdjustmentOf(_track).Trim.FittedTo(length).End;

    /// <summary>The file holds the song several times (<see cref="OpenMusic.Core.Support.LoopedUploads"/>): it ends after
    /// the first. Never played past, unlike an end the listener set.</summary>
    private double? LoopEnd => _track is { } track ? OpenMusic.Core.Support.LoopedUploads.Shared.Pass(AudioOf(track)) : null;

    /// <summary>The rate of the player that sounds, when it isn't the song's own: the next song's bend while a transition
    /// plays it, and until the second player took over in the return to its own tempo (as the Windows app's engine). Not
    /// in sync, where the group's clock keeps the place.</summary>
    public double? HeardRate => !_opened || InTime || Math.Abs(Active.Rate - RateOf(_track)) <= 0.0005 ? null : Active.Rate;

    private void ApplyTempo(Deck deck, Track? track)
    {
        var tempo = deck.Own = track is null ? SongTempo.Normal : AdjustmentOf(track).Tempo;
        deck.SetTempo(tempo.Rate, tempo.KeepPitch);
    }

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
            _fadeSet = null;
            // Its tempo only when that is what changed: this comes for another song's settings too, and a song that keeps a
            // transition's tempo would lose its sound for a moment.
            if (AdjustmentOf(track).Tempo is var tempo && tempo != Active.Own)
            {
                CancelTempoReturn(apply: false);
                if (_flowRun is null) ApplyTempo(Active, track);
                else Active.Own = tempo;
            }
        }
        CueStandby();
        ShowPlanInPause();
    }

    /// <summary>The song opened early waits at its start, at its tempo.</summary>
    private void CueStandby()
    {
        if (!_standbyReady || _standby is not { } track || _flowRun is not null) return;
        _cuedEntry = null;
        ApplyTempo(Other, track);
        var start = OwnStart(track, Other.Length) ?? (Style.SkipSilence ? Silence?.Cached(NextAudioOf(track))?.IntroSkip : null) ?? 0;
        if (Math.Abs(Other.Seconds - start) > 0.05) Other.SeekTo(start);
    }

    private string? _endsSoon;

    /// <summary>An end set for a song is met to a few milliseconds, not only at the next tick.</summary>
    private async void EndOnTime(double left)
    {
        if (left is <= 0 or > 0.3 || _track is not { } track || _endsSoon == track.Id || OwnEnd(Duration) is null) return;
        _endsSoon = track.Id;
        await Task.Delay(TimeSpan.FromSeconds(left + 0.005));
        _endsSoon = null;
        if (_track == track && _opened && _wants) Tick();
    }

    /// <summary>Not measured yet: while the song has hardly begun, a silent start is still skipped; its quiet ending
    /// counts in any case.</summary>
    private async void LateSilence(Track track, int generation, double startedAt)
    {
        if (Silence is not { } meter || await meter.InfoAsync(track, AudioOf(track)) is not { } info || generation != _generation || _track?.Id != track.Id || !Style.SkipSilence) return;
        _silence = info;
        if (startedAt <= 0 && _opened && info.IntroSkip is { } skip && CurrentTime < skip - 0.3 && OwnStart(track, Duration) is null) Active.SeekTo(skip);
    }

    // MARK: Soft Next

    private Track? _settling;
    private DateTime _settlingSince;

    /// <summary>How long before the end the next song opens.</summary>
    private double OpenLead(double lead)
    {
        if (!KeepsNextReady) return lead;
        if (_settling != _track) (_settling, _settlingSince) = (_track, DateTime.UtcNow);
        return (DateTime.UtcNow - _settlingSince).TotalSeconds >= SettledAfter ? double.PositiveInfinity : lead;
    }

    public bool BlendInto(Track next, double seconds)
    {
        if (!_opened || !_wants || _ended || seconds <= 0 || _next?.Id != next.Id || _fade is { Outgoing: true } || _flowRun is { Begun: true }
            || !StandbyIs(next) || !Active.IsPlaying) return false;
        CancelFlowStart();
        EndFade();
        // Flow joins these two songs: as a DJ's, through a filter.
        var filters = _track is { } from && FlowTransition(from, next) is not null;
        CueStandby();
        var (old, rate) = (Active, PaceOf(Active, _track));
        TakeStandby();
        // Both by their place in the song, the volume inside the sound too (not by the app's timer); Flow joins these two
        // as a DJ's, through a filter. The leaving one stays up until the new one is heard.
        var curve = Style.Curve;
        var fade = FadeByPlace(old, Active, seconds, rate, RateOf(_track), filters ? TransitionMix.SoftNext : p =>
        {
            var (incoming, outgoing) = curve.Gains(p);
            return (new FlowFX { Gain = (float)outgoing }, new FlowFX { Gain = (float)incoming });
        }, waits: true);
        fade.Filters = filters;
        Active.Player.PlayWhenReady = true;
        StartFade(fade);
        return true;
    }
}
