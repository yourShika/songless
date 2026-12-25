using OpenMusic.Core;
using Songless.Mobile.App;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

/// <summary>
/// After a Flow transition the new song goes back from the tempo it came in at to its own without the tempo changing
/// while it is heard (the Windows app's and the iPhone's way): the song is opened once more on the player the last song
/// left, at its own tempo, behind silence that ends exactly when the playing one reaches the same place. There the sound
/// moves over within 80 ms, by the place in each song (<see cref="Songless.Mobile.Audio.SongSound.Mix"/>), and the two
/// are a hair apart at most. When that can't be done (a stream that doesn't open, the end too near, each start too late to
/// set right), the song keeps the tempo it has (<see cref="KeepTempo"/>): a new one on the player that sounds is a jump in
/// place, and silence in the middle of the song. Only a song that is far from its own tempo, as the listener may have set it for
/// the transition, takes its own at once then (<see cref="TempoPatience.IsFar"/>).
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

    /// <summary>The next try waits: until then the second player is kept free for it (no next song is opened on it).</summary>
    private CancellationTokenSource? _tempoAgain;
    /// <summary>How often this song's way back failed.</summary>
    private int _tempoFailed;

    /// <summary>How far ahead (s by the clock) the two meet: each start that comes too late leaves the next one more
    /// time.</summary>
    private static readonly double[] TempoMeets = [2.5, 4, 6];
    /// <summary>How long the sound takes to move over (s).</summary>
    private const double TempoSwap = 0.08;

#if DEMO
    /// <summary>So many starts of the second player come too late.</summary>
    internal int TestLateStarts { get; set; }
