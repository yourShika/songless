using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

/// <summary>
/// Radio: the stations played lately (kept on this PC), and stations to start from the songs, artists and mixes on Home
/// and New, of the services that are shown (Main Service). A song station is its service's "radio" for that song; an
/// artist's is its own radio playlist.
/// </summary>
public sealed partial class RadioPage : Page
{
    private int _version = -1;
    /// <summary>The services the stations are from.</summary>
    private string _accounts = "";

    public RadioPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        Controls.ListHelpers.AttachContextMenu(Stations, item => item is CardItem card ? MediaMenus.For(card.Item) : null);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var services = App.Services;
        var recent = services.Settings.Values.Stations.Select(Station).ToList();
        Recent.ItemsSource = recent;
        RecentHeader.Visibility = Recent.Visibility = recent.Count > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        var asked = ServiceSets.Suggesting(ProviderCapabilities.Home | ProviderCapabilities.Radio);
        var accounts = ServiceSets.Accounts(asked);
        if (_version == services.SessionVersion && _accounts == accounts && Stations.ItemsSource is not null) return;
        (_version, _accounts) = (services.SessionVersion, accounts);
        if (services.Mock is { } mock)
        {
            Stations.ItemsSource = mock.Catalog.Artists.Select(a => new CardItem(MediaItem.Of(a with { Name = a.Name }), Strings.T("Artist Station"))).ToList();
            return;
        }
        Loading.IsActive = true;
        try
        {
            var items = await HomeAsync(asked);
            if (_accounts != accounts) return; // the page was opened again for other services
            var cards = new List<CardItem>();
            var seen = new HashSet<string>();
            foreach (var item in items.OfType<MediaItem.ArtistItem>().Take(8))
                if (seen.Add(item.Id)) cards.Add(new CardItem(item, Strings.T("Artist Station")));
            foreach (var item in items.OfType<MediaItem.TrackItem>().Take(16))
                if (seen.Add(item.Id)) cards.Add(new CardItem(item, $"{Strings.T("Song Station")} · {item.Track.ArtistLine}"));
            // SoundCloud has no radio for a playlist: its number would be taken for a song's.
            foreach (var item in items.OfType<MediaItem.PlaylistItem>().Where(p => p.Provider != ProviderId.SoundCloud && p.Playlist.Extra.GetValueOrDefault("moreToken") is null).Take(8))
                if (seen.Add(item.Id)) cards.Add(new CardItem(item, Strings.T("Mix Station")));
            Stations.ItemsSource = cards;
        }
        catch (Exception ex)
        {
            if (_accounts != accounts) return;
            _version = -1; // the stations of the services before may still be there: asked again at the next visit
            ShellPage.Current.ShowPageError(Strings.T("Couldn't load stations"), PageViewModel.Friendly(ex), Strings.T("Try Again"), () => { ShellPage.Current.Reload(); return Task.CompletedTask; });
        }
        finally
        {
            if (_accounts == accounts) Loading.IsActive = false;
        }
    }

    /// <summary>What is on Home, one service after another: as it was shown last, else asked for now. A service that doesn't
    /// answer is left out.</summary>
    private static async Task<List<MediaItem>> HomeAsync(IReadOnlyList<IMusicProvider> asked)
    {
        if (ShelvesViewModel.KnownHome is { } home) return [.. home.SelectMany(s => s.Shelf.Items)];
        var asks = asked.Select(p => App.Services.Cache.GetAsync($"shelves:radio:{ServiceSets.Accounts([p])}", () => p.HomeAsync())).ToList();
        var items = new List<MediaItem>();
        Exception? failure = null;
        foreach (var ask in asks)
        {
            try { items.AddRange((await ask).SelectMany(s => s.Items)); }
            catch (Exception e)
            {
                failure ??= e;
                Log.Info($"radio: a service's Home didn't load: {Log.Redact(e.Message)}");
            }
        }
        return items.Count == 0 && failure is not null ? throw failure : items;
    }

    /// <summary>The service a station played before is from; the older ones were all from the first one.</summary>
    private static ProviderId ServiceOf(AppSettings.RecentStation s) => ProviderIdExtensions.Parse(s.Provider ?? "") ?? App.Services.Provider.Id;

    private static CardItem Station(AppSettings.RecentStation s)
    {
        Uri? art = s.Artwork is { } a && Uri.TryCreate(a, UriKind.Absolute, out var u) ? u : null;
        var playlist = new Playlist { ProviderID = s.Seed, Provider = ServiceOf(s), Title = s.Kind == "track" ? OpenMusic.Core.Support.TitleNoise.Display(s.Name) : s.Name, Artwork = Artwork.FromUrl(art) };
        var card = new CardItem(MediaItem.Of(playlist), s.Kind switch { "track" => Strings.T("Song Station") + (s.Detail is { } d ? " · " + d : ""), "artist" => Strings.T("Artist Station"), _ => Strings.T("Mix Station") })
        {
            Station = s,
        };
        return card;
    }

    private async void Stations_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not CardItem card) return;
        if (card.Station is { } recent)
        {
            if (recent.Kind == "track")
            {
                // With its artist: Spotify's stations are made of that.
                var track = new Track { ProviderID = recent.Seed, Provider = ServiceOf(recent), Title = recent.Name, Artists = recent.Detail is { Length: > 0 } by ? [new ArtistRef(null, by)] : [] };
                await MediaMenus.StartTrackRadioAsync(track);
            }
            else await MediaMenus.StartSeedRadioAsync(recent.Seed, recent.Name, card.Artwork, recent.Kind, ServiceOf(recent));
            return;
        }
        switch (card.Item)
        {
            case MediaItem.TrackItem t: await MediaMenus.StartTrackRadioAsync(t.Track); break;
            case MediaItem.ArtistItem a when App.Services.Mock is not null:
                await App.Services.Player.PlayRadioAsync($"radio-{a.Artist.ProviderID}", a.Artist.Provider, a.Artist.Name);
                break;
            case MediaItem.ArtistItem a: await MediaMenus.StartArtistRadioAsync(a.Artist); break;
            case MediaItem.PlaylistItem p: await MediaMenus.StartSeedRadioAsync(p.Playlist.ProviderID, p.Playlist.Title, card.Artwork, provider: p.Playlist.Provider); break;
        }
    }
}
