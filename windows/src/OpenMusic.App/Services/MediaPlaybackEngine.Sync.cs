using System.Diagnostics;
using OpenMusic.Core;
using Windows.Media.Playback;

namespace OpenMusic.App.Services;

/// <summary>
/// Playing in sync with other devices (<see cref="ITimedPlaybackEngine"/>). MediaPlayer can't be told when to start, so
/// the start is timed here, earlier by the time it takes to sound, which is learned from each start (as Flow's).
/// </summary>
public sealed partial class MediaPlaybackEngine : ITimedPlaybackEngine
{
    private static readonly CrossfadeStyle PlainStyle = new() { SkipSilence = false, FadeOnPause = false };
    private CrossfadeStyle _style = new();
    private bool _inTime;
    private CancellationTokenSource? _timedStart;
    private static double _timedLatency = 0.05;

    public CrossfadeStyle Style
    {
        get => _inTime ? PlainStyle : _style;
        set => _style = value;
    }

    public bool InTime
    {
        get => _inTime;
        set
        {
            if (_inTime == value) return;
            _inTime = value;
            _timedStart?.Cancel();
            if (!value) return;
            // Also a transition both songs are heard in: the song it leads into plays, at its own tempo and level.
            StopFlowForTransport();
            EndKeptBend("in sync");
            if (_fade?.Outgoing is not null) EndFade();
            FlowMarker.Clear();
            _silence = null;
        }
    }

    public async Task<bool?> CueAsync(double seconds)
    {
        _timedStart?.Cancel();
        if (!_opened) return false;
        StopFlowForTransport();
        var item = _item;
        var gen = _generation;
        _wantsToPlay = false;
        _ended = false;
        _ticker.Stop();
        EndFade();
        Active.Pause();
        var cue = _timedStart = new CancellationTokenSource();
        try
        {
            await SeekAsync(Active, seconds, cue.Token);
        }
        catch (OperationCanceledException)
        {
        }
        if (cue.IsCancellationRequested || gen != _generation || !ReferenceEquals(item, _item)) return null;
        CurrentTime = seconds;
        Ran(seconds);
        return true;
    }

    public async void PlayAt(double seconds, double inSeconds)
    {
        _timedStart?.Cancel();
        if (!_opened) return;
        var clock = Stopwatch.StartNew();
        var start = _timedStart = new CancellationTokenSource();
        var token = start.Token;
        var player = Active;
        var item = _item;
        (_wantsToPlay, _heardPlaying, _ended) = (true, false, false);
        Ran(seconds);
        player.Volume = Level(_active);
        var target = inSeconds - _timedLatency;
        try
        {
            if (target > 0.03) await Task.Delay(TimeSpan.FromSeconds(target - 0.02), token);
            // The last moments on a worker: Task.Delay is only as fine as the system timer.
            await Task.Run(() =>
            {
                while (clock.Elapsed.TotalSeconds < target && !token.IsCancellationRequested) Thread.SpinWait(200);
                if (!token.IsCancellationRequested) player.Play();
            }, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (token.IsCancellationRequested || !ReferenceEquals(item, _item)) return;
        _ticker.Start();
        OnEvent?.Invoke(new PlaybackEvent.StateChanged(PlaybackState.Playing));
        // A start that was made too late says nothing about the delay.
        if (target < -0.02) return;
        await Task.Delay(400);
        if (token.IsCancellationRequested || !ReferenceEquals(item, _item) || PreciseTime is not { } now) return;
        var late = seconds + clock.Elapsed.TotalSeconds - inSeconds - now;
        Log.Info(FormattableString.Invariant($"engine: in sync from {seconds:F2}s, {late * 1000:+0;-0} ms late (counted on {_timedLatency * 1000:F0} ms)"));
        // More than this is a stream that had to load, not the player.
        if (Math.Abs(late) < 0.25) _timedLatency = Math.Clamp(_timedLatency + 0.7 * late, 0, 0.3);
    }

    public double? PreciseTime => _opened && Active.PlaybackSession is { PlaybackState: MediaPlaybackState.Playing } ? Heard(_active) : null;

    /// <summary>How long MediaPlayer is silent when it jumps while it plays (measured).</summary>
    private const double SeekCost = 0.04;

    public async void Nudge(double seconds)
    {
        if (PreciseTime is not { } now) return;
        if (seconds > 0)
        {
            FlowHost.Control(_active).Clear();
            Active.PlaybackSession.Position = TimeSpan.FromSeconds(now + seconds + SeekCost);
            return;
        }
        // Too early: it waits that long, which is exact. Not "paused" for anybody who listens to its state.
        var (player, item, start) = (Active, _item, _timedStart);
        player.Pause();
        await Task.Delay(TimeSpan.FromSeconds(-seconds));
        if (ReferenceEquals(item, _item) && _opened && _wantsToPlay && ReferenceEquals(start, _timedStart) && start?.IsCancellationRequested != true) player.Play();
    }

#if DEBUG
    /// <summary>The self-test's measurements: how exact starts are, and what a jump and a change of speed cost.</summary>
    internal async Task MeasureTimingAsync()
    {
        double Late(double from, Stopwatch clock, double lead) => (from + clock.Elapsed.TotalSeconds - lead - Active.PlaybackSession.Position.TotalSeconds) * 1000;
        InTime = true;
        for (var i = 0; i < 6; i++)
        {
            var from = 10 + i * 5.0;
            var cue = Stopwatch.StartNew();
            await CueAsync(from);
            var cued = cue.Elapsed.TotalMilliseconds;
            var clock = Stopwatch.StartNew();
            PlayAt(from, 0.5);
            var seen = new List<string>();
            for (var n = 0; n < 8; n++)
            {
                await Task.Delay(n == 0 ? 700 : 250);
                seen.Add(FormattableString.Invariant($"{Late(from, clock, 0.5):F0}"));
            }
            Log.Info(FormattableString.Invariant($"selftest: start {i}: cued in {cued:F0} ms, late {string.Join(" ", seen)} ms"));
            if (i < 2) continue;
            var before = Late(from, clock, 0.5);
            var what = i switch { 2 or 3 => "rate 1.015", 4 => "hop ahead", _ => "hop back" };
            if (i is 2 or 3) Active.PlaybackSession.PlaybackRate = 1.015;
            else Nudge(i == 4 ? 0.1 : -0.1);
            seen.Clear();
            for (var n = 0; n < 8; n++)
            {
                await Task.Delay(250);
                seen.Add(FormattableString.Invariant($"{Late(from, clock, 0.5) - before:F0}"));
            }
            if (i is 2 or 3) Active.PlaybackSession.PlaybackRate = 1;
            await Task.Delay(1000);
            seen.Add(FormattableString.Invariant($"then {Late(from, clock, 0.5) - before:F0}"));
            Log.Info($"selftest: {what}: {string.Join(" ", seen)} ms");
        }
        InTime = false;
    }
#endif
}
