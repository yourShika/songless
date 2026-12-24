using System.Diagnostics;
using OpenMusic.Core;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace OpenMusic.App.Services;

/// <summary>
/// After a Flow transition the new song goes back from the tempo it came in at to its own. Written on the player that
/// sounds, the new rate makes MediaPlayer build its audio graph anew: about 0.2 s of silence. So the song is opened once
/// more on the player the last song left, at its own tempo and silent, a little behind (or ahead, when it has to slow
/// down); the two drift together by the difference of their tempos, and where they meet the sound moves over within a
/// few hundredths of a second. A song that came in at its own tempo but far behind its player's position
/// (<see cref="FlowDelay"/>) goes over in the same way, to a player that is a tenth of a second behind. What can't be done in time (a stream that doesn't open, the end too near) falls back to
/// the single step.
/// </summary>
public sealed partial class MediaPlaybackEngine
{
    private sealed class TempoReturn
    {
        public CancellationTokenSource Cancel { get; } = new();
        public MediaPlaybackItem? Item { get; set; }
        public MediaSource? Source { get; set; }
        /// <summary>The sound is moving over: both volumes belong to it.</summary>
        public bool Swapping { get; set; }
    }

    private TempoReturn? _tempoReturn;

    /// <summary>The time the two players drift towards each other before they meet (s).</summary>
    private const double TempoMeet = 1.2;
    /// <summary>The longest wait for it; started further apart, the second player starts again.</summary>
    private const double TempoPatience = 4;
    private const double TempoSwap = 0.08;

    /// <summary>Self-test: how the last return went.</summary>
    internal string TempoReturnResult { get; private set; } = "none";

    /// <summary>Self-test: both players.</summary>
    internal IReadOnlyList<MediaPlayer> Players => _players;

    private async void ReturnToOwnTempo(Track track)
    {
        CancelTempoReturn(apply: false);
        var slot = 1 - _active;
        var (old, fresh) = (Active, Other);
        var item = _item;
        if (_streams[_active] is not { } playing || playing.TrackId != track.Id || _standby is not null
            || Duration is { } length && length - old.PlaybackSession.Position.TotalSeconds < 15)
        {
            StepToOwnTempo(track, "no time or no stream for a second player");
            return;
        }
        var run = _tempoReturn = new TempoReturn();
        var token = run.Cancel.Token;
        bool Current() => ReferenceEquals(_tempoReturn, run) && !token.IsCancellationRequested && ReferenceEquals(_item, item) && _opened && _wantsToPlay;
        try
        {
            var source = await CreateSourceAsync(playing.Stream, token);
            if (!Current())
            {
                source.Dispose();
                return;
            }
            run.Source = source;
#if DEBUG
            if (TestNoWayBack) throw new InvalidOperationException("self-test");
#endif
            run.Item = new MediaPlaybackItem(source);
            _loudness[slot] = _loudness[_active];
            _streams[slot] = playing;
            fresh.Volume = 0;
            await OpenAsync(fresh, run.Item, token).WaitAsync(TimeSpan.FromSeconds(8), token);
            if (!Current()) return;
            FlowHost.Control(slot).Clear();
            ApplyTempo(slot, track);
            var same = Math.Abs(old.PlaybackSession.PlaybackRate - RateOf(track)) < 0.0005;
            var latency = _startLatency;
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                var off = same
                    ? await JoinAsync(old, () => Sounding(1 - slot), fresh, slot, latency, Current, token)
                    : await MeetAsync(old, () => Sounding(1 - slot), fresh, RateOf(track), latency, attempt == 4, Current, token);
                if (!Current()) return;
                if (off.Met is { } met)
                {
                    await SwapAsync(run, slot, track, Current, token);
                    if (!ReferenceEquals(_tempoReturn, run)) return;
                    _tempoReturn = null;
                    TempoReturnResult = FormattableString.Invariant($"without a gap, {met * 1000:+0.0;-0.0} ms apart, try {attempt}");
                    Log.Info($"flow: {(same ? "over to a player on time" : "back to the song's own tempo")} {TempoReturnResult}");
                    if (same) FlowHost.Control(_active).LetDelayFall();
                    WatchSoundAfterFlow(_active);
                    CheckPace(_active, track);
                    return;
                }
                latency = Math.Clamp(latency + off.Late, 0, 0.6);
                fresh.Pause();
            }
            Fail("the second player never met the first");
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
            if (!ReferenceEquals(_tempoReturn, run)) return;
            CancelTempoReturn(apply: false);
            StepToOwnTempo(track, why);
        }
    }

