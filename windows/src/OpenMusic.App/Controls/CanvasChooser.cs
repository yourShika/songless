using System.Numerics;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// Choose Canvas… in the Canvas menu (iOS <c>CanvasChooser</c> and <c>CanvasEditor</c>): YouTube videos for the song (the
/// search can be refined with AMV, Edit, MV or Live; it searches only when asked, each query once), then the editor for
/// the chosen one: the stretch loops live in a portrait frame like the Canvas, the filmstrip shows the whole video with a
/// frame to drag, the length goes from 5 to 15 seconds, and a sideways drag on the preview moves the slice across a
/// landscape picture. Use as Canvas cuts exactly that and keeps the choice (<see cref="CanvasChoices"/>).
/// </summary>
internal sealed class CanvasChooser
{
    /// <summary>Search words, not translated: they refine a YouTube search.</summary>
    public static readonly string[] Chips = ["AMV", "Edit", "MV", "Live"];
    private const int ThumbCount = 12;
    private const double StripWidth = 480;
    private const double StripHeight = 50;
    private const double FrameWidth = 252;
    private const double FrameHeight = 448;

    private readonly Track _song;
    private readonly ICanvasVideos _videos;
    private readonly ContentDialog _dialog = new();
    private readonly Grid _pages = new();
    private readonly Dictionary<string, IReadOnlyList<Track>> _cache = [];
    private readonly TextBox _query = new() { PlaceholderText = T("Search YouTube"), MinWidth = 360 };
    private readonly List<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton> _chipButtons = [];
    private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ProgressRing _searching = new() { Width = 24, Height = 24, IsActive = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ListView _results = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, MaxHeight = 420 };
    private string? _chip;
    private bool _isClosed;
    private CancellationTokenSource? _work;
    private Editor? _editor;

    private CanvasChooser(Track song, ICanvasVideos videos)
    {
        _song = song;
        _videos = videos;
    }

    public static async Task ShowAsync(XamlRoot? root, Track song)
    {
        if (root is null || App.Services.CanvasVideos is not { } videos) return;
        var chooser = new CanvasChooser(song, videos);
        await chooser.RunAsync(root);
    }

#if DEBUG
    /// <summary>The open chooser, for the self-test (<c>canvas-open &lt;i&gt;</c>).</summary>
    internal static CanvasChooser? Current { get; private set; }

    internal void OpenResult(int index)
    {
        if (_results.Items.ElementAtOrDefault(index) is FrameworkElement { Tag: Track video }) Open(video);
    }

#endif

    private async Task RunAsync(XamlRoot root)
    {
#if DEBUG
        Current = this;
        _dialog.Closed += (_, _) => Current = null;
#endif
        _dialog.XamlRoot = root;
        _dialog.Title = T("Choose Canvas");
        _dialog.CloseButtonText = T("Cancel");
        _dialog.PrimaryButtonText = T("Use as Canvas");
        _dialog.IsPrimaryButtonEnabled = false;
        _dialog.DefaultButton = ContentDialogButton.Primary;
        _dialog.Resources["ContentDialogMaxWidth"] = 960.0;
        _dialog.Resources["ContentDialogMaxHeight"] = 900.0;
        AutomationProperties.SetAutomationId(_dialog, "CanvasChooser");
        _dialog.PrimaryButtonClick += Primary_Click;
        _dialog.Closed += (_, _) =>
        {
            _isClosed = true;
            _work?.Cancel();
            _editor?.Dispose();
        };
        _pages.MinWidth = 760;
        _pages.MinHeight = 520;
        _pages.Children.Add(SearchPage());
        _dialog.Content = _pages;
        // Without "(feat. …)" and the like, which keep YouTube from finding the official video.
        _query.Text = CanvasMatching.Query(_song);
        _ = SearchAsync();
        await Dialogs.ShowAsync(_dialog);
    }

    // MARK: Search

