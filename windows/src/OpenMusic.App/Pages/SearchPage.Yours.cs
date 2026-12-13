using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Pages;

// win-n-data: Search › Your Music (iOS YourMusicSearch.swift): the query in what is already yours (Songless playlists
// and their songs, liked songs, saved playlists, albums and artists of each signed-in service, everything played)
// instead of a service's catalog. A chip of its own at the end of the scopes.
public sealed partial class SearchPage
{
    public const string YoursTag = "Yours";

    /// <summary>The scope chosen last ("Yours" keeps Your Music for the next search).</summary>
    internal static string? LastScope { get; set; }

    private bool IsYours => Scopes.SelectedItem?.Tag as string == YoursTag;

    /// <summary>Your Music's playlists, albums and artists, above its songs.</summary>
    private readonly StackPanel _yoursTop = new();

    private void AddYoursScope()
    {
        var item = new SelectorBarItem { Text = Strings.T("Your Music"), Tag = YoursTag, Icon = new FontIcon { Glyph = "" } };
        AutomationProperties.SetAutomationId(item, "SearchScope-Yours");
        Scopes.Items.Add(item);
        PageBody.Children.Insert(PageBody.Children.IndexOf(TopRow), _yoursTop);
        if (LastScope == YoursTag)
        {
            _loading = true;
            item.IsSelected = true;
            _loading = false;
        }
    }

    private int _yoursRun;

    private async Task LoadYours()
    {
        var run = ++_yoursRun;
        LastScope = YoursTag;
        _services.Visibility = Visibility.Collapsed;
        Heading.Text = Strings.F("Results for “{0}”", _query);
        TopPanel.Visibility = Visibility.Collapsed;
        ShelfHost.Children.Clear();
        _yoursTop.Children.Clear();
        Empty.Visibility = Visibility.Collapsed;
        var services = App.Services;
        var saved = new List<MediaItem>();
        foreach (var provider in services.Providers.Where(p => p.IsSignedIn && p.Capabilities.HasFlag(ProviderCapabilities.Library)))
        {
            foreach (var kind in new[] { LibraryKind.LikedSongs, LibraryKind.Playlists, LibraryKind.Albums, LibraryKind.Artists })
            {
                try
                {
                    var page = await services.Cache.GetAsync($"yours:{provider.Id.RawValue()}:{kind}", () => provider.LibraryAsync(kind, null));
                    saved.AddRange(page.Items);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.Info($"your music: {provider.Id} {kind} unavailable: {e.Message}");
                    YouTubePageCheck.TellIf(e);
                }
                catch (OperationCanceledException) { return; }
            }
        }
        if (run != _yoursRun || !IsYours) return;
        var results = YourMusicResults.Search(_query, services.Mixes.Sorted, services.PlayLog.Plays, services.Player.RecentlyPlayed, saved);
        Songs.Context = new PlaybackContext(PlaybackContextKind.Search, _query);
        Songs.Rows = results.Tracks.Select((t, i) => new TrackRow(t, i)).ToList();
        SongsPanel.Visibility = results.Tracks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        TopRow.Visibility = SongsPanel.Visibility;
        if (results.Mixes.Count > 0 || results.Items.Count > 0)
        {
            var section = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
            section.Children.Add(PageParts.Section(Strings.T("Playlists, Albums and Artists")));
            var cards = new WrapGrid { ItemWidth = 188, Spacing = 0, Justify = true };
            foreach (var mix in results.Mixes)
            {
                var m = mix;
                var card = PageParts.Card(PageParts.MixCover(m, 172), m.Title, PageParts.Songs(m.Tracks.Count),
                    () => ShellPage.Current.Navigate("mix", m.Id.ToString()), PageParts.MixMarks(m));
                card.ContextFlyout = MediaMenus.ForMix(m);
                cards.Children.Add(card);
            }
            foreach (var item in results.Items.Select(i => new CardItem(i)))
            {
                var c = item;
                var art = new ArtworkView { Width = 172, Height = 172, Source = c.Artwork, Pixels = 344, CornerRadius = new CornerRadius(c.IsArtist ? 86 : 8) };
                var card = PageParts.Card(art, c.Title, c.Subtitle, () => ShellPage.Current.Open(c.Item), BrandMarks.For(c.Item.Provider, 11));
                card.ContextFlyout = MediaMenus.For(c.Item);
                cards.Children.Add(card);
            }
            section.Children.Add(cards);
            // Songless playlists and saved things first, above the songs.
            _yoursTop.Children.Add(section);
        }
        if (results.IsEmpty)
        {
            Empty.Text = Strings.F("Nothing of Yours Matches “{0}”", _query);
            Empty.Visibility = Visibility.Visible;
            if (_lyricsHits.Visibility == Visibility.Collapsed) ShelfHost.Children.Add(new TextBlock
            {
                Text = Strings.T("Your Music looks through your playlists, downloads, liked songs and everything you played."),
                Style = PageParts.Style("SecondaryBodyTextStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 40, 0, -32),
            });
        }
        Layout(ActualWidth);
        await LoadLyricsHitsAsync(50);
    }

    /// <summary>Back from Your Music to a scope: the services and the original order return.</summary>
    private void LeaveYours()
    {
        LastScope = null;
        _yoursRun++;
        _services.Visibility = Visibility.Visible;
        Empty.Text = Strings.T("No results");
        _yoursTop.Children.Clear();
    }
}
