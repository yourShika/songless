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

    private static void Warn(string text) => Current.ShowNotice(text, InfoBarSeverity.Warning);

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
                Say(Strings.T(player.ShuffleMode switch { ShuffleMode.On => "Shuffle On", ShuffleMode.Discover => "Shuffle & Discover", _ => "Shuffle Off" }));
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
        var hint = DispatcherTimerLite.After(TimeSpan.FromSeconds(0.5), () =>
        {
            if (player.IsLatestStart(start)) Say(Strings.T("Loading the songs…"));
        });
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
            if (player.IsLatestStart(start)) Warn(e.Message);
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
        var found = new List<Playlist>();
        foreach (var service in LibraryPlaylists.Services.Where(s => wanted.Service is null || s.Id == wanted.Service))
        {
            try
            {
                found.AddRange((await LibraryPlaylists.LoadAsync(service)).Select(p => p.Playlist));
            }
            catch (Exception e)
            {
                Log.Info($"link: playlists of {service.Id.RawValue()}: {Log.Redact(e.Message)}");
            }
        }
        found.AddRange(ShelvesViewModel.KnownHomePlaylists().Where(p => wanted.Service is null || p.Provider == wanted.Service));
        var index = SonglessCommand.MatchPlaylist([.. found.Select(p => p.Title)], wanted.Name);
        if (index < 0) Warn(Strings.F("No playlist called “{0}”", wanted.Name));
        else await MediaMenus.PlayPlaylistAsync(found[index], wanted.Shuffle);
    }

    /// <summary>Searches the service Search asks and plays the best match: a Songless playlist of that name too.</summary>
    private async Task PlaySearchAsync(string words)
    {
        if (ServiceLink.Find(words) is { } link)
        {
            OpenLink(link);
            return;
        }
        if (MusicRequest.Parse(words) is not { } request) return;
        var player = App.Services.Player;
        switch (request.Wanted)
        {
            case MusicRequest.Kind.Liked: RunMore(new SonglessCommand.Liked(true)); return;
            case MusicRequest.Kind.Downloads: RunMore(new SonglessCommand.Downloads(true)); return;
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
                var service = App.Services.Provider;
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
            if (player.IsLatestStart(start)) Warn(e.Message);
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
