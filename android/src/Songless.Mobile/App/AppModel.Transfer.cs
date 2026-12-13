using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Mobile.Lists;

namespace Songless.Mobile.App;

/// <summary>Playlists from and into files, and links that lead here: a file another app hands over, and songless:// links
/// (PlaylistTransfer.swift, ServicePages.swift).</summary>
public sealed partial class AppModel
{
    /// <summary>The transitions a <c>.songless</c> file carries. Null: this Songless has none, so none are written and a
    /// received file's aren't offered.</summary>
    internal FlowSettings? SharedFlow => Flow;

    public void Export(ConvertSource source) => ShowSheet(new ExportSheet(source));
    public void Import() => ShowSheet(new ImportSheet());

    /// <summary>A song's or an album's pages on the other services.</summary>
    internal ServicePages ServicePages => field ??= new(this, _data);
    public void ShowLinks(MediaItem item) => ShowSheet(new ShareLinksSheet(item));

    /// <summary>A playlist file another app handed over: a Songless playlist is shown first, a list's songs are looked up.</summary>
    public async void OpenPlaylistFile(string path)
    {
        await ReadyAsync();
        var found = await PlaylistTransfer.ReadAsync(path);
        Platform.Current.ForgetPicked();
        if (found.Playlist is { } playlist) ShowSheet(new SongFileSheet(playlist));
        else if (found.List is { } list) ShowSheet(new ImportSheet(list));
        else Show(found.Problem, "exclamationmark.triangle.fill");
    }

    /// <summary>Adds a file's playlist. One that is already here is replaced only when the listener chose that (the version
    /// before stays in Earlier Versions); else it becomes a playlist of its own.</summary>
    internal Mix AddShared(SharedPlaylist file, byte[]? cover, bool transitions, bool replace)
    {
        var here = Mixes.Get(file.Id);
        var now = DateTimeOffset.UtcNow;
        var mix = new Mix
        {
            Id = here is null || replace ? file.Id : Guid.NewGuid(), Title = file.Title, About = file.About, Cover = cover, Tracks = file.Tracks,
            Created = replace && here is not null ? here.Created : now, Pinned = replace ? here?.Pinned : null, Updated = now,
        };
        Mixes.Restore([mix]);
        if (transitions && SharedFlow is { } flow)
        {
            foreach (var (pair, choice) in file.TransitionsBeside(flow.PairTransitions, replace)) flow.PairTransitions[pair] = choice;
            if (file.Flow) flow.SetFlow(true, mix.Context);
            else flow.Changed?.Invoke();
        }
        Show(L.F("Added “%@”", mix.Title), "checkmark");
        return mix;
    }

    /// <summary>A list somebody shared from a message or a note: its songs are looked up.</summary>
    public void ImportText(string text)
    {
        var sheet = new ImportSheet();
        sheet.Type(text);
        ShowSheet(sheet);
    }

    // MARK: songless:// links

    /// <summary>Does what a songless:// link asks for, once the queue of last time is back: the link may be what started
    /// Songless (AppModel+Commands.swift).</summary>
    public async void Open(Uri link)
    {
        if (SonglessCommand.Parse(link) is not { } command) return;
        try
        {
            await ReadyAsync();
            await RunAsync(command);
        }
        catch (Exception e) { Report(e); }
    }

