using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Color = Windows.UI.Color;

namespace OpenMusic.App.Pages;

/// <summary>Small pieces the code-built pages (Library, History, a Songless playlist) share.</summary>
internal static class PageParts
{
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    public static TextBlock Title(string text) => new()
    {
        Text = text,
        Style = Style("PageTitleTextStyle"),
    };

    public static TextBlock Section(string text) => new()
    {
        Text = text,
        Style = Style("SubtitleTextBlockStyle"),
        Margin = new Thickness(0, 24, 0, 10),
    };

    public static TextBlock Secondary(string text) => new()
    {
        Text = text,
        Style = Style("SecondaryBodyTextStyle"),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A mix's cover: its first four covers as a 2x2 mosaic (one cover alone when it has fewer), or the Songless
    /// mark on the brand's deep sea-green.</summary>
    public static FrameworkElement MixCover(Mix mix, double size)
    {
        var grid = new Grid { Width = size, Height = size, CornerRadius = new CornerRadius(8) };
        // win-n-data: its own photo (Edit Details) instead of the songs' covers.
        if (MixCoverImage.For(mix, size > 120 ? 600 : 320) is { } photo)
        {
            grid.Children.Add(new Image { Source = photo, Stretch = Stretch.UniformToFill });
            return grid;
        }
        var covers = mix.Covers(size > 120 ? 300 : 160);
        if (covers.Count == 0)
        {
            grid.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x20, 0x78, 0x76), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x0B, 0x13, 0x19), Offset = 1 },
                },
            };
            grid.Children.Add(new FontIcon { Glyph = "", FontSize = size * 0.32, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(230, 0x7E, 0xCE, 0xC8)) });
            return grid;
        }
        if (covers.Count < 4)
        {
            grid.Children.Add(new ArtworkView { Source = covers[0], Pixels = (int)size });
            return grid;
        }
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 4; i++)
        {
            var art = new ArtworkView { Source = covers[i], Pixels = (int)(size / 2) };
            Grid.SetRow(art, i / 2);
            Grid.SetColumn(art, i % 2);
            grid.Children.Add(art);
        }
        return grid;
    }

    /// <summary>The services a list's songs come from, as their small marks side by side.</summary>
    public static StackPanel ServiceMarks(IEnumerable<ProviderId> services, double size = 12)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var service in services)
        {
            var mark = BrandMarks.For(service, size);
            ToolTipService.SetToolTip(mark, service.DisplayName());
            row.Children.Add(mark);
        }
        return row;
    }

    /// <summary>win-n-data: a Songless playlist's line under its card: a pin when pinned, then its services' marks.</summary>
    public static StackPanel MixMarks(Mix mix, double size = 11)
    {
        var marks = ServiceMarks(mix.Services, size);
        if (App.Services.Links.IsLinked(mix.Id)) marks.Children.Insert(0, KindMark(MediaMenus.LinkedGlyph, Strings.T("Linked"), size));
        if (App.Services.Smart.IsSmart(mix.Id)) marks.Children.Insert(0, KindMark(MediaMenus.SmartGlyph, Strings.T("Smart Playlist"), size));
        if (mix.Pinned is not null) marks.Children.Insert(0, PinMark(size));
        return marks;
    }

    /// <summary>The small pin of a pinned playlist or album.</summary>
    public static FontIcon PinMark(double size) => KindMark("\uE840", Strings.T("Pinned"), size);

    private static FontIcon KindMark(string glyph, string name, double size)
    {
        var pin = new FontIcon { Glyph = glyph, FontSize = size }.Colored("TextFillColorSecondaryBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pin, name);
        ToolTipService.SetToolTip(pin, name);
        return pin;
    }

    /// <summary>A page with nothing on it yet: a heading, and what would be here.</summary>
    /// <param name="above">So that it starts 24 px under the page's introduction.</param>
    public static StackPanel EmptyState(string title, string? text, double above = 24)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, above, 0, 0), Children = { new TextBlock { Text = title, Style = Style("SubtitleTextBlockStyle"), TextWrapping = TextWrapping.Wrap } } };
        if (text is not null) panel.Children.Add(Secondary(text));
        return panel;
    }

    /// <summary>A grid of <see cref="Card"/>s: their covers stand under the heading's edge, not 8 px (a card's own room) further in.</summary>
    public static WrapGrid CardGrid(double spacing, bool justify = false) =>
        new() { ItemWidth = 188, Spacing = spacing, Justify = justify, Margin = new Thickness(-8, 0, -8, 0) };

    /// <summary>A card: artwork, then a title and a line under it. <paramref name="open"/> runs on click.</summary>
    /// <param name="twoLines">The title gets two lines, as the cards on Home have them.</param>
    public static Button Card(FrameworkElement art, string title, string subtitle, Action open, FrameworkElement? badge = null, double width = 172, bool twoLines = false)
    {
        var stack = new StackPanel { Width = width, Spacing = 2 };
        stack.Children.Add(art);
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Style = Style(twoLines ? "CardTwoLineTitleTextStyle" : "CardTitleTextStyle"),
            Margin = new Thickness(0, 8, 0, 0),
        });
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (badge is not null) line.Children.Add(badge);
        // Beside a badge the line would run past the card: it ends with … instead.
        line.Children.Add(new TextBlock { Text = subtitle, Style = Style("CardSubtitleTextStyle"), MaxWidth = badge is null ? double.PositiveInfinity : width - 20 });
        stack.Children.Add(line);
        var button = new Button
        {
            Content = stack,
            Padding = new Thickness(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, _) => open();
        return button;
    }

    /// <summary>A wide shortcut tile (Liked Songs, Albums, …): a tinted glyph and a name.</summary>
    public static Button Tile(string glyph, string title, Color tint, Action open)
    {
        var grid = new Grid { ColumnSpacing = 12, Height = 56 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(6, 0, 0, 6),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = tint, Offset = 0 },
                    new GradientStop { Color = ArtworkPalette.Mix(tint, Windows.UI.Color.FromArgb(255, 0, 0, 0), 0.45), Offset = 1 },
                },
            },
            Child = new FontIcon { Glyph = glyph, FontSize = 20, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
        };
        grid.Children.Add(icon);
        var text = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var button = new Button
        {
            Content = grid,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(6),
        }.AsCard();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, _) => open();
        return button;
    }

    public static string Songs(int count) => count == 1 ? Strings.Get("OneSong", "1 song") : Strings.Format("NSongs", "{0} songs", count);

    public static string Playlists(int count) => count == 1 ? Strings.T("1 playlist") : Strings.F("{0} playlists", count);
}

