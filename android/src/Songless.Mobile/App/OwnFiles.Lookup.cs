using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>Look Up Online (Your Files), <c>own.lookup</c> in a backup: services and LRCLIB may be asked about the listener's
    /// files, with title, artist, album and length.</summary>
    public bool OwnLookup { get; set; } = true;
    /// <summary>Get Covers and Lyrics isn't done yet: it goes on after a restart.</summary>
    public bool OwnLookupRuns { get; set; }
}

/// <summary>Get Covers and Lyrics as it stands.</summary>
/// <param name="RestsUntil">A service asked for a break.</param>
public sealed record OwnLookupRun(int Done, int Of, int Covers, int Lyrics, DateTimeOffset? RestsUntil = null);

public sealed partial class OwnFiles
{
    /// <summary>Between two requests to the same service.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(2);
    /// <summary>After a 429 that doesn't say for how long.</summary>
    private static readonly TimeSpan Break = TimeSpan.FromMinutes(15);

    private readonly Dictionary<string, Paced> _paced = [];
    private readonly Dictionary<string, Task<OwnAnswer>> _asking = new(StringComparer.Ordinal);
    private DateTimeOffset _restsUntil;
    private CancellationTokenSource? _run;

    /// <summary>One request at a time, two seconds apart.</summary>
    private sealed class Paced
    {
        private readonly SemaphoreSlim _turn = new(1);
        private DateTime _last;

        public async Task<T> RunAsync<T>(Func<Task<T>> ask, CancellationToken ct)
        {
            await _turn.WaitAsync(ct);
            try
            {
                if (_last + OwnFiles.Pace - DateTime.UtcNow is { Ticks: > 0 } wait) await Task.Delay(wait, ct);
                return await ask();
            }
            finally
            {
                _last = DateTime.UtcNow;
                _turn.Release();
            }
        }
    }

    /// <summary>For the checks: how far apart the requests are.</summary>
    internal static TimeSpan Pace { get; set; } = Gap;
    /// <summary>For the checks: where a service's search and LRCLIB are asked instead.</summary>
    internal Func<ProviderId, string, Task<IReadOnlyList<Track>>>? SearchForChecks { get; set; }
    internal Func<OwnSong, Task<Lyrics?>>? LyricsForChecks { get; set; }

    /// <summary>The listener allows it (Look Up Online), and isn't in a Private Session.</summary>
    public bool LooksUp => _model.Settings.OwnLookup && !_model.IsPrivateNow;
    /// <summary>Someone could be asked now.</summary>
    internal bool MayAskNow => CanAsk;
    private bool CanAsk => LooksUp && !_model.IsOffline && DateTimeOffset.UtcNow >= _restsUntil;

    public void SetLookUp(bool on)
    {
        if (_model.Settings.OwnLookup == on) return;
        _model.Settings.OwnLookup = on;
        _model.Settings.Save();
        if (!on)
        {
            StopRun();
            _model.Lyrics.StopAsking();
        }
        Tell();
    }