    private void StepToOwnTempo(Track track, string why)
    {
        TempoReturnResult = $"in one step ({why})";
        Log.Info($"flow: back to the song's own tempo {TempoReturnResult}");
        ApplyTempo(_active, track);
        FlowHost.Control(_active).LetDelayFall();
        WatchSoundAfterFlow(_active);
        CheckPace(_active, track);
    }

    /// <summary>Starts <paramref name="fresh"/> so that it meets <paramref name="old"/> soon, and waits for that.
    /// <c>Met</c>: how far apart they are now (s). Null: they won't meet, and the start was <c>Late</c> by so much.</summary>
    private static async Task<(double? Met, double Late)> MeetAsync(MediaPlayer old, Func<double> oldAt, MediaPlayer fresh, double own, double latency, bool last, Func<bool> current, CancellationToken ct)
    {
        double Old() => oldAt();
        var bent = old.PlaybackSession.PlaybackRate;
        // How much the second player gains on the first each second.
        var drift = own - bent;
        var from = Old() + 0.8 * bent;
        // When the first one is here, the second is told to play.
        var start = from + drift * TempoMeet - latency * bent;
        // (The first one's place is where it sounds, behind its position while it is bent; so is the second's at a tempo of
        // its own.)
        var behind = FlowTempo.Behind(own);
        await SeekAsync(fresh, from + behind, ct);
        if (!current()) return (null, 0);
        var wait = (start - Old()) / bent;
        if (wait < 0) return (null, 0);
        var clock = Stopwatch.StartNew();
        if (wait > 0.03) await Task.Delay(TimeSpan.FromSeconds(wait - 0.02), ct);
        // The last moments on a worker: Task.Delay is only as fine as the system timer.
        await Task.Run(() =>
        {
            while (clock.Elapsed.TotalSeconds < wait && !ct.IsCancellationRequested) Thread.SpinWait(200);
            if (!ct.IsCancellationRequested) fresh.Play();
        }, ct);
        clock.Restart();
        // Its position means nothing until it plays.
        while (clock.Elapsed.TotalSeconds < 0.35 || fresh.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
        {
            if (!current() || clock.Elapsed.TotalSeconds > 3) return (null, 0);
            await Task.Delay(10, ct);
        }
        double Fresh() => fresh.PlaybackSession.Position.TotalSeconds - behind;
        double Apart() => Fresh() - Old();
        var at = Old();
        var expected = from + own * ((at - start) / bent - latency);
        var late = (expected - Fresh()) / own;
        var apart = Apart();
        // Near enough for the ear, or on the way there.
        const double Near = 0.004;
        var meets = -apart / drift;
        if (Math.Abs(apart) > Near && meets is < 0 or > TempoPatience) return last && Math.Abs(apart) < 0.02 ? (apart, late) : (null, late);
        var before = apart;
        var limit = clock.Elapsed.TotalSeconds + TempoPatience + 0.5;
        while (Math.Abs(apart) > Near && Math.Sign(apart) == Math.Sign(before))
        {
            if (!current() || clock.Elapsed.TotalSeconds > limit) return (null, late);
            await Task.Delay(8, ct);
            apart = Apart();
        }
        return (apart, late);
    }

    /// <summary>The same at the same tempo, where the two never meet by themselves: <paramref name="fresh"/> starts a little
    /// ahead, and its sound is held back by exactly that. <c>Met</c> as for <see cref="MeetAsync"/>.</summary>
    private static async Task<(double? Met, double Late)> JoinAsync(MediaPlayer old, Func<double> oldAt, MediaPlayer fresh, int slot, double latency, Func<bool> current, CancellationToken ct)
    {
        var rate = old.PlaybackSession.PlaybackRate;
        var control = FlowHost.Control(slot);
        var behind = FlowTempo.Behind(fresh.PlaybackSession.PlaybackRate);
        var from = oldAt() + 1.2 * rate;
        control.HoldBack(StartEarly * rate);
        await SeekAsync(fresh, from + behind, ct);
        if (!current()) return (null, 0);
        var wait = (from - StartEarly * rate - oldAt()) / rate - latency;
        if (wait < 0) return (null, 0);
        await Task.Delay(TimeSpan.FromSeconds(wait), ct);
        if (!current()) return (null, 0);
        fresh.Play();
        var clock = Stopwatch.StartNew();
        var ahead = new List<double>();
        while (clock.Elapsed.TotalSeconds < 0.6 || ahead.Count < 12)
        {
            if (!current() || clock.Elapsed.TotalSeconds > 3) return (null, 0);
            await Task.Delay(10, ct);
            if (clock.Elapsed.TotalSeconds > 0.25 && fresh.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
                ahead.Add(fresh.PlaybackSession.Position.TotalSeconds - behind - oldAt());
        }
        ahead.Sort();
        var lead = ahead[ahead.Count / 2];
        // Behind instead of ahead: again, started sooner.
        if (lead < 0) return (null, StartEarly - lead / rate);
        control.HoldBack(lead);
        // Until what was worked on before that has been heard.
        await Task.Delay(TimeSpan.FromSeconds(control.Ahead(fresh.PlaybackSession.Position.TotalSeconds) / rate + 0.2), ct);
        var apart = fresh.PlaybackSession.Position.TotalSeconds - behind - control.Delay - oldAt();
        return Math.Abs(apart) < 0.012 ? (apart, 0) : (null, 0);
    }

    /// <summary>The sound moves from the player at the bent tempo to the one at the song's own, which is the current one
    /// from then on.</summary>
    private async Task SwapAsync(TempoReturn run, int slot, Track track, Func<bool> current, CancellationToken ct)
    {
        var oldSlot = _active;
        var clock = Stopwatch.StartNew();
        run.Swapping = true;
        while (clock.Elapsed.TotalSeconds < TempoSwap)
        {
            var p = clock.Elapsed.TotalSeconds / TempoSwap;
            // The same sound on both: between a straight line (exactly alike) and equal power (not alike at all).
            _players[slot].Volume = Level(slot, Math.Pow(p, 0.8));
            _players[oldSlot].Volume = Level(oldSlot, Math.Pow(1 - p, 0.8));
            await Task.Delay(8, ct);
            if (!current()) return;
        }
        var (old, oldSource) = (_players[oldSlot], _source);
        _active = slot;
        _item = run.Item;
        _source = run.Source;
        (run.Item, run.Source) = (null, null);
        Active.Volume = Level(_active);
        CurrentTime = Active.PlaybackSession.Position.TotalSeconds;
        old.Volume = 0;
        old.Pause();
        old.Source = null;
        FlowHost.Control(oldSlot).Clear();
        ApplyTempo(oldSlot, null);
        if (oldSource is not null) Dispose(oldSource);
        if (Style.SkipSilence && _silence is null && Silence is { } analyzer) _ = LateSilence(analyzer, track, _item);
    }

    /// <summary>The second player is given up. <paramref name="apply"/>: the song takes its own tempo at once (a pause or a
    /// seek hides the step).</summary>
    private void CancelTempoReturn(bool apply)
    {
        if (_tempoReturn is not { } run) return;
        _tempoReturn = null;
        run.Cancel.Cancel();
        if (run.Item is { } item && ReferenceEquals(Other.Source, item))
        {
            Other.Pause();
            Other.Source = null;
        }
        Other.Volume = 0;
        if (run.Source is { } source) Dispose(source);
        if (!_opened) return;
        Active.Volume = Level(_active);
        if (apply && FlowHost.Control(_active).Delay > 0)
        {
            // The new rate builds the audio graph anew, and what the effect held back is gone with it: the song would come
            // back after that much silence (up to 2 s). So it goes on from where it is heard, with nothing held back.
            var here = Heard(_active);
            FlowHost.Control(_active).Clear();
            Active.PlaybackSession.Position = TimeSpan.FromSeconds(here);
        }
        if (apply) ApplyTempo(_active, _track);
        FlowHost.Control(_active).LetDelayFall();
    }
}
