using System.Diagnostics;
using OpenMusic.App.Interop;
using OpenMusic.Core;
using Microsoft.UI.Dispatching;

namespace OpenMusic.App.Services;

/// <summary>
/// Settings › Playback › When Someone Speaks: while music plays, looks at how loud the chosen programs are and lowers the
/// engine's own gain (<see cref="SpeechDucking"/> decides). Nothing runs while it's off or nothing plays.
/// </summary>
public sealed class SpeechDucker
{
    /// <summary>Between looks: while the gain moves, while a chosen program has its sound open, and otherwise.</summary>
    private static readonly TimeSpan Moving = TimeSpan.FromMilliseconds(33), Listening = TimeSpan.FromMilliseconds(50), Idle = TimeSpan.FromMilliseconds(250);
    /// <summary>How often new sound sessions are looked for.</summary>
    private static readonly TimeSpan Search = TimeSpan.FromSeconds(2);
    /// <summary>After a pause the gain goes back once the fade-out is surely over.</summary>
    private static readonly TimeSpan AfterPause = TimeSpan.FromSeconds(0.7);

    private sealed record Wish(bool Playing, bool On, IReadOnlyList<string> Programs, double LoweredTo);

    private readonly PlayerController _player;
    private readonly MediaPlaybackEngine _engine;
    private readonly AppSettings _settings;
    private readonly DispatcherQueue _dispatcher;
    private volatile Wish _wish = new(false, false, [], 1);
    private bool _running;

    public SpeechDucker(PlayerController player, MediaPlaybackEngine engine, AppSettings settings, DispatcherQueue dispatcher)
    {
        (_player, _engine, _settings, _dispatcher) = (player, engine, settings, dispatcher);
        settings.Changed += Update;
        player.AddChangeHandler(change =>
        {
            if (change is PlayerChange.State) Update();
        });
        Update();
    }

#if DEBUG
    /// <summary>Self-test: this peak instead of the programs'.</summary>
    internal static double? TestPeak { get; set; }
#endif

    private void Update()
    {
        var values = _settings.Values;
        _wish = new(_player.IsPlaying, values.DuckingOn && values.DuckingPrograms.Count > 0, [.. values.DuckingPrograms], Math.Clamp(values.DuckingLevel, 0, 100) / 100.0);
        if (_running || !_wish.Playing || !_wish.On) return;
        _running = true;
        _ = Task.Run(RunAsync).ContinueWith(t =>
        {
            if (t.Exception is { } e) Log.Error("ducking", e);
            _dispatcher.TryEnqueue(() =>
            {
                _running = false;
                _engine.DuckGain = 1;
                // Played on or switched on again in the meantime.
                if (t.Exception is null) Update();
            });
        }, TaskScheduler.Default);
    }

    private async Task RunAsync()
    {
        var ducking = new SpeechDucking();
        using var sessions = new AudioSessions();
        var last = Stopwatch.GetTimestamp();
        long? paused = null, searched = null;
        IReadOnlyList<string>? programs = null;
        var speaking = false;
        while (true)
        {
            var wish = _wish;
            var now = Stopwatch.GetTimestamp();
            var seconds = Stopwatch.GetElapsedTime(last, now).TotalSeconds;
            last = now;
            paused = wish.Playing ? null : paused ?? now;
            if (paused is { } since && Stopwatch.GetElapsedTime(since, now) > AfterPause) return;
            var active = false;
            if (wish.On)
            {
                if (searched is not { } at || Stopwatch.GetElapsedTime(at, now) > Search || !ReferenceEquals(programs, wish.Programs))
                {
                    searched = now;
                    programs = wish.Programs;
                    sessions.Refresh(name => SpeechPrograms.IsChosen(wish.Programs, name));
                }
                ducking.LoweredTo = wish.LoweredTo;
                (var peak, active) = sessions.Read();
#if DEBUG
                if (TestPeak is { } test) (peak, active) = (test, true);
#endif
                ducking.Hear(peak, seconds);
            }
            else
            {
                ducking.Stop();
                if (!ducking.IsMoving) return;
            }
            if (speaking != ducking.IsSpeaking)
            {
                speaking = ducking.IsSpeaking;
                Log.Info(speaking ? "ducking: someone speaks, music lowered" : "ducking: quiet again");
            }
            // Paused: it stays where it is until the sound is gone.
            if (wish.Playing && ducking.Step(Math.Min(seconds, 0.1)))
            {
                var gain = ducking.Gain;
                _dispatcher.TryEnqueue(() => _engine.DuckGain = gain);
            }
            await Task.Delay(ducking.IsMoving ? Moving : active ? Listening : Idle).ConfigureAwait(false);
        }
    }
}
