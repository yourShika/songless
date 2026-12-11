using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Media.Core;
using Windows.Media.Playback;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// The Canvas behind Now Playing: a muted, looping clip of the song's music video, zoomed past any black bars, faded in
/// once its first frame is ready. Plays only while Now Playing is open and the song plays (iOS <c>CanvasLayer</c>).
/// The small mark at the top says what's going on: looking, showing, none, or off in Settings.
/// </summary>
internal sealed class CanvasLayer
{
    private enum Phase { Looking, Loading, Showing, None, Off }

    private readonly Grid _host;
    private readonly Border _scrim;
    private readonly Border _mark;
    private readonly TextBlock _markText;
    private readonly PlayerViewModel _player = App.Services.PlayerViewModel;
    private MediaPlayer? _media;
    private MediaPlayerElement? _element;
    private CancellationTokenSource? _lookup;
    private string? _trackId;
    private bool _visible;
    private bool _shown;
    private Phase _phase = Phase.None;

    public CanvasLayer(Grid host, Border scrim, Border mark, TextBlock markText)
    {
        _host = host;
        _scrim = scrim;
        _mark = mark;
        _markText = markText;
        _player.PropertyChanged += Player_PropertyChanged;
        // Any setting saved (the volume too): only the Canvas switch matters, and Refresh sees whether it changed.
        App.Services.Settings.Changed += () => host.DispatcherQueue.TryEnqueue(() =>
        {
            if (_visible) Refresh(force: false);
        });
    }

    public bool IsVisible => _visible;

    /// <summary>Now Playing opened or closed.</summary>
    public void SetVisible(bool visible)
    {
        _visible = visible;
        if (visible) Refresh(force: false);
        UpdatePlayback();
    }

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Service) or nameof(PlayerViewModel.HasTrack):
                if (_visible) Refresh(force: false);
                break;
            case nameof(PlayerViewModel.IsPlaying):
                UpdatePlayback();
                break;
        }
    }

    /// <summary>Looks up the current song's clip when the song (or the Canvas setting) changed.</summary>
    private void Refresh(bool force)
    {
        var track = App.Services.Player.Current;
        var enabled = App.Services.Settings.Values.Canvas;
        var key = track is null ? null : (track.Extra.GetValueOrDefault("substituteFor") ?? track.Id) + (enabled ? "" : "|off");
        if (!force && key == _trackId) return;
        _trackId = key;
        _lookup?.Cancel();
        Clear();
        if (track is null)
        {
            SetPhase(Phase.None, show: false);
            return;
        }
        if (!enabled)
        {
            SetPhase(Phase.Off);
            return;
        }
        SetPhase(Phase.Looking);
        var lookup = new CancellationTokenSource();
        _lookup = lookup;
        _ = LoadAsync(track, lookup.Token);
    }

    private async Task LoadAsync(Track track, CancellationToken ct)
    {
        var clip = await App.Services.CanvasAsync(track, ct);
        if (ct.IsCancellationRequested) return;
        if (clip is null)
        {
            SetPhase(Phase.None);
            return;
        }
        SetPhase(Phase.Loading);
        // A saved clip is exactly the loop; a streamed video plays just its slice.
        var item = clip switch
        {
            CanvasClip.File f => new MediaPlaybackItem(MediaSource.CreateFromUri(new Uri(f.Path))),
            CanvasClip.Stream s => new MediaPlaybackItem(MediaSource.CreateFromUri(s.Url), TimeSpan.FromSeconds(s.Start), TimeSpan.FromSeconds(s.Length)),
            _ => throw new InvalidOperationException(),
        };
        var media = new MediaPlayer
        {
            IsMuted = true,
            IsLoopingEnabled = true,
            AutoPlay = false,
            AudioCategory = MediaPlayerAudioCategory.Other,
            Source = item,
        };
        media.CommandManager.IsEnabled = false; // Not the song: keep it out of the media keys and Windows' media flyout.
        media.PlaybackSession.PlaybackStateChanged += (session, _) =>
        {
            if (session.PlaybackState == MediaPlaybackState.Playing)
                _host.DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ReferenceEquals(media, _media)) return;
                    SetPhase(Phase.Showing);
                    FadeIn();
                });
        };
        media.MediaFailed += (_, e) => _host.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(media, _media)) return;
            Log.Info($"canvas: the clip didn't play ({e.Error} 0x{e.ExtendedErrorCode?.HResult:X8}: {e.ErrorMessage})");
            Clear();
            SetPhase(Phase.None);
        });
        _media = media;
        _element = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };
        _element.SetMediaPlayer(media);
        _host.Children.Add(_element);
        UpdatePlayback();
    }

    /// <summary>The clip runs while Now Playing shows and the song plays.</summary>
    private void UpdatePlayback()
    {
        if (_media is not { } media) return;
        if (_visible && _player.IsPlaying) media.Play();
        else media.Pause();
        if (!_visible) _mark.Visibility = Visibility.Collapsed;
        else if (_phase is not Phase.None || _player.HasTrack) _mark.Visibility = Visibility.Visible;
    }

    private void FadeIn()
    {
        if (_shown) return;
        _shown = true;
        Animate(_host, 1, 600);
        Animate(_scrim, 1, 600);
    }

    private void Clear()
    {
        _shown = false;
        _host.Opacity = 0;
        _scrim.Opacity = 0;
        if (_media is { } media)
        {
            _media = null;
            media.Pause();
            media.Source = null;
            media.Dispose();
        }
        if (_element is { } element)
        {
            _element = null;
            element.SetMediaPlayer(null);
            _host.Children.Remove(element);
        }
    }

    private void SetPhase(Phase phase, bool show = true)
    {
        _phase = phase;
        _markText.Text = phase switch
        {
            Phase.Looking => T("Looking for a Canvas…"),
            Phase.Loading => T("Loading the Canvas…"),
            Phase.Showing => T("Canvas from the music video"),
            Phase.Off => T("Canvas is off in Settings"),
            _ => T("No Canvas for this song"),
        };
        _mark.Visibility = show && _visible ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_mark, _markText.Text);
    }

    private static void Animate(UIElement target, double to, int ms)
    {
        var animation = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms), EnableDependentAnimation = true };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var story = new Storyboard();
        story.Children.Add(animation);
        story.Begin();
    }
}
