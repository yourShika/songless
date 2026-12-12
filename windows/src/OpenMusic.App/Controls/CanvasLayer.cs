using System.ComponentModel;
using System.Numerics;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Media.Core;
using Windows.Media.Playback;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// The Canvas behind Now Playing: a muted, looping clip of the song's music video, faded in once its first frame is
/// ready, zoomed past any black bars burnt into the picture (<see cref="CanvasLetterbox"/>, iOS <c>CanvasLetterbox</c>) and,
/// for a chosen Canvas, moved sideways to the chosen slice. Plays only while Now Playing is open and the song plays (iOS
/// <c>CanvasLayer</c>). The mark at the top says what's going on (looking, showing, none, or off in Settings) and opens
/// the Canvas menu (iOS <c>CanvasMark</c>): Choose Canvas…, No Canvas for This Song, Automatic Canvas, and Canvas on or
/// off for all songs.
/// </summary>
internal sealed class CanvasLayer
{
    private enum Phase { Looking, Loading, Showing, None, Off, Stopped }

    private readonly Grid _host;
    private readonly Border _scrim;
    private readonly Button _mark;
    private readonly TextBlock _markText;
    private readonly PlayerViewModel _player = App.Services.PlayerViewModel;
    private MediaPlayer? _media;
    private MediaPlayerElement? _element;
    private CancellationTokenSource? _lookup;
    private string? _trackId;
    private bool _visible;
    private bool _shown;
    private Phase _phase = Phase.None;
    private CanvasLetterbox.Box? _bars;
    private double _pan;
    private (double W, double H) _video;
    /// <summary>The clip on screen and its song, so a stalled loop can be loaded again without a new lookup.</summary>
    private CanvasClip? _clip;
    private Track? _clipTrack;
    /// <summary>Once a second while the loop plays on screen: four seconds without its position moving is a stall
    /// (a stalled stream, mostly after skipping several songs in a row). Loaded again twice at most, then dropped for
    /// the cover (iOS <c>CanvasPlayerView.watch</c>).</summary>
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };
    private TimeSpan? _lastPosition;
    private int _still;
    private int _stalls;

    public CanvasLayer(Grid host, Border scrim, Button mark, TextBlock markText)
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
        CanvasVideos.ChoicesChanged += () => host.DispatcherQueue.TryEnqueue(() =>
        {
            _trackId = null;
            if (_visible) Refresh(force: true);
        });
        // The zoomed picture stays inside the view.
        ElementCompositionPreview.GetElementVisual(host).Clip = ElementCompositionPreview.GetElementVisual(host).Compositor.CreateInsetClip();
        host.SizeChanged += (_, _) => Place();
        _watch.Tick += Watch_Tick;
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) => FillMenu(menu);
        mark.Flyout = menu;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mark, T("Canvas"));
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

    // MARK: The menu

    /// <summary>Every Canvas control in one place: what this song shows, its choices, and Canvas on or off for all songs.</summary>
    private void FillMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        var enabled = App.Services.Settings.Values.Canvas;
        var header = new MenuFlyoutItem { Text = _markText.Text, IsEnabled = false };
        menu.Items.Add(header);
        menu.Items.Add(new MenuFlyoutSeparator());
        if (App.Services.Player.Current is { } track && enabled && App.Services.CanvasVideos is not null)
        {
            var choice = CanvasVideos.Choice(track);
            menu.Items.Add(Item(T("Choose Canvas…"), "", "CanvasChoose", () => _ = CanvasChooser.ShowAsync(_mark.XamlRoot, track)));
            if (choice is not CanvasChoice.Off)
                menu.Items.Add(Item(T("No Canvas for This Song"), "", "CanvasNone", () => CanvasVideos.SetChoice(new CanvasChoice.Off(), track)));
            if (choice is not null)
                menu.Items.Add(Item(T("Automatic Canvas"), "", "CanvasAutomatic", () => CanvasVideos.SetChoice(null, track)));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(Item(enabled ? T("Turn Off Canvas for All Songs") : T("Turn On Canvas"), enabled ? "" : "", "CanvasToggle", () =>
        {
            var values = App.Services.Settings.Values;
            values.Canvas = !values.Canvas;
            App.Services.Settings.Save();
            ShellPage.Current?.ShowNotice(values.Canvas ? T("Canvas On") : T("Canvas Off"), InfoBarSeverity.Success);
        }));
    }

    private static MenuFlyoutItem Item(string text, string glyph, string id, Action run)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => run();
        return item;
    }

    // MARK: The clip

    /// <summary>Looks up the current song's clip when the song (or the Canvas setting) changed.</summary>
    private void Refresh(bool force)
    {
        var track = App.Services.Player.Current;
        var enabled = App.Services.Settings.Values.Canvas;
        var key = track is null ? null : YouTubeMusicProvider.CanvasKey(track) + (enabled ? "" : "|off");
        if (!force && key == _trackId) return;
        _trackId = key;
        _lookup?.Cancel();
        Clear();
        _clip = null;
        _clipTrack = null;
        _stalls = 0;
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
        await PlayClipAsync(track, clip, ct);
    }

    private async Task PlayClipAsync(Track track, CanvasClip clip, CancellationToken ct)
    {
        _clip = clip;
        _clipTrack = track;
        SetPhase(Phase.Loading);
        _pan = CanvasVideos.Choice(track) is CanvasChoice.Video chosen ? chosen.Pan : 0;
        _bars = null;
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
        media.PlaybackSession.NaturalVideoSizeChanged += (session, _) =>
        {
            var size = ((double)session.NaturalVideoWidth, (double)session.NaturalVideoHeight);
            _host.DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(media, _media)) return;
                _video = size;
                Place();
            });
        };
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
        // A paused song still shows the Canvas's first frame (it starts moving with the song).
        media.MediaOpened += (_, _) => _host.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(media, _media) || _player.IsPlaying) return;
            media.PlaybackSession.Position = TimeSpan.Zero;
            SetPhase(Phase.Showing);
            FadeIn();
        });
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
        // Burnt-in black bars: looked for in a few frames of the saved clip, then zoomed past.
        if (clip is CanvasClip.File file)
        {
            var bars = await CanvasVideos.BarsAsync(file.Path, ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(media, _media)) return;
            _bars = bars;
            Place();
        }
    }

    /// <summary>Zooms the picture past its black bars and moves a chosen slice into view (on top of filling the view).</summary>
    private void Place()
    {
        if (_element is not { } element) return;
        double w = _host.ActualWidth, h = _host.ActualHeight;
        var placement = CanvasLetterbox.Place(_bars, _video.W, _video.H, w, h, _pan);
        element.CenterPoint = new Vector3((float)w / 2, (float)h / 2, 0);
        element.Scale = new Vector3((float)placement.Scale, (float)placement.Scale, 1);
        element.Translation = new Vector3((float)placement.X, (float)placement.Y, 0);
    }

    /// <summary>The clip runs while Now Playing shows and the song plays.</summary>
    private void UpdatePlayback()
    {
        if (!_visible) _mark.Visibility = Visibility.Collapsed;
        else if (_phase is not Phase.None || _player.HasTrack) _mark.Visibility = Visibility.Visible;
        if (_media is not { } media)
        {
            _watch.Stop();
            return;
        }
        if (_visible && _player.IsPlaying)
        {
            media.Play();
            _still = 0;
            _lastPosition = null;
            _watch.Start();
        }
        else
        {
            media.Pause();
            _watch.Stop();
        }
    }

    private void Watch_Tick(object? sender, object e)
    {
        if (_media is not { } media || !_visible || !_player.IsPlaying)
        {
            _watch.Stop();
            return;
        }
        // Not yet on screen (still loading): the song change's own hand-over waits for it.
        if (!_shown)
        {
            _still = 0;
            _lastPosition = null;
            return;
        }
        var position = media.PlaybackSession.Position;
        // A loop jumping back to its start counts as moving.
        if (_lastPosition is not { } last || Math.Abs((position - last).TotalSeconds) > 0.05)
        {
            _lastPosition = position;
            _still = 0;
            return;
        }
        if (++_still < 4) return;
        _still = 0;
        _lastPosition = null;
        Stalled();
    }

    private void Stalled()
    {
        if (_clip is not { } clip || _clipTrack is not { } track) return;
        var ct = _lookup?.Token ?? CancellationToken.None;
        Clear();
        if (_stalls++ < 2)
        {
            Log.Info("canvas: the loop stalled, loading it again");
            _ = PlayClipAsync(track, clip, ct);
        }
        else
        {
            Log.Info("canvas: the loop stalled for good, dropping it");
            _clip = null;
            _clipTrack = null;
            SetPhase(Phase.Stopped);
        }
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
        _video = default;
        _watch.Stop();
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
            Phase.Stopped => T("The Canvas stopped playing"),
            _ => T("No Canvas for this song"),
        };
        _mark.Visibility = show && _visible ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(_mark, _markText.Text);
        ToolTipService.SetToolTip(_mark, _markText.Text);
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
