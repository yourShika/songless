using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Songless.Mobile.PlayerViews;

/// <summary>How the sung line stands out (LyricsStyles.swift).</summary>
public static class LyricsStyles
{
    public static readonly (string Id, string Title, string Detail)[] All =
    [
        ("classic", "Classic", "The sung line lights up, the others dim."),
        ("glow", "Glow", "The sung line glows in the song's color."),
        ("focus", "Focus", "The sung line grows, the others blur the further away they are."),
        ("bounce", "Bounce", "Each new line springs up."),
        ("wave", "Wave", "The words of each new line rise one after another."),
    ];

    /// <summary>Lyrics Size against Medium, the size they always had (LyricsLook in LyricsStyles.swift).</summary>
    public static double Scale(string? size) => size switch { "small" => 0.82, "large" => 1.18, "huge" => 1.36, _ => 1 };

    /// <summary>The style to draw: without animations, fades and color only.</summary>
    public static string Shown(string id) => All.All(s => s.Id != id) || (Motion.Reduced && id is "bounce" or "wave") ? "classic" : id;
}

/// <summary>One synced line: white while sung, at its full size, the others dimmed, a little smaller and blurred the
/// further away they are. Only the lines whose look changes do anything.</summary>
internal sealed class LyricRow : Press
{
    private readonly string _style;
    private readonly Color _accent;
    private readonly Control _words;
    private readonly Stack _body;
    private readonly Motion _light;
    private readonly Motion? _hop, _wave;
    private readonly ScaleTransform _size;
    private readonly bool _centered;
    private readonly TranslateTransform _lift = new();
    private (double Opacity, double Size, double Glow) _from, _to;
    private double _far = 1, _glow;
    private int _where = 1;

    /// <param name="below">The line in the listener's language.</param>
    /// <param name="compact">Smaller, for the preview in Settings.</param>
    public LyricRow(string text, string? below, string style, Color accent, bool compact = false)
    {
        (Shrink, Dim) = (1, 0.7);
        (_style, _accent) = (style, accent);
        // A pause in the singing is a line of its own.
        var shown = string.IsNullOrWhiteSpace(text) ? "♪" : text;
        var look = AppModel.Current.Settings;
        _centered = look.LyricsAlign == "center";
        var size = (compact ? 20.5 : 30) * LyricsStyles.Scale(look.LyricsSize);
        _words = style == "wave" ? Wave(shown, size, _centered) : Line(shown, size, FontWeight.Bold, _centered);
        _body = new Stack { Spacing = 4, Children = { _words } };
        if (below is not null) _body.Children.Add(Line(below, size * 0.6, FontWeight.SemiBold, _centered).Do(b => b.Opacity = 0.85));
        _from = _to = LookOf(1);
        _size = new ScaleTransform(_to.Size, _to.Size);
        _body.RenderTransform = new TransformGroup { Children = { _size, _lift } };
        _body.RenderTransformOrigin = new RelativePoint(_centered ? 0.5 : 0, 0.5, RelativeUnit.Relative);
        _body.Opacity = _to.Opacity;
        _body.Margin = new Thickness(0, compact ? 7 : 13);
        Child = _body;
        this.Named(shown);
        _light = new Motion(this, v =>
        {
            double At(double a, double b) => a + (b - a) * v;
            _body.Opacity = At(_from.Opacity, _to.Opacity);
            _size.ScaleX = _size.ScaleY = At(_from.Size, _to.Size) * (_hop is { } hop ? Hopped(hop.Value) : 1);
            if (style == "glow") Glow(At(_from.Glow, _to.Glow));
        });
        if (style == "bounce")
            _hop = new Motion(this, v =>
            {
                _lift.Y = 14 * v;
                _size.ScaleX = _size.ScaleY = (_from.Size + (_to.Size - _from.Size) * _light.Value) * Hopped(v);
            });
        if (style == "wave") _wave = new Motion(this, Rise);
    }

