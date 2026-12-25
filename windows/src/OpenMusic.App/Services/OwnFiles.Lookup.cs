using Microsoft.UI.Dispatching;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// What the listener's files are on the services: their match, for the cover, the Canvas and other devices, and lyrics from
/// LRCLIB. Asked with title, artist, album and length, never with a file or its name: when a song without a match plays, and
/// for Get Covers and Lyrics. Each service gets one request at a time with a pause between them, and one that says it is
/// asked too much is left alone for a while.
/// </summary>
public sealed partial class OwnFiles
{
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Break = TimeSpan.FromMinutes(15);
    /// <summary>YouTube's budget for extras fills up again by and by.</summary>
    private static readonly TimeSpan BudgetWait = TimeSpan.FromMinutes(1);

    /// <summary>How far Get Covers and Lyrics is.</summary>
    /// <param name="Until">A service asked for a break until then.</param>
    public sealed record FetchProgress(int Done, int Of, int Covers, int Lyrics, DateTimeOffset? Until);

    public FetchProgress? Fetching { get; private set; }
    /// <summary>What the last Get Covers and Lyrics in this run found, for the page.</summary>
    public (int Covers, int Lyrics)? Fetched { get; private set; }

    private CancellationTokenSource? _fetch;
    private readonly HashSet<string> _asking = new(StringComparer.Ordinal);
    private readonly Dictionary<ProviderId, Lane> _lanes = [];
    private readonly Lane _lrclib = new();

    /// <summary>One request after another to one service.</summary>
    private sealed class Lane
    {
        private readonly SemaphoreSlim _one = new(1);
        private DateTimeOffset _next;
        /// <summary>It said it is asked too much.</summary>
        public DateTimeOffset? Until { get; private set; }
        public bool Rests => Until is { } until && until > DateTimeOffset.UtcNow;

        public async Task<T> AskAsync<T>(Func<Task<T>> ask, CancellationToken ct)
        {
            await _one.WaitAsync(ct);
            try
            {
                if (Rests) throw ProviderException.RateLimited();
                if (_next - DateTimeOffset.UtcNow is { Ticks: > 0 } wait) await Task.Delay(wait, ct);
                return await ask();
            }
            catch (ProviderException e) when (e is { Kind: ProviderErrorKind.RateLimited } or { StatusCode: 429 })
            {
                if (!Rests) Until = DateTimeOffset.UtcNow + Break;
                throw;
            }
            finally
            {
                _next = DateTimeOffset.UtcNow + Gap;
                _one.Release();
            }
        }
    }

    /// <summary>YouTube has no room for an extra now (<see cref="YouTubeRequests"/>): not an answer.</summary>
    private sealed class NoRoomException() : Exception("no room for another search");

    private AppSettings.Data Values => _services.Settings.Values;

    /// <summary>Look Up Online, the switch in Your Files.</summary>
    public bool LooksUp
    {
        get => Values.OwnLookup;
        set
        {
            if (Values.OwnLookup == value) return;
            Values.OwnLookup = value;
            _services.Settings.Save();
            if (!value)
            {
                StopFetching();
                _services.Lyrics.StopAsking();
            }
            Tell();
        }
    }

