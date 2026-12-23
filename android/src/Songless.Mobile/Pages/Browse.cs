using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

/// <summary>Shelves as the iPhone shows them (BrowsePages.swift): songs in columns of four, portraits, wide cards,
/// covers, or colored tiles for moods and genres.</summary>
public static class Shelves
{
    private static AppModel Model => AppModel.Current;

    public static Control Stacked(IReadOnlyList<(ProviderId Service, Shelf Shelf)> shelves)
    {
        var column = new Stack { Spacing = 30 };
        foreach (var (service, shelf) in shelves) column.Children.Add(View(service, shelf));
        return column;
    }

    /// <summary>A service's row name in the app's language, where it is a known one (ShelfTitles).</summary>
    public static string Localized(string title) => ShelfTitles.Localize(title, L.T, (text, name) => L.F(text, name));

    public static bool AreCategories(Shelf shelf) => shelf.Items.Count > 0 && shelf.Items.All(i => i is MediaItem.PlaylistItem { Playlist: var p } && (p.Extra.ContainsKey("moreToken") || p.Extra.ContainsKey("color")));

    public static Control View(ProviderId service, Shelf shelf)
    {
        var categories = AreCategories(shelf);
        var opens = !categories && (shelf.MoreToken is not null || shelf.Items.Count > 12) ? () => Model.Open(new ShelfPage(shelf, service)) : (Action?)null;
        var header = Parts.SectionHeader(Localized(shelf.Title), shelf.Subtitle is { } subtitle ? Localized(subtitle) : null, opens);
        Control content;
        if (categories) content = Categories(service, [.. shelf.Items.OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist)]);
        else if (shelf.Items.All(i => i is MediaItem.TrackItem)) content = Songs([.. shelf.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track)], shelf.Title);
        else if (shelf.Style == ShelfStyle.Artists || shelf.Items.All(i => i is MediaItem.ArtistItem))
        {
            var artists = shelf.Items.OfType<MediaItem.ArtistItem>().Select(a => a.Artist).ToList();
            content = Parts.Carousel(artists.Count, 120, 150, i => Parts.ArtistCircle(artists[i]));
        }
        else if (shelf.Style == ShelfStyle.Hero) content = Heroes(shelf.Items);
        else content = Parts.Carousel(shelf.Items.Count, 160, 160 + Parts.CardText, i => Parts.MediaCard(shelf.Items[i]));
        return Ui.Column(12, header, content);
    }

    /// <summary>Songs four to a column, the next column peeking in.</summary>
    public static Control Songs(IReadOnlyList<Track> tracks, string title)
    {
        var width = Shell.Current.Bounds.Width - 2 * Ui.Gutter - 24;
        var columns = (tracks.Count + 3) / 4;
        return Parts.Carousel(columns, width > 100 ? width : 320, Math.Min(4, tracks.Count) * 57, c =>
        {
            var column = new Stack();
            for (var r = 0; r < 4 && c * 4 + r < tracks.Count; r++)
            {
                var at = c * 4 + r;
                var row = Parts.SongRow(tracks[at], () => Model.Play(tracks, new PlaybackContext(PlaybackContextKind.Other, title), at), subtitle: tracks[at].ArtistLine, gutter: 0);
                row.Height = 56;
                column.Children.Add(row);
                if (r < 3 && at < tracks.Count - 1) column.Children.Add(Ui.Divider(58));
            }
            return column;
        }, spacing: 16);
    }

    private static Control Heroes(IReadOnlyList<MediaItem> items)
    {
        var width = Math.Max(260, Shell.Current.Bounds.Width - 2 * Ui.Gutter - 24);
        return Parts.Carousel(items.Count, width, 220, i =>
        {
            var item = items[i];
            var words = Ui.Column(2, Ui.Text(item.DisplayTitle, Style.Title3, Brushes.White, FontWeight.Bold, 2),
                string.IsNullOrEmpty(item.Subtitle) ? null : Ui.Text(item.Subtitle, Style.Subheadline, Look.White(0.85)));
            words.Margin = new Thickness(16, 40, 16, 16);
            var shade = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom, Child = words,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new(Colors.Transparent, 0), new(Colors.Black.Fade(0.45), 0.45), new(Colors.Black.Fade(0.7), 1) },
                },
            };
            return new Press
            {
                OnTap = () => Model.Open(item), OnHold = from => Menus.Show(from, item),
                Child = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = Ui.Layers(new ArtworkView(item.Artwork) { CornerRadius = 0 }, shade) },
            }.Named(item.DisplayTitle);
        }, spacing: 12);
    }

    // MARK: Moods and genres

    private static Control Categories(ProviderId service, IReadOnlyList<Playlist> list)
    {
        var rows = list.Count > 6 ? 2 : 1;
        return Parts.Carousel((list.Count + rows - 1) / rows, 180, rows * 84 + (rows - 1) * 12, c =>
        {
            var column = Ui.Column(12);
            for (var r = 0; r < rows && c * rows + r < list.Count; r++) column.Children.Add(Category(service, list[c * rows + r], 84));
            return column;
        }, spacing: 12);
    }

    public static Control Category(ProviderId service, Playlist category, double height)
    {
        var (top, bottom) = CategoryFill(category.Extra.GetValueOrDefault("color"), category.Title);
        var radius = height >= 100 ? 14 : 12;
        var note = Ui.Icon("music.note", height * 0.62, Look.White(0.13)).At(HorizontalAlignment.Right, VerticalAlignment.Top);
        note.RenderTransform = new TransformGroup { Children = { new RotateTransform(18), new TranslateTransform(10, -6) } };
        var title = Ui.Text(category.Title, Style.Headline, Brushes.White, lines: 2).Bottom();
        title.Margin = new Thickness(height >= 100 ? 14 : 12);
        var glow = new Border
        {
            Background = new RadialGradientBrush
            {
                Center = new RelativePoint(1, 0, RelativeUnit.Relative), GradientOrigin = new RelativePoint(1, 0, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(140, RelativeUnit.Absolute), RadiusY = new RelativeScalar(140, RelativeUnit.Absolute),
                GradientStops = { new(Colors.White.Fade(0.16), 0), new(Colors.White.Fade(0), 1) },
            },
        };
        return new Press
        {
            Height = height, Shrink = 0.96,
            OnTap = () =>
            {
                if (category.Extra.GetValueOrDefault("moreToken") is { } token)
                    Model.Open(new ShelfPage(new Shelf(category.ProviderID, category.Title, ShelfStyle.Carousel, []) { MoreToken = token }, service, top.Mix(Colors.White, 0.2)));
                else Model.Open(MediaItem.Of(category));
            },
            Child = new Border
            {
                CornerRadius = new CornerRadius(radius), ClipToBounds = true,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops = { new(top, 0), new(bottom, 1) },
                },
                Child = Ui.Layers(glow, note, title),
            },
        }.Named(category.Title);
    }

    /// <summary>The service's color, or one of the title's own, dark enough for white words.</summary>
    private static (Color Top, Color Bottom) CategoryFill(string? hex, string title)
    {
        Color color;
        if (hex is null || !Color.TryParse(hex.StartsWith('#') ? hex : "#" + hex, out color) || Luminance(color) is < 0.02 or > 0.9)
        {
            uint hash = 2166136261;
            foreach (var c in title) hash = (hash ^ c) * 16777619;
            color = HsvColor.ToRgb(hash % 360, 0.72, 0.8);
        }
        return (Darken(color, 0.24), Darken(color, 0.12));
    }

    private static double Luminance(Color c)
    {
        static double Part(byte v) => v / 255.0 <= 0.04045 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
        return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
    }

    private static Color Darken(Color color, double to)
    {
        for (var i = 0; i < 24 && Luminance(color) > to; i++) color = color.Mix(Colors.Black, 0.08);
        return color;
    }
}