/// <summary>Lays children out in rows of equal columns that fit the width (cards, tiles).</summary>
internal sealed partial class WrapGrid : Panel
{
    public double ItemWidth { get; set; } = 188;
    public double Spacing { get; set; } = 8;
    /// <summary>Stretch items across the row (tiles) instead of keeping their width (cards).</summary>
    public bool Stretch { get; set; }
    /// <summary>Cards keep their width, but the gaps between columns grow so the rows end flush with the right edge
    /// (no ragged gap there); the last, shorter row keeps the same columns.</summary>
    public bool Justify { get; set; }
    /// <summary>Justified also with fewer items than columns: several grids under each other keep the same columns.</summary>
    public bool JustifyFew { get; set; }
    /// <summary>No item alone in the last row: four tiles stand as four, or as two and two.</summary>
    public bool Paired { get; set; }

    private int Columns(double width)
    {
        var columns = Math.Max(1, (int)((width + Spacing) / (ItemWidth + Spacing)));
        if (!Paired) return columns;
        columns = Math.Min(columns, Math.Max(1, Children.Count));
        return columns > 1 && columns < Children.Count ? columns - columns % 2 : columns;
    }

    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
    {
        var width = double.IsInfinity(available.Width) ? ItemWidth * 4 : available.Width;
        var columns = Columns(width);
        var cell = Stretch ? (width - Spacing * (columns - 1)) / columns : ItemWidth;
        double height = 0, row = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].Measure(new Windows.Foundation.Size(cell, double.PositiveInfinity));
            row = Math.Max(row, Children[i].DesiredSize.Height);
            if (i % columns == columns - 1 || i == Children.Count - 1)
            {
                height += row + (height > 0 ? Spacing : 0);
                row = 0;
            }
        }
        return new Windows.Foundation.Size(width, height);
    }

    protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size final)
    {
        var columns = Columns(final.Width);
        var cell = Stretch ? (final.Width - Spacing * (columns - 1)) / columns : ItemWidth;
        var step = Justify && !Stretch && columns > 1 && (JustifyFew || Children.Count >= columns) ? (final.Width - ItemWidth) / (columns - 1) : cell + Spacing;
        double y = 0;
        for (var start = 0; start < Children.Count; start += columns)
        {
            double row = 0;
            for (var i = start; i < Math.Min(start + columns, Children.Count); i++) row = Math.Max(row, Children[i].DesiredSize.Height);
            for (var i = start; i < Math.Min(start + columns, Children.Count); i++)
            {
                var x = (i - start) * step;
                Children[i].Arrange(new Windows.Foundation.Rect(x, y, cell, row));
            }
            y += row + Spacing;
        }
        return final;
    }
}
