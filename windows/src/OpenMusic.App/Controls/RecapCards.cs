using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

/// <summary>The cards that open the Recap of a week or a month (iOS RecapCards.swift): in Stats, and on Home at the start
/// of the next one.</summary>
internal static class RecapCards
{
    /// <summary>Its colors, still: there can be several beside the year's drifting ones.</summary>
    private static LinearGradientBrush Colors(RecapSpan span)
    {
        var palette = RecapBackdrop.Palettes[span.Kind == RecapKind.Week ? 1 : 3];
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = palette[0], Offset = 0 },
                new GradientStop { Color = palette[1], Offset = 0.5 },
                new GradientStop { Color = palette[2], Offset = 1 },
            },
        };
    }

    /// <param name="height">Stats' cards are lower than Home's.</param>
    public static Button Card(RecapSpan span, string id, double height = 112)
    {
        var week = span.Kind == RecapKind.Week;
        var year = span.Kind == RecapKind.Year;
        var grid = new Grid { Height = height, CornerRadius = new CornerRadius(14), Background = Colors(span), Padding = new Thickness(18, 0, 18, 0), ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // White text on the light greens and blues needs a shade.
        var shade = new Border { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(72, 0, 0, 0)), Margin = new Thickness(-18, 0, -18, 0) };
        Grid.SetColumnSpan(shade, 2);
        grid.Children.Add(shade);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        text.Children.Add(new TextBlock { Text = Strings.T("YOUR RECAP"), FontSize = 11, FontWeight = FontWeights.Black, CharacterSpacing = 180, Opacity = 0.9, Foreground = RecapBackdrop.White });
        text.Children.Add(new TextBlock { Text = week ? Strings.T("Your week") : year ? RecapText.Title(span) : RecapText.Month(span), FontSize = 26, FontWeight = FontWeights.Black, Foreground = RecapBackdrop.White, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = week ? RecapText.Title(span) : year ? Strings.T("Your year in music, from every service") : span.First.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), FontWeight = FontWeights.SemiBold, Opacity = 0.95, Foreground = RecapBackdrop.White, TextTrimming = TextTrimming.CharacterEllipsis });
        grid.Children.Add(text);
        var play = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = RecapBackdrop.White, VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "", FontSize = 16, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) },
        };
        Grid.SetColumn(play, 1);
        grid.Children.Add(play);
        var button = new Button
        {
            Content = grid, Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(14),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        AutomationProperties.SetName(button, Strings.F("Recap {0}", RecapText.Title(span)));
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => _ = ShellPage.Current.ShowRecapAsync(span);
        return button;
    }

    /// <summary>Home's card with the button that closes it for good.</summary>
    public static Grid Closable(RecapSpan span, Action close)
    {
        var card = Card(span, "HomeRecap", 104);
        // Room for the cross beside the play button.
        ((Grid)card.Content).Padding = new Thickness(18, 0, 64, 0);
        ((Border)((Grid)card.Content).Children[0]).Margin = new Thickness(-18, 0, -64, 0);
        var cross = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 12, Foreground = RecapBackdrop.White }, Width = 36, Height = 36, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(60, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0),
        };
        var name = Strings.T("Close");
        AutomationProperties.SetName(cross, $"{name}: {Strings.F("Recap {0}", RecapText.Title(span))}");
        AutomationProperties.SetAutomationId(cross, "HomeRecapClose");
        ToolTipService.SetToolTip(cross, name);
        cross.Click += (_, _) => close();
        return new Grid { MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left, Children = { card, cross } };
    }
}