#endif

    /// <summary>Self-test: how the last return went.</summary>
    internal string TempoReturnResult { get; private set; } = "none";

    /// <summary>Where the song is over: at its end, or before at the place it is left at (chosen, or planned).</summary>
    private double? LeavesAt(Track track, double now) =>
        _next is { } next && FlowTransition(track, next, _nextRepeats)?.OutAt / 1000.0 is { } place && place > now && !(place > Duration) ? place
            : _flowPlan is { } plan && plan.OutStart > now ? plan.OutStart
            : Duration is { } length ? EndOf(length) : null;

    private void ReturnToOwnTempo(Deck deck, Track track)
    {
        _tempoFailed = 0;
        TryOwnTempo(deck, track);
    }

    private async void TryOwnTempo(Deck deck, Track track)
    {
        CancelTempoReturn(apply: false);
        var own = RateOf(track);
        var bent = deck.Rate;
        // As good as its own (as the iPhone): setting the rest would be a jump in place, for nothing.
        if (Math.Abs(bent - own) < 0.0005) return;
        var isFar = TempoPatience.IsFar(bent, own);
        var meets = isFar ? TempoPatience.FarLeads : TempoMeets;
        var fresh = deck == _decks[0] ? _decks[1] : _decks[0];
        if (deck != Active || deck.Stream is not { } stream || deck.LandsRoughly || _standbyWanted is not null || LeavesAt(track, deck.Seconds) - deck.Seconds < 15)
        {
            KeepTempo(deck, track, "no time or no stream for a second player", tryAgain: false);
            return;
        }
        var run = _tempoReturn = new TempoReturn(fresh);
        var token = run.Cancel.Token;
        bool Current() => _tempoReturn == run && !token.IsCancellationRequested && deck == Active && _track?.Id == track.Id && _wants && _opened;
        try
        {
            // (Not for ever: until this is over the next song can't open on that player.)
            var patience = isFar ? TempoPatience.FarOpening : Math.Clamp((LeavesAt(track, deck.Seconds) - deck.Seconds) / bent - 45 ?? 20, 8, 20);
            await fresh.OpenAsync(stream, track, deck.Seconds + (meets[0] + 0.5) * bent, token).WaitAsync(TimeSpan.FromSeconds(patience), token);
            if (!Current()) return;
            ApplyTempo(fresh, track);
            // As loud as it is heard now: a song measured since it was opened would step to its new level with the player.
            fresh.LoudnessDb = deck.LoudnessDb;
            fresh.Player.Volume = LevelOf(deck);
            for (var attempt = 0; attempt < meets.Count; attempt++)
            {
                var lead = meets[attempt];
                // A place a little ahead: the playing song reaches it in `Left` s; the second one is heard from there on.
                var meet = deck.Seconds + lead * bent;
                double Left() => (meet - deck.Seconds) / bent;
                // The same place of the song by the second one's clock (in the middle of the move, at tempos far apart).
                var there = Math.Max(0, meet + TempoPatience.Beside(bent, own, TempoSwap / 2) + deck.Off - fresh.OffAt(meet));
                fresh.Sound.Mix = at => new FlowFX { Gain = run.Goes ? (float)Math.Clamp((at - there) / (TempoSwap * own), 0, 1) : 0 };
                deck.Sound.Mix = at => new FlowFX { Gain = run.Goes ? 1 - (float)Math.Clamp((at - meet) / (TempoSwap * bent), 0, 1) : 1 };
                fresh.CueBehindSilence(there, Math.Max(0, Left() - _startLatency) * own);
                fresh.Player.PlayWhenReady = true;
                var set = await MeasureAsync(fresh, there, Left, own, token);
                if (!Current()) return;
#if DEMO
                if (TestLateStarts > 0) (TestLateStarts, set) = (TestLateStarts - 1, null);
#endif
                if (set is null || !fresh.IsPlaying || deck.Sound.Position > meet)
                {
                    fresh.Player.PlayWhenReady = false;
                    continue;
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
                TempoReturnResult = FormattableString.Invariant($"without a gap, {apart * 1000:+0.0;-0.0} ms apart, try {attempt + 1}");
                Log.Info($"flow: back to the song's own tempo {TempoReturnResult}");
                return;
            }
            Fail("the second player started too late to be set right");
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
            KeepTempo(deck, track, why);
        }
    }

    /// <summary>The song stays at the tempo it came in at, until another try (<see cref="TempoPatience"/>), or a pause, a jump
    /// or the next song hides the change. What is planned and shown meanwhile goes by the tempo it has
    /// (<see cref="PaceOf"/>). Far from its own it doesn't: a moment's gap is heard less than a song that runs wrong.</summary>
    private async void KeepTempo(Deck deck, Track track, string why, bool tryAgain = true)
    {
        if (TempoPatience.IsFar(deck.Rate, RateOf(track)))
        {
            TempoReturnResult = FormattableString.Invariant($"at once, from ×{deck.Rate:F3} ({why})");
            Log.Info($"flow: back to the song's own tempo {TempoReturnResult}");
            ApplyTempo(deck, track);
            return;
        }
        deck.KeepsBend = true;
        var left = (LeavesAt(track, deck.Seconds) - deck.Seconds) / deck.Rate ?? double.PositiveInfinity;
        var wait = tryAgain ? TempoPatience.Again(++_tempoFailed, left) : null;
        TempoReturnResult = FormattableString.Invariant($"not yet ({why}): it keeps ×{deck.Rate:F3}, {(wait is { } s ? $"another try in {s:F0} s" : "until a pause, a jump or the next song")}");
        Log.Info($"flow: back to the song's own tempo {TempoReturnResult}");
        if (wait is not { } seconds) return;
        var again = _tempoAgain = new CancellationTokenSource();
        try { await Task.Delay(TimeSpan.FromSeconds(seconds), again.Token); }
        catch (OperationCanceledException) { return; }
        if (_tempoAgain != again) return;
        _tempoAgain = null;
        if (deck == Active && _track?.Id == track.Id && _opened && _wants && _flowRun is null && _fade is null) TryOwnTempo(deck, track);
    }

    /// <summary>How fast the song on <paramref name="deck"/> goes on: at its own tempo, or at the one a transition left it
    /// at.</summary>
    private double PaceOf(Deck deck, Track? track) => deck.KeepsBend ? deck.Rate : RateOf(track);

    /// <summary>The second player is given up, and no other try follows. <paramref name="apply"/>: the song takes its own tempo
    /// at once (a pause or a move hides the step).</summary>
    private void CancelTempoReturn(bool apply)
    {
        _tempoAgain?.Cancel();
        _tempoAgain = null;
        if (_tempoReturn is { } run)
        {
            _tempoReturn = null;
            run.Cancel.Cancel();
            run.Goes = false;
            if (run.Fresh != Active) run.Fresh.Clear();
            Active.Sound.Mix = null;
        }
        if (apply && _opened) ApplyTempo(Active, _track);
    }
}