/// <summary>Home: the services' shelves over the colors of the song playing.</summary>
public sealed partial class HomePage : Page
{
    protected override string Title => L.T("Home");
    protected override bool HasLargeTitle => true;
    protected override Control MakeBackdrop() => new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.85);

    protected override IEnumerable<Control> Actions()
    {
        yield return new Press
        {
            Height = 44, Shrink = 0.94, OnTap = () => Model.Open(new NewPage()),
            Child = Ui.Row(6, Ui.Icon("sparkles", 19), Ui.Text(L.T("New"), Style.Body, weight: FontWeight.Medium)).Center().Pad(14, 0, 4, 0),
        }.Named(L.T("New & Charts"));
        yield return AccountButton.Make();
    }

    private Loader<IReadOnlyList<(ProviderId, Shelf)>>? _shelves;

    protected override void Build()
    {
        Body.Children.Add(new HomeTop());
        Body.Children.Add(_shelves = Parts.Loading(() => Model.CachedAsync("home", () => Model.ShelvesAsync(ProviderCapabilities.Home)), shelves => shelves.Count == 0
            ? Parts.Unavailable(L.T("Nothing Here Yet"), "music.note.house", L.T("Play some music and Home fills up with picks for you."))
            : Shelves.Stacked(shelves).Pad(0, 10, 0, 0), Model.Cached<IReadOnlyList<(ProviderId, Shelf)>>("home")));
    }

    // Home loads anew by itself (iPhone: cameOnline) when its last try failed, or once what it shows is older than the
    // cache's 30 minutes and the page is at its top (so it doesn't jump): back online, back in the app, back on Home.
    protected override Func<Task>? Refresher => () =>
    {
        Model.Forget("home");
        return _shelves?.RefreshAsync() ?? Task.CompletedTask;
    };

    /// <summary>The Main Service the shelves were loaded for (<see cref="AppModel.MainServiceVersion"/>).</summary>
    private int _version = AppModel.Current.MainServiceVersion;

    private void Freshen()
    {
        if (_shelves is null || !IsEffectivelyVisible || Model.IsOffline) return;
        if (_version != Model.MainServiceVersion)
        {
            _version = Model.MainServiceVersion;
            _shelves.Again();
            return;
        }
        if (_shelves is not { IsLoading: false } shelves) return;
        if (shelves.Failed) shelves.Again();
        else if (Model.Cached<IReadOnlyList<(ProviderId, Shelf)>>("home") is null && Scroll.Offset.Y < 4) _ = shelves.RefreshAsync(quiet: true);
    }

    private void Later() => Avalonia.Threading.Dispatcher.UIThread.Post(Freshen, Avalonia.Threading.DispatcherPriority.Background);
    private void TabShown(AppTab tab) { if (tab == AppTab.Home) Later(); }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Model.Downloads.OnlineChanged += Later;
        Model.Returned += Later;
        Model.TabChanged += TabShown;
        Model.TabAgain += TabShown;
        Model.MainServiceChanged += Later;
        Later();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Model.Downloads.OnlineChanged -= Later;
        Model.Returned -= Later;
        Model.TabChanged -= TabShown;
        Model.TabAgain -= TabShown;
        Model.MainServiceChanged -= Later;
    }
}

