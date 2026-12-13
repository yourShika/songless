using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenMusic.App.Services;

namespace OpenMusic.App;

/// <summary>Styles and colors for UI built in code (Styles/Theme.xaml). A style's ThemeResource setters follow the
/// element's theme, which a brush read from Application.Current.Resources doesn't: that one is Windows' theme, not the one
/// chosen in Settings. Where there is no style, <see cref="Painted"/>.</summary>
public static class Ui
{
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    /// <summary>Puts theme brushes on an element, now and whenever its theme changes.</summary>
    public static T Painted<T>(this T element, Action<T, Func<string, Brush>> paint) where T : FrameworkElement
    {
        paint(element, Appearance.ThemeBrush);
        // Its own theme is only known in the window (the transition editor is dark in a light window).
        void Again() => paint(element, key => Appearance.ThemeBrush(key, element.ActualTheme));
        element.Loaded += (_, _) => Again();
        element.ActualThemeChanged += (_, _) => Again();
        return element;
    }

    /// <summary>A card's ground and its fine line, which is what shows a card on the light page.</summary>
    public static Border AsCard(this Border card)
    {
        card.BorderThickness = new Thickness(1);
        return card.Painted((c, brush) => (c.Background, c.BorderBrush) = (brush("CardBackgroundFillColorDefaultBrush"), brush("CardStrokeColorDefaultBrush")));
    }

    /// <inheritdoc cref="AsCard(Border)"/>
    public static Button AsCard(this Button card)
    {
        card.BorderThickness = new Thickness(1);
        return card.Painted((c, brush) => (c.Background, c.BorderBrush) = (brush("CardBackgroundFillColorDefaultBrush"), brush("CardStrokeColorDefaultBrush")));
    }

    public static T Colored<T>(this T icon, string key) where T : IconElement => icon.Painted((i, brush) => i.Foreground = brush(key));
}
