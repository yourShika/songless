using OpenMusic.Core;
using Microsoft.UI.Dispatching;
using Windows.Media;
using Windows.Media.Playback;

namespace OpenMusic.App.Services;

/// <summary>
/// Publishes the current song to the System Media Transport Controls (the Windows media flyout, media keys, the lock
/// screen, Bluetooth headsets) and routes their buttons back to the <see cref="PlayerController"/>. Updates only on
/// player changes (track, state, seek) and, while playing, the timeline about once a second from the player's own time
/// updates (the engine's ticker runs only while playing, so nothing runs while paused). The Windows media flyout shows
/// the position it was last given and doesn't move it on by itself.
/// </summary>
public sealed class SystemMediaControls
{
    private readonly SystemMediaTransportControls _smtc;
    private readonly PlayerController _player;
    private readonly DispatcherQueue _dispatcher;
    private string? _shownTrackId;
    private int _artGeneration;
    private double _timelineSentAt = double.NaN;
    private long _timelineSentTicks;

    private readonly LiveLyrics _live;

    public SystemMediaControls(MediaPlayer mediaPlayer, PlayerController player, DispatcherQueue dispatcher, LiveLyrics live)
    {
        _player = player;
        _live = live;
        _dispatcher = dispatcher;
        _smtc = mediaPlayer.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        // Lyrics in Media Controls: the sung line where the artist stands, the artist where the album does.
        live.Changed += () =>
        {
            if (_player.Current is not { } track || track.Id != _shownTrackId) return;
            Describe(track);
            _smtc.DisplayUpdater.Update();
        };
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsStopEnabled = false;
        _smtc.ButtonPressed += (_, e) =>
        {
            var button = e.Button;
            _dispatcher.TryEnqueue(() => Pressed(button));
        };
        _smtc.PlaybackPositionChangeRequested += (_, e) =>
        {
            var seconds = e.RequestedPlaybackPosition.TotalSeconds;
            _dispatcher.TryEnqueue(() => _player.Seek(seconds));
        };
        _smtc.ShuffleEnabledChangeRequested += (_, e) =>
        {
            var on = e.RequestedShuffleEnabled;
            _dispatcher.TryEnqueue(() => _player.Shuffle = on);
        };
        _smtc.AutoRepeatModeChangeRequested += (_, e) =>
        {
            var mode = e.RequestedAutoRepeatMode switch
            {
                MediaPlaybackAutoRepeatMode.List => RepeatMode.All,
                MediaPlaybackAutoRepeatMode.Track => RepeatMode.One,
                _ => RepeatMode.Off,
            };
            _dispatcher.TryEnqueue(() => _player.RepeatMode = mode);
        };
        // A cover that came only now, for the song still shown.
        ArtworkLoader.Shared.Want(url => ArtworkLoader.IsFrom(_artUrl, url));
        ArtworkLoader.Shared.Arrived += url =>
        {
            if (ArtworkLoader.IsFrom(_artUrl, url)) _ = ShowCover(_artUrl, _artGeneration);
        };
        player.AddChangeHandler(Changed);
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerController.CurrentTime)) TimeAdvanced();
            else if (e.PropertyName == nameof(PlayerController.Rate) && _smtc.PlaybackRate != _player.Rate) _smtc.PlaybackRate = _player.Rate;
        };
        Update(PlayerChange.Track);
        // Clean Up Song Titles: the media flyout shows the song's other title at once.
        OpenMusic.Core.Support.TitleNoise.EnabledChanged += () =>
        {
            if (_player.Current is not { } track || track.Id != _shownTrackId) return;
            _smtc.DisplayUpdater.MusicProperties.Title = track.DisplayTitle;
            _smtc.DisplayUpdater.Update();
        };
    }

    /// <summary>The position moved on while playing: refresh the flyout's timeline once a second at most.</summary>
    private void TimeAdvanced()
    {
        if (!_player.IsPlaying) return;
        var now = Environment.TickCount64;
        if (now - _timelineSentTicks < 1000 && Math.Abs(_player.CurrentTime - _timelineSentAt) < 2) return;
        UpdateTimeline();
    }

    private void UpdateTimeline()
    {
        var duration = _player.Duration ?? _player.Current?.Duration ?? 0;
        var position = Math.Clamp(_player.CurrentTime, 0, Math.Max(duration, 0));
        _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            EndTime = TimeSpan.FromSeconds(duration),
            MaxSeekTime = TimeSpan.FromSeconds(duration),
            Position = TimeSpan.FromSeconds(position),
        });
        _timelineSentAt = position;
        _timelineSentTicks = Environment.TickCount64;
    }

    private void Pressed(SystemMediaTransportControlsButton button)
    {
        switch (button)
        {
            case SystemMediaTransportControlsButton.Play: Transport.Play(); break;
            case SystemMediaTransportControlsButton.Pause: Transport.Pause(); break;
            case SystemMediaTransportControlsButton.Next: Transport.Next(); break;
            case SystemMediaTransportControlsButton.Previous: Transport.Previous(); break;
            case SystemMediaTransportControlsButton.Stop: Transport.Pause(); break;
        }
    }

    private void Changed(PlayerChange change) => Update(change);

    private void Update(PlayerChange change)
    {
        var current = _player.Current;
        if (change == PlayerChange.Track && current?.Id != _shownTrackId) _ = ShowTrack(current);
        _smtc.PlaybackStatus = current is null ? MediaPlaybackStatus.Closed
            : _player.IsPlaying ? MediaPlaybackStatus.Playing
            : _player.State == PlaybackState.Loading ? MediaPlaybackStatus.Changing
            : MediaPlaybackStatus.Paused;
        _smtc.IsNextEnabled = current is not null;
        _smtc.IsPreviousEnabled = current is not null;
        _smtc.ShuffleEnabled = _player.Shuffle;
        _smtc.AutoRepeatMode = _player.RepeatMode switch
        {
            RepeatMode.All => MediaPlaybackAutoRepeatMode.List,
            RepeatMode.One => MediaPlaybackAutoRepeatMode.Track,
            _ => MediaPlaybackAutoRepeatMode.None,
        };
        UpdateTimeline();
    }

    private void Describe(Track track)
    {
        var properties = _smtc.DisplayUpdater.MusicProperties;
        properties.Artist = _live.Line ?? track.ArtistLine;
        properties.AlbumTitle = _live.Line is null ? track.Album?.Title ?? "" : track.ArtistLine;
    }

    /// <summary>The cover asked for, for the song shown: one that comes later is put in then.</summary>
    private Uri? _artUrl;

    private async Task ShowTrack(Track? track)
    {
        _artUrl = null;
        _shownTrackId = track?.Id;
        var gen = ++_artGeneration;
        var updater = _smtc.DisplayUpdater;
        if (track is null)
        {
            updater.ClearAll();
            updater.Update();
            return;
        }
        updater.Type = MediaPlaybackType.Music;
        updater.AppMediaId = ProductInfo.Name;
        updater.MusicProperties.Title = track.DisplayTitle;
        Describe(track);
        updater.MusicProperties.AlbumArtist = track.Artists.FirstOrDefault()?.Name ?? "";
        updater.MusicProperties.TrackNumber = (uint)(track.TrackNumber ?? 0);
        updater.Update();
        try
        {
            var art = track.Artwork ?? await TrackArtwork.FindAsync(track);
            if (gen != _artGeneration) return;
            _artUrl = art?.Url(300);
        }
        catch (Exception)
        {
            // Without one, as below.
        }
        await ShowCover(_artUrl, gen);
    }

    private async Task ShowCover(Uri? url, int gen)
    {
        try
        {
            var thumbnail = await ArtworkLoader.ThumbnailAsync(url);
            if (gen != _artGeneration) return;
            _smtc.DisplayUpdater.Thumbnail = thumbnail;
            _smtc.DisplayUpdater.Update();
        }
        catch (Exception)
        {
            // The flyout shows the title without art.
        }
    }
}