    private void StartLookup()
    {
        _model.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerController.Current) && _model.Player.Current is { IsOwn: true } now) FindFor(now);
        };
    }

    /// <summary>The measuring for Sound Check and Flow heard how loud a file is: kept with it.</summary>
    internal void Heard(string audioId, double? loudness)
    {
        if (loudness is { } db && audioId.StartsWith(OwnSong.IdPrefix, StringComparison.Ordinal)) Library.SetLoudness(audioId, Math.Round(db + LoudnessMeter.Reference, 2));
    }

    // MARK: Matches

    /// <summary>A song that plays is looked for once.</summary>
    private async void FindFor(Track track)
    {
        if (!CanAsk || Library.Song(track.Id) is not { } song || !OwnMatching.MayAsk(song, Clock)) return;
        try { await FindAsync(song, waits: false, CancellationToken.None); }
        catch (Exception e) { Log.Info($"own files: not looked for ({e.GetType().Name})"); }
    }

    /// <summary>Match Automatically: the listener asks for it, so the month a song rests doesn't count.</summary>
    public async Task LookAsync(Track track)
    {
        if (LooksUp && Library.Song(track.Id) is { } song) await FindAsync(song, waits: false, CancellationToken.None);
    }

    private static long Clock => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Asks the services which song a file is.</summary>
    /// <param name="waits">For YouTube's turn; else it is passed over when it had enough questions.</param>
    private async Task<OwnAnswer> FindAsync(OwnSong song, bool waits, CancellationToken ct)
    {
        // Looked for already, because it plays or by Get Covers and Lyrics: both get that answer.
        if (_asking.TryGetValue(song.Id, out var asked)) return await asked.WaitAsync(ct);
        try { return await (_asking[song.Id] = FindNowAsync(song, waits, ct)); }
        finally { _asking.Remove(song.Id); }
    }

    private async Task<OwnAnswer> FindNowAsync(OwnSong song, bool waits, CancellationToken ct)
    {
        var services = OwnMatching.Order.Where(MayBeAsked).Select(id => (id, (Func<string, CancellationToken, Task<IReadOnlyList<Track>>>)((query, c) => SearchAsync(id, query, waits, c)))).ToList();
        var answer = await OwnMatching.AskAsync(song.Track, song.Isrc, services, song.IsGuessed, ct);
        // The core answers from any thread.
        return await OnUi(() =>
        {
            // The listener may have chosen meanwhile, or gone private.
            if (_model.IsPrivateNow || Library.Song(song.Id) is not { Link: null }) return answer;
            if (answer.Kind == OwnAnswerKind.Sure) Links.Found(song.Id, answer.Song!);
            else if (answer.IsLooked || answer.Maybe.Count > 0) Library.SetLooked(song.Id, answer.Maybe, answer.IsLooked);
            return answer;
        });
    }

    private bool MayBeAsked(ProviderId id) => _model.Provider(id) is { } provider && (id != ProviderId.Spotify || provider.IsSignedIn);

    /// <summary>One service's songs for a text; also what the match sheet searches with (the listener asked, so YouTube's budget
    /// doesn't count there).</summary>
    public async Task<IReadOnlyList<Track>> SearchAsync(ProviderId id, string query, bool waits, CancellationToken ct, bool byHand = false)
    {
        if (id == ProviderId.YouTubeMusic)
        {
            while (!byHand && !YouTubeRequests.TryExtra(YouTubeExtra.OwnSongs))
            {
                if (!waits) throw ProviderException.RateLimited();
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            using var background = byHand ? null : YouTubeBotCheck.Background();
            return await AskAsync();
        }
        return byHand ? await AskAsync() : await PaceOf(id.RawValue()).RunAsync(AskAsync, ct);

        async Task<IReadOnlyList<Track>> AskAsync()
        {
            if (!byHand && !await OnUi(() => CanAsk)) throw new OperationCanceledException("not now");
            try
            {
                return SearchForChecks is { } asked ? await asked(id, query) : (await _model.Provider(id)!.SearchAsync(query, SearchScope.Songs, ct)).Tracks;
            }
            catch (ProviderException e) when (!byHand && e.Kind == ProviderErrorKind.RateLimited)
            {
                await OnUi(TakeBreak);
                throw;
            }
        }
    }

    private Paced PaceOf(string who)
    {
        lock (_paced) return _paced.TryGetValue(who, out var paced) ? paced : _paced[who] = new Paced();
    }

    private bool TakeBreak()
    {
        _restsUntil = DateTimeOffset.UtcNow + Break;
        Log.Info("own files: a service asked for a break");
        if (Run is { } run) SetRun(run with { RestsUntil = _restsUntil });
        return true;
    }

    /// <summary>Compares new files with the songs the app has anyway (playlists, history): that asks nobody.</summary>
    private async Task MatchKnownAsync(IReadOnlyList<string> ids)
    {
        // In a Private Session nothing is written that others get to see.
        if (ids.Count == 0 || _model.IsPrivateNow) return;
        var songs = ids.Select(Library.Song).OfType<OwnSong>().Where(s => s.Link is null && s.ShownArtists.Count > 0).ToList();
        if (songs.Count == 0) return;
        List<Track> known = [.. _model.Mixes.Sorted.SelectMany(m => m.Tracks), .. _model.PlayLog.Plays.Select(p => p.Track)];
        var found = await Task.Run(() =>
        {
            var byTitle = known.Where(t => !OwnShare.IsOwnOrFor(t)).DistinctBy(t => t.Id).ToLookup(t => SongMatching.Fold(t.Title));
            return songs.Select(s => (s.Id, Answer: OwnMatching.Answer([.. byTitle[SongMatching.Fold(s.ShownTitle)]], s.Track, s.Isrc))).Where(a => a.Answer.Kind == OwnAnswerKind.Sure).ToList();
        });
        foreach (var (id, answer) in found) Links.Found(id, answer.Song!);
        if (found.Count > 0) Log.Info($"own files: {found.Count} matched with songs known here");
    }

    // MARK: Get Covers and Lyrics

    /// <summary>Null: it doesn't run.</summary>
    public OwnLookupRun? Run { get; private set; }

    /// <summary>Whether there is anything to look for.</summary>
    public bool HasLookups
    {
        get
        {
            var shown = Library.Shown.ToList();
            return OwnMatching.ForCovers(shown, Clock).Count > 0 || _model.Settings.KeepLyrics && OwnMatching.ForLyrics(shown, Clock).Count > 0;
        }
    }

    private void SetRun(OwnLookupRun? run)
    {
        Run = run;
        ProgressChanged?.Invoke();
    }

    /// <summary>Goes on with what a restart broke off.</summary>
    internal void ResumeRun()
    {
        if (_model.Settings.OwnLookupRuns && LooksUp) StartRun();
    }

    /// <summary>The listener stops it; the next time it goes on from there.</summary>
    public void StopRun()
    {
        _run?.Cancel();
        Runs(false);
    }

    private void Runs(bool on)
    {
        if (_model.Settings.OwnLookupRuns == on) return;
        _model.Settings.OwnLookupRuns = on;
        _model.Settings.Save();
    }

    public async void StartRun()
    {
        if (Run is not null || !LooksUp) return;
        var shown = Library.Shown.ToList();
        var covers = OwnMatching.ForCovers(shown, Clock);
        // Not kept, they would be asked for again with each play.
        var lyrics = _model.Settings.KeepLyrics ? OwnMatching.ForLyrics(shown, Clock) : [];
        if (covers.Count + lyrics.Count == 0)
        {
            Runs(false);
            _model.Show(L.T("No new covers or lyrics found."), "checkmark");
            return;
        }
        using var stop = _run = new CancellationTokenSource();
        Runs(true);
        SetRun(new OwnLookupRun(0, covers.Count + lyrics.Count, 0, 0, _restsUntil > DateTimeOffset.UtcNow ? _restsUntil : null));
        try
        {
            await Task.WhenAll(EachAsync(covers, CoverAsync, stop.Token), EachAsync(lyrics, TextAsync, stop.Token));
            Runs(false);
            var (c, l) = (Run!.Covers, Run.Lyrics);
            _model.Show(c + l == 0 ? L.T("No new covers or lyrics found.") : L.F("%lld covers and %lld lyrics found", c, l), "photo.on.rectangle");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Info($"own files: covers and lyrics broke off ({e.GetType().Name})"); }
        finally
        {
            _run = null;
            SetRun(null);
            Tell();
        }
    }

    private async Task EachAsync(IReadOnlyList<OwnSong> songs, Func<OwnSong, CancellationToken, Task<(bool Cover, bool Text)>> look, CancellationToken ct)
    {
        foreach (var song in songs)
        {
            var (cover, text) = (false, false);
            CancellationToken session;
            do
            {
                await UntilAsync(ct);
                session = _model.Lyrics.Asks;
                try { (cover, text) = await look(song, ct); }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // Offline or a break: it waits before the next one. This song has its turn the next time.
                    Log.Info($"own files: not looked for ({e.GetType().Name})");
                }
                ct.ThrowIfCancellationRequested();
                // A Private Session began on the way, so nothing was written: the same song once more after it.
            } while (session.IsCancellationRequested && !text);
            if (Run is { } run) SetRun(run with { Done = run.Done + 1, Covers = run.Covers + (cover ? 1 : 0), Lyrics = run.Lyrics + (text ? 1 : 0) });
        }
    }

    /// <summary>Waits for the connection, the end of a break and of a Private Session.</summary>
    private async Task UntilAsync(CancellationToken ct)
    {
        while (!CanAsk) await Task.Delay(TimeSpan.FromSeconds(3), ct);
        if (Run is { RestsUntil: not null } run) SetRun(run with { RestsUntil = null });
    }

    private async Task<(bool, bool)> CoverAsync(OwnSong song, CancellationToken ct)
    {
        // A match may have come meanwhile, by a play or another device: its cover is new too.
        if (Library.Song(song.Id) is not { } now) return default;
        if (!OwnMatching.MayAsk(now, Clock)) return (now.Link?.Song?.Artwork is not null, false);
        var answer = await FindAsync(now, waits: true, ct);
        return (answer is { Kind: OwnAnswerKind.Sure, Song.Artwork: not null }, false);
    }

    private async Task<(bool, bool)> TextAsync(OwnSong song, CancellationToken ct)
    {
        if (Library.Song(song.Id) is not { Text: null } now) return default;
        return (false, await LyricsFromLrcLibAsync(now, ct) is { } lyrics && await KeepAsync(now, lyrics));
    }

    private async Task<bool> KeepAsync(OwnSong song, Lyrics lyrics)
    {
        // Found as a Private Session began: the next time.
        if (_model.IsPrivateNow) return false;
        if (!_model.IsDemo) await _model.Lyrics.Library.KeepAsync(song.Track, lyrics);
        return true;
    }

    /// <summary>For a song that plays. Once it was asked in vain, it isn't again for a month.</summary>
    internal async Task<Lyrics?> LyricsFromLrcLibAsync(Track track) =>
        Library.Song(track.Id) is { } song && (song.Text is not null || OwnMatching.ForLyrics([song], Clock).Count > 0) ? await LyricsFromLrcLibAsync(song) : null;

    /// <summary>LRCLIB's lyrics for a file; null: it has none, and isn't asked again for a month.</summary>
    internal async Task<Lyrics?> LyricsFromLrcLibAsync(OwnSong song, CancellationToken ct = default)
    {
        if (!CanAsk || song.ShownArtists.FirstOrDefault(a => a.Trim().Length > 0) is not { } artist) return null;
        var hadNone = Links.HasNone(song.Track);
        try
        {
            var lyrics = await PaceOf("lrclib").RunAsync(async () =>
            {
                // It may have waited its turn; and LRCLIB may be asked twice for it.
                if (!CanAsk) throw new OperationCanceledException("not now");
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _model.Lyrics.Asks);
                return LyricsForChecks is { } asked ? await asked(song)
                    : await _model.Lyrics.Client().LyricsAsync(song.ShownTitle, artist, song.Album, song.Seconds > 0 ? song.Seconds : null, stop.Token);
            }, ct);
            // Remove Match came in between: what was found then isn't for it any more.
            if (!hadNone && Links.HasNone(song.Track)) return null;
            if (_model.IsPrivateNow) return lyrics is { Lines.Count: > 0 } ? lyrics : null;
            if (lyrics is { Lines.Count: > 0 })
            {
                if (song.Text is null) Library.SetText(song.Id, LrcLibClient.Source);
                return lyrics;
            }
            Library.SetTextLooked(song.Id);
            return null;
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.RateLimited)
        {
            TakeBreak();
            throw;
        }
    }
}
