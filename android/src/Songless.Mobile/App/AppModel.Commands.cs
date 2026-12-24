using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>What a songless:// link or a shortcut did, for a toast.</summary>
public sealed record CommandAnswer(string Text, string Symbol = "checkmark.circle.fill");

/// <summary>What the songless:// links do, from Android's own shortcuts, an automation app or a shared link
/// (AppModel+Commands.swift).</summary>
public sealed partial class AppModel
{
    public async void Run(SonglessCommand command)
    {
        try
        {
            // A link can be what starts the app: the queue and the sign-ins are back first.
            await ReadyAsync();
            if (await DoAsync(command) is { } said) Show(said.Text, said.Symbol);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private async Task<CommandAnswer?> DoAsync(SonglessCommand command)
    {
        switch (command)
        {
            case SonglessCommand.Control { Action: var action }:
                switch (action)
                {
                    case SonglessCommand.Transport.Play: Player.Resume(); break;
                    case SonglessCommand.Transport.Pause: Pause(); break;
                    case SonglessCommand.Transport.Toggle: Player.TogglePlayPause(); break;
                    case SonglessCommand.Transport.Next: Player.Next(); break;
                    default: Player.Previous(); break;
                }
                return null;
            case SonglessCommand.Like:
                if (Player.Current is { } now && CanLike(now))
                {
                    await CheckLikedAsync(now);
                    if (!IsLiked(now)) ToggleLike(now);
                }
                return null;
            case SonglessCommand.PlayPlaylist { Name: var name, Shuffle: var shuffled }:
                return OwnMix(name) is { } own ? PlayOwn(own, shuffled) : new(L.F("No Songless playlist called “%@”", name), "music.note.list");
            case SonglessCommand.PlayMix { Name: var name, Service: var service, Shuffle: var shuffled }:
                if (service is null && OwnMix(name) is { } mix) return PlayOwn(mix, shuffled);
                if (await PlaylistNamedAsync(name, service) is not { } playlist) return new(L.F("No playlist called “%@”", name), "music.note.list");
                return Playing(playlist, shuffled);
            case SonglessCommand.Open open: return await OpenAsync(open);
            case SonglessCommand.Search { Words: var words }:
                ShowSearch();
                (Shell.Current.Stack.Top as Pages.SearchPage)?.Submit(words);
                return null;
            case SonglessCommand.PlaySearch { Words: var words }:
                if (ServiceLink.Find(words) is { } link) { Open(link); return null; }
                return MusicRequest.Parse(words) is { } request ? await PlayAsync(request) : null;
            case SonglessCommand.Sleep sleep: return SetSleep(sleep);
            case SonglessCommand.Liked { Shuffle: var shuffled }: return await PlayLikedAsync(shuffled);
            case SonglessCommand.YourMix { Shuffle: var shuffled }:
                if (Suggestions.Mix is not { } today) return new(L.T("There is no mix for today yet"), "music.note.list");
                Suggestions.PlayMix(shuffled: shuffled);
                return Plays(today.Context.Title);
            case SonglessCommand.Continue: Suggestions.ContinueNewest(); return null;
            case SonglessCommand.Radio:
                if (Player.Current is not { } seed) return new(L.T("Nothing is playing"), "music.note");
                await Player.PlayRadioAsync(seed);
                return new(L.F("Radio from “%@”", seed.DisplayTitle), "dot.radiowaves.left.and.right");
            case SonglessCommand.SetShuffle { To: var to }:
                Player.ShuffleMode = to switch
                {
                    SonglessCommand.ShuffleTo.On => ShuffleMode.On, SonglessCommand.ShuffleTo.Off => ShuffleMode.Off, SonglessCommand.ShuffleTo.Discover => ShuffleMode.Discover,
                    _ => Player.ShuffleMode == ShuffleMode.Off ? ShuffleMode.On : ShuffleMode.Off,
                };
                return Player.ShuffleMode switch
                {
                    ShuffleMode.On => new(L.T("Shuffle On"), "shuffle"), ShuffleMode.Discover => new(ShuffleName, "sparkles"), _ => new(L.T("Shuffle Off"), "shuffle"),
                };
            case SonglessCommand.SetRepeat { To: var to }:
                Player.RepeatMode = to switch
                {
                    SonglessCommand.RepeatTo.Off => RepeatMode.Off, SonglessCommand.RepeatTo.All => RepeatMode.All, SonglessCommand.RepeatTo.One => RepeatMode.One,
                    _ => Player.RepeatMode switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off },
                };
                return Player.RepeatMode switch { RepeatMode.All => new(L.T("Repeat All"), "repeat"), RepeatMode.One => new(L.T("Repeat One"), "repeat.1"), _ => new(L.T("Repeat Off"), "repeat") };
            case SonglessCommand.Private { To: var to, Hours: var hours }:
                if (!(to == SonglessCommand.Switch.On || (to == SonglessCommand.Switch.Toggle && !Private.IsOn))) Private.Stop();
                else if (hours is { } length) Private.StartUntil(DateTimeOffset.Now.AddHours(length));
                else if (!Private.IsOn) Private.Start(PrivateSession.Length.UntilOff);
                return Private.IsOn ? new(L.T("Private Session on"), "eye.slash.fill") : new(L.T("Private Session off"), "eye.fill");
            case SonglessCommand.Downloads { Shuffle: var shuffled }: return PlayDownloads(shuffled);
            case SonglessCommand.Flow { To: var to }:
                Flow.Flow = to == SonglessCommand.Switch.On || to == SonglessCommand.Switch.Toggle && !Flow.Flow;
                Flow.Changed?.Invoke();
                return new(L.T(Flow.Flow ? "Flow On" : "Flow Off"), "waveform.path.ecg");
            case SonglessCommand.AutoMode: Auto.OpenFromLink(); return null;
            default: return null;
        }
    }

    private void ShowSearch()
    {
        Shell.Current.CloseOverlays();
        ShowNowPlaying(false);
        Tab = AppTab.Search;
        if (Shell.Current.Stack.Top is not Pages.SearchPage) TabAgain?.Invoke(AppTab.Search);
    }

    private CommandAnswer PlayDownloads(bool shuffled)
    {
        var saved = Downloads.SavedSongs.Where(s => Downloads.IsDownloaded(s.Track)).Select(s => s.Track).ToList();
        if (saved.Count == 0) return new(L.T("No Downloads"), "arrow.down.circle");
        Play(saved, Pages.DownloadsPage.Context, null, shuffled);
        return Plays(L.T("Downloads"));
    }

    private CommandAnswer Plays(string what) => new(L.F("Playing %@", what), "play.fill");

    private Mix? OwnMix(string name)
    {
        var all = Mixes.All.ToList();
        return SonglessCommand.MatchPlaylist([.. all.Select(m => m.Title)], name) is >= 0 and var at ? all[at] : null;
    }

    private CommandAnswer PlayOwn(Mix mix, bool shuffled)
    {
        if (!mix.Tracks.Any(t => t.IsPlayable)) return new(L.T("This playlist is empty"), "music.note.list");
        Play(mix, shuffled: shuffled);
        return Plays(mix.Title);
    }

    private CommandAnswer? Playing(MediaItem item, bool shuffled = false)
    {
        Play(item, shuffled);
        return Plays(item is MediaItem.TrackItem { Track: { Artists.Count: > 0 } track } ? $"{track.DisplayTitle} – {track.ArtistLine}" : item.DisplayTitle);
    }

    /// <summary>One of the listener's playlists on the services, else one Home shows ("Discover Weekly", a daily mix).</summary>
    private async Task<MediaItem?> PlaylistNamedAsync(string name, ProviderId? service)
    {
        var known = new List<MediaItem>();
        MediaItem? Found() => SonglessCommand.MatchPlaylist([.. known.Select(p => p.Title)], name) is >= 0 and var at ? known[at] : null;
        foreach (var provider in LibraryProviders.Where(p => service is null || p.Id == service).ToList())
        {
            try { known.AddRange((await CachedAsync($"library:playlists:{provider.Id.RawValue()}", () => provider.LibraryAsync(LibraryKind.Playlists, null))).Items.Where(i => i is MediaItem.PlaylistItem)); }
            catch (Exception e) { Log.Error("playlists by name", e); }
        }
        if (Found() is { } own) return own;
        try { known.AddRange((await ShelvesAsync(ProviderCapabilities.Home)).SelectMany(s => s.Shelf.Items).Where(i => i is MediaItem.PlaylistItem && (service is null || i.Provider == service))); }
        catch (Exception e) { Log.Error("playlists by name", e); }
        return Found();
    }

    /// <summary>A shared link. With play=1 an album or a playlist plays instead of opening its page; where its service can't
    /// be used (Spotify without an account), the best match for the link's words plays.</summary>
    private async Task<CommandAnswer?> OpenAsync(SonglessCommand.Open open)
    {
        if (open.Link is ServiceLink.Item { Service: var of } && Provider(of) is { IsSignedIn: false } && !WorksSignedOut(of) && open.Words.Length > 0)
            return MusicRequest.Parse(open.Words) is { } request ? await PlayAsync(request) : null;
        if (!open.Play) { Open(open.Link); return null; }
        switch (open.Link)
        {
            case ServiceLink.Item { What: ServiceLink.Kind.Album } a when Provider(a.Service) is { } provider:
                var album = await provider.AlbumAsync(a.Id);
                Play(album.Tracks, PlaybackContext.ForAlbum(album.Album));
                return Plays(album.Album.Title);
            case ServiceLink.Item { What: ServiceLink.Kind.Playlist } p when Provider(p.Service) is { } provider:
                var playlist = await provider.PlaylistAsync(p.Id);
                PlayPlaylist(playlist);
                return Plays(playlist.Playlist.Title);
            case ServiceLink.Item { What: ServiceLink.Kind.Artist } a when Provider(a.Service) is { } provider:
                var artist = await provider.ArtistAsync(a.Id);
                Play(artist.TopTracks, PlaybackContext.ForArtist(artist.Artist));
                return Plays(artist.Artist.Name);
            case ServiceLink.SoundCloudPage(var url) when SoundCloud is { } soundcloud: return Playing(await soundcloud.ResolveLinkAsync(url));
            default: Open(open.Link); return null;
        }
    }

    private CommandAnswer SetSleep(SonglessCommand.Sleep sleep)
    {
        switch (sleep.Until)
        {
            case SonglessCommand.SleepUntil.Minutes: Player.SetSleepTimer(sleep.Minutes); break;
            case SonglessCommand.SleepUntil.EndOfSong: Player.SetSleepTimerEndOfTrack(); break;
            case SonglessCommand.SleepUntil.Off: Player.CancelSleepTimer(); break;
            default: Player.SetSleepTimer(Settings.SleepMinutes); break;
        }
        return new(Player.SleepTimer switch
        {
            { Kind: SleepTimerKind.EndOfTrack } => L.T("Music stops when this song ends."),
            { Kind: SleepTimerKind.EndOfList } => L.T("Music stops when the playlist or album ends."),
            { Deadline: { } at } => L.F("Music stops at %@.", at.LocalDateTime.ToString("t", L.Culture)),
            _ => L.T("Sleep timer off"),
        }, "moon.zzz.fill");
    }

    /// <summary>The newest liked songs of every service at once; the rest follows while they play.</summary>
    public async Task<CommandAnswer?> PlayLikedAsync(bool shuffled)
    {
        var ticket = Player.BeginStart();
        var songs = new List<Track>();
        var left = new List<(IMusicProvider Service, string Token)>();
        Exception? failure = null;
        foreach (var service in LibraryProviders.ToList())
        {
            try
            {
                var page = await service.LibraryAsync(LibraryKind.LikedSongs, null);
                songs.AddRange(page.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track));
                if (page.Continuation is { } more) left.Add((service, more));
            }
            catch (Exception e) { failure ??= e; }
        }
        songs = await OnceEachAsync(songs);
        if (!Player.IsLatestStart(ticket)) return null;
        if (!songs.Any(t => t.IsPlayable)) return failure is not null ? new(Describe(failure), "exclamationmark.triangle.fill") : new(L.T("No Liked Songs"), "heart");
        var context = new PlaybackContext(PlaybackContextKind.LikedSongs, L.T("Liked Songs"));
        Play(songs, context, shuffled: shuffled);
        Rest(Player.Started);
        return Plays(context.Title);

        async void Rest(PlayerController.StartedList started)
        {
            try
            {
                foreach (var (service, token) in left)
                {
                    var next = token;
                    for (var page = 0; page < 50; page++)
                    {
                        var more = await service.LibraryAsync(LibraryKind.LikedSongs, next);
                        var fresh = await Task.Run(() => SameSongs.WithoutCopies([.. more.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track)], songs, IsHere));
                        if (!Player.Append(fresh, started, context)) return;
                        songs.AddRange(fresh);
                        if (more.Continuation is not { } further || further == next) break;
                        next = further;
                    }
                }
            }
            catch (Exception e) { Log.Error("liked songs", e); }
        }
    }

    /// <summary>The liked songs of several services with each song once, as Liked Songs shows them: without a connection the
    /// downloaded copy goes first. <paramref name="keeping"/>, where the list goes on, stays the copy it is.</summary>
    private async Task<List<Track>> OnceEachAsync(List<Track> songs, Track? keeping = null)
    {
        if (songs.Select(t => t.Provider).Distinct().Count() < 2) return songs;
        var (main, offline, kept) = (MainService, IsOffline, keeping is null ? null : SongKey.Of(keeping));
        var elsewhere = songs.Where(PlaysElsewhere).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var here = songs.Where(Own.IsHere).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        return await Task.Run(() => SameSongs.OneRow(songs, t => (t.Id == kept ? 32 : 0) + main.RowWorth(t, elsewhere.Contains(t.Id), t.IsOwn ? here.Contains(t.Id) : Downloads.IsDownloaded(t), offline)));
    }

    /// <summary>Plays what fits the words best: a Songless playlist of that name, or the best the services find.</summary>
    private async Task<CommandAnswer?> PlayAsync(MusicRequest request)
    {
        switch (request.Wanted)
        {
            case MusicRequest.Kind.Liked: return await PlayLikedAsync(true);
            case MusicRequest.Kind.Downloads: return PlayDownloads(true);
            case MusicRequest.Kind.Anything:
                if (Player.Current is not { } now) return await PlayLikedAsync(true);
                ResumeQueue();
                return Plays(now.DisplayTitle);
        }
        // An own playlist of exactly that name: nothing has to be searched.
        var own = Mixes.All.Where(m => m.Tracks.Any(t => t.IsPlayable)).ToList();
        var (whole, name) = (SongMatching.Normalize(request.Words), SongMatching.Normalize(request.Name));
        if (own.FirstOrDefault(m => SongMatching.Normalize(m.Title) is { Length: > 0 } title && (title == whole || (request.Wanted == MusicRequest.Kind.Playlist && title == name))) is { } mix)
            return PlayOwn(mix, Player.Shuffle);
        var ticket = Player.BeginStart();
        var found = await SearchAsync(request.Query, SearchScope.All);
        if (!Player.IsLatestStart(ticket)) return null;
        List<MediaItem> items = [.. found.Tracks.Where(t => t.IsPlayable).Select(MediaItem.Of), .. found.Artists.Select(MediaItem.Of), .. found.Albums.Select(MediaItem.Of), .. found.Playlists.Select(MediaItem.Of)];
        if (found.Top is { } top) items.Insert(0, top);
        var best = request.Best([.. items.Select((item, i) => Candidate(item, i == 0 && found.Top is not null)), .. own.Select(m => new MusicRequest.Candidate(MusicRequest.Kind.Playlist, m.Title, IsOwn: true))]);
        return best < 0 ? new(L.F("Nothing found for “%@”", request.Words), "magnifyingglass") : best < items.Count ? Playing(items[best]) : PlayOwn(own[best - items.Count], false);
    }

    private static MusicRequest.Candidate Candidate(MediaItem item, bool top) => item switch
    {
        MediaItem.TrackItem { Track: var t } => new(MusicRequest.Kind.Song, t.DisplayTitle, t.ArtistLine, top),
        MediaItem.AlbumItem { Album: var a } => new(MusicRequest.Kind.Album, a.Title, string.Join(", ", a.Artists.Select(x => x.Name)), top),
        MediaItem.ArtistItem { Artist: var a } => new(MusicRequest.Kind.Artist, a.Name, IsTop: top),
        MediaItem.PlaylistItem { Playlist: var p } => new(MusicRequest.Kind.Playlist, p.Title, p.Owner ?? "", top),
        _ => throw new ArgumentOutOfRangeException(nameof(item)),
    };
}
