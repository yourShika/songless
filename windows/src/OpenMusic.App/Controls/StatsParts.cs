using System.Globalization;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Color = Windows.UI.Color;

namespace OpenMusic.App.Controls;

/// <summary>Pieces Stats and the Recap both draw (iOS StatsPage.swift: ServiceBars, HourChart, listenerKind).</summary>
internal static class StatsParts
{
    public static Brush ServiceBrush(ProviderId service) => service == ProviderId.Local ? Appearance.ThemeBrush("TextFillColorTertiaryBrush") : (Brush)Application.Current.Resources[service switch
    {
        ProviderId.Spotify => "SpotifyBrandBrush",
        ProviderId.SoundCloud => "SoundCloudBrandBrush",
        _ => "YouTubeMusicBrandBrush",
    }];

    /// <summary>Minutes per service as bars in the service's own color, growing one after another.</summary>
    public static StackPanel ServiceBars(IReadOnlyList<(ProviderId Service, int Minutes)> services, Brush? secondary = null, double delay = 0)
    {
        var panel = new StackPanel { Spacing = 14 };
        var most = Math.Max(1, services.Select(s => s.Minutes).DefaultIfEmpty(1).Max());
        var total = Math.Max(1, services.Sum(s => s.Minutes));
        for (var i = 0; i < services.Count; i++)
        {
            var (service, minutes) = services[i];
            var row = new StackPanel { Spacing = 6 };
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            name.Children.Add(BrandMarks.For(service, 14));
            name.Children.Add(new TextBlock { Text = service.DisplayName(), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(name);
            var share = (int)Math.Round((double)minutes / total * 100);
            var value = new TextBlock { Text = $"{Strings.F("{0} min", Strings.Count(minutes))} · {share} %", VerticalAlignment = VerticalAlignment.Center };
            if (secondary is not null) value.Foreground = secondary;
            else value.Style = Ui.Style("SecondaryBodyTextStyle");
            Grid.SetColumn(value, 1);
            head.Children.Add(value);
            row.Children.Add(head);
            // The bar: its share of the most-played service's width, at least a stub.
            var track = new Grid { Height = 12 };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(minutes, most * 0.02), GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, most - minutes), GridUnitType.Star) });
            var fill = new Border { CornerRadius = new CornerRadius(6), Background = ServiceBrush(service) };
            track.Children.Add(Motion.Grow(fill, vertical: false, delay + i * 0.15, 1.1));
            row.Children.Add(track);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{service.DisplayName()}: {value.Text}");
            panel.Children.Add(row);
        }
        return panel;
    }

    /// <summary>Plays per hour of the day, the bars rising one after another; the busiest hour in full color.</summary>
    public static FrameworkElement HourChart(IReadOnlyList<int> hours, Color color, double height, Brush? labels = null, double delay = 0)
    {
        var most = Math.Max(1, hours.DefaultIfEmpty(0).Max());
        var outer = new Grid { RowSpacing = 4 };
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var bars = new Grid { ColumnSpacing = 3 };
        for (var h = 0; h < 24; h++)
        {
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            var column = new Grid();
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(most - hours[h], GridUnitType.Star) });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(hours[h], most * 0.015), GridUnitType.Star) });
            var bar = new Border
            {
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(color) { Opacity = hours[h] == most ? 1 : 0.55 },
            };
            Grid.SetRow(bar, 1);
            column.Children.Add(Motion.Grow(bar, vertical: true, delay + h * 0.03, 0.8));
            Grid.SetColumn(column, h);
            bars.Children.Add(column);
        }
        outer.Children.Add(bars);
        var axis = new Grid();
        string[] marks = ["0", "6", "12", "18", "24"];
        foreach (var _ in marks) axis.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < marks.Length; i++)
        {
            var text = new TextBlock
            {
                Text = marks[i], FontSize = 11,
                HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : i == marks.Length - 1 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
            };
            if (labels is not null) text.Foreground = labels;
            else text.Style = Ui.Style("OpenMusicSecondaryCaptionStyle"); // its color follows the window's theme
            Grid.SetColumn(text, i);
            axis.Children.Add(text);
        }
        Grid.SetRow(axis, 1);
        outer.Children.Add(axis);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(outer, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return outer;
    }

    /// <summary>"Night Owl: most of your music plays late at night." and friends.</summary>
    public static string KindSentence(ListenerKind kind) => kind switch
    {
        ListenerKind.EarlyBird => Strings.T("Early Bird: most of your music plays in the morning."),
        ListenerKind.Daytime => Strings.T("Daytime Listener: your music keeps you company through the day."),
        ListenerKind.Evening => Strings.T("Evening Listener: your music comes on after the day is done."),
        ListenerKind.NightOwl => Strings.T("Night Owl: most of your music plays late at night."),
        _ => "",
    };

    /// <summary>The sentence under the title: without the name it starts with.</summary>
    public static string KindDetail(ListenerKind kind) => KindSentence(kind) is var text && text.IndexOf(": ", StringComparison.Ordinal) is > 0 and var at ? RecapText.Capital(text[(at + 2)..]) : text;

    /// <summary>Makes a Songless playlist of the top songs, all of them.</summary>
    /// <param name="opening">Before the notice's Show opens it.</param>
    public static void SaveTopSongs(ListeningStats stats, string title, Action? opening = null)
    {
        var songs = stats.TopSongs.Select(s => s.Track).ToList();
        if (songs.Any(ImportedSong.IsNameOnly))
        {
            // Songs an import only names are looked up first, on a page of its own (not under the Recap).
            opening?.Invoke();
            _ = PlaylistTransfer.ReviewNamesAsync(title, songs);
            return;
        }
        var mix = App.Services.Mixes.Create(title, songs);
        ShellPage.Current.ShowNotice(Strings.F("Saved as {0}", mix.Title), InfoBarSeverity.Success, Strings.T("Show"), () =>
        {
            opening?.Invoke();
            ShellPage.Current.Navigate("mix", mix.Id.ToString());
        });
    }

    public static string KindTitle(ListenerKind kind) => kind switch
    {
        ListenerKind.EarlyBird => Strings.T("Early Bird"),
        ListenerKind.Daytime => Strings.T("Daytime Listener"),
        ListenerKind.Evening => Strings.T("Evening Listener"),
        _ => Strings.T("Night Owl"),
    };

    /// <summary>The hour as the language writes it ("21:00", "9 PM").</summary>
    public static string HourText(int hour) =>
        DateTime.Today.AddHours(hour).ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "H:mm" : "h tt", CultureInfo.CurrentCulture);

    /// <summary>Recap › Play Your Top Songs and the Stats list play in this context.</summary>
    public static PlaybackContext Context(string title, string id) => new(PlaybackContextKind.Other, title, id);
}