    /// <summary>Whether a service may be asked now without the listener asking for this song.</summary>
    internal bool MayAsk => LooksUp && !_services.IsPrivateNow && DownloadCenter.Shared.IsOnline;

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private void StartLookup() => _services.Player.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName is nameof(PlayerController.Current) or nameof(PlayerController.State))
        {
            KeepLoudness(_played);
            _played = _services.Player.Current is { IsOwn: true } now ? now : null;
            if (_played is not null) NoteCover(_played);
        }
        if (e.PropertyName is nameof(PlayerController.State) && _services.Player is { IsPlaying: true, Current: { IsOwn: true } track }) _ = LookUpAsync(track);
    };

    private Track? _played;

    /// <summary>How loud a song is was measured while it played: kept with it, for its next play.</summary>
    private void KeepLoudness(Track? track)
    {
        if (track is not null && Library.Song(track.Id) is { Loudness: null } && _services.FlowAnalyzer?.Loudness(track) is { } above) Library.SetLoudness(track.Id, Math.Round(above + LoudnessMeter.Reference, 2));
    }

    /// <summary>The playing song is looked for, once in a month at most.</summary>
    private async Task LookUpAsync(Track track)
    {
        if (!MayAsk || Library.Song(track.Id) is not { } song || !OwnMatching.MayAsk(song, Now) || !_asking.Add(song.Id)) return;
        try
        {
            await FindAsync(song, CancellationToken.None);
        }
        catch (Exception e)
        {
            Log.Info($"own files: {song.Id} couldn't be looked for ({e.GetType().Name})");
        }
        finally
        {
            _asking.Remove(song.Id);
        }
    }

    /// <summary>Asks the services for a song's match and keeps what they say.</summary>
    /// <returns>Null: YouTube had no room, so it is worth asking again soon.</returns>
    private async Task<OwnAnswer?> FindAsync(OwnSong song, CancellationToken ct)
    {
        var noRoom = false;
        var answer = await OwnMatching.AskAsync(song.Track, song.Isrc, Searches(e => noRoom |= e is NoRoomException), song.IsGuessed, ct);
        // The listener may have chosen meanwhile, or gone private.
        if (_services.IsPrivateNow || Library.Song(song.Id) is not { Link: null }) return answer;
        if (answer is { Kind: OwnAnswerKind.Sure, Song: { } found })
        {
            Links.Found(song.Id, found);
            Matched(song.Id);
        }
        else if (answer.Kind != OwnAnswerKind.Failed && !(noRoom && answer.Kind == OwnAnswerKind.None)) Library.SetLooked(song.Id, answer.Maybe, answer.IsLooked);
        Log.Info($"own files: {song.Id} looked for: {answer.Kind}{(answer.Song is { } s ? $" on {s.Provider.RawValue()}" : "")}{(noRoom ? ", YouTube not asked" : "")}");
        return noRoom && answer.Kind != OwnAnswerKind.Sure ? null : answer;
    }

    private IEnumerable<(ProviderId, Func<string, CancellationToken, Task<IReadOnlyList<Track>>>)> Searches(Action<Exception> failed)
    {
        foreach (var id in OwnMatching.Order)
        {
            if (_services.Providers.FirstOrDefault(p => p.Id == id) is not { } provider || !provider.IsSignedIn && !ServiceSets.WorksSignedOut(id)) continue;
            yield return (id, async (query, ct) =>
            {
                try
                {
                    return await LaneOf(id).AskAsync(async () =>
                    {
                        // It waited its turn, and the service before was asked: that may not be wanted any more.
                        if (!MayAsk) throw new OperationCanceledException("not now");
                        if (id == ProviderId.YouTubeMusic && !YouTubeRequests.TryExtra(YouTubeExtra.OwnSongs)) throw new NoRoomException();
                        using (YouTubeBotCheck.Background()) return (await provider.SearchAsync(query, SearchScope.Songs, ct)).Tracks;
                    }, ct);
                }
                catch (Exception e)
                {
                    failed(e);
                    throw;
                }
            });
        }
    }

    private Lane LaneOf(ProviderId id) => _lanes.TryGetValue(id, out var lane) ? lane : _lanes[id] = new Lane();

    /// <summary>A song's match is another one now: its cover may be too.</summary>
    private void Matched(string id)
    {
        if (Library.Song(id) is not { Cover: null } song) return;
        CoverChanged?.Invoke(song.Key);
        if (song.Album is null) return;
        // The other songs of the album show its cover.
        foreach (var other in Library.All.Where(s => s.Cover is null && s.Album == song.Album && s.Id != id).ToList()) CoverChanged?.Invoke(other.Key);
    }

    // MARK: By hand

    /// <summary>The search in Change Match…: the listener asked, so nothing holds it back but the services themselves.</summary>
    public async Task<IReadOnlyList<Track>> SearchAsync(string query, Track song, CancellationToken ct)
    {
        var asked = _services.Providers.Where(p => OwnMatching.Order.Contains(p.Id) && (p.IsSignedIn || ServiceSets.WorksSignedOut(p.Id))).ToList();
        var answers = await Task.WhenAll(asked.Select(async provider =>
        {
            try { return ((IReadOnlyList<Track>)[.. (await provider.SearchAsync(query, SearchScope.Songs, ct)).Tracks.Take(12)], Error: (Exception?)null); }
            catch (Exception e) when (e is not OperationCanceledException) { return ((IReadOnlyList<Track>)[], Error: e); }
        }));
        if (answers.Length > 0 && answers.All(a => a.Error is not null)) throw answers[0].Error!;
        // The likely ones first; what the listener typed may be for another title, so nothing is left out.
        var all = answers.SelectMany(a => a.Item1).DistinctBy(t => t.Id).ToList();
        var ranked = SongMatching.Rank(all, song).Ranked.Select(c => c.Track).ToList();
        return [.. ranked, .. all.Where(t => !ranked.Exists(r => r.Id == t.Id))];
    }

    /// <summary>The listener chose the match, or none (null).</summary>
    public void Choose(string id, Track? song)
    {
        Links.Choose(id, song);
        Matched(id);
        _services.Player.SourcesChanged();
    }

    /// <summary>Match Automatically: what is known goes, and the song is looked for now.</summary>
    public async Task<OwnAnswer?> MatchAgainAsync(string id)
    {
        Links.Forget(id);
        Matched(id);
        _services.Player.SourcesChanged();
        return Library.Song(id) is { } song && MayAsk && OwnMatching.MayAsk(song, Now) ? await FindAsync(song, CancellationToken.None) : null;
    }

    // MARK: Songs Songless knows already

    /// <summary>New songs are compared with those in playlists, Stats and the liked ones: a match without asking anyone.</summary>
    private async Task CompareAsync(IReadOnlyList<string> added)
    {
        var songs = added.Select(Library.Song).OfType<OwnSong>().Where(s => s.Link is null && s.ShownArtists.Any(a => a.Trim().Length > 0)).ToList();
        if (songs.Count == 0) return;
        IReadOnlyList<Track> liked = [];
        try { liked = await _services.Smart.LikedSongsAsync(read: false); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { Log.Info($"own files: liked songs: {e.GetType().Name}"); }
        List<IReadOnlyList<Track>> lists = [.. _services.Mixes.All.Select(m => m.Tracks), liked];
        var plays = _services.PlayLog.Plays.ToList();
        var found = await Task.Run(() => Lowered(() =>
        {
            var known = new Dictionary<string, Dictionary<string, Track>>(StringComparer.Ordinal);
            foreach (var track in lists.SelectMany(l => l).Concat(plays.Select(p => p.Track)))
            {
                if (track.IsOwn || track.Extra.ContainsKey("substituteFor")) continue;
                var title = Key(track);
                if (!known.TryGetValue(title, out var same)) known[title] = same = new(StringComparer.Ordinal);
                same.TryAdd(track.Id, track);
            }
            return songs.Where(s => known.ContainsKey(Key(s.Track)))
                .Select(s => (s.Id, OwnMatching.Answer([.. known[Key(s.Track)].Values], s.Track, s.Isrc)))
                .Where(a => a.Item2 is { Kind: OwnAnswerKind.Sure }).Select(a => (a.Id, Song: a.Item2.Song!)).ToList();
        }));
        foreach (var (id, song) in found)
        {
            Links.Found(id, song);
            Matched(id);
        }
        if (found.Count > 0) Log.Info($"own files: {found.Count} matched with songs known here");

        static string Key(Track track) => SongMatching.Normalize(SongMatching.Parts(track.Title).Base);
    }

    // MARK: Get Covers and Lyrics

    /// <summary>What Get Covers and Lyrics would look for now.</summary>
    public (int Covers, int Lyrics) Lacking => (OwnMatching.ForCovers(Library.Shown, Now).Count, Values.LyricsKeep ? OwnMatching.ForLyrics(Library.Shown, Now).Count : 0);

    /// <summary>Goes on where it was when Songless was closed.</summary>
    internal void ResumeFetching()
    {
        if (Values.OwnFetching && LooksUp) _ = FetchAsync();
    }

    public void StopFetching() => _fetch?.Cancel();

    /// <summary>Looks for covers and lyrics until there is nothing left to look for, or the listener stops it.</summary>
    public async Task FetchAsync()
    {
        if (_fetch is not null || !LooksUp) return;
        var stop = _fetch = new CancellationTokenSource();
        Keep(true);
        var covers = OwnMatching.ForCovers(Library.Shown, Now);
        var lyrics = Values.LyricsKeep ? OwnMatching.ForLyrics(Library.Shown, Now) : [];
        Fetched = null;
        Show(new FetchProgress(0, covers.Count + lyrics.Count, 0, 0, null));
        try
        {
            await Task.WhenAll(CoversAsync(covers, stop.Token), TextsAsync(lyrics, stop.Token));
        }
        catch (OperationCanceledException)
        {
            // Stopped: what was found stays.
        }
        catch (Exception e)
        {
            Log.Error("own files: covers and lyrics", e);
        }
        Log.Info($"own files: {Fetching?.Covers} covers and {Fetching?.Lyrics} lyrics found for {Fetching?.Done} of {Fetching?.Of}{(stop.IsCancellationRequested ? ", stopped" : "")}");
        Fetched = (Fetching?.Covers ?? 0, Fetching?.Lyrics ?? 0);
        _fetch = null;
        stop.Dispose();
        Keep(false);
        Show(null);
        Tell();

        void Keep(bool on)
        {
            if (Values.OwnFetching == on) return;
            Values.OwnFetching = on;
            _services.Settings.SaveQuietly();
        }
    }

    private void Show(FetchProgress? progress)
    {
        Fetching = progress;
        Progressed?.Invoke();
    }

    private void Count(int covers = 0, int lyrics = 0)
    {
        if (Fetching is { } f) Show(f with { Done = f.Done + 1, Covers = f.Covers + covers, Lyrics = f.Lyrics + lyrics });
    }

    /// <summary>Waits while nothing may be asked (offline, a Private Session, a game), and until <paramref name="until"/>.</summary>
    private async Task ReadyAsync(DateTimeOffset? until, CancellationToken ct)
    {
        while (until > DateTimeOffset.UtcNow || !MayAsk || GameMode.Active)
        {
            if (Fetching is { } f && f.Until != until) Show(f with { Until = until });
            var wait = until - DateTimeOffset.UtcNow is { } left && left < TimeSpan.FromSeconds(20) && left > TimeSpan.Zero ? left : TimeSpan.FromSeconds(20);
            await Task.Delay(wait, ct);
        }
        if (Fetching is { Until: not null } now) Show(now with { Until = null });
    }

    private async Task CoversAsync(IReadOnlyList<OwnSong> songs, CancellationToken ct)
    {
        foreach (var listed in songs)
        {
            for (var tries = 0; ; tries++)
            {
                await ReadyAsync(null, ct);
                // Matched while it waited, by playing or by another device.
                if (Library.Song(listed.Id) is not { } song || !OwnMatching.MayAsk(song, Now)) break;
                var session = _services.Lyrics.Asks;
                var answer = await FindAsync(song, ct);
                if (answer is null)
                {
                    await Task.Delay(BudgetWait, ct);
                    continue;
                }
                // A Private Session began on the way: the same song once more after it.
                if (session.IsCancellationRequested)
                {
                    tries--;
                    continue;
                }
                if (answer.Kind != OwnAnswerKind.Failed || tries >= 2) break;
                await ReadyAsync(Rest(_lanes.Values), ct);
            }
            Count(covers: Library.Song(listed.Id)?.Link?.Song?.Artwork?.WebUrl(600) is null ? 0 : 1);
        }
    }

    private async Task TextsAsync(IReadOnlyList<OwnSong> songs, CancellationToken ct)
    {
        foreach (var listed in songs)
        {
            var found = false;
            for (var tries = 0; tries < 3; tries++)
            {
                await ReadyAsync(null, ct);
                if (Library.Song(listed.Id) is not { Text: null } song) break;
                var session = _services.Lyrics.Asks;
                try
                {
                    var lyrics = await LrcLibAsync(song, ct);
                    // In a Private Session nothing was written: the same song once more after it.
                    if (_services.IsPrivateNow)
                    {
                        tries--;
                        continue;
                    }
                    found = lyrics is not null;
                    break;
                }
                catch (Exception e) when (e is not OperationCanceledException { CancellationToken.IsCancellationRequested: true })
                {
                    if (session.IsCancellationRequested) tries--;
                    else await ReadyAsync(Rest([_lrclib]) ?? DateTimeOffset.UtcNow + BudgetWait, ct);
                }
            }
            Count(lyrics: found ? 1 : 0);
        }
    }

    private static DateTimeOffset? Rest(IEnumerable<Lane> lanes) => lanes.Where(l => l.Rests).Select(l => l.Until).DefaultIfEmpty().Max();

    /// <summary>Whether LRCLIB may be asked for a song now. It isn't for one it had nothing for in the last month.</summary>
    internal bool MayAskLyrics(Track track) =>
        MayAsk && track.Artists.Count > 0 && !(Library.Song(track.Id)?.TextLooked is { } at && at <= Now && Now - at < OwnMatching.Rest);

    /// <summary>LRCLIB may be asked twice for it: not after a Private Session began.</summary>
    private async Task<Lyrics?> FromLrcLibAsync(Track track, CancellationToken ct)
    {
        if (!MayAsk) throw new OperationCanceledException("not now");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _services.Lyrics.Asks);
        try { return await _services.Lyrics.Client().LyricsAsync(track.Title, track.Artists[0].Name, track.Album?.Title, track.Duration, stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !ct.IsCancellationRequested) { throw new OperationCanceledException("not now"); }
    }

    /// <summary>LRCLIB for the song that plays, also for one whose file never was here.</summary>
    internal async Task<Lyrics?> LyricsOnlineAsync(Track track) => Library.Song(track.Id) is { } song ? await LrcLibAsync(song, CancellationToken.None)
        : await FromLrcLibAsync(track, CancellationToken.None);

    /// <summary>A song's lyrics from LRCLIB, kept on this PC; null: it has none. Throws when it couldn't be asked.</summary>
    internal async Task<Lyrics?> LrcLibAsync(OwnSong song, CancellationToken ct)
    {
        var track = song.Track;
        if (track.Artists.Count == 0) return null;
        var hadNone = Links.HasNone(track);
        var lyrics = await _lrclib.AskAsync(() => FromLrcLibAsync(track, ct), ct);
        // Remove Match came in between: what was found then isn't for it any more.
        if (!hadNone && Links.HasNone(track)) return null;
        if (lyrics is not null) await _services.Lyrics.KeepAsync(track, lyrics);
        if (_services.IsPrivateNow) return lyrics;
        // The file's own stay what they are.
        if (lyrics is not null && Library.Song(song.Id)?.Text is null) Library.SetText(song.Id, lyrics.Source ?? LrcLibClient.Source);
        else if (lyrics is null) Library.SetTextLooked(song.Id);
        return lyrics;
    }
}
