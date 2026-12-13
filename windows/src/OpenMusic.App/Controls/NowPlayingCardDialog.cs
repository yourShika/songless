using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// Share as Picture (iOS <c>NowPlayingCardSheet</c>, NowPlayingCard.swift): a card with the song's cover, title, artist
/// and colors, upright for stories or square, to copy, save as a PNG or hand to Windows' Share.
/// </summary>
internal static class NowPlayingCardDialog
{
    public enum Look { Colors, Dark, Light }

    /// <summary>The picture's width in pixels, the size the networks use.</summary>
    public const int PictureWidth = 1080;

    public static async Task ShowAsync(Track track)
    {
        var palette = await ArtworkPalette.LoadAsync(track.Artwork?.Url(64)) ?? ArtworkPalette.Songless;
        var story = true;
        var look = Look.Colors;
        // The card keeps its own size and is only shown smaller, so the picture doesn't depend on the window. The picture is
        // made from a second one that nobody sees: Windows draws text at the size it is shown, so the small one's is blurred.
        var host = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(host, "PictureCard");
        AutomationProperties.SetName(host, F("Picture of {0}", track.DisplayTitle));
        var full = new Canvas { Width = 0, Height = 0, IsHitTestVisible = false, Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 0, 0) } };
        void Draw()
        {
            host.Child = Card(track, palette, story, look);
            full.Children.Clear();
            full.Children.Add(Card(track, palette, story, look, spoken: false));
        }

        var options = new Grid { ColumnSpacing = 16, RowSpacing = 4 };
        options.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        options.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Row(options, T("Format"), "PictureFormat", [(T("Story"), "PictureStory", () => story = true), (T("Square"), "PictureSquare", () => story = false)], Draw);
        Row(options, T("Background"), "PictureBackground",
            [(T("Song Colors"), "PictureColors", () => look = Look.Colors), (T("Dark"), "PictureDark", () => look = Look.Dark), (T("Light"), "PictureLight", () => look = Look.Light)], Draw);

        var status = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        var actions = LyricsShareDialog.Actions(() => LyricsShareDialog.PngAsync((FrameworkElement)full.Children[0], PictureWidth), status, "Picture",
            track.DisplayTitle, string.IsNullOrEmpty(track.ArtistLine) ? track.DisplayTitle : $"{track.ArtistLine} – {track.DisplayTitle}", "Songless.png");

        // Room for the title, the choices and the buttons whatever the window's height; a dialog is never taller than 756.
        var height = (App.MainWindow?.Shell.ActualHeight ?? 800) - 400;
        host.Height = Math.Clamp(height, 220, 400);
        var layout = new StackPanel { Spacing = 14, Width = 400 };
        options.Children.Add(full);
        layout.Children.Add(options);
        layout.Children.Add(host);
        layout.Children.Add(actions);
        layout.Children.Add(status);
        Draw();

        var dialog = new ContentDialog
        {
            Title = T("Share as Picture"),
            Content = layout,
            CloseButtonText = T("Done"),
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "PictureDialog");
        await Dialogs.ShowAsync(dialog);
    }

    private static void Row(Grid grid, string label, string group, (string Text, string Id, Action Pick)[] choices, Action changed)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(title, row);
        grid.Children.Add(title);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var (text, id, pick) in choices)
        {
            var button = new RadioButton { Content = text, GroupName = group, MinWidth = 0, IsChecked = buttons.Children.Count == 0 };
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetName(button, $"{label}: {text}");
            button.Checked += (_, _) =>
            {
                pick();
                changed();
            };
            buttons.Children.Add(button);
        }
        Grid.SetRow(buttons, row);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
    }

    /// <summary>The card: 1080 × 1920 or 1080 × 1080, three times the sizes of the iPhone's <c>NowPlayingCard</c> (which draws
    /// its picture at 3×). Laid out at full size: Windows would only enlarge the text of a smaller card.</summary>
    public static FrameworkElement Card(Track track, ArtworkPalette palette, bool story, Look look, bool spoken = true)
    {
        var ink = new SolidColorBrush(look == Look.Light ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);
        var root = new Grid { Width = PictureWidth, Height = story ? 1920 : PictureWidth };
        root.Children.Add(new Border { Background = Background(palette, look) });
        if (look == Look.Colors)
        {
            var shade = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
            shade.GradientStops.Add(new GradientStop { Color = ArtworkPalette.WithAlpha(Microsoft.UI.Colors.Black, 0.1), Offset = 0 });
            shade.GradientStops.Add(new GradientStop { Color = ArtworkPalette.WithAlpha(Microsoft.UI.Colors.Black, 0.5), Offset = 1 });
            root.Children.Add(new Border { Background = shade });
        }

        var side = story ? 864 : 624;
        var art = new Grid { Width = side, Height = side, CornerRadius = new CornerRadius(48), Background = new SolidColorBrush(ArtworkPalette.WithAlpha(ink.Color, 0.1)) };
        art.Children.Add(new FontIcon { Glyph = "\uE8D6", FontSize = side * 0.3, Foreground = ink, Opacity = 0.6 });
        if (track.Artwork?.Url(900) is { } cover) art.Children.Add(new ArtworkView { Source = cover, Pixels = side });

        var titles = new StackPanel { Spacing = story ? 24 : 9 };
        titles.Children.Add(Line(track.DisplayTitle, story ? 90 : 66, FontWeights.Bold, 1, story ? 3 : 1, ink));
        titles.Children.Add(Line(track.ArtistLine, story ? 60 : 48, FontWeights.SemiBold, 0.75, story ? 2 : 1, ink));

        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Center };
        brand.Children.Add(new FontIcon { Glyph = "\uE8D6", FontSize = 39, Foreground = ink, FontWeight = FontWeights.Bold });
        brand.Children.Add(new TextBlock { Text = "Songless", FontSize = 39, FontWeight = FontWeights.Bold, Foreground = ink });

        var main = new StackPanel { Spacing = story ? 84 : 42, VerticalAlignment = VerticalAlignment.Center };
        main.Children.Add(art);
        main.Children.Add(titles);
        var content = new Grid { Padding = new Thickness(84, story ? 120 : 60, 84, story ? 120 : 60) };
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(brand, 1);
        content.Children.Add(main);
        content.Children.Add(brand);
        root.Children.Add(content);
        if (!spoken)
            foreach (var text in titles.Children.Concat(brand.Children)) AutomationProperties.SetAccessibilityView(text, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return root;
    }

    private static TextBlock Line(string text, double size, Windows.UI.Text.FontWeight weight, double opacity, int lines, Brush ink) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight,
        FontFamily = new FontFamily("Segoe UI Variable Display"),
        Foreground = ink,
        Opacity = opacity,
        MaxLines = lines,
        TextAlignment = TextAlignment.Center,
        TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        // The same picture whatever Windows' text size is.
        IsTextScaleFactorEnabled = false,
    };

    private static Brush Background(ArtworkPalette palette, Look look)
    {
        if (look == Look.Dark) return new SolidColorBrush(Color.FromArgb(255, 15, 15, 15));
        if (look == Look.Light) return new SolidColorBrush(Color.FromArgb(255, 245, 245, 245));
        var colors = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        colors.GradientStops.Add(new GradientStop { Color = palette.Colors[0], Offset = 0 });
        colors.GradientStops.Add(new GradientStop { Color = palette.Colors[4], Offset = 0.5 });
        colors.GradientStops.Add(new GradientStop { Color = palette.Colors[8], Offset = 1 });
        return colors;
    }
}
