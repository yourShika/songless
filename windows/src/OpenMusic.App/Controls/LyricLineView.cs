using System.ComponentModel;
using System.Numerics;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

/// <summary>
/// One synced lyric line in the chosen Lyrics Style (iOS <c>LyricRow</c>, Settings › Appearance › Lyrics Style): the sung
/// line lights up and the others dim (Classic), it glows in the song's color (Glow), grows while the others blur the
/// further away they are (Focus), springs up (Bounce), or its words rise one after another (Wave). Distant lines blur a
/// little in every style. Everything moves on the compositor: opacity, scale and lift are the element's own animated
/// properties, the glow and the blur are drop shadows of the text's own shape (no Win2D).
/// </summary>
public sealed partial class LyricLineView : Grid
{
    private enum Emphasis { Upcoming, Active, Sung }

    private readonly Border _effects = new() { IsHitTestVisible = false };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap };
    /// <summary>Hides the sharp text while its blurred shape shows. The text's own opacity stays 1: its alpha mask (the
    /// blur's shape) carries the element's own opacity, and a fully hidden element isn't drawn at all.</summary>
    private readonly Border _textHost = new();
    private FlowPanel? _words;
    /// <summary>The line in the listener's language, under it; made with the first one.</summary>
    private TextBlock? _below;
    private string _kind = "pane";
    private LyricRow? _row;
    private string _shown = "";
    private int _index = -1;
    private Emphasis? _emphasis;
    private double _blur;
    private bool _hover;
    private bool _risen;
    private bool _subscribed;
    private string _style = "classic";
    private double[] _base = [20, 28];
    /// <summary>White on the song's colors (full screen, the preview); else the theme's text color.</summary>
    private Brush? _ink;

    private Compositor? _compositor;
    private SpriteVisual? _spriteA, _spriteB;
    private DropShadow? _shadowA, _shadowB;
    /// <summary>What shows of the line now, or will once the change is through: the sharp text, and its two shadows.</summary>
    private (float Text, float A, float B) _layers = (1, 0, 0);
    private const double LayerChange = 450;

    /// <summary>For the Settings preview: the style and color to show, not the setting's and the song's.</summary>
    internal string? StyleOverride { get; set; }
    internal Windows.UI.Color? AccentOverride { get; set; }

    public LyricLineView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(_effects);
        _textHost.Child = _text;
        Children.Add(_textHost);
        OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(400) };
        ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(400) };
        TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(220) };
        Kind = "pane";
        DataContextChanged += (_, args) => Bind(args.NewValue as LyricRow);
        Loaded += (_, _) => Subscribe(true);
        Unloaded += (_, _) => Subscribe(false);
        _text.SizeChanged += (_, _) => SyncEffects();
        // The blurred shape has its own ink: while the music rests no next line would bring the other theme's.
        _text.ActualThemeChanged += (_, _) => ApplyEffects(animate: false);
        SizeChanged += (_, _) => UpdateCenter();
    }

    /// <summary>pane (the side pane), large (Now Playing), huge (full screen) or preview (Settings).</summary>
    public string Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            var (size, height, padding) = value switch
            {
                "large" => (30.0, 40.0, 10.0),
                "huge" => (42.0, 54.0, 14.0),
                "preview" => (19.0, 26.0, 7.0),
                _ => (20.0, 28.0, 6.0),
            };
            _base = [size, height];
            _text.FontWeight = value == "pane" ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Bold;
            _ink = value is "huge" or "preview" ? new SolidColorBrush(Microsoft.UI.Colors.White) : null;
            if (_ink is not null) _text.Foreground = _ink;
            Padding = new Thickness(0, padding, 0, padding);
            ApplyLook();
        }
    }

    /// <summary>What sings the line: this PC's song, or another device's.</summary>
    private ILyricsSource Player { get; set; } = App.Services.PlayerViewModel;

#if DEBUG
    /// <summary>It shows as the sung line.</summary>
    internal bool IsLit => _emphasis == Emphasis.Active;
    internal string DebugState => $"{_index} {_style} {_emphasis} blur {_blur:0.0} line {Opacity:0.00} text {_textHost.Opacity:0.00} a {_spriteA?.Opacity:0.00}/{_shadowA?.BlurRadius:0.0} {_spriteA?.Size} b {_spriteB?.Opacity:0.00}";
