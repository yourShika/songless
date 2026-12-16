using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Color = Windows.UI.Color;

namespace OpenMusic.App.Controls;

/// <summary>
/// The Recap of a year (iOS RecapView.swift): its listening from every service as a story of pages over the whole window
/// that play on their own (7 s each), with snippets of the songs it names behind them, each time a little different
/// (<see cref="RecapMix"/>: another order, other words, colors and songs). Click the right side (or →) for the next page, the left third (or ←) for
/// the last one, hold the mouse (or Space) to pause, Esc closes. The last page is a card to copy or save as a picture.
/// </summary>
public sealed partial class RecapView : Grid
{

    private const double PageSeconds = 7;
    private readonly RecapNumbers _numbers;
    private readonly RecapSpan _span;
    private readonly ListeningStats _stats;
    private readonly IReadOnlyList<RecapPage> _pages;
    private readonly RecapMix _mix;
    private readonly PreviewPlayer _preview = new() { HoldsMain = true };
    private Button? _soundButton;
    private FrameworkElement? _confetti;
    private readonly RecapBackdrop _backdrop = new();
    private readonly Grid _host = new() { MaxWidth = 820, Padding = new Thickness(56, 96, 56, 44) };
    private readonly Grid _bars = new() { ColumnSpacing = 4, Height = 3 };
    private readonly List<ScaleTransform> _fills = [];
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
    private readonly Button _pauseButton;
    private int _index;
    private double _progress;
    private bool _paused, _held, _closing;
    private DateTime _pressedAt;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _holdTimer;
    private FrameworkElement? _summaryCard;

    /// <summary>Raised once it closed (the shell takes it away).</summary>
    public event Action? Closed;

