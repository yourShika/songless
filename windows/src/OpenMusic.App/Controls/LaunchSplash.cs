using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace OpenMusic.App.Controls;

/// <summary>
/// Covers the window from launch until Home has its shelves, then opens into it: the Songless ribbon breathes on the
/// icon's deep tile, then grows and fades while the page underneath comes forward (iOS LaunchCurtain in
/// iOS/OpenMusic/Design/Launch.swift). Lifts after 8 seconds at the latest (offline). Once gone it leaves the tree's
/// work entirely (its animations stop), so it costs nothing afterwards.
/// </summary>
public sealed partial class LaunchSplash : Grid
{
    private readonly Image _symbol;
    private readonly CompositeTransform _symbolTransform = new();
    private readonly Ellipse _glow;
    private readonly TextBlock _wordmark;
    private readonly Storyboard _breathe = new();
    private readonly DateTime _shown = DateTime.UtcNow;
    private bool _lifting;

    public LaunchSplash()
    {
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x0B, 0x13, 0x19));
        _glow = new Ellipse
        {
            Width = 720,
            Height = 720,
            Opacity = 0.3,
            Fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(200, 0x3F, 0x6B, 0x6F), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(70, 0x3F, 0x6B, 0x6F), Offset = 0.45 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, 0x3F, 0x6B, 0x6F), Offset = 1 },
                },
            },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Children.Add(_glow);
        _symbol = new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///Assets/SonglessSymbol.png")) { DecodePixelWidth = 300 },
            Width = 150,
            Height = 150,
            RenderTransform = _symbolTransform,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        // Thin, wide and quiet like the icon's glass ribbon, catching the same sea-green light.
        _wordmark = new TextBlock
        {
            Text = "SONGLESS",
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.ExtraLight,
            CharacterSpacing = 500,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(242, 255, 255, 255), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(230, 0x7E, 0xCE, 0xC8), Offset = 1 },
                },
            },
        };
        var stack = new StackPanel { Spacing = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_symbol);
        stack.Children.Add(_wordmark);
        Children.Add(stack);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, OpenMusic.Core.ProductInfo.Name);

        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        Breathe(_symbolTransform, "ScaleX", 0.96, 1.04, ease);
        Breathe(_symbolTransform, "ScaleY", 0.96, 1.04, ease);
        Breathe(_symbolTransform, "Rotation", -4, 4, ease);
        Breathe(_glow, "Opacity", 0.3, 0.55, ease);
        Loaded += (_, _) => _breathe.Begin();
        // Offline, or another screen first: it goes after 8 s regardless (snapshots dismiss it themselves).
        if (!App.Services.Options.IsSnapshot) _ = LiftLater();
    }

    private void Breathe(DependencyObject target, string property, double from, double to, EasingFunctionBase ease)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromSeconds(1.4), AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease,
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        _breathe.Children.Add(animation);
    }

    private async Task LiftLater()
    {
        await Task.Delay(TimeSpan.FromSeconds(8));
        Lift();
    }

    /// <summary>Home is ready: open into it (after the splash was seen for at least 0.7 s, as a moment, not a flash).</summary>
    public async void Ready()
    {
        if (App.Services.Options.IsSnapshot) return;
        var left = TimeSpan.FromSeconds(0.7) - (DateTime.UtcNow - _shown);
        if (left > TimeSpan.Zero) await Task.Delay(left);
        Lift();
    }

    public void Lift(bool immediately = false)
    {
        if (_lifting) return;
        _lifting = true;
        if (immediately)
        {
            Gone();
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var story = new Storyboard();
        void Add(DependencyObject target, string property, double to, int ms)
        {
            var animation = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = ease };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            story.Children.Add(animation);
        }
        Add(_symbolTransform, "ScaleX", 2.6, 550);
        Add(_symbolTransform, "ScaleY", 2.6, 550);
        Add(_wordmark, "Opacity", 0, 300);
        Add(this, "Opacity", 0, 550);
        story.Completed += (_, _) => Gone();
        IsHitTestVisible = false;
        story.Begin();
    }

    private void Gone()
    {
        _breathe.Stop();
        Visibility = Visibility.Collapsed;
        Children.Clear();
    }
}