public static class AccountButton
{
    public static Control Make() => Glassy.Item("person.crop.circle", _ => AppModel.Current.ShowSheet(new SettingsSheet()), L.T("Account and Settings"), 24);
}

/// <summary>New releases, charts, moods and genres.</summary>
public sealed class NewPage : Page
{
    protected override string Title => L.T("New");
    protected override double TitleAfter => 30;
    protected override Control MakeBackdrop() => new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75);

    protected override void Build()
    {
        Body.Children.Add(Ui.Text(Title, Style.LargeTitle, weight: FontWeight.Bold).Pad(Ui.Gutter, 0, Ui.Gutter, 14));
        var shelves = Parts.Loading(() => Model.CachedAsync("explore", () => Model.ShelvesAsync(ProviderCapabilities.Home | ProviderCapabilities.Search)), shelves => shelves.Count == 0
            ? Parts.Unavailable(L.T("Nothing Here Yet"), "sparkles") : Shelves.Stacked(shelves), Model.Cached<IReadOnlyList<(ProviderId, Shelf)>>("explore"));
        Body.Children.Add(shelves.While(() => Model.MainServiceChanged += shelves.Again, () => Model.MainServiceChanged -= shelves.Again));
    }
}

/// <summary>"See All": a shelf's whole page.</summary>
public sealed class ShelfPage(Shelf shelf, ProviderId service, Color? color = null) : Page
{
    protected override string Title => Shelves.Localized(shelf.Title);
    protected override double TitleAfter => 70;
    protected override Control MakeBackdrop() => color is { } c ? new ColorWash(c) : new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.6);

    protected override void Build()
    {
        Body.Children.Add(Ui.Column(8, Ui.Text(Shelves.Localized(shelf.Title), Style.LargeTitle, weight: FontWeight.Bold, lines: 3),
            Ui.Row(6, Parts.ServiceMark(service), Ui.Text(service.DisplayName(), Style.Subheadline, Look.Secondary, FontWeight.SemiBold))).Pad(Ui.Gutter, 4, Ui.Gutter, 20));
        if (shelf.MoreToken is { } token && Model.Provider(service) is { } provider)
            Body.Children.Add(Parts.Loading(() => Model.CachedAsync($"shelf:{service}:{token}", () => provider.ShelfAsync(token)), Content));
        else Body.Children.Add(Content(shelf));
    }

    private Control Content(Shelf full)
    {
        if (full.Items.Count == 0) return Parts.Unavailable(L.T("Nothing Here Yet"), "music.note");
        var tracks = full.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track).ToList();
        if (tracks.Count == full.Items.Count)
        {
            var context = new PlaybackContext(PlaybackContextKind.Other, shelf.Title);
            return Ui.Column(14, Parts.PlayButtons(new PageTint(null), () => Model.Player.CurrentContext == context, () => Model.Play(tracks, context), () => Model.Play(tracks, context, shuffled: true)),
                new Lazy(tracks.Count, i => Parts.SongRow(tracks[i], () => Model.Play(tracks, context, i), subtitle: tracks[i].ArtistLine, duration: true)) { Extent = Parts.SongRowHeight });
        }
        return new Lazy(full.Items.Count, i => Parts.MediaCard(full.Items[i])) { MinCell = 150, Below = Parts.CardText, Spacing = 16, LineSpacing = 24 }.PadX(Ui.Gutter);
    }
}
