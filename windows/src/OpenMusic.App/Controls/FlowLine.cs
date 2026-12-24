using System.ComponentModel;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>The player's word on Flow: "Flow in 0:12" shortly before a transition, "Flow · Silk Blend" while both songs play,
/// else nothing. In Now Playing it takes the place of the line it is given (where the song plays from), in full screen it
/// lies between the times; it moves nothing around it. The words come up into place and go back the same way; from the
/// countdown to the way it goes, the old ones go on up and out while the new ones come (<see cref="FlowMarkMotion"/>). A
/// click opens the transition editor for the two songs. It follows the time the player shows anyway (no timer of its
/// own).</summary>
internal sealed partial class FlowLine : Grid
{
    private readonly HyperlinkButton _button;
    private readonly UIElement? _aside;
    /// <summary>The words there are, and the ones that go while others come.</summary>
    private Words _words, _others;
    private string? _line;
    private bool _shows, _runs, _active = true;
    private int _movement;

    /// <param name="aside">Steps aside while there is something to say.</param>
    /// <param name="ink">The words' color where it isn't the theme's.</param>
    public FlowLine(UIElement? aside, Brush? ink = null)
    {
        _aside = aside;
        VerticalAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Collapsed;
        (_words, _others) = (new Words(ink), new Words(ink));
        _button = new HyperlinkButton { Content = new Grid { Children = { _words, _others } }, Padding = new Thickness(6, 3, 6, 4), Margin = new Thickness(-6, -4, aside is null ? -6 : 0, -4), MinHeight = 24, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(_button, aside is null ? "FullscreenFlow" : "NowPlayingFlow");
        _button.Click += (_, _) => FlowMarker.Edit();
        Children.Add(_button);
        Loaded += (_, _) =>
        {
            if (_active) Begin();
        };
        Unloaded += (_, _) => { if (!IsLoaded) Listen(false); };
    }

    /// <summary>Off while it is put away without leaving the window.</summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (value == _active) return;
            _active = value;
            if (value && IsLoaded) Begin();
            else if (!value)
            {
                Listen(false);
                Show(false, atOnce: true);
            }
        }
    }

    private void Begin()
    {
        Listen(true);
        Update(atOnce: true);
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

    private void Update() => Update(atOnce: false);

    private void Update(bool atOnce)
    {
        var (moment, seconds, _) = FlowMarker.Now;
        var mark = FlowMarker.Mark;
        // The new song is the current one, and at its own time, only a moment after the transition has begun: the countdown
        // stays until then.
        if (_shows && !_runs && mark is { Begun: true } && moment == FlowMoment.None) return;
        if (mark is null || moment is not (FlowMoment.Soon or FlowMoment.Running))
        {
            Show(false, atOnce);
            return;
        }
        var runs = moment == FlowMoment.Running;
        // While both play, the next song is the large title right above.
        var said = runs ? $"{T("Flow")} · {FlowText.Way(mark)}" : F("Flow in {0}", ViewModels.Format.Time(Math.Ceiling(seconds)));
        // (Also where the last ones are still going: the next transition can be close when one is over.)
        var other = Visibility == Visibility.Visible && runs != _runs;
        if (other) Swap(atOnce);
        _runs = runs;
        // The tooltip on its own: the next transition can go the same way, and a plan can change while paused.
        var line = FlowText.Line(mark);
        if ((said, line) != (_words.Text, _line))
        {
            _line = line;
            _words.Text = said;
            AutomationProperties.SetName(_button, said);
            ToolTipService.SetToolTip(_button, line);
        }
        Show(true, atOnce, come: other);
    }

    /// <param name="come">The words are on their way already (<see cref="Swap"/>).</param>
    private void Show(bool on, bool atOnce, bool come = false)
    {
        if (on == _shows) return;
        _shows = on;
        // Only one of the two is there for a screen reader, and for the mouse.
        if (_aside is not null)
        {
            AutomationProperties.SetAccessibilityView(_aside, on ? AccessibilityView.Raw : AccessibilityView.Content);
            _aside.IsHitTestVisible = !on;
        }
        IsHitTestVisible = _button.IsTabStop = on;
        // (Back while it still goes: from where it is.)
        if (on && Visibility == Visibility.Collapsed) _words.Place(0, FlowMarkMotion.WordsRise);
        Visibility = Visibility.Visible;
        if (come)
        {
            if (_aside is not null) Words.Fade(_aside, 0, Seconds(atOnce), comes: false);
            return;
        }
        Move(atOnce, seconds =>
        {
            _words.Move(on ? 1 : 0, on ? 0 : FlowMarkMotion.WordsRise, seconds, comes: on);
            if (_aside is not null) Words.Fade(_aside, on ? 0 : 1, seconds, comes: !on);
        });
    }

    /// <summary>Other words, not the same ones with another digit: these go on up and out, and the next come from below.</summary>
    private void Swap(bool atOnce)
    {
        (_words, _others) = (_others, _words);
        _words.Place(0, FlowMarkMotion.WordsRise);
        Move(atOnce, seconds =>
        {
            // They pass each other in the same line: the old ones are nearly gone when the new ones can be read.
            _others.Move(0, -FlowMarkMotion.WordsRise, seconds * 0.6, comes: true);
            _words.Move(1, 0, seconds * 0.65, comes: true, after: 0.35 * (seconds ?? 0));
        });
    }

    /// <summary>How long a movement takes; null: nobody sees it, or a game needs the computer.</summary>
    private static double? Seconds(bool atOnce) =>
        atOnce || GameMode.Active || !WindowSight.IsSeenNow() ? null : Motion.Allowed ? FlowMarkMotion.WordsSeconds : FlowMarkMotion.CalmSeconds;

    private void Move(bool atOnce, Action<double?> start)
    {
        var movement = ++_movement;
        if (Seconds(atOnce) is not { } seconds)
        {
            start(null);
            Settle();
            return;
        }
        var batch = ElementCompositionPreview.GetElementVisual(this).Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        start(seconds);
        batch.Completed += (_, _) =>
        {
            if (movement == _movement) Settle();
        };
        batch.End();
    }

    private void Settle()
    {
        _others.Text = "";
        if (!_shows) Visibility = Visibility.Collapsed;
    }

    /// <summary>Flow's sign and what is said.</summary>
    private sealed partial class Words : Grid
    {
        private readonly TextBlock _text;

        public Words(Brush? ink)
        {
            _text = new TextBlock
            {
                Style = Ui.Style("CaptionTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            // The seconds change in place.
            Typography.SetNumeralAlignment(_text, FontNumeralAlignment.Tabular);
            var mark = Mark(12);
            if (ink is null)
            {
                _text.Painted((t, brush) => t.Foreground = brush("NowPlayingSecondaryTextBrush"));
                mark.Painted((m, brush) => m.Stroke = brush("NowPlayingSecondaryTextBrush"));
            }
            else _text.Foreground = mark.Stroke = ink;
            ColumnSpacing = 6;
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            HorizontalAlignment = ink is null ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            Visibility = Visibility.Collapsed;
            SetColumn(_text, 1);
            Children.Add(mark);
            Children.Add(_text);
            ElementCompositionPreview.SetIsTranslationEnabled(this, true);
        }

        public string Text
        {
            get => _text.Text;
            set
            {
                _text.Text = value;
                Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        public void Place(double opacity, double y)
        {
            var visual = ElementCompositionPreview.GetElementVisual(this);
            visual.StopAnimation("Opacity");
            visual.Opacity = (float)opacity;
            Rise(visual, y);
        }

        private static void Rise(Visual visual, double y)
        {
            visual.StopAnimation("Translation.Y");
            visual.Properties.InsertVector3("Translation", new Vector3(0, (float)y, 0));
        }

        /// <summary>From where they are; null seconds: at once.</summary>
        public void Move(double opacity, double y, double? seconds, bool comes, double after = 0)
        {
            if (seconds is not { } time)
            {
                Place(opacity, y);
                return;
            }
            // Reduce Motion: only the fade, from as strong as they are now.
            if (Motion.Allowed) Animate(ElementCompositionPreview.GetElementVisual(this), "Translation.Y", y, time, comes, after);
            else if (comes) Rise(ElementCompositionPreview.GetElementVisual(this), 0);
            Fade(this, opacity, time, comes, after);
        }

        public static void Fade(UIElement element, double to, double? seconds, bool comes, double after = 0)
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            if (seconds is { } time) Animate(visual, "Opacity", to, time, comes, after);
            else
            {
                visual.StopAnimation("Opacity");
                visual.Opacity = (float)to;
            }
        }

        private static void Animate(Visual visual, string what, double to, double seconds, bool comes, double after)
        {
            var move = visual.Compositor.CreateScalarKeyFrameAnimation();
            CompositionEasingFunction curve = !Motion.Allowed ? visual.Compositor.CreateLinearEasingFunction()
                : CompositionEasingFunction.CreatePowerEasingFunction(visual.Compositor, comes ? CompositionEasingFunctionMode.Out : CompositionEasingFunctionMode.In, (float)FlowMarkMotion.Power);
            move.InsertKeyFrame(1, (float)to, curve);
            (move.Duration, move.DelayTime) = (TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(after));
            visual.StartAnimation(what, move);
        }
    }
}
