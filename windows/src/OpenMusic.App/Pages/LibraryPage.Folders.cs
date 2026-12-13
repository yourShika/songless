using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>The playlists in Library: the pinned ones, the folders (they open and close), then the rest. Without folders all
/// of them in one grid.</summary>
public sealed partial class LibraryPage
{
    private readonly StackPanel _places = new();

    /// <summary>The services' playlists loaded so far, and the cards made, with what they show (<see cref="ListedPlaylist.Looks"/>):
    /// filling again keeps a card while that is the same, so covers don't blink.</summary>
    private List<MediaItem.PlaylistItem> _listed = [];
    private readonly Dictionary<string, (object Looks, Button Card)> _cards = new(StringComparer.Ordinal);

    private void WatchFolders(bool on)
    {
        App.Services.Folders.Changed -= PlacesChanged;
        App.Services.Smart.Changed -= PlacesChanged;
        App.Services.Links.Changed -= PlacesChanged;
        PlaylistPlaces.OpenChanged -= Fill;
        if (!on) return;
        App.Services.Folders.Changed += PlacesChanged;
        App.Services.Smart.Changed += PlacesChanged;
        App.Services.Links.Changed += PlacesChanged;
        PlaylistPlaces.OpenChanged += Fill;
    }

    private bool _placesWaiting;

    private void PlacesChanged()
    {
        if (_placesWaiting) return;
        _placesWaiting = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _placesWaiting = false;
            _cards.Clear(); // a pin more or less
            Fill();
        });
    }

    private void Fill()
    {
        var offset = _scroller.VerticalOffset;
        _places.MinHeight = _places.ActualHeight;
        foreach (var old in _places.Children) if (old is WrapGrid grid) grid.Children.Clear();
        _places.Children.Clear();
        var shelf = PlaylistPlaces.Arrange(_listed);
        var several = shelf.Folders.Count > 0;
        if (!several) Grid([.. shelf.Pinned, .. shelf.Rest], "");
        else
        {
            if (shelf.Pinned.Count > 0) Grid(shelf.Pinned, "");
            foreach (var (folder, playlists) in shelf.Folders)
            {
                var open = PlaylistPlaces.IsOpen(folder.Id);
                _places.Children.Add(Heading(folder, playlists.Count, open));
                if (open && playlists.Count > 0) Grid(playlists, $"in:{folder.Id}|");
                else if (open) _places.Children.Add(Empty());
            }
            if (shelf.Rest.Count > 0)
            {
                var rest = Grid(shelf.Rest, "");
                rest.Margin = new Thickness(-8, 12, -8, 0);
            }
        }
        _places.MinHeight = 0;
        if (offset > 0) ScrollTo(offset);

        WrapGrid Grid(IReadOnlyList<ListedPlaylist> playlists, string where)
        {
            var grid = CardGrid(4, justify: true);
            grid.JustifyFew = several;
            foreach (var playlist in playlists)
            {
                var key = where + playlist.Tag;
                // A pinned playlist is shown before its service answered; then it is another one to look at.
                var looks = playlist.Looks;
                var card = _cards.TryGetValue(key, out var made) && made.Looks.Equals(looks) ? made.Card : null;
                if (card is null)
                {
                    _cards[key] = (looks, card = CardFor(playlist));
                    var folder = where.Length > 0 ? where["in:".Length..^1] : null;
                    PlaylistDrag.Source(card, () => (playlist, null));
                    PlaylistDrag.Accept(card, () => (folder, playlist));
                }
                if (card.Parent is null) grid.Children.Add(card);
            }
            _places.Children.Add(grid);
            return grid;
        }

        static TextBlock Empty()
        {
            var text = Secondary(Strings.T("Nothing here yet. Right-click a playlist and choose Move to Folder, or drag one onto the folder."));
            text.Margin = new Thickness(44, 4, 0, 12);
            return text;
        }
    }

    private static Button CardFor(ListedPlaylist listed)
    {
        Button card;
        if (listed.Mix is { } mix)
        {
            card = Card(MixCover(mix, 172), mix.Title, Songs(mix.Tracks.Count), () => ShellPage.Current.Navigate("mix", mix.Id.ToString()), MixMarks(mix));
            card.ContextFlyout = MediaMenus.ForMix(mix);
            return card;
        }
        var item = listed.Item!;
        var art = new Controls.ArtworkView { Source = item.Artwork?.Url(300), Pixels = 172, Width = 172, Height = 172, CornerRadius = new CornerRadius(8) };
        var owner = item is MediaItem.PlaylistItem p ? p.Playlist.Owner : null;
        FrameworkElement mark = BrandMarks.For(item.Provider, 11);
        if (PlaylistPlaces.IsPinned(listed.Ref)) mark = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { PinMark(11), mark } };
        // A pinned album says that it is one, and whose when that is known.
        var about = item is MediaItem.AlbumItem { Album: var album } ? string.Join(" · ", new[] { Strings.T("Album"), album.ArtistLine }.Where(s => s.Length > 0)) : owner;
        card = Card(art, item.Title, about ?? item.Provider.DisplayName(), () => ShellPage.Current.Open(item), mark);
        card.ContextFlyout = MediaMenus.For(item, listed.InLibrary);
        return card;
    }

    /// <summary>A folder's line: opens and closes it, takes playlists dropped on it, and has its menu at the end.</summary>
    private static Grid Heading(PlaylistFolder folder, int count, bool open)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4), ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock { Text = folder.Name, Style = Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var songs = Secondary(Playlists(count));
        songs.VerticalAlignment = VerticalAlignment.Center;
        songs.TextWrapping = TextWrapping.NoWrap;
        var line = new Grid { ColumnSpacing = 12 };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        FrameworkElement[] parts = [new FontIcon { Glyph = open ? "\uE70D" : "\uE76C", FontSize = 12 },
            new FontIcon { Glyph = open ? MediaMenus.OpenFolderGlyph : MediaMenus.FolderGlyph, FontSize = 16 }, name, songs];
        for (var i = 0; i < parts.Length; i++)
        {
            Microsoft.UI.Xaml.Controls.Grid.SetColumn(parts[i], i);
            line.Children.Add(parts[i]);
        }
        var toggle = new Button
        {
            Content = line, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 44,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), ContextFlyout = MediaMenus.ForFolder(folder.Id),
        };
        AutomationProperties.SetName(toggle, $"{folder.Name}, {Strings.T("Folder")}, {songs.Text}, {Strings.T(open ? "Expanded" : "Collapsed")}");
        AutomationProperties.SetAutomationId(toggle, "LibraryFolder-" + folder.Id);
        toggle.Click += (_, _) => PlaylistPlaces.SetOpen(folder.Id, !open);
        PlaylistDrag.Source(toggle, () => (null, folder));
        PlaylistDrag.Accept(toggle, () => (folder.Id, null));
        row.Children.Add(toggle);
        var more = new Button
        {
            Content = new FontIcon { Glyph = "\uE712", FontSize = 14 }, Width = 40, Height = 40, Padding = new Thickness(0), Flyout = MediaMenus.ForFolder(folder.Id),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(more, Strings.F("More for {0}", folder.Name));
        ToolTipService.SetToolTip(more, Strings.T("More"));
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(more, 1);
        row.Children.Add(more);
        return row;
    }

    private static Button IconButton(string glyph, string name, string id, Action run)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Height = 32, VerticalAlignment = VerticalAlignment.Stretch };
        AutomationProperties.SetName(button, Strings.T(name));
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, Strings.T(name));
        button.Click += (_, _) => run();
        return button;
    }
}
