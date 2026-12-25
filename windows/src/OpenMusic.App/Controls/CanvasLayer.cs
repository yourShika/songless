using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Support;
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
/// the Canvas menu (iOS <c>CanvasMark</c>): Choose Canvas…, No Canvas for This Song, Automatic Canvas, Loop or Whole
/// Music Video, the whole video's timing, and Canvas on or off for all songs.
///
/// The whole video (<see cref="CanvasFullVideos"/>, <see cref="CanvasVideo"/>) comes over the loop once it is saved and
/// lined up with the song, muted, and is kept in time by <see cref="CanvasVideoSync"/> at every tick of the song (pause,
/// seek, tempo). Never with Spotify's sound; a video that doesn't line up for sure or can't keep up leaves the loop.
/// </summary>
internal sealed class CanvasLayer
{
    private enum Phase { Looking, Loading, Showing, Video, None, Off, Stopped }

    private readonly Grid _host;
    private readonly Border _scrim;
    private readonly UIElement _curtain;
    private readonly Button _mark;
    private readonly TextBlock _markText;
    private readonly PlayerViewModel _player = App.Services.PlayerViewModel;
    private MediaPlayer? _media;
    private MediaPlayerElement? _element;
    /// <summary>A saved clip's next turn: it waits at its start, and before the one on screen ends it comes up over it, so
    /// the loop has no cut and no hitch. (A streamed clip would be loaded twice for that: it repeats by itself.)</summary>
    private (MediaPlayer Media, MediaPlayerElement Element)? _next;
    private readonly DispatcherTimer _turn = new();
    private static readonly TimeSpan TurnFade = TimeSpan.FromMilliseconds(600);
    private CancellationTokenSource? _lookup;
    private string? _trackId;
    /// <summary>The copy of the song that is heard (<see cref="Track.Id"/>, a stand-in's own): the whole video is lined up
    /// with it, the loop with the song (<see cref="_trackId"/>).</summary>
    private string? _heard;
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

