using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// Karaoke (iOS <c>KaraokeLyrics</c>): the sung line large and centered, filling word by word from left to right in the
/// song's color, the next line below it, and Reduce Vocals under them. Between the player's ticks the clock carries the
/// time on (at most a second), redrawn up to 30 times a second while the song plays and the view shows; paused, nothing
/// runs.
/// </summary>
internal sealed partial class KaraokeView : Grid
{
    private readonly Grid _stage = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _lineHost = new() { MinHeight = 40 };
    private readonly Grid _nextHost = new();
    private readonly ReduceVocalsControl _vocals = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Lyrics? _lyrics;
    private IReadOnlyList<KaraokeTiming.Line?> _timing = [];
    private int? _index = -2;
    private int? _nextIndex = -2;
    private readonly List<(KaraokeTiming.Word Word, GradientStop From, GradientStop To, GradientStop[] Accent)> _fills = [];
    private double _anchorTime;
    private double _anchorAt;
    private bool _rendering;
    private bool _dirty = true;
    private double _lastFrame;
    private double _size = 26;

    private static PlayerViewModel Player => App.Services.PlayerViewModel;

    public KaraokeView()
    {
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _stage.Padding = new Thickness(8, 0, 8, 0);
        _nextHost.Margin = new Thickness(0, 30, 0, 0);
        Grid.SetRow(_nextHost, 1);
        _stage.Children.Add(_lineHost);
        _stage.Children.Add(_nextHost);
        Children.Add(_stage);
        _vocals.Margin = new Thickness(12, 0, 12, 10);
        _vocals.MaxWidth = 520;
        _vocals.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetRow(_vocals, 1);
        Children.Add(_vocals);
        AutomationProperties.SetAutomationId(this, "KaraokeView");
        AutomationProperties.SetName(this, T("Karaoke"));
        Loaded += (_, _) =>
        {
            Player.PropertyChanged += Player_PropertyChanged;
            Player.LyricLines.CollectionChanged += Lines_Changed;
            Player.PaletteChanged += OnPalette;
            WindowSight.Changed += Refresh;
            Anchor();
            _dirty = true;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            Player.PropertyChanged -= Player_PropertyChanged;
            Player.LyricLines.CollectionChanged -= Lines_Changed;
            Player.PaletteChanged -= OnPalette;
            WindowSight.Changed -= Refresh;
            WindowSight.Moves(this, false);
            SetRendering(false);
        };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility != Visibility.Visible)
            {
                // The line it ends with isn't the one it comes back from.
                _lineHost.Children.Clear();
                _nextHost.Children.Clear();
                _index = _nextIndex = -2;
            }
            Refresh();
        });
        ActualThemeChanged += (_, _) => Rebuild();
    }

    /// <summary>pane, large (Now Playing) or huge (full screen): the type's base size, scaled by Settings › Lyrics Size.</summary>
    public string Kind { get; set; } = "pane";

    private double BaseSize => (Kind switch { "large" => 38.0, "huge" => 60.0, _ => 26.0 })
        * App.Services.Settings.Values.LyricsSize switch { "small" => 0.82, "large" => 1.2, "huge" => 1.45, _ => 1.0 };

    /// <summary>White on Now Playing's colors; the theme's text color in the pane.</summary>
    private Windows.UI.Color Ink => ActualTheme == ElementTheme.Light ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;

    /// <summary>The sung words: the song's color, darkened on the light pane as on the player bar.</summary>
    private Windows.UI.Color Sung(ArtworkPalette palette) =>
        ActualTheme == ElementTheme.Light ? ArtworkPalette.Mix(palette.Accent, Microsoft.UI.Colors.Black, 0.5) : palette.Accent;

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Position):
                Anchor();
                // Not while Karaoke is off: this view is there then too, only hidden.
                if (!_rendering && Visibility == Visibility.Visible && MayBeSeen) Render();
                break;
            case nameof(PlayerViewModel.IsPlaying):
                Anchor();
                Refresh();
                break;
            case nameof(PlayerViewModel.HasLyrics):
            case nameof(PlayerViewModel.CurrentLyrics):
                _dirty = true;
                Refresh();
                break;
        }
    }

    private void Lines_Changed(object? sender, NotifyCollectionChangedEventArgs e) => _dirty = true;

    private void OnPalette(ArtworkPalette palette)
    {
        foreach (var fill in _fills)
            foreach (var stop in fill.Accent) stop.Color = Sung(palette);
    }

    private void Anchor()
    {
        _anchorTime = App.Services.Player.CurrentTime;
        _anchorAt = _clock.Elapsed.TotalSeconds;
    }

    /// <summary>The player's time moves in steps; between them, the clock carries it on (at most a second).</summary>
    private double Now => Player.IsPlaying
        ? _anchorTime + Math.Min(1, Math.Max(0, _clock.Elapsed.TotalSeconds - _anchorAt)) * App.Services.Player.HeardRate
        : _anchorTime;

    /// <summary>Starts or stops the frames, and draws the moment now.</summary>
    internal void Refresh()
    {
        var shown = IsLoaded && Visibility == Visibility.Visible;
        WindowSight.Moves(this, shown && Player.IsPlaying);
        // Unseen, it stands still; the moment it's back, it's drawn where the song is.
        SetRendering(shown && Player.IsPlaying && !WindowSight.OutOfSight);
        if (shown && MayBeSeen) Render();
    }

    /// <summary>Paused, it is drawn even when nobody seems to look: then nothing notices the window being uncovered.</summary>
    private static bool MayBeSeen => !WindowSight.OutOfSight || !Player.IsPlaying;

    /// <summary>Settings › Lyrics Size changed, or the theme: everything is made again.</summary>
    internal void Rebuild()
    {
        _index = -2;
        _nextIndex = -2;
        if (Visibility == Visibility.Visible) Render();
    }

    private void SetRendering(bool on)
    {
        if (on == _rendering) return;
        _rendering = on;
        if (on) CompositionTarget.Rendering += OnFrame;
        else CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        var t = _clock.Elapsed.TotalSeconds;
        if (t - _lastFrame < 1.0 / (GameMode.Active ? 12 : 30)) return;
        _lastFrame = t;
        Render();
    }

    private void Render()
    {
        if (_dirty || !ReferenceEquals(_lyrics, Player.CurrentLyrics))
        {
            _dirty = false;
            _lyrics = Player.CurrentLyrics;
            _timing = _lyrics is { IsSynced: true } l ? KaraokeTiming.Lines(l) : [];
            _index = -2;
            _nextIndex = -2;
        }
        if (_lyrics is not { IsSynced: true } lyrics) return;
        var now = Now;
        var index = KaraokeTiming.LineAt(lyrics, now);
        var size = BaseSize;
        if (index != _index || size != _size)
        {
            _size = size;
            _index = index;
            ShowLine(index);
        }
        var next = Enumerable.Range((index ?? -1) + 1, Math.Max(0, lyrics.Lines.Count - (index ?? -1) - 1)).Cast<int?>()
            .FirstOrDefault(i => lyrics.Lines[i!.Value].Text.Trim().Length > 0);
        if (next != _nextIndex)
        {
            _nextIndex = next;
            ShowNext(next is { } n ? lyrics.Lines[n].Text : null);
        }
        foreach (var (word, from, to, _) in _fills) Fill(word.Progress(now), from, to);
    }

    private void ShowLine(int? index)
    {
        _fills.Clear();
        FrameworkElement line;
        var ink = Ink;
        if (index is { } i && i < _timing.Count && _timing[i] is { Words.Count: > 0 } timing)
        {
            var panel = new FlowPanel { Centered = true, Spacing = _size * 0.27, LineSpacing = _size * 0.1, HorizontalAlignment = HorizontalAlignment.Stretch };
            var accent = Sung(Player.Palette);
            var dim = Windows.UI.Color.FromArgb(0x8C, ink.R, ink.G, ink.B);
            foreach (var word in timing.Words)
            {
                // Filled up to the sung part, then a short soft edge.
                var a0 = new GradientStop { Color = accent, Offset = 0 };
                var a1 = new GradientStop { Color = accent, Offset = 0 };
                var d0 = new GradientStop { Color = dim, Offset = 0 };
                var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0.5), EndPoint = new Windows.Foundation.Point(1, 0.5) };
                brush.GradientStops.Add(a0);
                brush.GradientStops.Add(a1);
                brush.GradientStops.Add(d0);
                brush.GradientStops.Add(new GradientStop { Color = dim, Offset = 1 });
                panel.Children.Add(new TextBlock { Text = word.Text, FontSize = _size, FontWeight = Microsoft.UI.Text.FontWeights.ExtraBold, Foreground = brush });
                _fills.Add((word, a1, d0, [a0, a1]));
            }
            AutomationProperties.SetName(panel, string.Join(' ', timing.Words.Select(w => w.Text)));
            line = Player.LyricLines.ElementAtOrDefault(i)?.Below is { } below ? WithBelow(panel, below, ink) : panel;
        }
        else
        {
            line = new TextBlock
            {
                Text = "♪",
                FontSize = _size,
                FontWeight = Microsoft.UI.Text.FontWeights.ExtraBold,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, ink.R, ink.G, ink.B)),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
        }
        Swap(_lineHost, line, 24);
    }

    /// <summary>The sung line with its translation under it.</summary>
    private StackPanel WithBelow(FrameworkElement line, string below, Windows.UI.Color ink)
    {
        var both = new StackPanel { Spacing = 10 };
        both.Children.Add(line);
        both.Children.Add(new TextBlock
        {
            Text = below,
            FontSize = _size * 0.55,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, ink.R, ink.G, ink.B)),
        });
        return both;
    }

    private void ShowNext(string? text)
    {
        var ink = Ink;
        var next = new TextBlock
        {
            Text = text ?? "",
            FontSize = _size * 0.6,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, ink.R, ink.G, ink.B)),
        };
        Swap(_nextHost, next, 16);
    }

    private static void Fill(double progress, GradientStop from, GradientStop to)
    {
        const double edge = 0.14;
        double a, b;
        if (progress <= 0) a = b = 0;
        else if (progress >= 1) a = b = 1;
        else
        {
            b = Math.Min(1, progress * (1 + edge));
            a = Math.Max(0, b - edge);
        }
        if (Math.Abs(from.Offset - a) > 0.002) from.Offset = a;
        if (Math.Abs(to.Offset - b) > 0.002) to.Offset = b;
    }

    /// <summary>The new line comes up into place while the old one fades away downwards.</summary>
    private static void Swap(Grid host, FrameworkElement next, float offset)
    {
        var old = host.Children.OfType<FrameworkElement>().Where(c => c.Tag is not "leaving").ToList();
        host.Children.Add(next);
        if (!Motion.Enabled)
        {
            foreach (var o in old) host.Children.Remove(o);
            return;
        }
        var c = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
        foreach (var o in old)
        {
            o.Tag = "leaving";
            o.StartAnimation(Move(c, Vector3.Zero, new Vector3(0, offset, 0)));
            // From what it shows now: a line that was still coming (several jumps in a row) must not flash up first.
            o.StartAnimation(Fade(c, null, 0));
            // Not a DispatcherQueueTimer: nobody would hold it, and one that is collected while it runs never ticks (the line
            // stays) or takes the app down (an access violation in CoreMessagingXP.dll, from the finalizer).
            DispatcherTimerLite.After(TimeSpan.FromMilliseconds(380), () => host.Children.Remove(o));
        }
        next.StartAnimation(Move(c, new Vector3(0, offset, 0), Vector3.Zero));
        next.StartAnimation(Fade(c, 0, 1));
    }

    private static Microsoft.UI.Composition.Vector3KeyFrameAnimation Move(Microsoft.UI.Composition.Compositor c, Vector3 from, Vector3 to)
    {
        var a = c.CreateVector3KeyFrameAnimation();
        a.Target = "Translation";
        a.InsertKeyFrame(0, from);
        a.InsertKeyFrame(1, to, c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.2f, 1)));
        a.Duration = TimeSpan.FromMilliseconds(350);
        return a;
    }

    private static Microsoft.UI.Composition.ScalarKeyFrameAnimation Fade(Microsoft.UI.Composition.Compositor c, float? from, float to)
    {
        var a = c.CreateScalarKeyFrameAnimation();
        a.Target = "Opacity";
        if (from is { } start) a.InsertKeyFrame(0, start);
        a.InsertKeyFrame(1, to);
        a.Duration = TimeSpan.FromMilliseconds(350);
        return a;
    }
}