    private static TextBlock Line(string text, double size, FontWeight weight, bool centered = false) => new()
    {
        Text = text, FontSize = size, LineHeight = size * 1.2, FontWeight = weight, LetterSpacing = Ui.Tracking(size), Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap,
        TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left,
    };

    private (double Opacity, double Size, double Glow) LookOf(int where) => where == 0 ? (1, 1, 1)
        : ((where < 0 ? 0.5 : 0.56) * (_style == "focus" ? 0.9 : 1) * _far, Motion.Reduced ? 1 : _style == "focus" ? 0.86 : 0.95, 0);

    /// <param name="where">-1 sung, 0 now, 1 to come.</param>
    /// <param name="distance">Lines away from the sung one; 0 while the listener looks around.</param>
    public void Show(int where, int distance, bool atOnce)
    {
        // Lines further off are fainter. The iPhone blurs them; a blur for each line takes phones' graphics too long.
        var far = where == 0 || distance == 0 ? 1 : _style == "focus" ? Math.Max(0.35, 0.75 - (distance - 1) * 0.15) : Math.Max(0.55, 1 - (distance - 1) * 0.15);
        if (where == _where && Math.Abs(far - _far) < 0.01 && !atOnce) return;
        _far = far;
        var before = _where;
        _where = where;
        (_from, _to) = ((_body.Opacity, _size.ScaleX, _glow), LookOf(where));
        if (atOnce)
        {
            _hop?.Set(0);
            _light.Set(1);
            _wave?.Set(where > 0 ? 0 : Risen);
            return;
        }
        _light.Set(0);
        _light.Spring(1, 0.45, 1);
        if (where == 0) _hop?.Do(h => h.Ease(1, 0.08, () => h.Spring(0, 0.4, 0.36)));
        if (_wave is null || where > 0 == before > 0) return;
        _wave.Set(where > 0 ? 0 : Risen);
        if (where == 0) { _wave.Set(0); _wave.Even(Risen, Risen); }
    }

    /// <summary>A close light and a wide one in the song's color.</summary>
    private void Glow(double strength)
    {
        _glow = strength;
        _words.Effect = strength <= 0.01 ? null : new ImmutableDropShadowEffect(0, 0, 10, _accent, 0.95 * strength);
        _body.Effect = strength > 0.01 ? new ImmutableDropShadowEffect(0, 0, 32, _accent, 0.7 * strength) : null;
    }

    /// <summary>Smaller on the way down, a little larger on the way up.</summary>
    private static double Hopped(double v) => v > 0 ? 1 - 0.07 * v : 1 - 0.2 * v;

    // MARK: Wave

    private double Risen => 0.9 + Math.Min(14, ((WrapPanel)_words).Children.Count) * 0.055;

    private static WrapPanel Wave(string text, double size, bool centered)
    {
        var panel = new WrapPanel { ItemSpacing = size * 0.26, LineSpacing = 2, ItemsAlignment = centered ? WrapPanelItemsAlignment.Center : WrapPanelItemsAlignment.Start };
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            panel.Children.Add(Line(word, size, FontWeight.Bold).Do(w => (w.Opacity, w.RenderTransform) = (0.7, new TranslateTransform(0, 7))));
        return panel;
    }

    /// <summary>Each word springs up a moment after the one before it.</summary>
    private void Rise(double seconds)
    {
        var words = ((WrapPanel)_words).Children;
        for (var i = 0; i < words.Count; i++)
        {
            var t = Math.Max(0, seconds - Math.Min(i, 14) * 0.055);
            // iOS's spring with a response of 0.45 and a damping of 0.6.
            const double swing = 2 * Math.PI / 0.45, damped = swing * 0.8;
            var v = 1 - Math.Exp(-0.6 * swing * t) * (Math.Cos(damped * t) + 0.75 * Math.Sin(damped * t));
            words[i].Opacity = 0.7 + 0.3 * Math.Clamp(v, 0, 1);
            ((TranslateTransform)words[i].RenderTransform!).Y = 7 * (1 - v);
        }
    }
}