    private async Task RunAsync(SonglessCommand command)
    {
        switch (command)
        {
            case SonglessCommand.Open { Play: true } open: await PlayAsync(open.Link, open.Words); break;
            case SonglessCommand.Open open: Open(open.Link); break;
            case SonglessCommand.Search search: AskSearch(search.Words); break;
            case SonglessCommand.PlaySearch { Words: var words }:
                if (ServiceLink.Find(words) is { } there) Open(there);
                else if (MusicRequest.Parse(words) is { Wanted: not (MusicRequest.Kind.Downloads or MusicRequest.Kind.Anything) } request)
                {
                    if (request.Wanted == MusicRequest.Kind.Liked) await PlayLikedAsync(true);
                    else if (PlayNamed(Mixes.Sorted.Where(m => SongMatching.Normalize(m.Title) == SongMatching.Normalize(request.Words)), request.Words, false) is false)
                        await PlayAsync(request, words, Player.BeginStart());
                }
                else Show(L.F("Nothing found for “%@”", words), "magnifyingglass");
                break;
            case SonglessCommand.PlayPlaylist(var name, var shuffle):
                if (!PlayNamed(Mixes.Sorted, name, shuffle)) Show(L.F("No Songless playlist called “%@”", name), "music.note.list");
                break;
            case SonglessCommand.PlayMix(var name, var service, var shuffle):
                if (service is null && PlayNamed(Mixes.Sorted, name, shuffle)) break;
                List<Playlist> known = [.. Providers.Where(p => service is null || p.Id == service).SelectMany(p => KnownPlaylists(p.Id))];
                if (SonglessCommand.MatchPlaylist([.. known.Select(p => p.Title)], name) is var place and >= 0) Play(MediaItem.Of(known[place]), shuffle);
                else Show(L.F("Nothing found for “%@”", name), "music.note.list");
                break;
            case SonglessCommand.Liked(var shuffle): await PlayLikedAsync(shuffle); break;
            case SonglessCommand.Radio:
                if (Player.Current is { } seed) StartRadio(seed);
                else Show(L.T("Nothing is playing"), "music.note");
                break;
            case SonglessCommand.Like: if (Player.Current is { } track && !IsLiked(track)) ToggleLike(track); break;
            case SonglessCommand.Control(var what):
                switch (what)
                {
                    case SonglessCommand.Transport.Play: if (!Player.IsPlaying) Player.TogglePlayPause(); break;
                    case SonglessCommand.Transport.Pause: if (Player.IsPlaying) Player.TogglePlayPause(); break;
                    case SonglessCommand.Transport.Toggle: Player.TogglePlayPause(); break;
                    case SonglessCommand.Transport.Next: Player.Next(); break;
                    case SonglessCommand.Transport.Previous: Player.Previous(); break;
                }
                break;
            case SonglessCommand.SetShuffle(var to):
                Player.ShuffleMode = to switch
                {
                    SonglessCommand.ShuffleTo.On => ShuffleMode.On,
                    SonglessCommand.ShuffleTo.Off => ShuffleMode.Off,
                    SonglessCommand.ShuffleTo.Discover => ShuffleMode.Discover,
                    _ => Player.ShuffleMode == ShuffleMode.Off ? ShuffleMode.On : ShuffleMode.Off,
                };
                Show(L.T(Player.ShuffleMode switch { ShuffleMode.On => "Shuffle On", ShuffleMode.Discover => "Shuffle & Discover", _ => "Shuffle Off" }), "shuffle");
                break;
            case SonglessCommand.SetRepeat(var to):
                Player.RepeatMode = to switch
                {
                    SonglessCommand.RepeatTo.Off => RepeatMode.Off,
                    SonglessCommand.RepeatTo.All => RepeatMode.All,
                    SonglessCommand.RepeatTo.One => RepeatMode.One,
                    _ => Player.RepeatMode switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off },
                };
                Show(L.T(Player.RepeatMode switch { RepeatMode.All => "Repeat All", RepeatMode.One => "Repeat One", _ => "Repeat Off" }), Player.RepeatMode == RepeatMode.One ? "repeat.1" : "repeat");
                break;
            case SonglessCommand.Sleep(var until, var minutes):
                if (until == SonglessCommand.SleepUntil.Minutes) Player.SetSleepTimer(minutes);
                else if (until == SonglessCommand.SleepUntil.LastLength) Player.SetSleepTimer(30);
                else if (until == SonglessCommand.SleepUntil.EndOfSong) Player.SetSleepTimerEndOfTrack();
                else Player.CancelSleepTimer();
                Show(Player.SleepTimer == SleepTimer.Off ? L.T("Sleep timer off") : Player.SleepTimer == SleepTimer.EndOfTrack ? L.T("Music stops when this song ends.")
                    : L.F("Music stops at %@.", DateTime.Now.AddSeconds(Player.SleepTimerRemaining ?? 0).ToString("t", L.Culture)), "moon.zzz");
                break;
            default: Show(L.T("Songless for Android can't do what this link asks for yet."), "link"); break;
        }
    }

    private bool PlayNamed(IEnumerable<Mix> among, string name, bool shuffle)
    {
        var mixes = among.Where(m => m.Tracks.Count > 0).ToList();
        if (SonglessCommand.MatchPlaylist([.. mixes.Select(m => m.Title)], name) is not (var index and >= 0)) return false;
        Play(mixes[index], shuffled: shuffle ? true : null);
        return true;
    }

    /// <summary>The liked songs of every signed-in service: as last read here, else read now.</summary>
    private async Task PlayLikedAsync(bool shuffle)
    {
        var ticket = Player.BeginStart();
        await Smart.Liked.LoadedAsync();
        List<Track> songs = [.. Smart.Liked.Songs.Where(l => l.List is not null).SelectMany(l => l.Songs)];
        if (songs.Count == 0)
            foreach (var service in LibraryProviders.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Like)).ToList()) songs.AddRange(await WholeLikedSongsAsync(service));
        if (!Player.IsLatestStart(ticket)) return;
        if (songs.Count == 0) Show(L.T("No Liked Songs"), "heart.slash");
        else Play(songs, new PlaybackContext(PlaybackContextKind.LikedSongs, L.T("Liked Songs")), shuffled: shuffle ? true : null);
    }

    private void AskSearch(string words)
    {
        Shell.Current.CloseOverlays();
        NowPlayingAsked?.Invoke(false);
        if (Tab != AppTab.Search) Tab = AppTab.Search;
        if (Shell.Current.Stack.Depth > 1) Shell.Current.Stack.Home();
        (Shell.Current.Stack.Top as Pages.SearchPage)?.Submit(words);
    }

    /// <summary>A songless:// link of Links for All Services: plays the song, album or playlist it's about. Where its
    /// service can't (nobody is signed in there, it isn't available), the best match for <paramref name="words"/> plays.
    /// Not if something else was chosen meanwhile.</summary>
    private async Task PlayAsync(ServiceLink link, string words)
    {
        var ticket = Player.BeginStart();
        var item = await ItemOfAsync(link);
        if (!Player.IsLatestStart(ticket)) return;
        if (item is not null) Play(item);
        else if (words.Length > 0 && MusicRequest.Parse(words) is { } request) await PlayAsync(request, words, ticket);
        // Says what's the matter.
        else Open(link);
    }

    /// <summary>What a service's link is about, with its songs kept where Play looks; null when that can't be had.</summary>
    private async Task<MediaItem?> ItemOfAsync(ServiceLink link)
    {
        IMusicProvider? Service(ProviderId id) => BrowseProviders(ProviderCapabilities.Search).FirstOrDefault(p => p.Id == id);
        try
        {
            switch (link)
            {
                case ServiceLink.Item { What: ServiceLink.Kind.Track } t when Service(t.Service) is { } service: return MediaItem.Of(await service.TrackAsync(t.Id));
                case ServiceLink.Item { What: ServiceLink.Kind.Album } a when Service(a.Service) is { } service:
                    var album = MediaItem.Of(new Album { ProviderID = a.Id, Provider = service.Id, Title = "" });
                    return (await TracksAsync(album)).Tracks.Count > 0 ? album : null;
                case ServiceLink.Item { What: ServiceLink.Kind.Playlist } p when Service(p.Service) is { } service:
                    var playlist = MediaItem.Of(new Playlist { ProviderID = p.Id, Provider = service.Id, Title = "" });
                    return (await TracksAsync(playlist)).Tracks.Count > 0 ? playlist : null;
                case ServiceLink.SoundCloudPage(var url) when SoundCloud is { } soundcloud: return await soundcloud.ResolveLinkAsync(url);
            }
        }
        catch (Exception e) { Log.Error("shared link", e); }
        return null;
    }

    /// <summary>Searches the services and plays the best match.</summary>
    private async Task PlayAsync(MusicRequest request, string words, int ticket)
    {
        try
        {
            var results = await SearchAsync(request.Query, SearchScope.All);
            if (!Player.IsLatestStart(ticket)) return;
            List<MediaItem> items = [.. results.Top is { } top ? [top] : Array.Empty<MediaItem>(), .. results.Tracks.Where(t => t.IsPlayable).Select(MediaItem.Of),
                .. results.Artists.Select(MediaItem.Of), .. results.Albums.Select(MediaItem.Of), .. results.Playlists.Select(MediaItem.Of)];
            var best = request.Best([.. items.Select((item, i) => new MusicRequest.Candidate(item switch
            {
                MediaItem.TrackItem => MusicRequest.Kind.Song,
                MediaItem.AlbumItem => MusicRequest.Kind.Album,
                MediaItem.ArtistItem => MusicRequest.Kind.Artist,
                _ => MusicRequest.Kind.Playlist,
            }, item.DisplayTitle, item is MediaItem.ArtistItem ? "" : item.Subtitle ?? "", i == 0 && results.Top is not null))]);
            if (best < 0)
            {
                Show(L.F("Nothing found for “%@”", words), "magnifyingglass");
                return;
            }
            Play(items[best]);
        }
        catch (Exception e) { Report(e); }
    }
}