    /// <param name="curtain">What lies over the picture and opens when it is ready: the song's colors. The picture
    /// itself can't fade in (a video at half opacity blends with black, not with what is behind it).</param>
    public CanvasLayer(Grid host, UIElement curtain, Border scrim, Button mark, TextBlock markText)
    {
        _host = host;
        _curtain = curtain;
        _scrim = scrim;
        _mark = mark;
        _markText = markText;
        _player.PropertyChanged += Player_PropertyChanged;
        App.Services.Player.PropertyChanged += Song_PropertyChanged;
        // Any setting saved (the volume too): only the Canvas switches matter, and Refresh sees whether they changed.
        App.Services.Settings.Changed += () => host.DispatcherQueue.TryEnqueue(() =>
        {
            if (Wanted) Refresh(force: false);
            UpdateFullWanted();
            UpdateLights();
        });
        _player.PaletteChanged += palette =>
        {
            if (LightsWanted) _lights?.ShowColors(palette);
        };
        WindowSight.Changed += Resume;
        CanvasVideos.ChoicesChanged += () => host.DispatcherQueue.TryEnqueue(LookAgain);
        CanvasVideos.PrivacyTurned += () => host.DispatcherQueue.TryEnqueue(PrivacyTurned);
        // The zoomed picture stays inside the view.
        ElementCompositionPreview.GetElementVisual(host).Clip = ElementCompositionPreview.GetElementVisual(host).Compositor.CreateInsetClip();
        host.SizeChanged += (_, _) => Place();
        _watch.Tick += Watch_Tick;
        _turn.Tick += (_, _) => Turn();
        _hold.Tick += (_, _) =>
        {
            _hold.Stop();
            _holding = null;
            SetFills(_shown);
        };
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) => FillMenu(menu);
        mark.Flyout = menu;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mark, T("Canvas"));
    }

    public bool IsVisible => _visible;

    private bool _covered;
    private SoundPictureView? _lights;

    /// <summary>The Sound Picture that stands in where there is no Canvas.</summary>
    public SoundPictureView? Lights
    {
        get => _lights;
        init => _lights = value;
    }

    /// <summary>Not while a Canvas is looked for: its picture would only flash before the Canvas.</summary>
    private bool LightsWanted => App.Services.Settings.Values.SoundPicture && Wanted && _player.HasTrack && _phase is (Phase.None or Phase.Off or Phase.Stopped);

    private void UpdateLights() => _lights?.Update(LightsWanted, OnScreen);

    /// <summary>Something else shows the Canvas over this one (full screen over Now Playing): the clip waits underneath.</summary>
    public void SetCovered(bool covered)
    {
        if (_covered == covered) return;
        _covered = covered;
        Resume();
    }

    /// <summary>For the self-test: whether a clip is there, and whether it moves.</summary>
    internal string DebugState => $"clip {(_media is null ? "none" : "ready")}, watch {(_watch.IsEnabled ? "running" : "off")}, {_media?.PlaybackSession.PlaybackState} at {_media?.PlaybackSession.Position.TotalSeconds:0.00}, video {_video.W}x{_video.H} ({_media?.PlaybackSession.NaturalVideoWidth}), zoom {_element?.Scale.X:0.00}, bars {_bars}" +
        (_full is { } full && _sync is { } sync
            ? FormattableString.Invariant($"; whole video {(_fullShown ? "shown" : "loading")}, {full.PlaybackSession.PlaybackState} at {full.PlaybackSession.Position.TotalSeconds:0.00} for song {App.Services.Player.ExactTime:0.00} (offset {sync.Offset:0.00}, off by {full.PlaybackSession.Position.TotalSeconds - sync.Target(App.Services.Player.ExactTime):0.00}, lead {sync.Lead:0.00}, rate {full.PlaybackSession.PlaybackRate:0.00})")
            : $"; whole video none ({_videoNote ?? "-"})");

    /// <summary>Open, so the song's clip is looked up and opened. Also behind other windows: it waits there on its first
    /// picture, the right one the moment the window is seen again. Not while minimized or in the tray (it's looked up on
    /// the way back), nor while Game Mode rests it.</summary>
    private bool Wanted => _visible && !_covered && !WindowSight.Away && !GameMode.StopsCanvas;

    /// <summary>Open and to be seen, so the clip runs.</summary>
    private bool OnScreen => Wanted && !WindowSight.OutOfSight;

    /// <summary>Shown or hidden another way: a song that changed meanwhile gets its clip, and the clip runs or waits.</summary>
    private void Resume()
    {
        if (Wanted) Refresh(force: false);
        UpdatePlayback();
    }

    /// <summary>The Canvas takes the cover's place: its picture is on screen, or the song just changed (or a stalled loop
    /// loads again) and the next picture is on its way. Then the cover waits a moment for the lookup, and a little longer
    /// once there is a clip, so going from one Canvas to the next doesn't flash it in between.</summary>
    public bool Fills { get; private set; }

    public event Action? FillsChanged;

    private readonly DispatcherTimer _hold = new();
    private Phase? _holding;

    private void UpdateFills()
    {
        if (_shown || !Fills || _phase is not (Phase.Looking or Phase.Loading or Phase.Showing or Phase.Video))
        {
            _hold.Stop();
            _holding = null;
            SetFills(_shown);
        }
        // Each phase waits once: the same one again (several songs skipped in a row) doesn't start over.
        else if (_holding != _phase)
        {
            _holding = _phase;
            _hold.Stop();
            _hold.Interval = TimeSpan.FromSeconds(_phase == Phase.Looking ? 0.4 : 1.5);
            _hold.Start();
        }
    }

    private void SetFills(bool fills)
    {
        if (Fills == fills) return;
        Fills = fills;
        FillsChanged?.Invoke();
    }

    /// <summary>Now Playing opened or closed.</summary>
    public void SetVisible(bool visible)
    {
        _visible = visible;
        Resume();
    }

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Service) or nameof(PlayerViewModel.HasTrack):
                if (Wanted) Refresh(force: false);
                else if (WindowSight.Rests && _trackId is not null && App.Services.Player.Current is { } now && YouTubeMusicProvider.CanvasKey(now) != _trackId) Drop();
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
        if (enabled) AddVideoItems(menu);
        menu.Items.Add(Item(enabled ? T("Turn Off Canvas for All Songs") : T("Turn On Canvas"), enabled ? "" : "", "CanvasToggle", () =>
        {
            var values = App.Services.Settings.Values;
            values.Canvas = !values.Canvas;
            App.Services.Settings.Save();
            ShellPage.Current?.ShowNotice(values.Canvas ? T("Canvas On") : T("Canvas Off"), InfoBarSeverity.Success);
        }));
    }

    /// <summary>Loop or Whole Music Video, why the whole video isn't there, and its timing while it plays.</summary>
    private void AddVideoItems(MenuFlyout menu)
    {
        var video = App.Services.Settings.Values.CanvasVideo;
        menu.Items.Add(Mode(T("Loop"), "CanvasLoop", !video, false));
        menu.Items.Add(Mode(T("Whole Music Video"), "CanvasWholeVideo", video, true));
        if (video && _videoNote is { } note) menu.Items.Add(new MenuFlyoutItem { Text = note, IsEnabled = false });
        if (_fullShown && _fullVideo is { } ready && _fullTrack is { } track)
        {
            var nudge = CanvasFullVideos.Nudge(track, ready.VideoId);
            var timing = new MenuFlyoutSubItem { Text = T("Video Timing"), Icon = new FontIcon { Glyph = "\uE916" } };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(timing, "CanvasTiming");
            timing.Items.Add(new MenuFlyoutItem
            {
                Text = Math.Abs(nudge) < 0.001 ? T("As Lined Up") : F("Moved by {0}", Seconds(nudge, signed: true)),
                IsEnabled = false,
            });
            timing.Items.Add(new MenuFlyoutSeparator());
            foreach (var (step, id) in new[] { (CanvasVideo.SmallStep, "CanvasEarlierSmall"), (CanvasVideo.LargeStep, "CanvasEarlierLarge"), (-CanvasVideo.SmallStep, "CanvasLaterSmall"), (-CanvasVideo.LargeStep, "CanvasLaterLarge") })
            {
                var text = step > 0 ? F("Picture {0} Earlier", Seconds(step, signed: false)) : F("Picture {0} Later", Seconds(-step, signed: false));
                timing.Items.Add(Item(text, step > 0 ? "\uE892" : "\uE893", id, () => Nudge(track, ready, CanvasVideo.Nudged(CanvasFullVideos.Nudge(track, ready.VideoId), step))));
            }
            if (Math.Abs(nudge) >= 0.001)
            {
                timing.Items.Add(new MenuFlyoutSeparator());
                timing.Items.Add(Item(T("Reset Timing"), "\uE777", "CanvasTimingReset", () => Nudge(track, ready, 0)));
            }
            menu.Items.Add(timing);
        }
        menu.Items.Add(new MenuFlyoutSeparator());

        RadioMenuFlyoutItem Mode(string text, string id, bool on, bool whole)
        {
            var item = new RadioMenuFlyoutItem { Text = text, GroupName = "CanvasMode", IsChecked = on };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, id);
            item.Click += (_, _) =>
            {
                var values = App.Services.Settings.Values;
                if (values.CanvasVideo == whole) return;
                values.CanvasVideo = whole;
                App.Services.Settings.Save();
            };
            return item;
        }
    }

    /// <summary>"0.1 s", "+1 s", in the app's language.</summary>
    private static string Seconds(double value, bool signed) =>
        (signed && value > 0 ? "+" : "") + value.ToString("0.0#", System.Globalization.CultureInfo.CurrentCulture) + " s";

    private static MenuFlyoutItem Item(string text, string glyph, string id, Action run)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => run();
        return item;
    }

    // MARK: The clip

    /// <summary>What the loop goes by: the song (a stand-in's original) and whether Canvas is on.</summary>
    private static string LoopKey(Track track) => YouTubeMusicProvider.CanvasKey(track) + (App.Services.Settings.Values.Canvas ? "" : "|off");

    /// <summary>Looks up the current song's clip when the song (or the Canvas setting) changed.</summary>
    private void Refresh(bool force)
    {
        var track = App.Services.Player.Current;
        var enabled = App.Services.Settings.Values.Canvas;
        var key = track is null ? null : LoopKey(track);
        if (!force && key == _trackId) return;
        _trackId = key;
        _heard = track?.Id;
        _lookup?.Cancel();
        Clear();
        _videoNote = null;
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

    /// <summary>What was found, or is being looked for, doesn't count any more. Out of sight the lookup only ends: the song is
    /// looked up on the way back.</summary>
    private void LookAgain()
    {
        _trackId = null;
        if (Wanted)
        {
            Refresh(force: true);
            return;
        }
        _lookup?.Cancel();
        _fullLookup?.Cancel();
    }

    /// <summary>A Private Session began or ended while one of the listener's files plays. A saved loop on screen stays; a whole
    /// video that isn't there yet is looked for anew, by what may be asked now.</summary>
    private void PrivacyTurned()
    {
        if (_clip is not CanvasClip.File || _phase == Phase.None)
        {
            LookAgain();
            return;
        }
        if (_fullLookup is null || _fullFound) return;
        ClearFull();
        _videoNote = null;
        UpdatePlayback();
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
        var media = Player(item);
        media.IsLoopingEnabled = clip is not CanvasClip.File;
        if (clip is CanvasClip.File) media.MediaEnded += TurnMissed;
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
                    Ready();
                });
        };
        // A paused song still shows the Canvas's first frame (it starts moving with the song), and so does a window behind
        // others (it starts moving once that is seen).
        media.MediaOpened += (_, _) => _host.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(media, _media) || (OnScreen && _player.IsPlaying)) return;
            media.PlaybackSession.Position = TimeSpan.Zero;
            Ready();
        });
        media.MediaFailed += (_, e) => _host.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(media, _media)) return;
            Log.Info($"canvas: the clip didn't play ({e.Error} 0x{e.ExtendedErrorCode?.HResult:X8}: {e.ErrorMessage})");
            Clear();
            SetPhase(Phase.None);
        });
        _measuring = clip is CanvasClip.File;
        _media = media;
        _element = Screen(media);
        UpdatePlayback();
        // Burnt-in black bars: looked for in a few frames of the saved clip, then zoomed past. The picture waits for that
        // (not long), so the bars don't show first and jump away.
        if (clip is CanvasClip.File file)
        {
            var measured = CanvasVideos.BarsAsync(file.Path, ct);
            await Task.WhenAny(measured, Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None));
            if (ct.IsCancellationRequested || !ReferenceEquals(media, _media)) return;
            _measuring = false;
            if (measured.IsCompletedSuccessfully)
            {
                _bars = measured.Result;
                Place();
            }
            if (_waiting) Ready();
            if (measured.IsCompleted) return;
            var bars = await measured;
            if (ct.IsCancellationRequested || !ReferenceEquals(media, _media)) return;
            _bars = bars;
            Place();
        }
    }

    private static MediaPlayer Player(MediaPlaybackItem item)
    {
        var media = new MediaPlayer { IsMuted = true, AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Other, Source = item };
        media.CommandManager.IsEnabled = false; // Not the song: keep it out of the media keys and Windows' media flyout.
        return media;
    }

    private MediaPlayerElement Screen(MediaPlayer media)
    {
        var element = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };
        element.SetMediaPlayer(media);
        _host.Children.Add(element);
        return element;
    }

    // MARK: The whole video

    private MediaPlayer? _full;
    private MediaPlayerElement? _fullElement;
    private CanvasVideoSync? _sync;
    private CanvasFullVideos.Ready? _fullVideo;
    private Track? _fullTrack;
    /// <summary>The whole video's lookup for this song: set once it started, so it runs once per song.</summary>
    private CancellationTokenSource? _fullLookup;
    /// <summary>That lookup brought the video, also when it was given up since.</summary>
    private bool _fullFound;
    /// <summary>The whole video is on screen over the loop.</summary>
    private bool _fullShown;
    /// <summary>Why the whole video isn't on screen (the menu says it), or null.</summary>
    private string? _videoNote;
    private (double W, double H) _fullSize;
    private CanvasLetterbox.Box? _fullBars;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private (double Time, double At)? _lastSong;
    /// <summary>It was out of sight or away: the next steer starts afresh.</summary>
    private bool _resteer;

    /// <summary>The loop is on screen and the whole video was chosen: looked for once per song, a few seconds on (songs
    /// skipped through ask for nothing).</summary>
    private void StartFull()
    {
        if (_fullLookup is not null || !CanvasFullVideos.Chosen || !OnScreen || _phase != Phase.Showing || App.Services.Player.Current is not { } playing) return;
        var lookup = new CancellationTokenSource();
        _fullLookup = lookup;
        if (!CanvasVideo.Allowed(playing))
        {
            _videoNote = T("The whole video doesn't play along with Spotify's sound.");
            return;
        }
        _videoNote = T("Loading the whole video…");
        _ = LoadFullAsync(playing, _trackId, lookup.Token);
    }

    private async Task LoadFullAsync(Track playing, string? key, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), ct);
            var outcome = await CanvasFullVideos.PrepareAsync(playing, ct);
            if (ct.IsCancellationRequested || key != _trackId) return;
            _videoNote = outcome.Note;
            if (outcome.Video is { } ready && CanvasFullVideos.Chosen) OpenFull(playing, ready);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Loop or whole video was switched in the menu (or Canvas off).</summary>
    private void UpdateFullWanted()
    {
        if (CanvasFullVideos.Chosen)
        {
            if (Wanted) StartFull();
            return;
        }
        if (_fullLookup is null && _full is null) return;
        ClearFull();
        _videoNote = null;
        if (_phase == Phase.Video) SetPhase(_media is null ? Phase.None : Phase.Showing);
        UpdatePlayback();
    }

    private void OpenFull(Track playing, CanvasFullVideos.Ready ready)
    {
        ClearFull(keepLookup: true);
        _fullFound = true;
        _fullVideo = ready;
        _fullTrack = playing;
        var sync = new CanvasVideoSync(ready.Offset + CanvasFullVideos.Nudge(playing, ready.VideoId), ready.Length > 0 ? ready.Length : double.MaxValue);
        _sync = sync;
        var media = Player(new MediaPlaybackItem(MediaSource.CreateFromUri(new Uri(ready.Path))));
        media.IsLoopingEnabled = false;
        var element = Screen(media);
        element.Opacity = 0;
        Canvas.SetZIndex(element, 5);
        (_full, _fullElement) = (media, element);
        Log.Info(FormattableString.Invariant($"canvas: {playing.Title}: the whole video {ready.VideoId}, {ready.Length:0} s, song starts at {ready.Offset:0.00} s in it"));
        media.PlaybackSession.NaturalVideoSizeChanged += (session, _) =>
        {
            var size = ((double)session.NaturalVideoWidth, (double)session.NaturalVideoHeight);
            _host.DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(media, _full)) return;
                _fullSize = size;
                Place();
            });
        };
        media.MediaOpened += (_, _) => _host.DispatcherQueue.TryEnqueue(async () =>
        {
            if (!ReferenceEquals(media, _full)) return;
            if (ready.Length <= 0 && media.PlaybackSession.NaturalDuration > TimeSpan.Zero)
                _sync = new CanvasVideoSync(sync.Offset, media.PlaybackSession.NaturalDuration.TotalSeconds);
            Steer();
            // Its picture at the song's place is decoded meanwhile.
            await Task.Delay(400);
            if (ReferenceEquals(media, _full)) ShowFull();
        });
        media.MediaFailed += (_, e) => _host.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(media, _full)) return;
            Log.Info($"canvas: the whole video didn't play ({e.Error} 0x{e.ExtendedErrorCode?.HResult:X8}: {e.ErrorMessage})");
            GiveUpFull(T("The whole video couldn't be loaded."));
        });
        _ = MeasureFullBarsAsync(ready.Path, media);
    }

    private async Task MeasureFullBarsAsync(string path, MediaPlayer media)
    {
        try
        {
            var bars = await CanvasVideos.BarsAsync(path, _fullLookup?.Token ?? CancellationToken.None);
            if (!ReferenceEquals(media, _full)) return;
            _fullBars = bars;
            Place();
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Over the loop, which waits paused underneath.</summary>
    private void ShowFull()
    {
        if (_fullShown || _fullElement is not { } element) return;
        _fullShown = true;
        _videoNote = null;
        var fade = new Storyboard();
        Animate(fade, element, 1, 400);
        fade.Completed += (_, _) =>
        {
            element.Opacity = 1;
            fade.Stop();
        };
        fade.Begin();
        if (!_shown) FadeIn();
        SetPhase(Phase.Video);
        UpdatePlayback();
    }

    /// <summary>The song's time moved (a tick, a seek), its tempo changed, or it paused: the video follows.</summary>
    private void Song_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerController.Current)) HeardChanged();
        if (_full is null || e.PropertyName is not (nameof(PlayerController.CurrentTime) or nameof(PlayerController.HeardRate))) return;
        var player = App.Services.Player;
        var now = _clock.Elapsed.TotalSeconds;
        // More than a second away from where it would be: the song jumped (a seek), which isn't the video's fault.
        if (_lastSong is { } last && Math.Abs(player.CurrentTime - (last.Time + (_player.IsPlaying ? (now - last.At) * player.HeardRate : 0))) > 1) _sync?.SongJumped();
        _lastSong = (player.CurrentTime, now);
        Steer();
    }

    /// <summary>
    /// Another copy of the same song plays (another version chosen in Now Playing, a stand-in after a failed load): the
    /// loop stays, but the whole video was lined up with the copy before, its intro and length, so it goes and is looked
    /// up again for the copy heard now (<see cref="YouTubeMusicProvider.CanvasHeardKey"/>). A new song is
    /// <see cref="Refresh"/>'s.
    /// </summary>
    private void HeardChanged()
    {
        if (App.Services.Player.Current is not { } now || now.Id == _heard || _trackId is null || LoopKey(now) != _trackId) return;
        _heard = now.Id;
        if (_fullLookup is null && _full is null) return;
        ClearFull();
        _videoNote = null;
        if (_phase == Phase.Video) SetPhase(_media is null ? Phase.None : Phase.Showing);
        // Looked up again from here while the loop shows (StartFull).
        UpdatePlayback();
    }

    /// <summary>One step of keeping the video with the song (<see cref="CanvasVideoSync"/>).</summary>
    private void Steer()
    {
        if (_full is not { } media || _sync is not { } sync) return;
        var session = media.PlaybackSession;
        if (!OnScreen)
        {
            // Nobody sees it: it waits, and picks up where the song is when seen again.
            media.Pause();
            _resteer = true;
            return;
        }
        if (_resteer)
        {
            _resteer = false;
            sync.SongJumped();
        }
        var player = App.Services.Player;
        var playing = _player.IsPlaying;
        // As fast as the song is heard: after a Flow transition that may be a bend, not the song's own tempo.
        var rate = Math.Clamp(player.HeardRate, 0.25, 4);
        if (Math.Abs(session.PlaybackRate - rate) > 0.001) session.PlaybackRate = rate;
        switch (sync.Next(player.ExactTime, session.Position.TotalSeconds, playing, _clock.Elapsed.TotalSeconds))
        {
            case CanvasVideoSync.Step.Seek seek:
                session.Position = TimeSpan.FromSeconds(seek.To);
                if (playing) media.Play();
                else media.Pause();
                break;
            case CanvasVideoSync.Step.Hold hold:
                media.Pause();
                if (Math.Abs(session.Position.TotalSeconds - hold.At) > 0.2) session.Position = TimeSpan.FromSeconds(hold.At);
                break;
            case CanvasVideoSync.Step.GiveUp:
                Log.Info("canvas: the whole video doesn't keep up with the song, back to the loop");
                GiveUpFull(T("The video didn't keep up with the song, so the loop plays."));
                break;
            default:
                if (!playing) media.Pause();
                else if (session.PlaybackState != MediaPlaybackState.Playing) media.Play();
                break;
        }
    }

    /// <summary>The listener moved the picture earlier or later (seconds; plus: earlier), saved by song and video.</summary>
    private void Nudge(Track track, CanvasFullVideos.Ready ready, double nudge)
    {
        CanvasFullVideos.SetNudge(track, ready.VideoId, nudge);
        if (_sync is not { } sync || !ReferenceEquals(ready, _fullVideo)) return;
        sync.Offset = ready.Offset + nudge;
        sync.SongJumped();
        Steer();
    }

    /// <summary>Back to the loop for this song, saying why.</summary>
    private void GiveUpFull(string note)
    {
        ClearFull(keepLookup: true);
        _videoNote = note;
        if (_phase == Phase.Video) SetPhase(_media is null ? Phase.None : Phase.Showing);
        UpdatePlayback();
    }

    private void ClearFull(bool keepLookup = false)
    {
        if (!keepLookup)
        {
            _fullLookup?.Cancel();
            _fullLookup = null;
            _fullFound = false;
        }
        var (media, element) = (_full, _fullElement);
        (_full, _fullElement, _sync, _fullVideo, _fullTrack, _fullBars, _lastSong) = (null, null, null, null, null, null, null);
        _fullSize = default;
        _fullShown = false;
        _resteer = false;
        if (media is null && element is null) return;
        media?.Pause();
        _ = LetGoAsync(media, element);
    }

    // MARK: Turns of a saved clip

    /// <summary>The second player gets the clip once the first picture is on screen: songs skipped through need only one.</summary>
    private void PrepareNext()
    {
        if (_next is not null || _clip is not CanvasClip.File file) return;
        var media = Player(new MediaPlaybackItem(MediaSource.CreateFromUri(new Uri(file.Path))));
        media.MediaEnded += TurnMissed;
        var element = Screen(media);
        element.Opacity = 0;
        _next = (media, element);
        Place();
    }

    /// <summary>Waits for the moment the clip on screen is about to end.</summary>
    private void FollowTurn()
    {
        _turn.Stop();
        if (_media is not { IsLoopingEnabled: false } media || !OnScreen || !_player.IsPlaying) return;
        var length = media.PlaybackSession.NaturalDuration;
        var left = length - Fade(length) - media.PlaybackSession.Position;
        // Its length isn't known yet: looked at again in a moment.
        _turn.Interval = length <= TimeSpan.Zero ? TimeSpan.FromSeconds(0.5) : left < TimeSpan.FromMilliseconds(10) ? TimeSpan.FromMilliseconds(10) : left;
        _turn.Start();
    }

    private static TimeSpan Fade(TimeSpan length) => length / 4 < TurnFade ? length / 4 : TurnFade;

    private void Turn()
    {
        _turn.Stop();
        if (_media is not { } media || _element is not { } element) return;
        var length = media.PlaybackSession.NaturalDuration;
        if (!_shown || length <= TimeSpan.Zero || media.PlaybackSession.Position < length - Fade(length) - TimeSpan.FromMilliseconds(60))
        {
            FollowTurn();
            return;
        }
        // Not there yet: the one on screen starts again itself when it ends.
        if (_next is not { } next || next.Media.PlaybackSession.NaturalDuration <= TimeSpan.Zero) return;
        (_media, _element, _next) = (next.Media, next.Element, (media, element));
        Canvas.SetZIndex(element, 0);
        Canvas.SetZIndex(next.Element, 1);
        next.Media.Play();
        var fade = new Storyboard();
        Animate(fade, next.Element, 1, (int)Fade(length).TotalMilliseconds);
        fade.Completed += (_, _) =>
        {
            // Stays up once the fade lets go of it.
            next.Element.Opacity = 1;
            fade.Stop();
            if (_next is not { } old || !ReferenceEquals(old.Media, media)) return;
            element.Opacity = 0;
            media.Pause();
            media.PlaybackSession.Position = TimeSpan.Zero;
        };
        fade.Begin();
        FollowTurn();
    }

    /// <summary>It ended with nothing to take over: from its start again.</summary>
    private void TurnMissed(MediaPlayer media, object args) => _host.DispatcherQueue.TryEnqueue(() =>
    {
        if (!ReferenceEquals(media, _media)) return;
        media.PlaybackSession.Position = TimeSpan.Zero;
        UpdatePlayback();
    });

    /// <summary>The clip is still looked through for black bars; its picture came meanwhile and waits.</summary>
    private bool _measuring, _waiting;

    /// <summary>The first picture is there: on screen with it, once its black bars are known.</summary>
    private void Ready()
    {
        _waiting = _measuring;
        if (_waiting) return;
        if (_video.W <= 0) Place();
        FadeIn();
        SetPhase(_fullShown ? Phase.Video : Phase.Showing);
        PrepareNext();
        StartFull();
    }

    private static (double W, double H) SizeOf(MediaPlayer? media) =>
        media?.PlaybackSession is { } session ? (session.NaturalVideoWidth, session.NaturalVideoHeight) : default;

    /// <summary>Zooms the picture past its black bars and moves a chosen slice into view (on top of filling the view).</summary>
    private void Place()
    {
        if ((_element ?? _fullElement) is not { } element) return;
        double w = _host.ActualWidth, h = _host.ActualHeight;
        // Drawn by the processor, a video's size comes without NaturalVideoSizeChanged telling.
        if (_video.W <= 0) _video = SizeOf(_media);
        if (_fullSize.W <= 0) _fullSize = SizeOf(_full);
        var placement = CanvasLetterbox.Place(_bars, _video.W, _video.H, w, h, _pan);
        if (_element is not null) Put(element);
        if (_next is { } next) Put(next.Element);
        if (_fullElement is { } full)
        {
            placement = CanvasLetterbox.Place(_fullBars, _fullSize.W, _fullSize.H, w, h, _pan);
            Put(full);
        }

        void Put(MediaPlayerElement e)
        {
            e.CenterPoint = new Vector3((float)w / 2, (float)h / 2, 0);
            e.Scale = new Vector3((float)placement.Scale, (float)placement.Scale, 1);
            e.Translation = new Vector3((float)placement.X, (float)placement.Y, 0);
        }
    }

    /// <summary>The clip runs while Now Playing shows and the song plays.</summary>
    private void UpdatePlayback()
    {
        UpdateLights();
        if (!_visible) _mark.Visibility = Visibility.Collapsed;
        else if (_phase is not Phase.None || _player.HasTrack) _mark.Visibility = Visibility.Visible;
        WindowSight.Moves(this, (_media is not null || _full is not null) && _visible && !_covered && _player.IsPlaying);
        if (_fullShown)
        {
            // The loop waits underneath, for when the whole video gives up.
            _media?.Pause();
            _next?.Media.Pause();
            _watch.Stop();
            _turn.Stop();
            Steer();
            return;
        }
        if (_phase == Phase.Showing) StartFull();
        if (_media is not { } media)
        {
            _watch.Stop();
            _turn.Stop();
            return;
        }
        if (OnScreen && _player.IsPlaying)
        {
            media.Play();
            FollowTurn();
            _still = 0;
            _lastPosition = null;
            _watch.Start();
        }
        else
        {
            media.Pause();
            _next?.Media.Pause();
            _watch.Stop();
            _turn.Stop();
        }
    }

    private void Watch_Tick(object? sender, object e)
    {
        if (_media is not { } media || !OnScreen || !_player.IsPlaying)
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

    /// <summary>No clips are looked up in Game Mode, nor for a minimized window: the next song shows its cover, not the last
    /// one's Canvas. Once the game is over or the window is back, the song playing then gets its own.</summary>
    private void Drop()
    {
        _lookup?.Cancel();
        Clear();
        _trackId = null;
        _clip = null;
        _clipTrack = null;
        SetPhase(Phase.None, show: false);
    }

    private void FadeIn()
    {
        if (_shown) return;
        _shown = true;
        _fade = new Storyboard();
        _host.Opacity = 1;
        Animate(_fade, _curtain, 0, 600);
        Animate(_fade, _scrim, 1, 600);
        _fade.Begin();
        UpdateFills();
    }

    private void Clear()
    {
        ClearFull();
        _shown = false;
        // A finished fade holds its value over what is set here: the scrim would stay, dark, with no picture.
        _fade?.Stop();
        _fade = null;
        _curtain.Opacity = 1;
        _host.Opacity = 0;
        _scrim.Opacity = 0;
        _video = default;
        _measuring = _waiting = false;
        _watch.Stop();
        _turn.Stop();
        if (_next is { } next)
        {
            _next = null;
            next.Media.Pause();
            _ = LetGoAsync(next.Media, next.Element);
        }
        var (media, element) = (_media, _element);
        (_media, _element) = (null, null);
        WindowSight.Moves(this, false);
        if (media is null && element is null) return;
        media?.Pause();
        _ = LetGoAsync(media, element);
    }

    /// <summary>Let go of a clip once the colors are drawn over it: its picture goes black the moment the player is gone,
    /// which is before anything set here reaches the screen.</summary>
    private async Task LetGoAsync(MediaPlayer? media, MediaPlayerElement? element)
    {
        await Task.Delay(120);
        try
        {
            element?.SetMediaPlayer(null);
            if (element is not null) _host.Children.Remove(element);
            if (media is null) return;
            media.Source = null;
            media.Dispose();
        }
        catch (Exception e)
        {
            Log.Info($"canvas: letting go of a clip failed ({e.Message})");
        }
    }

    private void SetPhase(Phase phase, bool show = true)
    {
        _phase = phase;
        UpdateLights();
        _markText.Text = phase switch
        {
            Phase.Looking => T("Looking for a Canvas…"),
            Phase.Loading => T("Loading the Canvas…"),
            Phase.Showing => T("Canvas from the music video"),
            Phase.Video => T("The music video, in time with the song"),
            Phase.Off => T("Canvas is off in Settings"),
            Phase.Stopped => T("The Canvas stopped playing"),
            _ => T("No Canvas for this song"),
        };
        _mark.Visibility = show && _visible ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(_mark, _markText.Text);
        ToolTipService.SetToolTip(_mark, _markText.Text);
        UpdateFills();
    }

    private Storyboard? _fade;

    private static void Animate(Storyboard story, UIElement target, double to, int ms)
    {
        var animation = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms), EnableDependentAnimation = true };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Opacity");
        story.Children.Add(animation);
    }
}
