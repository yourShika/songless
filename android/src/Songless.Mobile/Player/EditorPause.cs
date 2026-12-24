using System.ComponentModel;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>
/// The music while the transition editor is open. The rule is the core's (<see cref="MusicRest"/>, as on Windows); here is
/// what only a phone has: the listener's Pause from outside the app, calls, headphones, and music carried on with another
/// device. What the app would start by itself goes through <see cref="PlayerController.GoOn"/>. UI thread.
/// </summary>
internal sealed class EditorPause
{
    private readonly PlayerController _player;
    private readonly MusicRest _rest;
    private int _editors;
    /// <summary>Another device played already when the music here was paused.</summary>
    private bool _wasThere;
    private SleepTimer _sleep = SleepTimer.Off;

    public EditorPause(PlayerController player)
    {
        _player = player;
        _rest = new MusicRest(player, () => PreviewStops?.Invoke())
        {
            // The player gave up on the song; the listener went on with the music on another device; a call has the sound.
            StaysQuiet = () => player.State == PlaybackState.Failed || (!_wasThere && IsThere) || PlaysAfterCall?.Invoke() == true,
        };
    }

    /// <summary>Another device plays the listener's music now.</summary>
    public Func<bool>? PlaysThere { get; init; }
    /// <summary>A call has the sound: true when the music goes on by itself after it (<see cref="Platform.PlayAfterCall"/>).</summary>
    public Func<bool>? PlaysAfterCall { get; init; }
    /// <summary>The preview has to end: the listener plays or pauses the music, or the phone needs the sound.</summary>
    public event Action? PreviewStops;

    public bool IsOwed => _rest.IsOwed;
    private bool IsThere => PlaysThere?.Invoke() == true;

    // MARK: The editor

    public void Open()
    {
        if (_editors++ > 0) return;
        (_wasThere, _sleep) = (IsThere, _player.SleepTimer);
        _player.PropertyChanged += Follow;
        _rest.Begin();
    }

    public void Close()
    {
        if (_editors == 0 || --_editors > 0) return;
        _player.PropertyChanged -= Follow;
        _rest.End();
    }

    /// <summary>The listener may have started the music again since the editor opened.</summary>
    public void PreviewStarts()
    {
        // Without an editor nothing would end the rest.
        if (_editors == 0) return;
        if (_player.IsPlaying) _wasThere = IsThere;
        _rest.PreviewStarts();
    }

    public void PreviewEnds() => _rest.PreviewEnded();

    // MARK: The phone meanwhile

    /// <summary>The listener's Pause, from wherever it came. The player itself tells nobody of it: it is paused already.</summary>
    public void Paused()
    {
        if (_editors == 0) return;
        _rest.Paused();
        PreviewStops?.Invoke();
    }

    /// <summary>A call took the sound: the preview doesn't play over it.</summary>
    public void SoundTaken()
    {
        if (_editors > 0) PreviewStops?.Invoke();
    }

    private void Follow(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlayerController.SleepTimer)) return;
        var before = _sleep;
        _sleep = _player.SleepTimer;
        // It ran out (timers may be a little early), and wasn't just switched off: that is a pause too.
        if (_sleep.Kind == SleepTimerKind.Off && before is { Kind: SleepTimerKind.At, Deadline: { } end } && end <= DateTimeOffset.UtcNow.AddSeconds(1)) Paused();
    }
}
