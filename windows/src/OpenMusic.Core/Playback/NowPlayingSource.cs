using System.ComponentModel;

namespace OpenMusic.Core;

/// <summary>What is playing, wherever it plays: a song, where it is, and whether it moves.</summary>
public sealed record NowPlayingSnapshot
{
    public required Track Track { get; init; }
    public double Position { get; init; }
    public double? Duration { get; init; }
    public bool IsPlaying { get; init; }
    /// <summary>How fast the position moves while it plays (Tempo &amp; Pitch).</summary>
    public double Rate { get; init; } = 1;
    public bool IsBuffering { get; init; }
    public bool Repeats { get; init; }
    /// <summary>Which device plays it ("This PC", or a remote device's name).</summary>
    public string Device { get; init; } = "";
}

/// <summary>
/// A source of "now playing" for things that show it elsewhere (Discord through Overtone). The local player is one
/// (<see cref="LocalNowPlayingSource"/>); a remote device controlled from here (the device hub) can be another, so a
/// consumer like the Overtone client doesn't care where the music actually plays.
/// </summary>
public interface INowPlayingSource
{
    /// <summary>Null when nothing plays or is cued.</summary>
    NowPlayingSnapshot? Current { get; }

    /// <summary>The song, play/pause, buffering or repeat changed, or the position jumped (a seek). Not raised for the
    /// position moving along by itself: read <see cref="Current"/> when you need it.</summary>
    event Action? Changed;
}

/// <summary><see cref="INowPlayingSource"/> for this PC's own player.</summary>
public sealed class LocalNowPlayingSource : INowPlayingSource
{
    private readonly PlayerController _player;
    private double _lastPosition;
    private DateTime _lastPositionAt = DateTime.UtcNow;

    public LocalNowPlayingSource(PlayerController player)
    {
        _player = player;
        player.PropertyChanged += Player_PropertyChanged;
    }

    public event Action? Changed;

    public NowPlayingSnapshot? Current => _player.Current is not { } track ? null : new NowPlayingSnapshot
    {
        Track = track,
        Position = _player.CurrentTime,
        Duration = _player.Duration ?? track.Duration,
        IsPlaying = _player.IsPlaying,
        Rate = _player.Rate,
        IsBuffering = _player.State is PlaybackState.Buffering or PlaybackState.Loading,
        Repeats = _player.RepeatMode == RepeatMode.One,
        Device = "This PC",
    };

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerController.Current):
            case nameof(PlayerController.State):
            case nameof(PlayerController.RepeatMode):
            case nameof(PlayerController.Rate):
                Changed?.Invoke();
                break;
            case nameof(PlayerController.CurrentTime):
                // Only a jump counts (a seek): playing moves the position about as fast as the clock.
                var now = DateTime.UtcNow;
                var expected = _lastPosition + (_player.IsPlaying ? (now - _lastPositionAt).TotalSeconds * _player.Rate : 0);
                var jumped = Math.Abs(_player.CurrentTime - expected) > 2.5;
                _lastPosition = _player.CurrentTime;
                _lastPositionAt = now;
                if (jumped) Changed?.Invoke();
                break;
        }
    }
}
