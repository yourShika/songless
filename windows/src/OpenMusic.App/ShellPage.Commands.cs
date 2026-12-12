using OpenMusic.App.Pages;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

/// <summary>
/// The <c>songless://</c> commands for automations (sleep timer, liked songs, downloads, radio, shuffle, repeat, volume,
/// Flow, Private Session, a playlist of any service, search); <see cref="RunCommand"/> has the ones from before. The local
/// interface runs the same commands.
/// </summary>
public sealed partial class ShellPage
{
    private List<Action>? _waiting = [];

    /// <summary>Runs <paramref name="open"/> once the window has its first page: one started with Windows opens it only
    /// when it first shows, which would cover what a link or the jump list asked for.</summary>
    public void OnceOpened(Action open)
    {
        if (_waiting is { } waiting) waiting.Add(open);
        else open();
    }

    /// <summary>A command that stays in the background runs at once, whether the window was ever shown or not.</summary>
    public void HandleLinkOnceOpened(Uri link)
    {
        if (SonglessCommand.Parse(link) is { StaysInBackground: true }) HandleLink(link);
        else OnceOpened(() => HandleLink(link));
    }

    private void RunWaiting()
    {
        var waiting = _waiting;
        _waiting = null;
        foreach (var open in waiting ?? []) open();
    }

    private void RunAutomation(SonglessCommand command)
    {
        var services = App.Services;
        var player = services.Player;
        switch (command)
        {
            case SonglessCommand.Sleep { EndOfSong: true }:
                if (player.Current is null) ShowNotice(Strings.T("Nothing is playing."), InfoBarSeverity.Informational);
                else player.SetSleepTimerEndOfTrack();
                break;
            case SonglessCommand.Sleep { Minutes: var minutes }:
                // Any length, without changing the one Settings starts with.
                var length = minutes ?? services.Settings.Values.SleepTimerMinutes;
                if (length > 0) player.SetSleepTimer(length);
                else player.CancelSleepTimer();
                break;
            case SonglessCommand.PlayLiked { Shuffle: var shuffle }:
                _ = PlayLikedAsync(shuffle);
                break;
            case SonglessCommand.PlayDownloads { Shuffle: var shuffle }:
                var saved = DownloadCenter.Shared.Store.All.Select(s => s.Track).ToList();
                if (saved.Count == 0) ShowNotice(Strings.T("No Downloads"), InfoBarSeverity.Informational);
                else player.Play(saved, shuffled: shuffle, context: new PlaybackContext(PlaybackContextKind.Playlist, Strings.T("Downloads"), "downloads"));
                break;
            case SonglessCommand.Radio:
                if (player.Current is { } seed) _ = MediaMenus.StartTrackRadioAsync(seed);
                else ShowNotice(Strings.T("Nothing is playing."), InfoBarSeverity.Informational);
                break;
            case SonglessCommand.SetShuffle { On: var on }:
                // Already on (Discover too): stays as it is.
                if ((on ?? !player.Shuffle) != player.Shuffle) player.Shuffle = !player.Shuffle;
                break;
            case SonglessCommand.SetRepeat { Mode: var mode }:
                player.RepeatMode = mode ?? player.RepeatMode switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
                break;
            case SonglessCommand.SetVolume { Level: var level }:
                player.Volume = (float)level;
                break;
            case SonglessCommand.SetFlow { On: var on }:
                var flow = services.Settings.Values.Flow;
                var flowOn = on ?? !flow.Flow;
                if (flow.Flow == flowOn) break;
                flow.Flow = flowOn;
                flow.Changed?.Invoke();
                break;
            case SonglessCommand.SetPrivate { On: var on }:
                var hidden = on ?? !services.Private.IsOn;
                if (hidden == services.Private.IsOn) break;
                if (hidden) services.Private.Start(PrivateSession.Length.UntilOff);
                else services.Private.Stop();
                break;
            case SonglessCommand.PlayMix mix:
                _ = PlayMixAsync(mix);
                break;
            case SonglessCommand.Search { Query: var query }:
                Search(query);
                break;
            case SonglessCommand.PlaySearch { Query: var query }:
                _ = PlaySearchAsync(query);
                break;
        }
    }

