using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

/// <summary>The <c>songless://</c> commands that play something or set a switch (iOS <c>AppModel+Commands.swift</c>):
/// sleep, liked, downloads, radio, shuffle, repeat, flow, private, mix, search, play?q=. Each says what it did.</summary>
public sealed partial class ShellPage
{
    private static void Say(string text) => Current.ShowNotice(text, InfoBarSeverity.Informational);

    /// <summary>A command that couldn't be done; from the tray with the window hidden, the tray icon says it.</summary>
    private static void Warn(string text)
    {
        App.MainWindow?.TellFromTray(text);
        Current.ShowNotice(text, InfoBarSeverity.Warning);
    }

    private void RunMore(SonglessCommand command)
    {
        var player = App.Services.Player;
        switch (command)
        {
            case SonglessCommand.Sleep sleep: RunSleep(sleep); break;
            case SonglessCommand.Liked { Shuffle: var shuffle }:
                _ = PlayLoadedAsync(LibraryViewModel.LikedSongsAsync, shuffle, new PlaybackContext(PlaybackContextKind.LikedSongs, Strings.T("Liked Songs")),
                    Strings.T("No Liked Songs"));
                break;
            case SonglessCommand.Downloads { Shuffle: var shuffle }:
                var saved = DownloadCenter.Shared.Store.All.Select(s => s.Track).ToList();
                if (saved.Count == 0) Warn(Strings.T("No Downloads"));
                else player.Play(saved, shuffled: shuffle, context: new PlaybackContext(PlaybackContextKind.Playlist, Strings.T("Downloads"), "downloads"));
                break;
            case SonglessCommand.YourMix { Shuffle: var shuffle }:
                if (!App.Services.Suggestions.PlayMix(shuffle)) Warn(Strings.T("There is no mix for today yet"));
                break;
            case SonglessCommand.Continue:
                if (!App.Services.Suggestions.ContinueNewest()) Warn(Strings.T("Nothing to continue yet"));
                break;
            case SonglessCommand.Radio:
                if (player.Current is { } seed) _ = MediaMenus.StartTrackRadioAsync(seed);
                else Warn(Strings.T("Nothing is playing"));
                break;
            case SonglessCommand.SetShuffle { To: var to }:
                player.ShuffleMode = to switch
                {
                    SonglessCommand.ShuffleTo.On => ShuffleMode.On,
                    SonglessCommand.ShuffleTo.Off => ShuffleMode.Off,
                    SonglessCommand.ShuffleTo.Discover => ShuffleMode.Discover,
                    _ => player.ShuffleMode == ShuffleMode.Off ? ShuffleMode.On : ShuffleMode.Off,
                };
                Say(Strings.T(player.ShuffleMode switch { ShuffleMode.On => "Shuffle On",
                    ShuffleMode.Discover => player.DiscoverRests ? "Shuffle & Discover: rests while the playlist repeats" : "Shuffle & Discover", _ => "Shuffle Off" }));
                break;
            case SonglessCommand.SetRepeat { To: var to }:
                player.RepeatMode = to switch
                {
                    SonglessCommand.RepeatTo.Off => RepeatMode.Off,
                    SonglessCommand.RepeatTo.All => RepeatMode.All,
                    SonglessCommand.RepeatTo.One => RepeatMode.One,
                    _ => player.RepeatMode switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off },
                };
                Say(Strings.T(player.RepeatMode switch { RepeatMode.All => "Repeat All", RepeatMode.One => "Repeat One", _ => "Repeat Off" }));
                break;
            case SonglessCommand.Flow { To: var to }:
                var flow = App.Services.Flow;
                flow.Flow = Wanted(to, flow.Flow);
                flow.Changed?.Invoke();
                Say(Strings.T(flow.Flow ? "Flow On" : "Flow Off"));
                break;
            case SonglessCommand.Private { To: var to, Hours: var hours }:
                var session = App.Services.Private;
                if (!Wanted(to, session.IsOn)) session.Stop();
                else if (hours is { } length) session.StartUntil(DateTimeOffset.UtcNow.AddHours(length));
                else if (!session.IsOn) session.Start(PrivateSession.Length.UntilOff);
                Say(!session.IsOn ? Strings.T("Private Session off")
                    : PrivateUntilText(session) is { } until ? $"{Strings.T("Private Session")} · {until}" : Strings.T("Private Session on"));
                break;
            case SonglessCommand.SetVolume { Level: var level }: Transport.VolumeHere = level; break;
            case SonglessCommand.PlayMix mix: _ = PlayMixAsync(mix); break;
            case SonglessCommand.Search { Words: var words }: Search(words); break;
            case SonglessCommand.PlaySearch { Words: var words }: _ = PlaySearchAsync(words); break;
        }
    }

    private static bool Wanted(SonglessCommand.Switch to, bool now) => to switch
    {
        SonglessCommand.Switch.On => true,
        SonglessCommand.Switch.Off => false,
        _ => !now,
    };

    private static void RunSleep(SonglessCommand.Sleep sleep)
    {
        var player = App.Services.Player;
        switch (sleep.Until)
        {
            case SonglessCommand.SleepUntil.Minutes: player.SetSleepTimer(sleep.Minutes); break;
            case SonglessCommand.SleepUntil.LastLength: player.SetSleepTimer(App.Services.Settings.Values.SleepTimerMinutes); break;
            case SonglessCommand.SleepUntil.EndOfSong: player.SetSleepTimerEndOfTrack(); break;
            default: player.CancelSleepTimer(); break;
        }
        Say(SleepTimerMenu.Status() ?? Strings.T("Sleep timer off"));
    }

    /// <summary>Loads songs and plays them, unless something else was started meanwhile.</summary>
    private static async Task PlayLoadedAsync(Func<Task<List<Track>>> load, bool shuffled, PlaybackContext context, string nothing)
    {
        var player = App.Services.Player;
        var start = player.BeginStart();
        var hint = MediaMenus.LoadingHint(start);
        try
        {
            var tracks = await load();
            if (!player.IsLatestStart(start)) return;
            if (tracks.Count == 0) Warn(nothing);
            else player.Play(tracks, shuffled: shuffled, context: context);
        }
        catch (Exception e)
        {
            Log.Info($"link: couldn't load the songs: {Log.Redact(e.Message)}");
            if (player.IsLatestStart(start)) Warn(Strings.Error(e));
        }
        finally
        {
            hint.Cancel();
        }
    }

    /// <summary>A playlist by its name: Songless playlists first (without a service in the link), then the listener's own
    /// on the services, then the ones Home showed last ("Discover Weekly", a daily mix).</summary>
    private async Task PlayMixAsync(SonglessCommand.PlayMix wanted)
    {
        if (wanted.Service is null)
        {
            var mixes = App.Services.Mixes.All;
            var own = SonglessCommand.MatchPlaylist([.. mixes.Select(m => m.Title)], wanted.Name);
            if (own >= 0)
            {
                var mix = mixes[own];
                if (mix.Tracks.Count > 0) App.Services.Player.Play(mix.Tracks.ToList(), shuffled: wanted.Shuffle, context: mix.Context);
                else Warn(Strings.T("This playlist is empty"));
                return;
            }
        }
        var player = App.Services.Player;
        var start = player.BeginStart();
        var hint = MediaMenus.LoadingHint(start);
        Playlist? found = null;
        try
        {
            found = await FindPlaylistAsync(wanted, () => player.IsLatestStart(start));
        }
        finally
        {
            hint.Cancel();
        }
        if (!player.IsLatestStart(start)) return;
        if (found is null) Warn(Strings.F("No playlist called “{0}”", wanted.Name));
        else await MediaMenus.PlayPlaylistAsync(found, wanted.Shuffle);
    }

    /// <summary>The playlist a mix link names. The lists already loaded come first; the services' later pages, and Home when
    /// it hasn't loaded yet (a link that started the app), are only asked for when the name isn't there.</summary>
    private static async Task<Playlist?> FindPlaylistAsync(SonglessCommand.PlayMix wanted, Func<bool> goOn)
    {
        var found = new List<Playlist>();
        Playlist? Match() => SonglessCommand.MatchPlaylist([.. found.Select(p => p.Title)], wanted.Name) is >= 0 and var i ? found[i] : null;
        var services = LibraryPlaylists.Services.Where(s => wanted.Service is null || s.Id == wanted.Service).ToList();
        foreach (var service in services) found.AddRange(await Ask(service, LibraryPlaylists.LoadAsync));
        found.AddRange(HomePlaylists(ShelvesViewModel.KnownHomePlaylists()));
        // Only a part of the name: a later page may have the playlist that is called exactly so.
        if (Match() is { } known && string.Equals(known.Title, wanted.Name, StringComparison.CurrentCultureIgnoreCase)) return known;
        foreach (var service in services)
        {
            if (!goOn()) return null;
            found.AddRange(await Ask(service, LibraryPlaylists.LoadMoreAsync));
        }
        if (Match() is null && goOn() && !ShelvesViewModel.IsHomeKnown) found.AddRange(HomePlaylists(await ShelvesViewModel.AskHomePlaylistsAsync()));
        return Match();

        IEnumerable<Playlist> HomePlaylists(IReadOnlyList<Playlist> all) => all.Where(p => wanted.Service is null || p.Provider == wanted.Service);

        static async Task<IEnumerable<Playlist>> Ask(IMusicProvider service, Func<IMusicProvider, Task<IReadOnlyList<MediaItem.PlaylistItem>>> load)
        {
            try
            {
                return (await load(service)).Select(p => p.Playlist);
            }
            catch (Exception e)
            {
                Log.Info($"link: playlists of {service.Id.RawValue()}: {Log.Redact(e.Message)}");
                return [];
            }
        }
    }

    /// <summary>"Play something": goes on with the queue, else the liked songs, else the downloads, shuffled (iOS
    /// <c>playAnything</c>).</summary>
    private async Task PlayAnythingAsync()
    {
        var player = App.Services.Player;
        if (player.Current is { } track)
        {
            Transport.ResumeQueue();
            Say(Strings.F("Playing {0}", track.DisplayTitle));
            return;
        }
        var start = player.BeginStart();
        var hint = MediaMenus.LoadingHint(start);
        var liked = new List<Track>();
        try
        {
            liked = await LibraryViewModel.LikedSongsAsync();
        }
        catch (Exception e)
        {
            Log.Info($"link: liked songs: {Log.Redact(e.Message)}");
        }
        finally
        {
            hint.Cancel();
        }
        if (!player.IsLatestStart(start)) return;
        if (liked.Any(t => t.IsPlayable)) player.Play(liked, shuffled: true, context: new PlaybackContext(PlaybackContextKind.LikedSongs, Strings.T("Liked Songs")));
        else RunMore(new SonglessCommand.Downloads(true));
    }

    /// <summary>Searches the service Search asks and plays the best match: a Songless playlist of that name too.</summary>
    private async Task PlaySearchAsync(string words)
    {
        if (ServiceLink.Find(words) is { } link)
        {
            OpenLink(link, bringUp: true);
            return;
        }
        if (MusicRequest.Parse(words) is not { } request) return;
        var player = App.Services.Player;
        switch (request.Wanted)
        {
            case MusicRequest.Kind.Liked: RunMore(new SonglessCommand.Liked(true)); return;
            case MusicRequest.Kind.Downloads: RunMore(new SonglessCommand.Downloads(true)); return;
            case MusicRequest.Kind.Anything: await PlayAnythingAsync(); return;
        }
        var start = player.BeginStart();
        var mixes = App.Services.Mixes.All.Where(m => m.Tracks.Count > 0).ToList();
        var items = new List<(MusicRequest.Candidate Candidate, Action Play)>();
        foreach (var mix in mixes)
            items.Add((new(MusicRequest.Kind.Playlist, mix.Title, IsOwn: true), () => player.Play(mix.Tracks.ToList(), context: mix.Context)));
        // An own playlist of exactly that name: nothing has to be searched.
        var exact = mixes.FindIndex(m => SongMatching.Normalize(m.Title) is { Length: > 0 } title && title == SongMatching.Normalize(request.Words));
        try
        {
            if (exact < 0)
            {
                var service = App.Services.ProviderFor(Pages.SearchPage.DefaultService);
                var results = await App.Services.Cache.GetAsync($"search:{service.Id.RawValue()}:{SearchScope.All}:{request.Query}", () => service.SearchAsync(request.Query, SearchScope.All));
                if (!player.IsLatestStart(start)) return;
                if (results.Top is { } top) items.Add((Candidate(top, true), () => PlayFound(top)));
                foreach (var t in results.Tracks.Where(t => t.IsPlayable)) items.Add((Candidate(MediaItem.Of(t)), () => PlayFound(MediaItem.Of(t))));
                foreach (var a in results.Artists) items.Add((Candidate(MediaItem.Of(a)), () => PlayFound(MediaItem.Of(a))));
                foreach (var a in results.Albums) items.Add((Candidate(MediaItem.Of(a)), () => PlayFound(MediaItem.Of(a))));
                foreach (var p in results.Playlists) items.Add((Candidate(MediaItem.Of(p)), () => PlayFound(MediaItem.Of(p))));
            }
        }
        catch (Exception e)
        {
            Log.Info($"link: search failed: {Log.Redact(e.Message)}");
            if (player.IsLatestStart(start)) Warn(Strings.Error(e));
            return;
        }
        var best = exact >= 0 ? exact : request.Best([.. items.Select(i => i.Candidate)]);
        if (best < 0)
        {
            Warn(Strings.F("Nothing found for “{0}”", words));
            return;
        }
        items[best].Play();
        Say(Strings.F("Playing {0}", items[best].Candidate.Title));
    }

    private static MusicRequest.Candidate Candidate(MediaItem item, bool top = false) => new(item switch
    {
        MediaItem.TrackItem => MusicRequest.Kind.Song,
        MediaItem.AlbumItem => MusicRequest.Kind.Album,
        MediaItem.ArtistItem => MusicRequest.Kind.Artist,
        _ => MusicRequest.Kind.Playlist,
    }, item.DisplayTitle, item is MediaItem.ArtistItem ? "" : item.Subtitle ?? "", top);

    private static void PlayFound(MediaItem item)
    {
        if (item is MediaItem.ArtistItem { Artist: var artist }) _ = PlayLoadedAsync(async () =>
        {
            var page = await App.Services.Cache.GetAsync($"artist:{AppServices.PageId(artist.Provider, artist.ProviderID)}",
                () => App.Services.ProviderFor(artist.Provider).ArtistAsync(artist.ProviderID));
            return [.. page.TopTracks];
        }, false, PlaybackContext.ForArtist(artist), Strings.F("Nothing found for “{0}”", artist.Name));
        else MediaMenus.Play(item);
    }
}
