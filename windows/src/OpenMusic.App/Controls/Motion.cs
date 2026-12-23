using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace OpenMusic.App.Controls;

/// <summary>
/// The small animations Stats and the Recap share (iOS StatsPage.swift and RecapView.swift: Rise, Spin, CountUp, bars
/// that grow). Opacity and render-transform storyboards run on the compositor, off the UI thread. With Windows'
/// animation effects off, everything appears in place at once.
/// </summary>
internal static class Motion
{
    private static readonly Windows.UI.ViewManagement.UISettings Settings = new();

    /// <summary>Animations may run: Windows allows them, and Game Mode isn't resting them.</summary>
    public static bool Enabled => !Services.GameMode.Active && Allowed;

#if DEBUG
    /// <summary>For the self-test: as with Windows' animation effects off, which is for every program.</summary>
    internal static bool TestCalm { get; set; }
#endif

    /// <summary>Windows' Settings › Accessibility › Animation effects.</summary>
    public static bool Allowed
    {
        get
        {
#if DEBUG
            if (TestCalm) return false;
#endif
            try { return Settings.AnimationsEnabled; }
            catch (Exception) { return true; }
        }
    }

    /// <summary>Comes up into place (or in from a side, <paramref name="fromX"/> px) after <paramref name="delay"/> s,
    /// fading in, with a little overshoot.</summary>
    public static T Rise<T>(T element, double delay, double fromX = 0) where T : UIElement
    {
        if (!Enabled) return element;
        var move = new TranslateTransform { X = fromX, Y = fromX == 0 ? 28 : 0 };
        element.RenderTransform = move;
        element.Opacity = 0;
        var board = new Storyboard();
        var begin = TimeSpan.FromSeconds(delay);
        Add(board, new DoubleAnimation { To = 1, Duration = Seconds(0.55), BeginTime = begin }, element, "Opacity");
        Add(board, new DoubleAnimation { To = 0, Duration = Seconds(0.8), BeginTime = begin, EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 } },
            move, fromX == 0 ? "Y" : "X");
        board.Begin();
        return element;
    }

    /// <summary>Turns and grows into place (the Recap's top artist).</summary>
    public static T Spin<T>(T element, double delay) where T : FrameworkElement
    {
        if (!Enabled) return element;
        var transform = new CompositeTransform { ScaleX = 0.3, ScaleY = 0.3, Rotation = -120 };
        element.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        element.RenderTransform = transform;
        element.Opacity = 0;
        var board = new Storyboard();
        var begin = TimeSpan.FromSeconds(delay);
        var spring = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 6 };
        Add(board, new DoubleAnimation { To = 1, Duration = Seconds(0.6), BeginTime = begin }, element, "Opacity");
        Add(board, new DoubleAnimation { To = 1, Duration = Seconds(1.1), BeginTime = begin, EasingFunction = spring }, transform, "ScaleX");
        Add(board, new DoubleAnimation { To = 1, Duration = Seconds(1.1), BeginTime = begin, EasingFunction = spring }, transform, "ScaleY");
        Add(board, new DoubleAnimation { To = 0, Duration = Seconds(1.1), BeginTime = begin, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }, transform, "Rotation");
        board.Begin();
        return element;
    }

    /// <summary>A bar growing from zero to its size: up from its foot (<paramref name="vertical"/>) or out from its left end.</summary>
    public static T Grow<T>(T bar, bool vertical, double delay, double duration = 0.9) where T : UIElement
    {
        if (!Enabled) return bar;
        var scale = vertical ? new ScaleTransform { ScaleY = 0 } : new ScaleTransform { ScaleX = 0 };
        bar.RenderTransformOrigin = vertical ? new Windows.Foundation.Point(0.5, 1) : new Windows.Foundation.Point(0, 0.5);
        bar.RenderTransform = scale;
        var board = new Storyboard();
        Add(board, new DoubleAnimation
        {
            To = 1, Duration = Seconds(duration), BeginTime = TimeSpan.FromSeconds(delay),
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 },
        }, scale, vertical ? "ScaleY" : "ScaleX");
        board.Begin();
        return bar;
    }

    /// <summary>A record turning for as long as it's shown (6 s a turn), on the compositor.</summary>
    public static void Turn(FrameworkElement element)
    {
        if (!Allowed) return;
        var rotate = new RotateTransform();
        element.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        element.RenderTransform = rotate;
        var board = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        Add(board, new DoubleAnimation { From = 0, To = 360, Duration = Seconds(6) }, rotate, "Angle");
        board.Begin();
        // Stands still while nobody sees it, and turns on from there.
        void Sight()
        {
            if (Services.WindowSight.Rests) board.Pause();
            else board.Resume();
        }
        element.Loaded += (_, _) =>
        {
            Services.WindowSight.Changed += Sight;
            Services.WindowSight.Moves(board, true);
            Sight();
        };
        element.Unloaded += (_, _) =>
        {
            Services.WindowSight.Changed -= Sight;
            Services.WindowSight.Moves(board, false);
            board.Stop();
        };
    }

    /// <summary>A number that counts up to <paramref name="target"/> when it appears, fast at first and settling (ease
    /// out), 40 steps. Only its own short timer runs, and only while it counts.</summary>
    public static TextBlock CountUp(TextBlock text, int target, double duration = 1.4, double delay = 0)
    {
        string Show(int value) => value.ToString("N0", CultureInfo.CurrentCulture);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(text, Show(target));
        if (!Enabled || target == 0)
        {
            text.Text = Show(target);
            return text;
        }
        text.Text = Show(0);
        const int steps = 40;
        var step = 0;
        var timer = text.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(Math.Max(delay, 0.01));
        timer.Tick += (t, _) =>
        {
            t.Interval = TimeSpan.FromSeconds(duration / steps);
            step++;
            var p = (double)step / steps;
            text.Text = Show(step >= steps ? target : (int)Math.Round(target * (1 - Math.Pow(1 - p, 3))));
            if (step >= steps) t.Stop();
        };
        timer.Start();
        text.Unloaded += (_, _) => timer.Stop();
        return text;
    }

    private static void Add(Storyboard board, Timeline animation, DependencyObject target, string property)
    {
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        board.Children.Add(animation);
    }

    private static Duration Seconds(double s) => new(TimeSpan.FromSeconds(s));
}
