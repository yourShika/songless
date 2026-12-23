using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>Now Playing's word on Flow: "Flow in 0:12" shortly before a transition, "Flow into …" while both songs play,
/// else nothing. It takes the place of the line it is given (where the song plays from) and moves nothing. A click opens
/// the transition editor for the two songs. It follows the time the player shows anyway (no timer of its own).</summary>
internal sealed partial class FlowLine : Grid
{
    private readonly HyperlinkButton _button;
    private readonly TextBlock _text;
    private readonly UIElement _aside;
    private Storyboard? _fade;
    private string? _short, _full;
    private bool _shows;

    /// <param name="aside">Steps aside while there is something to say.</param>
    public FlowLine(UIElement aside)
    {
        _aside = aside;
        VerticalAlignment = VerticalAlignment.Center;
        Opacity = 0;
        Visibility = Visibility.Collapsed;
        _text = new TextBlock
        {
            Style = Ui.Style("CaptionTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        }.Painted((t, brush) => t.Foreground = brush("NowPlayingSecondaryTextBrush"));
        var mark = Mark(12);
        mark.Painted((m, brush) => m.Stroke = brush("NowPlayingSecondaryTextBrush"));
        var content = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
        SetColumn(_text, 1);
        content.Children.Add(mark);
        content.Children.Add(_text);
        _button = new HyperlinkButton { Content = content, Padding = new Thickness(6, 3, 6, 4), Margin = new Thickness(-6, -4, 0, -4), MinHeight = 24, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(_button, "NowPlayingFlow");
        _button.Click += (_, _) => FlowMarker.Edit();
        Children.Add(_button);
        SizeChanged += (_, _) => Fit();
        Loaded += (_, _) =>
        {
            Listen(true);
            Update();
        };
        Unloaded += (_, _) => { if (!IsLoaded) Listen(false); };
    }

    /// <summary>Flow's sign: one line goes under the other.</summary>
    public static Microsoft.UI.Xaml.Shapes.Path Mark(double size) => new()
    {
        Width = size, Height = size, StrokeThickness = 1.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        VerticalAlignment = VerticalAlignment.Center,
        Data = new GeometryGroup
        {
            Children = { Crossing(size, 0.24, 0.76), Crossing(size, 0.76, 0.24) },
        },
    };

    private static PathGeometry Crossing(double size, double from, double to) => new()
    {
        Figures =
        {
            new PathFigure
            {
                StartPoint = new(size * 0.06, size * from),
                Segments = { new BezierSegment { Point1 = new(size * 0.5, size * from), Point2 = new(size * 0.5, size * to), Point3 = new(size * 0.94, size * to) } },
            },
        },
    };

    private void Listen(bool on)
    {
        FlowMarker.Changed -= Update;
        App.Services.PlayerViewModel.PropertyChanged -= Player_PropertyChanged;
        if (!on) return;
        FlowMarker.Changed += Update;
        App.Services.PlayerViewModel.PropertyChanged += Player_PropertyChanged;
    }

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.HasTrack)) Update();
    }

    private void Update()
    {
        var (moment, seconds, _) = FlowMarker.Now;
        var mark = FlowMarker.Mark;
        if (mark is null || moment is not (FlowMoment.Soon or FlowMoment.Running))
        {
            Show(false);
            return;
        }
        string brief, full;
        if (moment == FlowMoment.Soon) brief = full = F("Flow in {0}", ViewModels.Format.Time(Math.Ceiling(seconds)));
        else
        {
            brief = F("Flow into {0}", FlowMarker.Song(mark.NextId)?.DisplayTitle ?? App.Services.PlayerViewModel.Title);
            full = $"{brief} · {FlowText.Way(mark)}";
        }
        if (full != _full)
        {
            (_short, _full) = (brief, full);
            AutomationProperties.SetName(_button, full);
            ToolTipService.SetToolTip(_button, FlowText.Line(mark));
            Fit();
        }
        Show(true);
    }

    /// <summary>The way's name only where there is room for it.</summary>
    private void Fit()
    {
        if (_full is null) return;
        _text.Text = _full;
        if (_full == _short || ActualWidth <= 0) return;
        _text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        if (_text.DesiredSize.Width > ActualWidth - 12 - 6 - 6) _text.Text = _short!;
        _text.InvalidateMeasure();
    }

    private void Show(bool on)
    {
        if (on == _shows) return;
        _shows = on;
        // Only one of the two is there for a screen reader, and for the mouse.
        AutomationProperties.SetAccessibilityView(_aside, on ? AccessibilityView.Raw : AccessibilityView.Content);
        IsHitTestVisible = _button.IsTabStop = on;
        _aside.IsHitTestVisible = !on;
        _fade?.Stop();
        _fade = null;
        Visibility = Visibility.Visible;
        var (from, asideFrom) = (Opacity, _aside.Opacity);
        (Opacity, _aside.Opacity) = on ? (1, 0) : (0, 1);
        if (!Motion.Enabled)
        {
            Settle();
            return;
        }
        var story = _fade = new Storyboard();
        Add(this, from, on ? 1 : 0);
        Add(_aside, asideFrom, on ? 0 : 1);
        story.Completed += (_, _) => Settle();
        story.Begin();

        void Add(UIElement element, double start, double end)
        {
            var fade = new DoubleAnimation { From = start, To = end, Duration = TimeSpan.FromMilliseconds(200) };
            Storyboard.SetTarget(fade, element);
            Storyboard.SetTargetProperty(fade, "Opacity");
            story.Children.Add(fade);
        }
        void Settle()
        {
            if (!_shows) Visibility = Visibility.Collapsed;
        }
    }
}
