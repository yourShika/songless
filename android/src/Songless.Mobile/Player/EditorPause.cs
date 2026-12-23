using System.ComponentModel;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>
/// The music while the transition editor is open: paused from the moment it opens, so that only the preview is heard, and on
/// again once it closes, if it played before. Whatever the listener does with the player meanwhile wins. In a group
/// listening together a pause is everybody's: there the music only makes way for the preview itself. UI thread.
/// </summary>
internal sealed class EditorPause(PlayerController player)
{
    private int _editors, _list;
    /// <summary>The music is to play on once the editor closes (in a group: once the preview is over).</summary>
    private bool _owed;
    /// <summary>The listener started the music since the editor (or its last preview) paused it.</summary>
    private bool _overruled;
    private bool _group, _plays, _wasThere;
    private SleepTimer _sleep = SleepTimer.Off;

    /// <summary>Another device plays the listener's music now.</summary>
    public Func<bool>? PlaysThere { get; init; }
    /// <summary>A call has the sound: true when the music goes on by itself after it (<see cref="Platform.PlayAfterCall"/>).</summary>
    public Func<bool>? PlaysAfterCall { get; init; }
    /// <summary>The preview has to end: the listener plays or pauses the music, or the phone needs the sound.</summary>
    public event Action? PreviewStops;

    public bool IsOwed => _owed;
    private bool InGroup => _group && player.IsInSync;

    // MARK: The editor

    public void Open()
    {
        if (_editors++ > 0) return;
        (_owed, _overruled, _group, _plays, _sleep) = (false, false, player.IsInSync, player.IsPlaying, player.SleepTimer);
        player.PropertyChanged += Follow;
        if (!_group) Take();
    }

    public void Close()
    {
        if (_editors == 0 || --_editors > 0) return;
        player.PropertyChanged -= Follow;
        GiveBack();
    }

    /// <summary>The listener may have started the music again since the editor opened.</summary>
    public void PreviewStarts() => Take();

    public void PreviewEnds()
    {
        if (InGroup) GiveBack();
    }

    private void Take()
    {
        if (!player.IsPlaying) return;
        _group = player.IsInSync;
        Owe();
        player.Pause();
        _wasThere = PlaysThere?.Invoke() == true;
    }

    private void Owe() => (_owed, _overruled, _list) = (true, false, player.ListGeneration);

    private void GiveBack()
    {
        if (!_owed) return;
        _owed = false;
        // Other songs were put here, or the player gave up on this one.
        if (player.Current is null || player.ListGeneration != _list || player.State is PlaybackState.Ended or PlaybackState.Failed or PlaybackState.Idle) return;
        // In a group since: Play would be everybody's.
        if (player.IsInSync && !_group) return;
        // The listener went on with the music on another device: it stays there.
        if (!_wasThere && PlaysThere?.Invoke() == true) return;
        if (PlaysAfterCall?.Invoke() != true) player.Resume();
    }

    // MARK: The player meanwhile

    /// <summary>The listener's Pause, from wherever it came. The player itself tells nobody of it: it is paused already.</summary>
    public void Paused()
    {
        if (_editors == 0) return;
        _owed = false;
        PreviewStops?.Invoke();
    }

    /// <summary>A call took the sound: the preview doesn't play over it.</summary>
    public void SoundTaken()
    {
        if (_editors > 0) PreviewStops?.Invoke();
    }

    /// <summary>Something is about to start the music by itself (a call is over, the car connected). True: not now, it plays
    /// once the editor closes.</summary>
    public bool PlaysLater()
    {
        if (_editors == 0 || _overruled || InGroup || player.IsPlaying) return false;
        _wasThere = PlaysThere?.Invoke() == true;
        Owe();
        return true;
    }

    private void Follow(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerController.SleepTimer))
        {
            var before = _sleep;
            _sleep = player.SleepTimer;
            // It ran out (timers may be a little early), and wasn't just switched off: that is a pause too.
            if (_sleep.Kind == SleepTimerKind.Off && before is { Kind: SleepTimerKind.At, Deadline: { } end } && end <= DateTimeOffset.UtcNow.AddSeconds(1)) Paused();
        }
        if (e.PropertyName != nameof(PlayerController.IsPlaying)) return;
        // A pause may still be on its way (the Spotify app): only a start after a stop counts.
        var started = player.IsPlaying && !_plays;
        _plays = player.IsPlaying;
        if (!started || InGroup) return;
        (_owed, _overruled) = (false, true);
        PreviewStops?.Invoke();
    }
}