    private FrameworkElement SearchPage()
    {
        var page = new Grid { RowSpacing = 10 };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        AutomationProperties.SetAutomationId(_query, "CanvasSearchBox");
        AutomationProperties.SetName(_query, T("Search YouTube"));
        _query.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            _ = SearchAsync();
        };
        bar.Children.Add(_query);
        var search = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        AutomationProperties.SetName(search, T("Search"));
        AutomationProperties.SetAutomationId(search, "CanvasSearch");
        search.Click += (_, _) => _ = SearchAsync();
        bar.Children.Add(search);
        bar.Children.Add(_searching);
        page.Children.Add(bar);

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var word in Chips)
        {
            var chip = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = word, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 4, 14, 5) };
            AutomationProperties.SetAutomationId(chip, "CanvasChip" + word);
            chip.Click += (_, _) =>
            {
                _chip = chip.IsChecked == true ? word : null;
                foreach (var other in _chipButtons) other.IsChecked = (string)other.Content == _chip;
                _ = SearchAsync();
            };
            _chipButtons.Add(chip);
            chips.Children.Add(chip);
        }
        Grid.SetRow(chips, 1);
        page.Children.Add(chips);
        var footer = new TextBlock
        {
            Text = T("Adds a word to the search: AMV and Edit find fan-made clips, MV the official music video, Live a concert."),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"),
            TextWrapping = TextWrapping.Wrap,
        };
        var info = new StackPanel { Children = { footer, _state } };
        Grid.SetRow(info, 2);
        page.Children.Add(info);
        AutomationProperties.SetAutomationId(_results, "CanvasResults");
        AutomationProperties.SetName(_results, T("Choose Canvas"));
        _results.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement { Tag: Track video }) Open(video);
        };
        Grid.SetRow(_results, 3);
        page.Children.Add(_results);
        return page;
    }

    private string FullQuery => string.Join(' ', new[] { _query.Text.Trim(), _chip }.Where(s => !string.IsNullOrEmpty(s)));

    private async Task SearchAsync()
    {
        var wanted = FullQuery;
        if (wanted.Length == 0) return;
        if (_cache.TryGetValue(wanted, out var known))
        {
            ShowResults(known);
            return;
        }
        _searching.IsActive = true;
        _state.Text = "";
        try
        {
            // The ones that fit the song first.
            var found = await CanvasMatching.SearchAsync(wanted, _song, q => _videos.SearchAsync(q, CancellationToken.None), () => !_isClosed && wanted == FullQuery);
            _cache[wanted] = found;
            Log.Info($"canvas: chooser: \"{wanted}\" gave {found.Count} videos");
            if (wanted == FullQuery) ShowResults(found);
        }
        catch (Exception e)
        {
            if (wanted == FullQuery) _state.Text = e.Message;
            Log.Info($"canvas: chooser search failed ({e.GetType().Name}: {e.Message})");
        }
        finally
        {
            _searching.IsActive = false;
        }
    }

    private void ShowResults(IReadOnlyList<Track> videos)
    {
        _state.Text = videos.Count == 0 ? T("No videos found") : "";
        _results.Items.Clear();
        foreach (var video in videos) _results.Items.Add(Row(video));
    }

    /// <summary>A video: thumbnail, title, channel and length, and a mark on official music videos.</summary>
    private static FrameworkElement Row(Track video)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4), Tag = video };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var art = new ArtworkView { Width = 112, Height = 63, CornerRadius = new CornerRadius(6), Source = video.Artwork?.Url(240), Pixels = 224 };
        row.Children.Add(art);
        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = video.Title, FontWeight = Microsoft.UI.Text.FontWeights.Medium, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (video.Extra.GetValueOrDefault("musicVideoType") == "MUSIC_VIDEO_TYPE_OMV")
            meta.Children.Add(new Border
            {
                Padding = new Thickness(6, 1, 6, 2),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x4D, 0x1E, 0xD7, 0x60)),
                Child = new TextBlock { Text = T("Official"), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold },
            });
        var detail = string.Join(" · ", new[] { video.ArtistLine, video.Duration is { } d ? Clock(d) : "" }.Where(s => s.Length > 0));
        meta.Children.Add(new TextBlock { Text = detail, Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(meta);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        AutomationProperties.SetName(row, video.Title);
        return row;
    }

    public static string Clock(double seconds)
    {
        var s = Math.Max(0, (int)Math.Floor(seconds));
        return $"{s / 60}:{s % 60:00}";
    }

    // MARK: Editor

    private void Open(Track video)
    {
        _work?.Cancel();
        _editor?.Dispose();
        var work = new CancellationTokenSource();
        _work = work;
        _editor = new Editor(this, video, work.Token);
        _pages.Children[0].Visibility = Visibility.Collapsed;
        if (_pages.Children.Count > 1) _pages.Children.RemoveAt(1);
        _pages.Children.Add(_editor.Root);
        _dialog.Title = video.Title;
    }

    private void Back()
    {
        _work?.Cancel();
        _editor?.Dispose();
        _editor = null;
        if (_pages.Children.Count > 1) _pages.Children.RemoveAt(1);
        _pages.Children[0].Visibility = Visibility.Visible;
        _dialog.Title = T("Choose Canvas");
        _dialog.IsPrimaryButtonEnabled = false;
    }

    private async void Primary_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_editor is not { Source: { } source } editor) return;
        var deferral = args.GetDeferral();
        sender.IsPrimaryButtonEnabled = false;
        editor.Cutting(true);
        try
        {
            var choice = editor.Choice;
            var file = await _videos.CutAsync(choice, source, CancellationToken.None);
            Log.Info($"canvas: chosen Canvas cut to {Path.GetFileName(file)}");
            CanvasVideos.SetChoice(choice, _song);
        }
        catch (Exception e)
        {
            args.Cancel = true;
            editor.Cutting(false);
            sender.IsPrimaryButtonEnabled = true;
            Log.Info($"canvas: cutting the chosen Canvas failed: {e.Message}");
            editor.Fail(F("Couldn't cut the Canvas: {0}", e.Message));
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>Picks the stretch of one video that becomes the Canvas.</summary>
    private sealed class Editor : IDisposable
    {
        private readonly CanvasChooser _owner;
        private readonly Track _clip;
        private readonly CancellationToken _ct;
        private readonly Grid _frame = new() { Width = FrameWidth, Height = FrameHeight, CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
        private readonly MediaPlayerElement _element = new() { AreTransportControlsEnabled = false, Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
        private readonly MediaPlayer _player = new() { IsMuted = true, AutoPlay = true, AudioCategory = MediaPlayerAudioCategory.Other };
        private readonly Border _panHint = new() { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(10), Padding = new Thickness(10, 5, 10, 6), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0x20, 0x20, 0x20)) };
        private readonly Grid _strip = new() { Width = StripWidth, Height = StripHeight, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0x80, 0x80, 0x80)), IsTabStop = true, UseSystemFocusVisuals = true };
        private readonly StackPanel _thumbs = new() { Orientation = Orientation.Horizontal };
        private readonly Border _dimLeft = new() { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Border _dimRight = new() { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Right };
        private readonly Border _window = new() { BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left, BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1E, 0xD7, 0x60)) };
        private readonly TextBlock _range = new() { Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _lengthText = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
        private readonly ProgressRing _busy = new() { IsActive = true, Width = 32, Height = 32 };
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _loop;
        private double _start;
        private double _length = YouTubeMusicProvider.CanvasLength;
        private double _pan;
        private double _aspect = 16.0 / 9;
        private (double W, double H) _video;
        private CanvasLetterbox.Box? _bars;
        private double? _dragFrom;
        private double _dragX;
        private double? _panFrom;
        private double _panX;

        public Grid Root { get; } = new() { ColumnSpacing = 28, RowSpacing = 12 };
        public CanvasEditorSource? Source { get; private set; }

        public Editor(CanvasChooser owner, Track video, CancellationToken ct)
        {
            _owner = owner;
            _clip = video;
            _ct = ct;
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var back = new HyperlinkButton { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "", FontSize = 12 }, new TextBlock { Text = T("Back") } } } };
            AutomationProperties.SetAutomationId(back, "CanvasBack");
            back.Click += (_, _) => _owner.Back();
            Grid.SetColumnSpan(back, 2);
            Root.Children.Add(back);

            // The preview: the stretch, looped and muted, in a portrait frame like the Canvas.
            _element.SetMediaPlayer(_player);
            _frame.Children.Add(_element);
            _panHint.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "", FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) }, new TextBlock { Text = T("Drag sideways to move the picture"), FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), TextWrapping = TextWrapping.Wrap, MaxWidth = FrameWidth - 64 } } };
            _frame.Children.Add(_panHint);
            _frame.Children.Add(_busy);
            _busy.HorizontalAlignment = HorizontalAlignment.Center;
            _busy.VerticalAlignment = VerticalAlignment.Center;
            ElementCompositionClip(_frame);
            AutomationProperties.SetAutomationId(_frame, "CanvasPreview");
            AutomationProperties.SetName(_frame, T("Canvas preview"));
            _frame.IsTabStop = true;
            _frame.UseSystemFocusVisuals = true;
            _frame.PointerPressed += Frame_PointerPressed;
            _frame.PointerMoved += Frame_PointerMoved;
            _frame.PointerReleased += (_, _) => _panFrom = null;
            _frame.PointerCaptureLost += (_, _) => _panFrom = null;
            _frame.KeyDown += (_, e) =>
            {
                if (!CanPan || e.Key is not (Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right)) return;
                _pan = Math.Clamp(_pan + (e.Key == Windows.System.VirtualKey.Right ? 0.2 : -0.2), -1, 1);
                Place();
                e.Handled = true;
            };
            _frame.SizeChanged += (_, _) => Place();
            Grid.SetRow(_frame, 1);
            Root.Children.Add(_frame);

            // The filmstrip, the times and the length.
            var side = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Top };
            _strip.Children.Add(_thumbs);
            _strip.Children.Add(_dimLeft);
            _strip.Children.Add(_dimRight);
            _strip.Children.Add(_window);
            AutomationProperties.SetAutomationId(_strip, "CanvasFilmstrip");
            AutomationProperties.SetName(_strip, T("Canvas start"));
            _strip.PointerPressed += Strip_PointerPressed;
            _strip.PointerMoved += Strip_PointerMoved;
            _strip.PointerReleased += (_, _) => EndStripDrag();
            _strip.PointerCaptureLost += (_, _) => EndStripDrag();
            _strip.KeyDown += (_, e) =>
            {
                if (Source is null || e.Key is not (Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right)) return;
                SetStart(_start + (e.Key == Windows.System.VirtualKey.Right ? 1 : -1), seek: true);
                e.Handled = true;
            };
            side.Children.Add(_strip);
            var times = new Grid { ColumnSpacing = 12, Width = StripWidth, HorizontalAlignment = HorizontalAlignment.Left };
            times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            times.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            times.Children.Add(_range);
            var stepper = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            stepper.Children.Add(_lengthText);
            stepper.Children.Add(Step("", T("Shorter"), "CanvasShorter", -1));
            stepper.Children.Add(Step("", T("Longer"), "CanvasLonger", 1));
            Grid.SetColumn(stepper, 1);
            times.Children.Add(stepper);
            side.Children.Add(times);
            side.Children.Add(_message);
            Grid.SetRow(side, 1);
            Grid.SetColumn(side, 1);
            Root.Children.Add(side);

            for (var i = 0; i < ThumbCount; i++) _thumbs.Children.Add(new Border { Width = StripWidth / ThumbCount, Height = StripHeight });
            _player.PlaybackSession.NaturalVideoSizeChanged += (session, _) =>
            {
                var size = ((double)session.NaturalVideoWidth, (double)session.NaturalVideoHeight);
                _frame.DispatcherQueue.TryEnqueue(() =>
                {
                    if (size.Item1 <= 0 || size.Item2 <= 0) return;
                    _video = size;
                    _aspect = size.Item1 / size.Item2;
                    _panHint.Visibility = CanPan ? Visibility.Visible : Visibility.Collapsed;
                    Place();
                });
            };
            _player.PlaybackSession.PlaybackStateChanged += (session, _) =>
            {
                if (session.PlaybackState == MediaPlaybackState.Playing) _frame.DispatcherQueue.TryEnqueue(() => _busy.IsActive = false);
            };
            _player.MediaFailed += (_, e) => _frame.DispatcherQueue.TryEnqueue(() => Fail($"{T("Couldn't load this video")} ({e.ErrorMessage})"));
            // Loops the stretch: back to its start when playback leaves it.
            _loop = _frame.DispatcherQueue.CreateTimer();
            _loop.Interval = TimeSpan.FromMilliseconds(50);
            _loop.Tick += (_, _) =>
            {
                if (Source is null) return;
                var t = _player.PlaybackSession.Position.TotalSeconds;
                if (t >= _start + _length || t < _start - 0.5) Seek();
            };
            Update();
            _ = LoadAsync();
        }

        /// <summary>A portrait slice of a landscape video can move sideways; a portrait video fills the frame as it is.</summary>
        private bool CanPan => _aspect > 9.0 / 16.0 + 0.02;

        public CanvasChoice.Video Choice => new(Source!.VideoId, Math.Round(_start * 10) / 10, _length, CanPan ? Math.Round(_pan * 100) / 100 : 0);

        private async Task LoadAsync()
        {
            try
            {
                var source = await _owner._videos.SourceAsync(_clip, _ct);
                if (_ct.IsCancellationRequested) return;
                // Where the listener left it, when this is the video they chose before; else where the automatic Canvas starts.
                if (CanvasVideos.Choice(_owner._song) is CanvasChoice.Video chosen && chosen.Id == source.VideoId)
                {
                    _start = chosen.Start;
                    _length = chosen.Length;
                    _pan = chosen.Pan;
                }
                else
                {
                    _length = Math.Min(_length, Math.Max(1, source.Length));
                    _start = Math.Max(0, Math.Min(source.Length * 0.35, source.Length - _length - 5));
                }
                Source = source;
                _player.Source = new MediaPlaybackItem(MediaSource.CreateFromUri(source.PreviewUrl));
                Seek();
                _loop.Start();
                _owner._dialog.IsPrimaryButtonEnabled = true;
                Update();
                var thumbs = source.Storyboard is { } board
                    ? await CanvasVideos.StoryboardThumbnailsAsync(board, source.Length, source.UserAgent, ThumbCount, _ct)
                    : source.PreviewUrl.IsFile ? await CanvasVideos.FileThumbnailsAsync(source.PreviewUrl.LocalPath, source.Length, ThumbCount, _ct) : [];
                if (_ct.IsCancellationRequested) return;
                for (var i = 0; i < Math.Min(ThumbCount, thumbs.Count); i++)
                    if (thumbs[i] is { } image && _thumbs.Children[i] is Border cell) cell.Child = new Image { Source = image, Stretch = Stretch.UniformToFill };
                // Black bars in a saved video (a streamed one isn't sampled).
                if (source.PreviewUrl.IsFile)
                {
                    _bars = await CanvasVideos.BarsAsync(source.PreviewUrl.LocalPath, _ct);
                    Place();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                Log.Info($"canvas: the editor couldn't load {_clip.ProviderID} ({e.GetType().Name}: {e.Message})");
                Fail($"{T("Couldn't load this video")}: {e.Message}");
            }
        }

        public void Fail(string text)
        {
            _busy.IsActive = false;
            _message.Text = text;
        }

        public void Cutting(bool on)
        {
            _busy.IsActive = on;
            _message.Text = "";
        }

        private Button Step(string glyph, string label, string id, int by)
        {
            var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(10, 6, 10, 6) };
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) =>
            {
                _length = Math.Clamp(_length + by, 5, 15);
                if (Source is { } source) _start = Math.Min(_start, Math.Max(0, source.Length - _length));
                Update();
                Seek();
            };
            return button;
        }

        private void Seek()
        {
            _player.PlaybackSession.Position = TimeSpan.FromSeconds(_start);
            if (_player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) _player.Play();
        }

        private void SetStart(double start, bool seek)
        {
            if (Source is not { } source) return;
            _start = Math.Clamp(start, 0, Math.Max(0, source.Length - _length));
            Update();
            if (seek) Seek();
        }

        private void Update()
        {
            _range.Text = $"{Clock(_start)} – {Clock(_start + _length)}";
            _lengthText.Text = F("Length: {0} s", (int)_length);
            var total = Math.Max(Source?.Length ?? 1, _length);
            var frameW = Math.Max(18, StripWidth * _length / total);
            var x = Math.Min(StripWidth * _start / total, StripWidth - frameW);
            _window.Width = frameW;
            _window.Margin = new Thickness(x, 0, 0, 0);
            _dimLeft.Width = Math.Max(0, x);
            _dimRight.Width = Math.Max(0, StripWidth - x - frameW);
            AutomationProperties.SetItemStatus(_strip, _range.Text);
        }

        private void Strip_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (Source is not { } source) return;
            var x = e.GetCurrentPoint(_strip).Position.X;
            var total = Math.Max(source.Length, _length);
            var touched = x / StripWidth * total;
            _dragFrom = touched >= _start && touched <= _start + _length ? _start : touched - _length / 2;
            _dragX = x;
            _strip.CapturePointer(e.Pointer);
            SetStart(_dragFrom.Value, seek: true);
            e.Handled = true;
        }

        private void Strip_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (_dragFrom is not { } from || Source is not { } source) return;
            var total = Math.Max(source.Length, _length);
            SetStart(from + (e.GetCurrentPoint(_strip).Position.X - _dragX) / StripWidth * total, seek: true);
        }

        private void EndStripDrag()
        {
            if (_dragFrom is null) return;
            _dragFrom = null;
            SetStart(Math.Round(_start * 10) / 10, seek: true);
        }

        private void Frame_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (!CanPan) return;
            _panFrom = _pan;
            _panX = e.GetCurrentPoint(_frame).Position.X;
            _frame.CapturePointer(e.Pointer);
            e.Handled = true;
        }

        private void Frame_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (_panFrom is not { } from) return;
            // At this size the picture reaches this far past each side of the frame.
            var reach = Math.Max(1, (FrameHeight * _aspect - FrameWidth) / 2);
            _pan = Math.Clamp(from - (e.GetCurrentPoint(_frame).Position.X - _panX) / reach, -1, 1);
            Place();
        }

        /// <summary>Past the black bars, with the slice where the listener moved it.</summary>
        private void Place()
        {
            var p = CanvasLetterbox.Place(_bars, _video.W, _video.H, _frame.ActualWidth, _frame.ActualHeight, CanPan ? _pan : 0);
            _element.CenterPoint = new Vector3((float)_frame.ActualWidth / 2, (float)_frame.ActualHeight / 2, 0);
            _element.Scale = new Vector3((float)p.Scale, (float)p.Scale, 1);
            _element.Translation = new Vector3((float)p.X, (float)p.Y, 0);
        }

        private static void ElementCompositionClip(UIElement element)
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
            visual.Clip = visual.Compositor.CreateInsetClip();
        }

        public void Dispose()
        {
            _loop.Stop();
            _player.Pause();
            _element.SetMediaPlayer(null);
            _player.Source = null;
            _player.Dispose();
        }
    }
}