    /// <summary>Liked Songs of every signed-in service, as its page lists them. What goes wrong is said as on that page.</summary>
    private async Task PlayLikedAsync(bool shuffle)
    {
        var player = App.Services.Player;
        var start = player.BeginStart();
        var liked = new LibraryViewModel();
        await liked.LoadSongsAsync(LibraryKind.LikedSongs);
        if (!player.IsLatestStart(start)) return;
        var tracks = liked.Songs.Select(r => r.Track).ToList();
        if (tracks.Count > 0) player.Play(tracks, shuffled: shuffle, context: new PlaybackContext(PlaybackContextKind.LikedSongs, Strings.T("Liked Songs")));
        else if (liked.Error is null && !liked.NeedsSignIn) ShowNotice(Strings.T("No Liked Songs"), InfoBarSeverity.Informational);
    }

    /// <summary>A playlist by its name: Songless playlists, then each service's own playlists, then what its Home offers
    /// ("Daily Mix 1" isn't in the library).</summary>
    private async Task PlayMixAsync(SonglessCommand.PlayMix wanted)
    {
        var services = App.Services;
        var player = services.Player;
        if (wanted.Service is null or SonglessCommand.MixService.Songless)
        {
            var mixes = services.Mixes.All;
            var index = SonglessCommand.MatchPlaylist([.. mixes.Select(m => m.Title)], wanted.Name);
            if (index >= 0)
            {
                var mix = mixes[index];
                if (mix.Tracks.Count > 0) player.Play(mix.Tracks.ToList(), shuffled: wanted.Shuffle, context: mix.Context);
                return;
            }
        }
        ProviderId? service = wanted.Service switch
        {
            SonglessCommand.MixService.YouTubeMusic => ProviderId.YouTubeMusic,
            SonglessCommand.MixService.Spotify => ProviderId.Spotify,
            SonglessCommand.MixService.SoundCloud => ProviderId.SoundCloud,
            _ => null,
        };
        if (service is { } chosen && !services.Has(chosen))
        {
            ShowNotice(Strings.F("{0} isn't set up.", chosen.DisplayName()), InfoBarSeverity.Warning);
            return;
        }
        if (wanted.Service != SonglessCommand.MixService.Songless)
        {
            var start = player.BeginStart();
            var found = await FindPlaylistAsync(wanted.Name, service);
            if (!player.IsLatestStart(start)) return;
            if (found is not null)
            {
                await MediaMenus.PlayPlaylistAsync(found, wanted.Shuffle);
                return;
            }
        }
        ShowNotice(Strings.F("No playlist or mix called “{0}”", wanted.Name), InfoBarSeverity.Warning);
    }

    private static async Task<Playlist?> FindPlaylistAsync(string name, ProviderId? service)
    {
        var playlists = new List<Playlist>();
        foreach (var library in LibraryPlaylists.Services.Where(p => service is null || p.Id == service))
        {
            try { playlists.AddRange((await LibraryPlaylists.LoadAsync(library)).Select(p => p.Playlist)); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Info($"link: no playlists from {library.Id.RawValue()}: {Log.Redact(e.Message)}"); }
        }
        if (Pick() is { } own) return own;
        // Not in the library: what Home shows (kept from the last visit when it's fresh).
        var home = new ShelvesViewModel();
        await home.LoadAsync("home");
        playlists = home.Shelves.SelectMany(s => s.Shelf.Items).OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist)
            .Where(p => service is null || p.Provider == service).ToList();
        return Pick();

        Playlist? Pick() => SonglessCommand.MatchPlaylist([.. playlists.Select(p => p.Title)], name) is >= 0 and var i ? playlists[i] : null;
    }

    /// <summary>Plays the first song a service finds for the words: the service Search asked last, else the main one.</summary>
    private async Task PlaySearchAsync(string query)
    {
        var services = App.Services;
        var start = services.Player.BeginStart();
        try
        {
            var asked = services.ProviderFor(SearchPage.LastService ?? services.Provider.Id);
            var results = await services.Cache.GetAsync($"search:{asked.Id.RawValue()}:{SearchScope.Songs}:{query}", () => asked.SearchAsync(query, SearchScope.Songs));
            if (!services.Player.IsLatestStart(start)) return;
            if (results.Tracks.FirstOrDefault(t => t.IsPlayable) is { } best) PlayLinked(best);
            else ShowNotice(Strings.F("Nothing found for “{0}”", query), InfoBarSeverity.Warning);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info($"link: search failed: {Log.Redact(e.Message)}");
            if (services.Player.IsLatestStart(start)) ShowNotice(PageViewModel.Friendly(e), InfoBarSeverity.Warning);
        }
    }
}