/// <summary>
/// Karaoke's experimental Reduce Vocals slider (iOS <c>ReduceVocalsControl</c>): lowers what's sung in the middle of the
/// mix of whatever Songless plays itself (the engine's audio effect, <see cref="VocalReductionProcessor"/>), not
/// Spotify, which plays in the Spotify app.
/// </summary>
internal sealed partial class ReduceVocalsControl : StackPanel
{
    private readonly Slider _slider = new() { Minimum = 0, Maximum = 100, StepFrequency = 1 };
    private readonly TextBlock _percent = new() { FontSize = 13, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _note = new() { FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap };

    public ReduceVocalsControl()
    {
        Spacing = 2;
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new FontIcon { Glyph = "", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        var title = new TextBlock { Text = T("Reduce Vocals"), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(title, 1);
        header.Children.Add(title);
        var chip = new Border
        {
            Padding = new Thickness(6, 1, 6, 2),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x29, 0x80, 0x80, 0x80)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = T("Experimental"), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold },
        };
        Grid.SetColumn(chip, 2);
        header.Children.Add(chip);
        Grid.SetColumn(_percent, 4);
        header.Children.Add(_percent);
        Children.Add(header);
        AutomationProperties.SetName(_slider, T("Reduce Vocals"));
        AutomationProperties.SetAutomationId(_slider, "ReduceVocalsSlider");
        _slider.ValueChanged += (_, e) =>
        {
            VocalReduction.Amount = (float)(e.NewValue / 100);
            Update();
        };
        Children.Add(_slider);
        Children.Add(_note);
        Loaded += (_, _) =>
        {
            App.Services.PlayerViewModel.PropertyChanged += Player_PropertyChanged;
            VocalReduction.Changed += OnAmountChanged;
            _slider.Value = Math.Round(VocalReduction.Amount * 100);
            Update();
        };
        Unloaded += (_, _) =>
        {
            App.Services.PlayerViewModel.PropertyChanged -= Player_PropertyChanged;
            VocalReduction.Changed -= OnAmountChanged;
        };
    }

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.Service)) Update();
    }

    private void OnAmountChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        var value = Math.Round(VocalReduction.Amount * 100);
        if (Math.Abs(_slider.Value - value) > 0.5) _slider.Value = value;
        Update();
    });

    /// <summary>Why the slider can't work for this song, or null.</summary>
    private static string? Blocked()
    {
        if (App.Services.Player.Current is { Provider: ProviderId.Spotify }) return T("Spotify plays in the Spotify app, where Songless can't change the sound.");
        if (!EqualizerHost.IsAvailable) return T("Reduce Vocals doesn't work with this song.");
        return null;
    }

    private void Update()
    {
        var blocked = Blocked();
        _slider.IsEnabled = blocked is null;
        Opacity = blocked is null ? 1 : 0.7;
        _percent.Text = blocked is null ? $"{Math.Round(VocalReduction.Amount * 100):0} %" : "";
        _note.Text = blocked ?? (VocalReduction.Amount > 0 ? T("Lowers what's sung in the middle of the mix. Works best on studio recordings.") : "");
        _note.Visibility = _note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
