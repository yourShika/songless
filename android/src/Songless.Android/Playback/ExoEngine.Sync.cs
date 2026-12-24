using System.Diagnostics;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;

namespace Songless.Droid.Playback;

// Playing in time with other devices. The song is started at once, behind silence whose length is then set by where the
// player really is: so it is heard at its moment, whatever the phone takes to start.
public sealed partial class ExoEngine
{
    private bool _inTime;
    private CancellationTokenSource? _timed;
    /// <summary>How long a start takes to be heard (s), learned from each one; for starts too near to be set right.</summary>
    private static double _startLatency = 0.08;

    public bool InTime
    {
        get => _inTime;
        set
        {
            if (_inTime == value) return;
            _inTime = value;
            _timed?.Cancel();
            if (!value) return;
            StopFlowForTransport();
            if (_fade is { Outgoing: true }) EndFade();
            FlowMarker.Mark = null;
            _silence = null;
        }
    }

    public async Task<bool?> CueAsync(double seconds)
    {
        _timed?.Cancel();
        if (!_opened) return false;
        StopFlowForTransport();
        var (track, generation) = (_track, _generation);
        (_wants, _ended) = (false, false);
        _ticker.Stop();
        EndFade();
        Active.Player.PlayWhenReady = false;
        var cue = _timed = new CancellationTokenSource();
        Active.SeekTo(ByClock(Active, seconds));
        await Active.ReadyAsync(TimeSpan.FromSeconds(1));
        if (cue.IsCancellationRequested || generation != _generation || track != _track) return null;
        return true;
    }

    public async void PlayAt(double seconds, double inSeconds)
    {
        _timed?.Cancel();
        if (!_opened) return;
        var clock = Stopwatch.StartNew();
        var token = (_timed = new CancellationTokenSource()).Token;
        var deck = Active;
        (_wants, _ended) = (true, false);
        deck.Player.Volume = LevelOf(deck);
        var from = ByClock(deck, seconds);
        deck.CueBehindSilence(from, Math.Max(0, inSeconds - _startLatency));
        deck.Player.PlayWhenReady = true;
        _ticker.Start();
        Raise(new PlaybackEvent.StateChanged(PlaybackState.Playing));
        try
        {
            if (await MeasureAsync(deck, from, () => inSeconds - clock.Elapsed.TotalSeconds, 1, token) is { } off)
                Log.Info(FormattableString.Invariant($"engine: in time from {seconds:F2} s, the start was {off * 1000:+0;-0} ms late before it was set right"));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Sets the silence before a song that has just been started so that its first sound is heard when
    /// <paramref name="left"/> (s by the clock) is over. Read several times: one reading is a few ms off.</summary>
    /// <returns>How late it would have been (s); null when there was no time to set it.</returns>
    private static async Task<double?> MeasureAsync(Deck deck, double from, Func<double> left, double rate, CancellationToken ct)
    {
        var readings = new List<double>();
        while (readings.Count < 12)
        {
            await Task.Delay(25, ct);
            // The player has up to 0.75 s in hand: later than that nothing changes any more.
            if (left() < 0.8 && readings.Count > 0) break;
            if (left() <= 0.05) return null;
            var played = deck.Raw - from;
            if (!deck.IsPlaying || played < 0.1) continue;
            readings.Add(played + left() * rate);
        }
        ct.ThrowIfCancellationRequested();
        readings.Sort();
        var wanted = readings[readings.Count / 2];
        var off = (deck.Sound.Silence - wanted) / rate;
        if (Math.Abs(off) < 0.25) _startLatency = Math.Clamp(_startLatency + 0.5 * off, 0, 0.4);
        if (deck.SetSilence(wanted)) return off;
        Log.Info(FormattableString.Invariant($"engine: too late to set the start right: {deck.Sound.Silence:F3} s of silence, {wanted:F3} wanted, {left():F2} s left, {readings.Count} readings"));
        return null;
    }

    public double? PreciseTime => _opened && Active.IsPlaying ? Active.Seconds + Active.Off : null;

    /// <summary>Where the player is sent so that the song is heard from <paramref name="seconds"/> on.</summary>
    private static double ByClock(Deck deck, double seconds) => Math.Max(0, seconds - deck.OffAt(seconds));

    /// <summary>How long a jump is silent (s).</summary>
    private const double SeekCost = 0.06;

    public async void Nudge(double seconds)
    {
        if (PreciseTime is not { } now) return;
        if (seconds > 0)
        {
            Active.SeekTo(ByClock(Active, now + seconds + SeekCost));
            return;
        }
        // Too early: it waits that long. Not "paused" for anybody who listens to its state.
        var (deck, track, timed) = (Active, _track, _timed);
        deck.Player.PlayWhenReady = false;
        await Task.Delay(TimeSpan.FromSeconds(-seconds));
        if (deck == Active && track == _track && _opened && _wants && timed == _timed && timed?.IsCancellationRequested != true) deck.Player.PlayWhenReady = true;
    }
}
