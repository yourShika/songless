using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Controls;
using Songless.Devices;

namespace OpenMusic.App;

/// <summary>
/// <c>songless://</c> commands (toggle, play, pause, next, previous, like, playlist?name=, open?url=; the others are in
/// ShellPage.Commands.cs; iOS <c>AppModel.handle(url:)</c>) and Spotify, YouTube and SoundCloud links (pasted into Search or sent through
/// <c>songless://open?url=</c>; iOS <c>open(link:)</c>).
/// </summary>
public sealed partial class ShellPage
{
    private static readonly HttpClient ShortLinks = new(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 8 })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    /// <summary>A <c>songless://</c> command: done here, true. False when the link is something else.</summary>
    private bool HandleCommandLink(Uri link)
    {
        if (SonglessCommand.Parse(link) is not { } command) return false;
        RunCommand(command);
        return true;
    }

    public void RunCommand(SonglessCommand command)
    {
        var player = App.Services.Player;
        Log.Info($"link: command {command.GetType().Name}");
        switch (command)
        {
            case SonglessCommand.Control { Action: var action }:
                switch (action)
                {
                    case SonglessCommand.Transport.Play: player.Resume(); break;
                    case SonglessCommand.Transport.Pause: player.Pause(); break;
                    case SonglessCommand.Transport.Toggle: player.TogglePlayPause(); break;
                    case SonglessCommand.Transport.Next: player.Next(); break;
                    case SonglessCommand.Transport.Previous: player.Previous(); break;
                }
                break;
            case SonglessCommand.Like:
                var vm = App.Services.PlayerViewModel;
                if (player.Current is not null && !vm.IsLiked) _ = vm.ToggleLike();
                break;
            case SonglessCommand.PlayPlaylist { Name: var name, Shuffle: var shuffle }:
                var mixes = App.Services.Mixes.All;
                var index = SonglessCommand.MatchPlaylist([.. mixes.Select(m => m.Title)], name);
                if (index < 0)
                {
                    ShowNotice(Strings.F("No Songless playlist called “{0}”", name), InfoBarSeverity.Warning);
                    break;
                }
                var mix = mixes[index];
                if (mix.Tracks.Count > 0) player.Play(mix.Tracks.ToList(), shuffled: shuffle, context: mix.Context);
                break;
            case SonglessCommand.Open { Link: var target, Play: var play, Words: var words }:
                OpenLink(target, play: play, words: words);
                break;
            default:
                RunMore(command);
                break;
        }
    }

    /// <summary>Opens what a Spotify, YouTube or SoundCloud link points at: plays a song, opens an album, playlist or
    /// artist. A short link is followed first.</summary>
    /// <param name="bringUp">The window may be hidden or behind others: a page brings it up, a song doesn't.</param>
    /// <param name="play">Plays an album or a playlist instead of opening it.</param>
    /// <param name="words">With <paramref name="play"/>: the best match for these plays when the link's service can't
    /// (nobody is signed in there, the song isn't available).</param>
    public async void OpenLink(ServiceLink link, bool bringUp = false, bool play = false, string words = "")
    {
        if (play && words.Length > 0 && !ServiceSets.Browse(ProviderCapabilities.Search).Any(p => p.Id == link.Provider))
        {
            _ = PlaySearchAsync(words);
            return;
        }
        // Whatever the link is, it plays once it's loaded, unless something else was started meanwhile. A linked song
        // plays, too, and a short link may lead to one: it counts as the choice from the click on.
        var player = App.Services.Player;
        var starts = play || link is ServiceLink.Item { What: ServiceLink.Kind.Track } or ServiceLink.SoundCloudPage or ServiceLink.Short;
        var start = starts ? player.BeginStart() : 0;
        bool Plays() => !starts || player.IsLatestStart(start);
        var hint = starts ? MediaMenus.LoadingHint(start) : null;
        void Show(Action open)
        {
            if (bringUp) _window.BringToFront();
            OnceOpened(open);
        }
        try
        {
            if (link is ServiceLink.Short { Url: var url })
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, url);
                using var response = await ShortLinks.SendAsync(request);
                if (response.RequestMessage?.RequestUri is not { } final || ServiceLink.Parse(final) is not { } parsed || parsed == link)
                {
                    // Something else was chosen meanwhile: the failed link isn't worth a word.
                    if (Plays()) ShowNotice(Strings.T("This link doesn't lead to music Songless can open."), InfoBarSeverity.Warning);
                    return;
                }
                link = parsed;
            }
            var services = App.Services;
            if (!services.Has(link.Provider))
            {
                ShowNotice(Strings.F("{0} isn't set up.", link.Provider.DisplayName()), InfoBarSeverity.Warning);
                return;
            }
            var provider = services.ProviderFor(link.Provider);
            switch (link)
            {
                case ServiceLink.Item { What: ServiceLink.Kind.Track, Id: var id }:
                    var linked = await provider.TrackAsync(id);
                    if (Plays()) PlayLinked(linked);
                    break;
                case ServiceLink.Item { What: ServiceLink.Kind.Album, Service: var s, Id: var id } when play:
                    // Kept where Play looks for it, under the id the link has.
                    var album = (await services.Cache.GetAsync($"album:{AppServices.PageId(s, id)}", () => provider.KeptAlbumAsync(id))).Album;
                    if (Plays()) MediaMenus.Play(MediaItem.Of(album with { ProviderID = id }));
                    break;
                case ServiceLink.Item { What: ServiceLink.Kind.Playlist, Service: var s, Id: var id } when play:
                    if (Plays()) MediaMenus.Play(MediaItem.Of(new Playlist { ProviderID = id, Provider = s, Title = "" }));
                    break;
                case ServiceLink.Item { What: ServiceLink.Kind.Album, Service: var s, Id: var id }:
                    Show(() => Navigate("album", AppServices.PageId(s, id)));
                    break;
                case ServiceLink.Item { What: ServiceLink.Kind.Playlist, Service: var s, Id: var id }:
                    Show(() => Navigate("playlist", AppServices.PageId(s, id)));
                    break;
                case ServiceLink.Item { What: ServiceLink.Kind.Artist, Service: var s, Id: var id }:
                    Show(() => Navigate("artist", AppServices.PageId(s, id)));
                    break;
                case ServiceLink.SoundCloudPage { Url: var page }:
                    if (services.SoundCloud is not { } soundcloud)
                    {
                        ShowNotice(Strings.T("This link doesn't lead to music Songless can open."), InfoBarSeverity.Warning);
                        return;
                    }
                    var item = await soundcloud.ResolveLinkAsync(page);
                    if (item is MediaItem.TrackItem { Track: var track })
                    {
                        if (Plays()) PlayLinked(track);
                    }
                    else if (!play) Show(() => Open(item));
                    else if (!Plays()) break;
                    else if (MediaMenus.CanPlay(item)) MediaMenus.Play(item);
                    else Show(() => Open(item));
                    break;
            }
        }
        catch (Exception e)
        {
            if (!Plays()) return;
            if (play && words.Length > 0)
            {
                _ = PlaySearchAsync(words);
                return;
            }
            Log.Info($"link: couldn't open a {link.Provider.RawValue()} link: {Log.Redact(e.Message)}");
            ShowNotice(e is ProviderException { Kind: ProviderErrorKind.NotFound } ? Strings.T("This link doesn't lead to music Songless can open.") : e.Message,
                InfoBarSeverity.Warning);
        }
        finally
        {
            hint?.Cancel();
        }
    }

    /// <summary>The song a link leads to; null: it leads to something else. A short link is followed first.</summary>
    internal async Task<Track?> SongOfAsync(ServiceLink link)
    {
        if (link is ServiceLink.Short { Url: var url })
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await ShortLinks.SendAsync(request);
            if (response.RequestMessage?.RequestUri is not { } final || ServiceLink.Parse(final) is not { } parsed || parsed is ServiceLink.Short) return null;
            link = parsed;
        }
        var services = App.Services;
        return link switch
        {
            _ when !services.Has(link.Provider) => null,
            ServiceLink.Item { What: ServiceLink.Kind.Track, Id: var id } => await services.ProviderFor(link.Provider).TrackAsync(id),
            ServiceLink.SoundCloudPage { Url: var page } when services.SoundCloud is { } soundcloud => (await soundcloud.ResolveLinkAsync(page) as MediaItem.TrackItem)?.Track,
            _ => null,
        };
    }

    private void PlayLinked(Track track)
    {
        App.Services.Player.Play(track);
        ShowNotice(Strings.F("Playing {0}", track.DisplayTitle), InfoBarSeverity.Informational);
    }

    /// <summary>Search: a pasted Spotify, YouTube or SoundCloud link opens what it points at (iOS SearchPage). True when
    /// the text was one.</summary>
    /// <summary>Self-test: as if <paramref name="text"/> was pasted into Search.</summary>
    internal bool PasteIntoSearch(string text) => OpenPastedLink(SearchBox, text);

    private bool OpenPastedLink(AutoSuggestBox box, string text)
    {
        if (!(text.Contains('/') || text.StartsWith("spotify:", StringComparison.Ordinal)) || ServiceLink.Find(text) is not { } link) return false;
        box.Text = "";
        box.IsSuggestionListOpen = false;
        OpenLink(link);
        return true;
    }
}