    public RecapView(RecapNumbers numbers)
    {
        _numbers = numbers;
        _span = numbers.Span;
        _stats = numbers.Stats;
        _mix = new RecapMix(numbers, (ulong)Random.Shared.NextInt64(1, long.MaxValue), RecapBackdrop.Palettes.Length, t => !ImportedSong.IsNameOnly(t));
        _pages = _mix.Pages;

        RequestedTheme = ElementTheme.Dark;
        IsTabStop = true;
        TabFocusNavigation = KeyboardNavigationMode.Cycle;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
        AutomationProperties.SetName(this, Strings.F("Recap {0}", Title));
        AutomationProperties.SetAutomationId(this, "Recap");
        Children.Add(_backdrop);
        Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0)) });
        Children.Add(_host);

        // Top: the pages' progress, the name and year, pause and close.
        var top = new StackPanel { Spacing = 12, Padding = new Thickness(20, 14, 20, 0), VerticalAlignment = VerticalAlignment.Top };
        for (var i = 0; i < _pages.Count; i++)
        {
            _bars.ColumnDefinitions.Add(new ColumnDefinition());
            var track = new Grid { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(Color.FromArgb(77, 255, 255, 255)) };
            var scale = new ScaleTransform { ScaleX = 0 };
            track.Children.Add(new Border { Background = RecapBackdrop.White, RenderTransform = scale });
            _fills.Add(scale);
            Grid.SetColumn(track, i);
            _bars.Children.Add(track);
        }
        AutomationProperties.SetAccessibilityView(_bars, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        top.Children.Add(_bars);
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = $"Songless · {Title}", FontWeight = FontWeights.Bold, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center, Foreground = RecapBackdrop.White });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _pauseButton = RoundButton("", Strings.T("Pause"), TogglePause, "RecapPause");
        if (HasPlayableSongs)
        {
            _soundButton = RoundButton(App.Services.Settings.Values.RecapSound ? "\uE767" : "\uE74F",
                Strings.T(App.Services.Settings.Values.RecapSound ? "Snippets Off" : "Snippets On"), ToggleSound, "RecapSound");
            buttons.Children.Add(_soundButton);
        }
        buttons.Children.Add(_pauseButton);
        buttons.Children.Add(RoundButton("", Strings.T("Close"), Close, "RecapClose"));
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        top.Children.Add(row);
        Children.Add(top);

        _timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(50);
        _timer.Tick += (_, _) => Tick();
        PointerPressed += OnPointerPressed;
        PointerReleased += OnPointerReleased;
        KeyDown += OnKeyDown;
        Loaded += (_, _) =>
        {
            Show(0, animate: false);
            _timer.Start();
            Focus(FocusState.Programmatic);
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _preview.Close();
        };
    }

    /// <summary>Which wording and move the page shows.</summary>
    private int Variant => _mix.Variants[Math.Min(_index, _mix.Variants.Count - 1)];

    private string Pick(params string[] keys) => Strings.T(keys[Variant % keys.Length]);

    /// <summary>The page's song, unless it plays already.</summary>
    private void PlaySnippet()
    {
        if (_closing || !App.Services.Settings.Values.RecapSound || _mix.Songs[_index] is not { } song) return;
        _preview.Play(song);
    }

    private void ToggleSound()
    {
        var values = App.Services.Settings.Values;
        values.RecapSound = !values.RecapSound;
        App.Services.Settings.Save();
        if (_soundButton is not null)
        {
            ((FontIcon)_soundButton.Content).Glyph = values.RecapSound ? "\uE767" : "\uE74F";
            var label = Strings.T(values.RecapSound ? "Snippets Off" : "Snippets On");
            AutomationProperties.SetName(_soundButton, label);
            ToolTipService.SetToolTip(_soundButton, label);
        }
        if (values.RecapSound) PlaySnippet();
        else _preview.Close();
    }

    /// <summary>"2026", "November 2026" or "Nov 30 – Dec 6".</summary>
    private string Title => RecapText.Title(_span);

    // MARK: Paging

    private void Tick()
    {
        if (_paused || _held) return;
        _progress = Math.Min(1, _progress + _timer.Interval.TotalSeconds / PageSeconds);
        _fills[_index].ScaleX = _progress;
        if (_progress >= 1 && _index < _pages.Count - 1) Go(1);
    }

    private void Go(int step)
    {
        var next = _index + step;
        if (next < 0)
        {
            _progress = 0;
            return;
        }
        if (next >= _pages.Count) return;
        Show(next, animate: true);
    }

    /// <summary>The page at <paramref name="index"/>: the old one shrinks and fades, the new one grows in, the colors
    /// ease into its palette.</summary>
    private void Show(int index, bool animate)
    {
        _index = index;
        _progress = 0;
        for (var i = 0; i < _fills.Count; i++) _fills[i].ScaleX = i < index ? 1 : 0;
        _backdrop.SetPalette(RecapBackdrop.Palettes[_mix.Palettes[index % _mix.Palettes.Count] % RecapBackdrop.Palettes.Length], animate);
        if (_confetti is not null)
        {
            Children.Remove(_confetti);
            _confetti = null;
        }
        var old = _host.Children.OfType<FrameworkElement>().ToList();
        foreach (var page in old)
        {
            if (!animate || !Motion.Enabled)
            {
                _host.Children.Remove(page);
                continue;
            }
            page.IsHitTestVisible = false;
            var leave = new Storyboard();
            var scale = new ScaleTransform();
            page.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            page.RenderTransform = scale;
            AddAnimation(leave, new DoubleAnimation { To = 0, Duration = new(TimeSpan.FromSeconds(0.3)) }, page, "Opacity");
            AddAnimation(leave, new DoubleAnimation { To = 0.94, Duration = new(TimeSpan.FromSeconds(0.3)) }, scale, "ScaleX");
            AddAnimation(leave, new DoubleAnimation { To = 0.94, Duration = new(TimeSpan.FromSeconds(0.3)) }, scale, "ScaleY");
            leave.Completed += (_, _) => _host.Children.Remove(page);
            leave.Begin();
        }
        var content = Build(_pages[index]);
        if (animate && Motion.Enabled)
        {
            // Pages come in a little differently each time: growing, from the side, or up from below.
            var way = Variant % 3;
            var move = new CompositeTransform
            {
                ScaleX = way switch { 0 => 1.06, 2 => 0.92, _ => 1 }, ScaleY = way switch { 0 => 1.06, 2 => 0.92, _ => 1 },
                TranslateX = way == 1 ? 90 : 0, TranslateY = way == 2 ? 70 : 0,
            };
            content.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            content.RenderTransform = move;
            var enter = new Storyboard();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            foreach (var (to, property) in new[] { (1.0, "ScaleX"), (1.0, "ScaleY"), (0.0, "TranslateX"), (0.0, "TranslateY") })
                AddAnimation(enter, new DoubleAnimation { To = to, Duration = new(TimeSpan.FromSeconds(0.55)), EasingFunction = ease }, move, property);
            if (way != 0)
            {
                content.Opacity = 0;
                AddAnimation(enter, new DoubleAnimation { To = 1, Duration = new(TimeSpan.FromSeconds(0.4)) }, content, "Opacity");
            }
            enter.Begin();
        }
        _host.Children.Add(content);
        AutomationProperties.SetName(content, $"{index + 1} / {_pages.Count}");
        if (_pages[index] == RecapPage.Summary && Motion.Enabled)
        {
            _confetti = Confetti(Variant, ActualHeight > 0 ? ActualHeight : 900, ActualWidth > 0 ? ActualWidth : 1400);
            Children.Insert(Children.IndexOf(_host), _confetti);
        }
        PlaySnippet();
    }

    private static void AddAnimation(Storyboard board, Timeline animation, DependencyObject target, string property)
    {
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        board.Children.Add(animation);
    }

    /// <summary>Opens page <paramref name="index"/> at once (self-test screenshots).</summary>
    public void Jump(int index) => Show(Math.Clamp(index, 0, _pages.Count - 1), animate: false);

    public int PageCount => _pages.Count;

    private void TogglePause()
    {
        _paused = !_paused;
        ((FontIcon)_pauseButton.Content).Glyph = _paused ? "" : "";
        var label = Strings.T(_paused ? "Play" : "Pause");
        AutomationProperties.SetName(_pauseButton, label);
        ToolTipService.SetToolTip(_pauseButton, label);
    }

    public void Close()
    {
        if (_closing) return;
        _closing = true;
        _timer.Stop();
        _preview.Close();
        if (!Motion.Enabled)
        {
            Closed?.Invoke();
            return;
        }
        var board = new Storyboard();
        AddAnimation(board, new DoubleAnimation { To = 0, Duration = new(TimeSpan.FromSeconds(0.25)) }, this, "Opacity");
        board.Completed += (_, _) => Closed?.Invoke();
        board.Begin();
    }

    // MARK: Input

    private static bool OnControl(RoutedEventArgs e) =>
        e.OriginalSource is DependencyObject source && ListHelpers.Ancestor<ButtonBase>(source) is not null;

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (OnControl(e)) return;
        _pressedAt = DateTime.UtcNow;
        _holdTimer ??= CreateHoldTimer();
        _holdTimer.Start();
        CapturePointer(e.Pointer);
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateHoldTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => _held = true;
        return timer;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (OnControl(e) || _pressedAt == default) return;
        _holdTimer?.Stop();
        ReleasePointerCapture(e.Pointer);
        var wasHeld = _held || DateTime.UtcNow - _pressedAt > TimeSpan.FromMilliseconds(250);
        _held = false;
        _pressedAt = default;
        if (wasHeld) return;
        var x = e.GetCurrentPoint(this).Position.X;
        Go(x < ActualWidth * 0.3 ? -1 : 1);
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Right or VirtualKey.PageDown: Go(1); break;
            case VirtualKey.Left or VirtualKey.PageUp: Go(-1); break;
            case VirtualKey.Space: TogglePause(); break;
            case VirtualKey.Escape: Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    // MARK: Pages

    private FrameworkElement Build(RecapPage page) => page switch
    {
        RecapPage.Intro => Intro(),
        RecapPage.Minutes => Minutes(),
        RecapPage.Services => Services(),
        RecapPage.TopArtist => TopArtist(),
        RecapPage.Artists => Artists(),
        RecapPage.TopSong => TopSong(),
        RecapPage.Songs => Songs(),
        RecapPage.Clock => Clock(),
        RecapPage.Discoveries => Discoveries(),
        RecapPage.Months => Months(),
        RecapPage.Days => Days(),
        RecapPage.FirstSong => FirstSong(),
        RecapPage.OnRepeat => OnRepeat(),
        _ => Summary(),
    };

    private static TextBlock Text(string text, double size, Windows.UI.Text.FontWeight weight, double opacity = 1, TextAlignment align = TextAlignment.Left) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, Opacity = opacity, TextAlignment = align, TextWrapping = TextWrapping.Wrap,
        Foreground = RecapBackdrop.White, LineHeight = size * 1.12, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
    };

    private static StackPanel Column(double spacing, HorizontalAlignment align = HorizontalAlignment.Left) =>
        new() { Spacing = spacing, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = align };

    private FrameworkElement Intro()
    {
        var grid = new Grid();
        var middle = Column(6, HorizontalAlignment.Center);
        if (_span.Kind == RecapKind.Week)
        {
            middle.Children.Add(Motion.Rise(Text(Strings.T("Your week"), 72, FontWeights.Black, align: TextAlignment.Center), 0));
            middle.Children.Add(Motion.Rise(Text(Title, 34, FontWeights.Bold, align: TextAlignment.Center), 0.2));
        }
        else
        {
            middle.Children.Add(Motion.Rise(Text(Pick("Your", "Press play on"), 34, FontWeights.Bold, align: TextAlignment.Center), 0));
            middle.Children.Add(Motion.Rise(_span.Kind == RecapKind.Year ? Text(Title, 150, FontWeights.Black, align: TextAlignment.Center)
                : Text(RecapText.Month(_span), 92, FontWeights.Black, align: TextAlignment.Center), 0.15));
            middle.Children.Add(Motion.Rise(Text(Pick("in music", "one more time"), 34, FontWeights.Bold, align: TextAlignment.Center), 0.35));
        }
        grid.Children.Add(middle);
        var foot = Text(Strings.T("Everything you played in Songless, from YouTube Music, Spotify and SoundCloud together."), 19, FontWeights.SemiBold, 0.85, TextAlignment.Center);
        foot.VerticalAlignment = VerticalAlignment.Bottom;
        foot.MaxWidth = 560;
        grid.Children.Add(Motion.Rise(foot, 0.7));
        return grid;
    }

    private FrameworkElement Minutes()
    {
        var stack = Column(12);
        stack.Children.Add(Motion.Rise(Text(_span.Kind == RecapKind.Year ? Pick("This year you listened for", "All together you listened for") : Strings.T("You listened for"), 30, FontWeights.Bold), 0));
        stack.Children.Add(Motion.Rise(Motion.CountUp(Text("", 110, FontWeights.Black), _stats.Minutes, 2.2, 0.3), 0.2));
        stack.Children.Add(Motion.Rise(Text(Strings.F("[label] {0} minutes", _stats.Minutes), 44, FontWeights.ExtraBold), 0.4));
        var days = _stats.Minutes / 1440.0;
        var equal = days >= 1
            ? Strings.F("That's {0} days of music.", days.ToString("0.0", CultureInfo.CurrentCulture))
            : Strings.F("That's {0} hours of music.", Strings.Count(_stats.Minutes / 60));
        if (_span.Kind != RecapKind.Year) equal = Compared();
        if (equal.Length > 0) stack.Children.Add(Motion.Rise(Text(equal, 22, FontWeights.SemiBold, 0.85), 1.6));
        stack.Children.Add(Motion.Rise(Text(Strings.F("{0} plays · {1} different songs", Strings.Count(_stats.Plays), Strings.Count(_stats.Songs)), 18, FontWeights.SemiBold, 0.75), 2.0));
        return stack;
    }

    /// <summary>"42 minutes more than the week before"; empty when there is nothing to compare with.</summary>
    private string Compared()
    {
        if (_numbers.MinutesBefore is not { } before || Math.Abs(before - _stats.Minutes) < 2) return "";
        var more = _stats.Minutes > before;
        return Strings.F((_span.Kind, more) switch
        {
            (RecapKind.Week, true) => "{0} minutes more than the week before",
            (RecapKind.Week, false) => "{0} minutes less than the week before",
            (_, true) => "{0} minutes more than the month before",
            _ => "{0} minutes less than the month before",
        }, Math.Abs(_stats.Minutes - before).ToString("N0", CultureInfo.CurrentCulture));
    }

    private FrameworkElement Services()
    {
        var stack = Column(22);
        stack.Children.Add(Motion.Rise(Text(Strings.T("One app, every service"), 44, FontWeights.ExtraBold), 0));
        stack.Children.Add(Motion.Rise(Text(Strings.F("Most of your music came from {0}.", _stats.Services[0].Service.DisplayName()), 22, FontWeights.SemiBold, 0.85), 0.2));
        var card = new Border
        {
            Padding = new Thickness(22), CornerRadius = new CornerRadius(20), Background = new SolidColorBrush(Color.FromArgb(56, 0, 0, 0)),
            Child = StatsParts.ServiceBars(_stats.Services, new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 0.6),
        };
        stack.Children.Add(Motion.Rise(card, 0.4));
        return stack;
    }

    private FrameworkElement TopArtist()
    {
        var artist = _stats.TopArtists[0];
        var stack = Column(20, HorizontalAlignment.Center);
        stack.Children.Add(Motion.Rise(Text(Pick("Your top artist", "The artist you came back to most"), 26, FontWeights.Bold, 0.9, TextAlignment.Center), 0));
        var art = new ArtworkView { Width = 240, Height = 240, CornerRadius = new CornerRadius(120), Source = artist.Artwork?.Url(480), Pixels = 480 };
        var frame = new Grid { Width = 240, Height = 240, CornerRadius = new CornerRadius(120), HorizontalAlignment = HorizontalAlignment.Center, Children = { art } };
        frame.Shadow = new ThemeShadow();
        frame.Translation = new System.Numerics.Vector3(0, 0, 32);
        stack.Children.Add(Motion.Spin(frame, 0.2));
        stack.Children.Add(Motion.Rise(Text(artist.Name, 48, FontWeights.Black, align: TextAlignment.Center), 0.7));
        stack.Children.Add(Motion.Rise(Text(Strings.F("{0} plays · {1} minutes", Strings.Count(artist.Plays), Strings.Count(artist.Minutes)), 19, FontWeights.SemiBold, 0.85, TextAlignment.Center), 1.0));
        return stack;
    }

    private FrameworkElement Artists()
    {
        var stack = Column(14);
        stack.Children.Add(Motion.Rise(Text(Pick("Your top artists", "Who you listened to most"), 44, FontWeights.ExtraBold), 0));
        var i = 0;
        foreach (var artist in _stats.TopArtists.Take(5))
        {
            var row = Ranked(++i, new ArtworkView { Width = 62, Height = 62, CornerRadius = new CornerRadius(31), Source = artist.Artwork?.Url(124), Pixels = 124 },
                artist.Name, Strings.F("{0} plays", Strings.Count(artist.Plays)));
            stack.Children.Add(Motion.Rise(row, 0.25 + (i - 1) * 0.18, fromX: Variant % 2 == 0 ? 60 : -60));
        }
        return stack;
    }

    private static Grid Ranked(int rank, FrameworkElement art, string title, string detail)
    {
        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var number = Text(rank.ToString(CultureInfo.CurrentCulture), 32, FontWeights.Black, align: TextAlignment.Center);
        number.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(number);
        Grid.SetColumn(art, 1);
        row.Children.Add(art);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        var name = Text(title, 22, FontWeights.Bold);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(name);
        var line = Text(detail, 15, FontWeights.Normal, 0.75);
        line.TextWrapping = TextWrapping.NoWrap;
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(line);
        Grid.SetColumn(text, 2);
        row.Children.Add(text);
        AutomationProperties.SetName(row, $"{rank}. {title}, {detail}");
        return row;
    }

    private FrameworkElement TopSong()
    {
        var song = _stats.TopSongs[0];
        var stack = Column(20, HorizontalAlignment.Center);
        stack.Children.Add(Motion.Rise(Text(Pick(_span.Kind switch { RecapKind.Year => "Your song of the year", RecapKind.Month => "Your song of the month", _ => "Your song of the week" }, "One song stood out"), 26, FontWeights.Bold, 0.9, TextAlignment.Center), 0));
        stack.Children.Add(Vinyl(song.Track.Artwork, 0.2));
        var titles = Column(6, HorizontalAlignment.Center);
        titles.Children.Add(Text(song.Track.DisplayTitle, 40, FontWeights.Black, align: TextAlignment.Center));
        titles.Children.Add(Text(song.Track.ArtistLine, 20, FontWeights.SemiBold, 0.85, TextAlignment.Center));
        stack.Children.Add(Motion.Rise(titles, 0.8));
        stack.Children.Add(Motion.Rise(Text(Strings.F("You played it {0} times.", song.Plays), 18, FontWeights.SemiBold, 0.85, TextAlignment.Center), 1.1));
        if (OpenMusic.Core.Library.ImportedSong.IsNameOnly(song.Track)) return stack; // an import only names it
        var play = Pill("", Strings.T("Play"), () =>
        {
            _preview.Stop();
            App.Services.Player.Play([song.Track], context: StatsParts.Context(Strings.T("Recap"), "recap"));
        }, "RecapPlaySong");
        play.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(Motion.Rise(play, 1.3));
        return stack;
    }

    /// <summary>The song of the year as a record sliding out of its sleeve and turning.</summary>
    private static FrameworkElement Vinyl(Artwork? artwork, double delay)
    {
        const double side = 220;
        var disc = new Grid { Width = side, Height = side };
        disc.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Fill = new SolidColorBrush(Microsoft.UI.Colors.Black) });
        foreach (var r in new[] { 0.92, 0.82, 0.72, 0.62 })
            disc.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = side * r, Height = side * r, Stroke = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)), StrokeThickness = 1 });
        disc.Children.Add(new ArtworkView { Width = 90, Height = 90, CornerRadius = new CornerRadius(45), Source = artwork?.Url(180), Pixels = 180 });
        disc.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Microsoft.UI.Colors.Black) });
        var record = new Grid { Width = side, Height = side, Children = { disc } };
        Motion.Turn(disc);
        var sleeve = new ArtworkView { Width = side, Height = side, CornerRadius = new CornerRadius(10), Source = artwork?.Url(440), Pixels = 440 };
        var sleeveFrame = new Grid { Width = side, Height = side, CornerRadius = new CornerRadius(10), Children = { sleeve }, Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 24) };
        var stage = new Grid { Width = side + 110, Height = side, HorizontalAlignment = HorizontalAlignment.Center };
        stage.Children.Add(record);
        stage.Children.Add(sleeveFrame);
        // Out: the record 70 px right, the sleeve 40 px left, the whole growing from 0.8.
        var recordMove = new TranslateTransform();
        var sleeveMove = new TranslateTransform();
        record.RenderTransform = recordMove;
        sleeveFrame.RenderTransform = sleeveMove;
        if (!Motion.Enabled)
        {
            recordMove.X = 70;
            sleeveMove.X = -40;
            return stage;
        }
        var grow = new ScaleTransform { ScaleX = 0.8, ScaleY = 0.8 };
        stage.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        stage.RenderTransform = grow;
        stage.Opacity = 0;
        var board = new Storyboard();
        var begin = TimeSpan.FromSeconds(delay);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        AddAnimation(board, new DoubleAnimation { To = 1, Duration = new(TimeSpan.FromSeconds(0.8)), BeginTime = begin }, stage, "Opacity");
        AddAnimation(board, new DoubleAnimation { To = 1, Duration = new(TimeSpan.FromSeconds(1.2)), BeginTime = begin, EasingFunction = ease }, grow, "ScaleX");
        AddAnimation(board, new DoubleAnimation { To = 1, Duration = new(TimeSpan.FromSeconds(1.2)), BeginTime = begin, EasingFunction = ease }, grow, "ScaleY");
        AddAnimation(board, new DoubleAnimation { To = 70, Duration = new(TimeSpan.FromSeconds(1.2)), BeginTime = begin, EasingFunction = ease }, recordMove, "X");
        AddAnimation(board, new DoubleAnimation { To = -40, Duration = new(TimeSpan.FromSeconds(1.2)), BeginTime = begin, EasingFunction = ease }, sleeveMove, "X");
        board.Begin();
        return stage;
    }

    private FrameworkElement Songs()
    {
        var stack = Column(14);
        stack.Children.Add(Motion.Rise(Text(Pick("Your top songs", "The songs that carried your year"), 44, FontWeights.ExtraBold), 0));
        var i = 0;
        foreach (var song in _stats.TopSongs.Take(5))
        {
            var row = Ranked(++i, new ArtworkView { Width = 62, Height = 62, CornerRadius = new CornerRadius(8), Source = song.Track.Artwork?.Url(124), Pixels = 124 },
                song.Track.DisplayTitle, song.Track.ArtistLine);
            stack.Children.Add(Motion.Rise(row, 0.25 + (i - 1) * 0.18, fromX: Variant % 2 == 0 ? -60 : 60));
        }
        if (HasPlayableSongs) stack.Children.Add(Motion.Rise(Pill("", Strings.T("Play Your Top Songs"), PlayTopSongs, "RecapPlayTopSongs"), 1.4));
        return stack;
    }

    /// <summary>Not only songs an import names without an id.</summary>
    private bool HasPlayableSongs => _stats.TopSongs.Any(s => !OpenMusic.Core.Library.ImportedSong.IsNameOnly(s.Track));

    private void PlayTopSongs()
    {
        _preview.Stop();
        App.Services.Player.Play(_stats.TopSongs.Select(s => s.Track).ToList(), context: StatsParts.Context(Strings.F("Recap {0}", Title), "recap"));
    }

    private FrameworkElement FirstSong()
    {
        var song = _numbers.FirstSong!;
        var stack = Column(20, HorizontalAlignment.Center);
        stack.Children.Add(Motion.Rise(Text(Pick("Your year began with", "It all started with"), 26, FontWeights.Bold, 0.9, TextAlignment.Center), 0));
        var art = new ArtworkView { Width = 230, Height = 230, CornerRadius = new CornerRadius(16), Source = song.Artwork?.Url(460), Pixels = 460 };
        var frame = new Grid
        {
            Width = 230, Height = 230, CornerRadius = new CornerRadius(16), HorizontalAlignment = HorizontalAlignment.Center, Children = { art },
            Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 32),
        };
        stack.Children.Add(Motion.Spin(frame, 0.2));
        stack.Children.Add(Motion.Rise(Titles(song), 0.8));
        return stack;
    }

    private FrameworkElement OnRepeat()
    {
        var on = _numbers.OnRepeat!;
        var stack = Column(20, HorizontalAlignment.Center);
        stack.Children.Add(Motion.Rise(Text(Strings.T("On repeat"), 60, FontWeights.Black, align: TextAlignment.Center), 0));
        stack.Children.Add(RepeatStack(on.Track.Artwork, Math.Min(on.Plays, 5), 0.25));
        stack.Children.Add(Motion.Rise(Titles(on.Track), 0.9));
        var count = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 2 };
        count.Children.Add(Motion.CountUp(Text("", 58, FontWeights.Black), on.Plays, 0.8, 1.2));
        count.Children.Add(Text("×", 58, FontWeights.Black));
        var block = Column(2, HorizontalAlignment.Center);
        block.Children.Add(count);
        block.Children.Add(Text(Strings.F("played on {0}", on.Day.ToString("M", CultureInfo.CurrentCulture)), 19, FontWeights.SemiBold, 0.85, TextAlignment.Center));
        stack.Children.Add(Motion.Rise(block, 1.2));
        return stack;
    }

    private static StackPanel Titles(Track song)
    {
        var titles = Column(6, HorizontalAlignment.Center);
        titles.Children.Add(Text(song.DisplayTitle, 40, FontWeights.Black, align: TextAlignment.Center));
        titles.Children.Add(Text(song.ArtistLine, 20, FontWeights.SemiBold, 0.85, TextAlignment.Center));
        return titles;
    }

    /// <summary>The song on repeat: its cover laid out again and again, fanning open.</summary>
    private static FrameworkElement RepeatStack(Artwork? artwork, int copies, double delay)
    {
        const double side = 170;
        var stage = new Grid { Height = 230, Width = side + 4 * 40, HorizontalAlignment = HorizontalAlignment.Center };
        var board = new Storyboard();
        var begin = TimeSpan.FromSeconds(delay);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        // The outer ones first, so the middle one lies on top.
        foreach (var i in Enumerable.Range(0, Math.Max(1, copies)).OrderByDescending(i => Math.Abs(i - (copies - 1) / 2.0)))
        {
            var spread = i - (copies - 1) / 2.0;
            var art = new ArtworkView { Width = side, Height = side, CornerRadius = new CornerRadius(12), Source = artwork?.Url(340), Pixels = 340 };
            var card = new Grid
            {
                Width = side, Height = side, CornerRadius = new CornerRadius(12), Children = { art }, Shadow = new ThemeShadow(),
                Translation = new System.Numerics.Vector3(0, 0, 16), RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            };
            var move = new CompositeTransform();
            card.RenderTransform = move;
            stage.Children.Add(card);
            double rotation = spread * 9, x = spread * 34, y = Math.Abs(spread) * 10;
            if (!Motion.Enabled)
            {
                (move.Rotation, move.TranslateX, move.TranslateY) = (rotation, x, y);
                continue;
            }
            AddAnimation(board, new DoubleAnimation { To = rotation, Duration = new(TimeSpan.FromSeconds(1.0)), BeginTime = begin, EasingFunction = ease }, move, "Rotation");
            AddAnimation(board, new DoubleAnimation { To = x, Duration = new(TimeSpan.FromSeconds(1.0)), BeginTime = begin, EasingFunction = ease }, move, "TranslateX");
            AddAnimation(board, new DoubleAnimation { To = y, Duration = new(TimeSpan.FromSeconds(1.0)), BeginTime = begin, EasingFunction = ease }, move, "TranslateY");
        }
        if (Motion.Enabled)
        {
            stage.Opacity = 0;
            AddAnimation(board, new DoubleAnimation { To = 1, Duration = new(TimeSpan.FromSeconds(0.5)), BeginTime = begin }, stage, "Opacity");
            board.Begin();
        }
        AutomationProperties.SetAccessibilityView(stage, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return stage;
    }

    /// <summary>A burst of paper falling over the summary, once.</summary>
    private static FrameworkElement Confetti(int seed, double height, double width)
    {
        var canvas = new Canvas { IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(canvas, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var random = new Random(seed);
        Color[] colors = [Microsoft.UI.Colors.White, Color.FromArgb(255, 255, 214, 10), Color.FromArgb(255, 255, 55, 95), Color.FromArgb(255, 0, 199, 190),
            Color.FromArgb(255, 255, 149, 0), Color.FromArgb(255, 50, 173, 230)];
        var board = new Storyboard();
        for (var i = 0; i < 70; i++)
        {
            var piece = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 9, Height = 5, Fill = new SolidColorBrush(colors[i % colors.Length]), RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5) };
            var move = new CompositeTransform { TranslateX = random.NextDouble() * width, TranslateY = -20, Rotation = random.Next(360) };
            piece.RenderTransform = move;
            canvas.Children.Add(piece);
            var begin = TimeSpan.FromSeconds(random.NextDouble() * 0.8);
            var fall = TimeSpan.FromSeconds(height / (160 + random.NextDouble() * 220));
            AddAnimation(board, new DoubleAnimation { To = height + 20, Duration = new(fall), BeginTime = begin }, move, "TranslateY");
            AddAnimation(board, new DoubleAnimation { By = (random.NextDouble() - 0.5) * 240, Duration = new(fall), BeginTime = begin }, move, "TranslateX");
            AddAnimation(board, new DoubleAnimation { By = (i % 2 == 0 ? 1 : -1) * 220 * fall.TotalSeconds, Duration = new(fall), BeginTime = begin }, move, "Rotation");
        }
        AddAnimation(board, new DoubleAnimation { To = 0, Duration = new(TimeSpan.FromSeconds(0.8)), BeginTime = TimeSpan.FromSeconds(3.7) }, canvas, "Opacity");
        board.Begin();
        return canvas;
    }

    private FrameworkElement Clock()
    {
        var kind = ListeningStats.Kind(_stats.Hours);
        var stack = Column(20);
        stack.Children.Add(Motion.Rise(Text(StatsParts.KindTitle(kind), 56, FontWeights.Black), 0));
        stack.Children.Add(Motion.Rise(Text(StatsParts.KindDetail(kind), 22, FontWeights.SemiBold, 0.85), 0.2));
        stack.Children.Add(Motion.Rise(StatsParts.HourChart(_stats.Hours, Microsoft.UI.Colors.White, 180, new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 0.5), 0.4));
        if (ListeningStats.PeakHour(_stats.Hours) is { } peak)
            stack.Children.Add(Motion.Rise(Text(Strings.F("Most played at {0}", StatsParts.HourText(peak)), 18, FontWeights.SemiBold, 0.8), 1.5));
        return stack;
    }

    private FrameworkElement Discoveries()
    {
        var stack = Column(26);
        stack.Children.Add(Motion.Rise(Text(Strings.T("New to you"), 44, FontWeights.ExtraBold), 0));
        stack.Children.Add(BigFact(0.2, _stats.Discoveries, Strings.F("[label] {0} songs you heard for the first time", _stats.Discoveries)));
        if (_span.Kind == RecapKind.Year || _stats.Streak >= 2) stack.Children.Add(BigFact(0.5, _stats.Streak, Strings.F("[label] {0} days in a row with music, your longest streak", _stats.Streak)));
        // A week and a month have their own page for the days.
        if (_span.Kind == RecapKind.Year && _stats.BusiestDay is { } day)
        {
            var block = Column(4);
            block.Children.Add(Text(day.Date.ToString("M", CultureInfo.CurrentCulture), 40, FontWeights.Black));
            block.Children.Add(Text(Strings.F("your biggest day: {0} minutes", Strings.Count(day.Minutes)), 18, FontWeights.SemiBold, 0.8));
            stack.Children.Add(Motion.Rise(block, 0.8));
        }
        return stack;
    }

    private static FrameworkElement BigFact(double delay, int value, string label)
    {
        var block = Column(2);
        block.Children.Add(Motion.CountUp(Text("", 68, FontWeights.Black), value, 1.2, delay + 0.2));
        block.Children.Add(Text(label, 18, FontWeights.SemiBold, 0.8));
        return Motion.Rise(block, delay);
    }

    private FrameworkElement Months()
    {
        var months = _stats.Months;
        var best = ListeningStats.BestMonth(months);
        var most = Math.Max(1, months.Max());
        var names = CultureInfo.CurrentCulture.DateTimeFormat.MonthNames;
        var stack = Column(20);
        stack.Children.Add(Motion.Rise(Text(Strings.T("Your year, month by month"), 44, FontWeights.ExtraBold), 0));
        stack.Children.Add(Motion.Rise(Text(Strings.F("{0} was your biggest month.", RecapText.Capital(names[best])), 22, FontWeights.SemiBold, 0.85), 0.2));
        var chart = new Grid { ColumnSpacing = 8, Height = 220 };
        for (var m = 0; m < 12; m++)
        {
            chart.ColumnDefinitions.Add(new ColumnDefinition());
            var column = new Grid { RowSpacing = 6 };
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(most - months[m], GridUnitType.Star) });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(months[m], most * 0.02), GridUnitType.Star) });
            column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var bar = new Border { CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Color.FromArgb(m == best ? (byte)255 : (byte)115, 255, 255, 255)) };
            Grid.SetRow(bar, 1);
            column.Children.Add(Motion.Grow(bar, vertical: true, 0.4 + m * 0.06));
            var label = Text(names[m].Length > 0 ? names[m][..1].ToUpper(CultureInfo.CurrentUICulture) : "", 13, FontWeights.Bold, 0.8, TextAlignment.Center);
            Grid.SetRow(label, 2);
            column.Children.Add(label);
            Grid.SetColumn(column, m);
            chart.Children.Add(column);
        }
        AutomationProperties.SetAccessibilityView(chart, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        stack.Children.Add(chart);
        return stack;
    }

    /// <summary>A week's or a month's days as bars, the biggest in full white.</summary>
    private FrameworkElement Days()
    {
        var days = _numbers.Days;
        var best = _numbers.BestDay ?? 0;
        var most = Math.Max(1, days.Max());
        var week = _span.Kind == RecapKind.Week;
        var stack = Column(20);
        stack.Children.Add(Motion.Rise(Text(Strings.T(week ? "Your week, day by day" : "Your month, day by day"), 44, FontWeights.ExtraBold), 0));
        stack.Children.Add(Motion.Rise(Text(Strings.F("{0} was your biggest day: {1} minutes.", RecapText.BestDay(_span, best), Strings.Count(days[best])), 22, FontWeights.SemiBold, 0.85), 0.2));
        var chart = new Grid { ColumnSpacing = week ? 14 : 4, Height = 220 };
        for (var d = 0; d < days.Count; d++)
        {
            chart.ColumnDefinitions.Add(new ColumnDefinition());
            var column = new Grid { RowSpacing = 6 };
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(most - days[d], GridUnitType.Star) });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(days[d], most * 0.02), GridUnitType.Star) });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
            var bar = new Border { CornerRadius = new CornerRadius(week ? 6 : 3), Background = new SolidColorBrush(Color.FromArgb(d == best ? (byte)255 : (byte)115, 255, 255, 255)) };
            Grid.SetRow(bar, 1);
            column.Children.Add(Motion.Grow(bar, vertical: true, 0.4 + d * (week ? 0.08 : 0.02)));
            // Wider than a month's narrow bar: the number stands over its neighbors' empty labels.
            var label = Text(RecapText.DayLabel(_span, d), 13, FontWeights.Bold, 0.8, TextAlignment.Center);
            label.TextWrapping = TextWrapping.NoWrap;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            if (!week) label.Margin = new Thickness(-10, 0, -10, 0);
            Grid.SetRow(label, 2);
            column.Children.Add(label);
            Grid.SetColumn(column, d);
            chart.Children.Add(column);
        }
        AutomationProperties.SetAccessibilityView(chart, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        stack.Children.Add(chart);
        return stack;
    }

    private FrameworkElement Summary()
    {
        var stack = Column(22, HorizontalAlignment.Center);
        _summaryCard = Card(_span, _stats);
        stack.Children.Add(Motion.Rise(_summaryCard, 0));
        var buttons = new FlowPanel { Centered = true, Spacing = 12, LineSpacing = 12 };
        buttons.Children.Add(Pill("", Strings.T("Copy Picture"), () => _ = CopyPictureAsync(), "RecapCopy", solid: true));
        buttons.Children.Add(Pill("", Strings.T("Save Picture…"), () => _ = SavePictureAsync(), "RecapSave"));
        if (HasPlayableSongs || _stats.TopSongs.Count == 0) buttons.Children.Add(Pill("", Strings.T("Play"), PlayTopSongs, "RecapPlay"));
        if (HasPlayableSongs) buttons.Children.Add(Pill("\uE710", Strings.T("Save as Playlist"), () =>
        {
            if (!_paused) TogglePause();
            StatsParts.SaveTopSongs(_stats, $"{Strings.T("Top Songs")} {Title}", opening: Close);
        }, "RecapSavePlaylist"));
        stack.Children.Add(Motion.Rise(buttons, 0.4));
        return stack;
    }

    /// <summary>The summary to keep and share (iOS RecapCard): the numbers and top fives on the Recap's colors.</summary>
    private static FrameworkElement Card(RecapSpan span, ListeningStats stats)
    {
        var card = new Grid { Width = 440, CornerRadius = new CornerRadius(26) };
        // A still gradient of the first palette (a picture can't hold the drifting mesh).
        var palette = RecapBackdrop.Palettes[0];
        card.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = palette[0], Offset = 0 },
                new GradientStop { Color = palette[1], Offset = 0.5 },
                new GradientStop { Color = palette[2], Offset = 1 },
            },
        };
        card.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(51, 0, 0, 0)) });
        var stack = new StackPanel { Spacing = 18, Padding = new Thickness(26) };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Text(RecapText.Title(span), span.Kind switch { RecapKind.Year => 48, RecapKind.Month => 34, _ => 30 }, FontWeights.Black));
        var brand = Text("Songless", 18, FontWeights.ExtraBold, 0.85);
        brand.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(brand, 1);
        head.Children.Add(brand);
        stack.Children.Add(head);
        var lists = new Grid { ColumnSpacing = 16 };
        lists.ColumnDefinitions.Add(new ColumnDefinition());
        lists.ColumnDefinitions.Add(new ColumnDefinition());
        lists.Children.Add(Top(Strings.T("Top Artists"), stats.TopArtists.Take(5).Select(a => a.Name)));
        var songs = Top(Strings.T("Top Songs"), stats.TopSongs.Take(5).Select(s => s.Track.DisplayTitle));
        Grid.SetColumn(songs, 1);
        lists.Children.Add(songs);
        stack.Children.Add(lists);
        var facts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 26 };
        foreach (var (value, label) in new[] { (stats.Minutes, Strings.F("[label] {0} Minutes", stats.Minutes)), (stats.Songs, Strings.F("[label] {0} Songs", stats.Songs)), (stats.Artists, Strings.F("[label] {0} Artists", stats.Artists)) })
        {
            var fact = new StackPanel();
            fact.Children.Add(Text(value.ToString("N0", CultureInfo.CurrentCulture), 26, FontWeights.Black));
            fact.Children.Add(Text(label, 12, FontWeights.SemiBold, 0.75));
            facts.Children.Add(fact);
        }
        stack.Children.Add(facts);
        if (stats.Services.Count > 0)
        {
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var (service, _) in stats.Services)
                chips.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 4), Background = StatsParts.ServiceBrush(service),
                    Child = Text(service.DisplayName(), 12, FontWeights.Bold),
                });
            stack.Children.Add(chips);
        }
        card.Children.Add(stack);
        card.Shadow = new ThemeShadow();
        card.Translation = new System.Numerics.Vector3(0, 0, 40);
        return card;
    }

    private static StackPanel Top(string title, IEnumerable<string> items)
    {
        var column = new StackPanel { Spacing = 5 };
        column.Children.Add(Text(title.ToUpper(CultureInfo.CurrentUICulture), 12, FontWeights.ExtraBold, 0.75));
        var i = 0;
        foreach (var item in items)
        {
            var line = Text($"{++i}  {item}", 14, FontWeights.SemiBold);
            line.TextWrapping = TextWrapping.NoWrap;
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            column.Children.Add(line);
        }
        return column;
    }

    private Button RoundButton(string glyph, string name, Action run, string id)
    {
        var button = new Button
        {
            Width = 40, Height = 40, Padding = new Thickness(0), CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), Content = new FontIcon { Glyph = glyph, FontSize = 14, Foreground = RecapBackdrop.White },
        };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    private static Button Pill(string glyph, string label, Action run, string id, bool solid = false)
    {
        var foreground = solid ? new SolidColorBrush(Microsoft.UI.Colors.Black) : RecapBackdrop.White;
        var button = new Button
        {
            Padding = new Thickness(20, 11, 22, 12), CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(0),
            Background = solid ? RecapBackdrop.White : new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = 14, Foreground = foreground },
                    new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = foreground },
                },
            },
        };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => run();
        return button;
    }

    // MARK: The picture

    /// <summary>The summary card as a PNG at twice its size.</summary>
    private async Task<byte[]?> RenderCardAsync()
    {
        if (_summaryCard is null || _summaryCard.ActualWidth <= 0) return null;
        var bitmap = new RenderTargetBitmap();
        var scale = XamlRoot?.RasterizationScale ?? 1;
        await bitmap.RenderAsync(_summaryCard, (int)(_summaryCard.ActualWidth * 2 * scale), (int)(_summaryCard.ActualHeight * 2 * scale));
        var pixels = await bitmap.GetPixelsAsync();
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, Windows.Storage.Streams.InputStreamOptions.None);
        return bytes;
    }

    private async Task CopyPictureAsync()
    {
        try
        {
            if (await RenderCardAsync() is not { } png) return;
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            ShellPage.Current.ShowNotice(Strings.T("Picture copied"), InfoBarSeverity.Success);
        }
        catch (Exception e)
        {
            Log.Error("recap picture", e);
        }
    }

    private async Task SavePictureAsync()
    {
        try
        {
            if (await RenderCardAsync() is not { } png) return;
            _paused = true;
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = $"Songless Recap {_span.Id}" };
            picker.FileTypeChoices.Add("PNG", [".png"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWindow!.Hwnd);
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            await Windows.Storage.FileIO.WriteBytesAsync(file, png);
            ShellPage.Current.ShowNotice(Strings.F("Saved {0}", file.Name), InfoBarSeverity.Success);
        }
        catch (Exception e)
        {
            Log.Error("recap picture", e);
        }
    }
}
