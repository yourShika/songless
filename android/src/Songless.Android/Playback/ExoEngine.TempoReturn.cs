using OpenMusic.Core;
using Songless.Mobile.App;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

/// <summary>
/// After a Flow transition the new song goes back from the tempo it came in at to its own without the tempo changing
/// while it is heard (the Windows app's and the iPhone's way): the song is opened once more on the player the last song
/// left, at its own tempo, behind silence that ends exactly when the playing one reaches the same place. There the sound
/// moves over within 80 ms, by the place in each song (<see cref="Songless.Mobile.Audio.SongSound.Mix"/>), and the two
/// are a hair apart at most. What can't be done in time (a stream that doesn't open, the end too near, a start too late
/// to set right) falls back to the single step.
/// </summary>
public sealed partial class ExoEngine
{
    private sealed class TempoReturn(Deck fresh)
    {
        public Deck Fresh => fresh;
        public CancellationTokenSource Cancel { get; } = new();
        /// <summary>The second player is set right: the sound may move over (read by both songs' sound).</summary>
        public volatile bool Goes;
    }

    private TempoReturn? _tempoReturn;

    /// <summary>How far ahead (s by the clock) the two meet, and how long the sound takes to move over.</summary>
    private const double TempoMeet = 3, TempoSwap = 0.08;

    /// <summary>Self-test: how the last return went.</summary>
    internal string TempoReturnResult { get; private set; } = "none";

    /// <summary>Where the song is over: at its end, or before at the place it is left at.</summary>
    private double? LeavesAt(Track track, double now) =>
        _next is { } next && FlowTransition(track, next, _nextRepeats)?.OutAt / 1000.0 is { } place && place > now && !(place > Duration) ? place : Duration;

    private async void ReturnToOwnTempo(Deck deck, Track track)
    {
        CancelTempoReturn(apply: false);
        var own = RateOf(track);
        var bent = deck.Rate;
        if (Math.Abs(bent - own) < 0.0005)
        {
            ApplyTempo(deck, track);
            return;
        }
        var fresh = deck == _decks[0] ? _decks[1] : _decks[0];
        if (deck != Active || deck.Stream is not { } stream || deck.LandsRoughly || _standbyWanted is not null || LeavesAt(track, deck.Seconds) - deck.Seconds < 15)
        {
            StepToOwnTempo("no time or no stream for a second player");
            return;
        }
        var run = _tempoReturn = new TempoReturn(fresh);
        var token = run.Cancel.Token;
        bool Current() => _tempoReturn == run && !token.IsCancellationRequested && deck == Active && _track?.Id == track.Id && _wants && _opened;
        try
        {
            await fresh.OpenAsync(stream, track, deck.Seconds + TempoMeet * bent, token);
            if (!Current()) return;
            fresh.SetTempo(own, AdjustmentOf(track).Tempo.KeepPitch);
            // As loud as it is heard now: a song measured since it was opened would step to its new level with the player.
            fresh.LoudnessDb = deck.LoudnessDb;
            fresh.Player.Volume = LevelOf(deck);
            // A place a little ahead: the playing song reaches it in `left` s; the second one is heard from there on.
            var meet = deck.Seconds + Math.Max(1.5, TempoMeet - 0.5) * bent;
            double Left() => (meet - deck.Seconds) / bent;
            if (deck.Sound.Position > meet - 0.1 * bent || Left() < 1.2) throw new TimeoutException();
            // The same place of the song by the second one's clock.
            var there = Math.Max(0, meet + deck.Off - fresh.OffAt(meet));
            fresh.Sound.Mix = at => new FlowFX { Gain = run.Goes ? (float)Math.Clamp((at - there) / (TempoSwap * own), 0, 1) : 0 };
            deck.Sound.Mix = at => new FlowFX { Gain = run.Goes ? 1 - (float)Math.Clamp((at - meet) / (TempoSwap * bent), 0, 1) : 1 };
            fresh.CueBehindSilence(there, Math.Max(0, Left() - _startLatency) * own);
            fresh.Player.PlayWhenReady = true;
            if (await MeasureAsync(fresh, there, Left, own, token) is null || !Current() || !fresh.IsPlaying || deck.Sound.Position > meet)
            {
                if (Current()) Fail("the second player started too late to be set right");
                return;
            }
            run.Goes = true;
            while (deck.Seconds < meet + TempoSwap * bent + 0.05)
            {
                await Task.Delay(20, token);
                if (!Current()) return;
            }
            // Where the second one is against where it should be, now that it is heard alone.
            var apart = fresh.Seconds - (there + (deck.Seconds - meet) / bent * own);
            _tempoReturn = null;
            _active = Array.IndexOf(_decks, fresh);
            deck.Clear();
            fresh.Sound.Mix = null;
            Level();
            TempoReturnResult = FormattableString.Invariant($"without a gap, {apart * 1000:+0.0;-0.0} ms apart");
            Log.Info($"flow: back to the song's own tempo {TempoReturnResult}");
        }
        catch (OperationCanceledException)
        {
            // Paused, moved or another song: whoever called it off looked after the tempo.
        }
        catch (Exception e)
        {
            Fail(e.GetType().Name);
        }

        void Fail(string why)
        {
            if (_tempoReturn != run) return;
            CancelTempoReturn(apply: false);
            StepToOwnTempo(why);
        }
    }

    private void StepToOwnTempo(string why)
    {
        TempoReturnResult = $"in one step ({why})";
        Log.Info($"flow: back to the song's own tempo {TempoReturnResult}");
        if (_opened) ApplyTempo(Active, _track);
    }

    /// <summary>The second player is given up. <paramref name="apply"/>: the song takes its own tempo at once (a pause or a
    /// move hides the step).</summary>
    private void CancelTempoReturn(bool apply)
    {
        if (_tempoReturn is not { } run) return;
        _tempoReturn = null;
        run.Cancel.Cancel();
        run.Goes = false;
        if (run.Fresh != Active) run.Fresh.Clear();
        Active.Sound.Mix = null;
        if (apply && _opened) ApplyTempo(Active, _track);
    }
}
