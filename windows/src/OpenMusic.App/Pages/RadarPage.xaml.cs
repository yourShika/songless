using System.Globalization;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Release Radar: new albums and singles of the artists the listener hears and follows (iOS
/// <c>ReleaseRadarPage</c>).</summary>
public sealed partial class RadarPage : Page
{
    private readonly StackPanel _list = new();

    public RadarPage()
    {
        InitializeComponent();
        var content = new StackPanel { Padding = new Thickness(36, 20, 36, 24) };
        content.Children.Add(Title(T("Release Radar")));
        content.Children.Add(Secondary(T("New albums and singles of the artists you hear and follow. Songless looks once a day, a few artists at a time.")));
        content.Children.Add(_list);
        Content = new ScrollViewer { Content = content };
        AutomationProperties.SetAutomationId(_list, "RadarPage");
        Loaded += (_, _) => App.Services.Suggestions.RadarChanged += Draw;
        Unloaded += (_, _) => App.Services.Suggestions.RadarChanged -= Draw;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Draw();

    private void Draw()
    {
        _list.Children.Clear();
        var releases = App.Services.Suggestions.Releases;
        if (releases.Count == 0)
        {
            _list.Children.Add(EmptyState(T("Nothing New Yet"), App.Services.Settings.Values.ReleaseRadar
                ? T("From now on, what your artists bring out shows up here. The first look at every artist takes a few days.")
                : T("Release Radar is switched off in Settings › Suggestions.")));
            return;
        }
        foreach (var (title, from, to) in new[] { (T("This Week"), 0, 7), (T("This Month"), 8, 31), (T("Earlier"), 32, int.MaxValue) })
        {
            var some = releases.Where(r => DaysAgo(r) is var days && days >= from && days <= to).ToList();
            if (some.Count == 0) continue;
            _list.Children.Add(Section(title));
            var grid = CardGrid(12);
            foreach (var release in some) grid.Children.Add(Card(release));
            _list.Children.Add(grid);
        }
    }

    private static int DaysAgo(ReleaseRadar.Release release) =>
        DateOnly.TryParse(release.Day, CultureInfo.InvariantCulture, out var day) ? DateOnly.FromDateTime(DateTime.Now).DayNumber - day.DayNumber : 0;

    private static Button Card(ReleaseRadar.Release release)
    {
        var item = release.Item;
        var art = new ArtworkView { Source = item.Artwork?.Url(360), Pixels = 172, Width = 172, Height = 172, CornerRadius = new CornerRadius(8) };
        var card = PageParts.Card(art, item.DisplayTitle, Line(release), () => ShellPage.Current.Open(item),
            BrandMarks.For(item.Provider, 12), twoLines: true);
        ToolTipService.SetToolTip(card, $"{item.DisplayTitle}\n{Line(release)}");
        AutomationProperties.SetName(card, $"{item.DisplayTitle}, {Line(release)}");
        card.ContextFlyout = MediaMenus.For(item);
        return card;
    }

    /// <summary>"14 Mar · Single · Queen": the day first, which a long name would push out of the card.</summary>
    internal static string Line(ReleaseRadar.Release release)
    {
        var kind = release.Item is Core.MediaItem.AlbumItem { Album.Kind: not Core.AlbumKind.Album and var k } ? ViewModels.Format.AlbumKind(k) : null;
        var day = DateTime.TryParse(release.Day, CultureInfo.InvariantCulture, out var date) ? Core.Support.RegionFormats.ShortDay(date) : null;
        return string.Join(" · ", new[] { day, kind, release.Artist }.Where(s => s is not null));
    }
}