#endif

    private string StyleNow => StyleOverride ?? Karaoke.Style;

    private Windows.UI.Color Accent => AccentOverride ?? Player.Palette.Accent;

    private void Subscribe(bool on)
    {
        if (on == _subscribed || StyleOverride is not null) return;
        _subscribed = on;
        if (on)
        {
            if (_row is not null) _row.PropertyChanged += OnRowChanged;
            ShowBelow();
            Player.LyricIndexChanged += OnIndexChanged;
            Player.PaletteChanged += OnPalette;
            Update(Player.CurrentLyricIndex, animate: false);
        }
        else
        {
            if (_row is not null) _row.PropertyChanged -= OnRowChanged;
            Player.LyricIndexChanged -= OnIndexChanged;
            Player.PaletteChanged -= OnPalette;
        }
    }

    private void OnIndexChanged(int index) => Update(index, animate: true);

    private void OnPalette(ArtworkPalette palette)
    {
        if (_shadowA is not null && _emphasis == Emphasis.Active && _style == "glow") ApplyEffects();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LyricRow.Below)) ShowBelow();
    }

    private void ShowBelow()
    {
        if (_row?.Below is not { } text)
        {
            if (_below is not null) _below.Visibility = Visibility.Collapsed;
            return;
        }
        if (_below is null)
        {
            _below = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = 0.85, Margin = new Thickness(0, 3, 0, 0) };
            SetRow(_below, 1);
            Children.Add(_below);
        }
        if (_ink is not null) _below.Foreground = _ink;
        _below.Text = text;
        _below.Visibility = Visibility.Visible;
        ApplyLook();
    }

    private void Bind(LyricRow? row)
    {
        if (_subscribed && _row is not null) _row.PropertyChanged -= OnRowChanged;
        _row = row;
        if (row is null) return;
        if (_subscribed) row.PropertyChanged += OnRowChanged;
        if ((row.Source ?? App.Services.PlayerViewModel) is var source && !ReferenceEquals(source, Player))
        {
            var listening = _subscribed;
            Subscribe(false);
            Player = source;
            Subscribe(listening);
        }
        _hover = false;
        _emphasis = null;
        SetText(row.Text, row.Index);
        ShowBelow();
        Update(Player.CurrentLyricIndex, animate: false);
    }

    /// <summary>The Settings preview: its own text and place.</summary>
    internal void SetPreview(string text, int index)
    {
        _row = null;
        SetText(text, index);
    }

    private void SetText(string text, int index)
    {
        _index = index;
        _style = StyleNow;
        _shown = text.Length == 0 ? "♪" : text;
        if (_style == "wave")
        {
            _text.Visibility = Visibility.Collapsed;
            if (_words is null)
            {
                _words = new FlowPanel();
                Children.Add(_words);
            }
            _words.Visibility = Visibility.Visible;
            _words.Children.Clear();
            foreach (var word in _shown.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var block = new TextBlock { Text = word, FontWeight = _text.FontWeight };
                if (_ink is not null) block.Foreground = _ink;
                _words.Children.Add(block);
            }
            _risen = true;
        }
        else
        {
            _text.Visibility = Visibility.Visible;
            if (_words is not null) _words.Visibility = Visibility.Collapsed;
            _text.Text = _shown;
        }
        ApplyLook();
    }

    /// <summary>Puts the line in its place for the sung line <paramref name="active"/> (−1: none yet).</summary>
    internal void Update(int active, bool animate)
    {
        if (_index < 0) return;
        _style = StyleNow;
        // Lyrics without times show plainly.
        var plain = _row is { Line.Time: null };
        var emphasis = plain || active < 0 ? Emphasis.Upcoming : _index == active ? Emphasis.Active : _index < active ? Emphasis.Sung : Emphasis.Upcoming;
        var distance = Math.Abs(_index - Math.Max(0, active));
        _blur = plain ? 0 : Blur(distance, _style);
        var became = _emphasis is { } before && before != Emphasis.Active && emphasis == Emphasis.Active;
        _emphasis = emphasis;
        ApplyState();
        ApplyEffects(animate);
        if (_style == "wave") Rise(emphasis != Emphasis.Upcoming, animate && Motion.Enabled);
        if (_style == "bounce" && became && animate && Motion.Enabled) Hop();
    }

    /// <summary>No blur on the sung line and its neighbours, then a little more per line; Focus blurs more, from the
    /// neighbours on (iOS <c>LyricRow.blur</c>, in points).</summary>
    internal static double Blur(int distance, string style)
    {
        if (style == "focus") return distance == 0 ? 0 : Math.Min(6, 1.2 + (distance - 1) * 1.4);
        return distance <= 1 ? 0 : Math.Min(2.4, (distance - 1) * 0.8);
    }

    private double LineOpacity => _hover ? 1 : _emphasis switch
    {
        Emphasis.Active => 1,
        Emphasis.Sung => _style == "focus" ? 0.5 : 0.56,
        _ => _style == "focus" ? 0.6 : 0.66,
    };

    private bool Centered => App.Services.Settings.Values.LyricsAlign == "center" && _kind != "preview";

    private void ApplyState()
    {
        Opacity = LineOpacity;
        var focusScale = _style == "focus" && _emphasis != Emphasis.Active && Motion.Allowed ? 0.86f : 1f;
        var scale = _hover && Centered ? 1.03f : _hover ? 1f : focusScale;
        Scale = new Vector3(scale, scale, 1);
        Translation = _hover && !Centered ? new Vector3(8, 0, 0) : Vector3.Zero;
    }

    private void UpdateCenter() =>
        CenterPoint = new Vector3(Centered ? (float)ActualWidth / 2 : 0, (float)ActualHeight / 2, 0);

    /// <summary>Hovering a line (a click jumps there): it lights up and leans in a little, eased.</summary>
    internal void SetHover(bool on)
    {
        _hover = on;
        UpdateCenter();
        ApplyState();
        ApplyEffects();
    }

    /// <summary>The template's own size, scaled by Settings › Lyrics Size, and the chosen alignment.</summary>
    internal void ApplyLook()
    {
        var values = App.Services.Settings.Values;
        var scale = _kind == "preview" ? 1.0 : values.LyricsSize switch { "small" => 0.82, "large" => 1.2, "huge" => 1.45, _ => 1.0 };
        _text.FontSize = _base[0] * scale;
        _text.LineHeight = _base[1] * scale;
        var center = Centered;
        _text.TextAlignment = center ? TextAlignment.Center : TextAlignment.Left;
        _text.HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        if (_below is not null)
        {
            _below.FontSize = Math.Max(13, _text.FontSize * 0.62);
            _below.TextAlignment = _text.TextAlignment;
            _below.HorizontalAlignment = _text.HorizontalAlignment;
        }
        if (_words is not null)
        {
            _words.Centered = center;
            _words.HorizontalAlignment = center ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            _words.Spacing = _text.FontSize * 0.26;
            _words.LineSpacing = Math.Max(0, _text.LineHeight - _text.FontSize * 1.33);
            foreach (var word in _words.Children.OfType<TextBlock>()) word.FontSize = _text.FontSize;
        }
        UpdateCenter();
    }

    // MARK: Glow and blur

    private void EnsureEffects()
    {
        if (_compositor is not null) return;
        _compositor = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
        var container = _compositor.CreateContainerVisual();
        (_spriteA, _shadowA) = Shadowed(_compositor);
        (_spriteB, _shadowB) = Shadowed(_compositor);
        container.Children.InsertAtTop(_spriteB);
        container.Children.InsertAtTop(_spriteA);
        ElementCompositionPreview.SetElementChildVisual(_effects, container);
        SyncEffects();
    }

    private static (SpriteVisual, DropShadow) Shadowed(Compositor compositor)
    {
        var sprite = compositor.CreateSpriteVisual();
        var shadow = compositor.CreateDropShadow();
        shadow.Offset = Vector3.Zero;
        shadow.SourcePolicy = CompositionDropShadowSourcePolicy.Default;
        sprite.Shadow = shadow;
        sprite.Opacity = 0;
        return (sprite, shadow);
    }

    /// <summary>The shadows follow the text's shape, size and place.</summary>
    private void SyncEffects()
    {
        if (_spriteA is null || _spriteB is null || _shadowA is null || _shadowB is null) return;
        if (_text.ActualWidth <= 0) return;
        var mask = _text.GetAlphaMask();
        _shadowA.Mask = mask;
        _shadowB.Mask = mask;
        var offset = _text.ActualOffset + _textHost.ActualOffset - _effects.ActualOffset;
        var size = new Vector2((float)_text.ActualWidth, (float)_text.ActualHeight);
        _spriteA.Size = _spriteB.Size = size;
        _spriteA.Offset = _spriteB.Offset = offset;
    }

    private void ApplyEffects(bool animate = true)
    {
        // Wave's words have no single shape to shade.
        var glow = _style == "glow" && _emphasis == Emphasis.Active && !_hover && _style != "wave";
        var blur = _blur > 0 && !_hover && _style != "wave";
        if (!glow && !blur && _compositor is null) return;
        EnsureEffects();
        animate &= Motion.Enabled;
        if (glow)
        {
            var accent = Accent;
            _shadowA!.Color = Windows.UI.Color.FromArgb(0xF2, accent.R, accent.G, accent.B);
            _shadowA.BlurRadius = 7;
            _shadowB!.Color = Windows.UI.Color.FromArgb(0xB3, accent.R, accent.G, accent.B);
            _shadowB.BlurRadius = 22;
            ShowLayers(1, 1, 1, animate);
        }
        else if (blur)
        {
            // The text itself steps back and its blurred shape shows instead.
            var ink = (_ink as SolidColorBrush)?.Color ?? (_text.ActualTheme == ElementTheme.Light ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);
            _shadowA!.Color = ink;
            _shadowA.StopAnimation("BlurRadius");
            if (animate && _layers.A > 0)
            {
                var soften = _compositor!.CreateScalarKeyFrameAnimation();
                soften.InsertKeyFrame(1, (float)(_blur * 2));
                soften.Duration = TimeSpan.FromMilliseconds(LayerChange);
                _shadowA.StartAnimation("BlurRadius", soften);
            }
            else _shadowA.BlurRadius = (float)(_blur * 2);
            ShowLayers(0.01f, 1, 0, animate);
        }
        else
        {
            ShowLayers(1, 0, 0, animate);
        }
    }

    /// <summary>Sharp text and blurred shape take turns, and the line stays as bright as it is throughout: what goes
    /// fades by just as much as what comes adds. (Faded evenly, the line all but vanished halfway.)</summary>
    private void ShowLayers(float text, float a, float b, bool animate)
    {
        var before = _layers;
        _layers = (text, a, b);
        Fade(ElementCompositionPreview.GetElementVisual(_textHost), before.Text, text);
        Fade(_spriteA!, before.A, a);
        Fade(_spriteB!, before.B, b);

        void Fade(Visual layer, float from, float to)
        {
            if (from == to && animate) return;
            layer.StopAnimation("Opacity");
            layer.Opacity = to;
            if (!animate) return;
            var linear = _compositor!.CreateLinearEasingFunction();
            var fade = _compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, from);
            for (var i = 1; i < 8; i++)
            {
                // Two layers of a line at 0.6 cover 1 - (1 - 0.6 x)(1 - 0.6 y), which stays 0.6.
                var comes = i / 8f;
                fade.InsertKeyFrame(comes, to > from ? Math.Max(from, comes) : Math.Max(to, (1 - 0.4f / (1 - 0.6f * comes)) / 0.6f), linear);
            }
            fade.InsertKeyFrame(1, to, linear);
            fade.Duration = TimeSpan.FromMilliseconds(LayerChange);
            layer.StartAnimation("Opacity", fade);
        }
    }

    // MARK: Bounce and Wave

    /// <summary>Bounce: a quick dip and spring up when the line becomes the sung one.</summary>
    private void Hop()
    {
        var c = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
        var easeIn = c.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0), new Vector2(1, 1));
        var snappy = c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.9f), new Vector2(0.3f, 1.2f));
        var bouncy = c.CreateCubicBezierEasingFunction(new Vector2(0.34f, 1.56f), new Vector2(0.64f, 1));
        var scale = c.CreateVector3KeyFrameAnimation();
        scale.Target = "Scale";
        scale.InsertKeyFrame(0, Vector3.One);
        scale.InsertKeyFrame(0.11f, new Vector3(0.93f, 0.93f, 1), easeIn);
        scale.InsertKeyFrame(0.43f, new Vector3(1.06f, 1.06f, 1), snappy);
        scale.InsertKeyFrame(1, Vector3.One, bouncy);
        scale.Duration = TimeSpan.FromMilliseconds(700);
        var lift = c.CreateVector3KeyFrameAnimation();
        lift.Target = "Translation";
        lift.InsertKeyFrame(0, Vector3.Zero);
        lift.InsertKeyFrame(0.11f, new Vector3(0, 14, 0), easeIn);
        lift.InsertKeyFrame(0.43f, new Vector3(0, -5, 0), snappy);
        lift.InsertKeyFrame(1, Vector3.Zero, bouncy);
        lift.Duration = TimeSpan.FromMilliseconds(700);
        StartAnimation(scale);
        StartAnimation(lift);
    }

    /// <summary>Wave: the words rise one after another when the line becomes the sung one, and sit a little low and dim
    /// before.</summary>
    private void Rise(bool risen, bool animate)
    {
        if (_words is null || risen == _risen) return;
        _risen = risen;
        var words = _words.Children.OfType<TextBlock>().ToList();
        if (!risen || !animate)
        {
            foreach (var word in words)
            {
                word.Translation = risen ? Vector3.Zero : new Vector3(0, 7, 0);
                word.Opacity = risen ? 1 : 0.7;
            }
            return;
        }
        var c = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
        var spring = c.CreateCubicBezierEasingFunction(new Vector2(0.34f, 1.56f), new Vector2(0.64f, 1));
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            word.Translation = Vector3.Zero;
            word.Opacity = 1;
            var delay = TimeSpan.FromMilliseconds(Math.Min(i, 14) * 55);
            var move = c.CreateVector3KeyFrameAnimation();
            move.Target = "Translation";
            move.InsertKeyFrame(0, new Vector3(0, 7, 0));
            move.InsertKeyFrame(1, Vector3.Zero, spring);
            move.Duration = TimeSpan.FromMilliseconds(450);
            move.DelayTime = delay;
            move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.Target = "Opacity";
            fade.InsertKeyFrame(0, 0.7f);
            fade.InsertKeyFrame(1, 1);
            fade.Duration = TimeSpan.FromMilliseconds(450);
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            word.StartAnimation(move);
            word.StartAnimation(fade);
        }
    }
}
