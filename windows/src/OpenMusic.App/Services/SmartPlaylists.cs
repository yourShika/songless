using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Dispatching;

namespace OpenMusic.App.Services;

/// <summary>
/// Smart playlists: their rules, what they choose from, and filling them (iOS: SmartPlaylists.swift). A playlist is filled
/// when it is opened here, when its rules change, and, by the device that filled it last, now and then in the background.
/// The songs found are written into the Songless playlist itself, so everything that plays, downloads or shares a playlist
/// works with it, and an older version of Songless has a normal playlist with the songs last found. UI thread; choosing runs
/// on the thread pool.
/// </summary>
public sealed class SmartPlaylists
{
    private readonly AppServices _services;
    private readonly SharedCollection<SmartRules> _rules;
    private readonly string? _file;
    private readonly LikedSnapshot _liked;
    private readonly string? _datesFile;
    /// <summary>Only this PC's: what it wrote as <see cref="SmartRules.Filled"/> last, by playlist.</summary>
    private readonly Dictionary<string, long> _filled;
    private string? _dates;
    private DispatcherQueueTimer? _timer;

    internal SmartPlaylists(AppServices services, string? directory)
    {
        _services = services;
        _rules = services.SharedRecords.Get(SmartRules.Shared);
        _file = directory is null ? null : Path.Combine(directory, "smart-playlists.json");
        _datesFile = directory is null ? null : Path.Combine(directory, "song-dates.json");
        _liked = new LikedSnapshot(services, directory is null ? null : Path.Combine(directory, "liked-songs.json"));
        _filled = SmallFile.Times(_file);
        // Another device's rules don't fill the playlist here: its songs come with it.
        _rules.Changed += _ => Changed?.Invoke();
        void Stale() => _pool = null;
        services.PlayLog.Changed += Stale;
        services.PlayImports.Changed += Stale;
        services.Mixes.Changed += Stale;
        _liked.Changed += () =>
        {
            Stale();
            LikedRead?.Invoke();
        };
        services.FlowAnalyzer.Measured += (_, _) => services.Dispatcher.TryEnqueue(Stale);
    }

    /// <summary>A playlist became smart or normal, or its rules changed.</summary>
    public event Action? Changed;

    /// <summary>Liked songs came in: rules may find others.</summary>
    internal event Action? LikedRead;

    public SmartRules? Get(Guid id) => _rules.Get(SharedRecords.MixId(id));
    public bool IsSmart(Guid id) => _rules.Contains(SharedRecords.MixId(id));
    /// <summary>Makes room for another one when it has to.</summary>
    public bool CanCreate => _services.Mixes.MakeRoom(_rules);
    /// <summary>Another device fills this playlist by what only that one knows; opening it here changes nothing.</summary>
    public bool IsFilledElsewhere(Guid id) => Get(id) is { } rules && SmartLibrary.IsFilledElsewhere(rules, Mine(id), NowMs);
    private long? Mine(Guid id) => _filled.TryGetValue(SharedRecords.MixId(id), out var mine) ? mine : null;
    private static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>The liked songs of the signed-in services, the last ones first and the services taking turns (Add Songs).</summary>
    /// <param name="read">Asks the services for what was never read, or not for a day.</param>
    internal async Task<IReadOnlyList<Track>> LikedSongsAsync(bool read)
    {
        if (read) await _liked.ReadAsync();
        else await _liked.LoadedAsync();
        return [.. _liked.Songs.SelectMany(l => l.Songs.Select((song, i) => (song, i))).OrderBy(x => x.i).Select(x => x.song)];
    }

    /// <summary>Services whose liked songs were never read here, so Your Music can say what it may miss (after
    /// <see cref="LikedSongsAsync"/>).</summary>
    internal IReadOnlyList<ProviderId> UnreadLiked => _liked.Unread;

    /// <summary>Some service's liked songs were never read, or not for a day, and can be (after <see cref="LikedSongsAsync"/>).</summary>
    internal bool LikedIsStale => _liked.IsStale;

    // MARK: Choosing

    private Task<SmartPool>? _pool;

    /// <summary>Every song the rules can choose from.</summary>
    private async Task<SmartPool> PoolAsync()
    {
        await _liked.LoadedAsync();
        var joined = await _services.PlayImports.JoinedAsync();
        if (_pool is { } known) return await known;
        DownloadCenter.Shared.Store.Changed -= DownloadsChanged;
        DownloadCenter.Shared.Store.Changed += DownloadsChanged;
        var plays = _services.PlayImports.IsEmpty ? [.. _services.PlayLog.Plays] : joined.Plays;
        var liked = _liked.Songs.ToList();
        var likedSongs = liked.SelectMany(l => l.Songs).ToList();
        // A linked playlist counts (its songs came from somewhere else), a smart one doesn't: it would feed itself.
        var mixes = _services.Mixes.All.Where(m => !IsSmart(m.Id)).ToList();
        var downloads = DownloadCenter.Shared.Store.All;
        var analyzer = _services.FlowAnalyzer;
        var (kept, datesFile) = (_dates, _datesFile);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var task = Task.Run(() =>
        {
            var dates = SongDates.FromJson(kept ?? SmallFile.Read(datesFile));
            var changed = false;
            foreach (var (list, songs) in liked)
                if (list is not null) changed |= dates.Look("liked:" + list, songs.Select(s => s.Id), now);
            foreach (var mix in mixes) changed |= dates.Look("mix:" + mix.Id, mix.Tracks.Select(t => t.Id), now, mix.Created.ToUnixTimeSeconds());
            if (changed) dates.Forget(likedSongs.Concat(mixes.SelectMany(m => m.Tracks)).Select(t => t.Id).ToHashSet(StringComparer.Ordinal));
            var copies = SongBeats.Copies(plays, downloads);
            double? Bpm(string id) => SmartLibrary.Tempo(SongBeats.Of(id, analyzer, copies));
            (int?, double?) Traits(string id) => SongBeats.Of(id, analyzer, copies) is { } info ? (SongTraits.Key(info), SongTraits.Energy(info)) : (null, null);
            var all = SmartLibrary.Songs(plays, likedSongs, mixes.SelectMany(m => m.Tracks), downloads.Select(d => (d.Track, d.Date.ToUnixTimeSeconds())), dates, Bpm, Traits);
            return (new SmartPool(all), dates.ToJson(), changed);
        });
        var pool = _pool = Take(task);
        return await pool;

        async Task<SmartPool> Take(Task<(SmartPool Pool, string Dates, bool Changed)> making)
        {
            var (made, json, changed) = await making;
            _dates = json;
            if (changed && _datesFile is { } file) _writing = _writing.ContinueWith(_ => SmallFile.Write(file, json), TaskScheduler.Default);
            return made;
        }
    }

    private void DownloadsChanged() => _services.Dispatcher.TryEnqueue(() => _pool = null);

    private static bool AsksForLiked(SmartRules rules) => rules.Rules.Any(r => r.Known == SmartKind.Liked);

    private static Task<IReadOnlyList<Track>> FindAsync(SmartRules rules, SmartPool pool, string seed) =>
        Task.Run(() => SmartPlaylist.Find(rules, pool, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), SmartPlaylist.Day(DateTimeOffset.Now), seed));

    /// <summary>What rules would find, for the editor. Asks the services for their liked songs when those weren't read for a
    /// day: a rule about them waits for that, for others <see cref="LikedRead"/> tells when there is more to find.</summary>
    public async Task<IReadOnlyList<Track>> PreviewAsync(SmartRules rules, Guid seed)
    {
        if (AsksForLiked(rules)) await _liked.ReadAsync();
        else if (SmartLibrary.NeedsLiked(rules)) _ = _liked.ReadAsync();
        return await FindAsync(rules, await PoolAsync(), SharedRecords.MixId(seed));
    }

    /// <summary>The artists of the songs there are, the one with the most songs first: suggestions while typing.</summary>
    public async Task<IReadOnlyList<string>> ArtistsAsync()
    {
        var pool = await PoolAsync();
        return await Task.Run(() => pool.Artists);
    }

    // MARK: Filling

    private readonly OneAtATime<Guid> _filling = new();

    /// <summary>The playlist was opened here: what its rules find now.</summary>
    public async Task OpenedAsync(Guid id)
    {
        await FillAsync(id, SmartLibrary.Look.Opened);
        await WithLikedAsync(id);
    }

    /// <summary>The songs the rules choose from include the liked ones, also when no rule asks for them: when those weren't
    /// read for a day they are, and the playlist is filled again. What is known already was shown before.</summary>
    private async Task WithLikedAsync(Guid id)
    {
        if (Get(id) is not { IsUnderstood: true } rules || !SmartLibrary.NeedsLiked(rules) || !_liked.IsStale) return;
        await _liked.ReadAsync();
        await FillAsync(id, SmartLibrary.Look.Opened);
    }

    private Task FillAsync(Guid id, SmartLibrary.Look look) =>
        _filling.RunAsync(id, look == SmartLibrary.Look.Edited, edited => FillOnceAsync(id, edited ? SmartLibrary.Look.Edited : look));

    private async Task FillOnceAsync(Guid id, SmartLibrary.Look look)
    {
        if (Get(id) is not { IsUnderstood: true } rules) return;
        // Nothing happens by itself in a Private Session.
        if (look == SmartLibrary.Look.Background && _services.IsPrivateNow) return;
        if (AsksForLiked(rules) && look != SmartLibrary.Look.Background) await _liked.ReadAsync();
        var found = await FindAsync(rules, await PoolAsync(), SharedRecords.MixId(id));
        if (_services.Mixes.Get(id) is not { } mix || Get(id) is not { } now) return;
        if (!now.AsksTheSame(rules)) return; // changed meanwhile, here (then it is filled again) or on another device
        if (!SmartLibrary.Writes(now, [.. found.Select(t => t.Id)], [.. mix.Tracks.Select(t => t.Id)], _liked.Known, Mine(id), look, NowMs)) return;
        Keep(id, now, byHand: look != SmartLibrary.Look.Background);
        _services.Mixes.SetTracks(id, found);
        Log.Info($"smart playlist filled ({look}): {found.Count} songs");
    }

    /// <summary>Called once, when the shell is there: five minutes after the start and every six hours, the playlists this PC
    /// filled last are looked at again. Nothing is asked anywhere for it.</summary>
    public void Start(DispatcherQueue queue)
    {
        if (_timer is not null || _services.IsDemo) return;
        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMinutes(5);
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(6);
            _ = FillAllAsync();
        };
        _timer.Start();
    }

    private void FillAgain() => _ = FillAllAsync();

    internal async Task FillAllAsync()
    {
        if (GameMode.HoldsBack(FillAgain)) return;
        foreach (var mix in _services.Mixes.All.Where(m => IsSmart(m.Id)).ToList()) await FillAsync(mix.Id, SmartLibrary.Look.Background);
    }

    // MARK: Changing

    /// <summary>A new playlist that fills itself; null when there is no room for another.</summary>
    public async Task<Mix?> CreateAsync(string title, SmartRules rules, Guid seed)
    {
        if (!CanCreate) return null;
        var found = await PreviewAsync(rules, seed);
        var mix = _services.Mixes.Create(title, found);
        Keep(mix.Id, rules);
        // Mixed up by its own id from now on.
        await FillAsync(mix.Id, SmartLibrary.Look.Edited);
        _ = WithLikedAsync(mix.Id);
        return _services.Mixes.Get(mix.Id);
    }

    /// <summary>Other rules for a playlist, or the first ones for a normal one.</summary>
    public async Task SetAsync(Guid id, SmartRules rules)
    {
        if (!IsSmart(id)) _services.Mixes.MakeRoom(_rules);
        Keep(id, rules);
        await FillAsync(id, SmartLibrary.Look.Edited);
        await WithLikedAsync(id);
    }

    /// <summary>"Fill on This Device": from now on this PC keeps the playlist up to date, with what it knows.</summary>
    public Task FillHereAsync(Guid id) => Get(id) is { } rules ? SetAsync(id, rules) : Task.CompletedTask;

    /// <summary>A backup was restored here: from now on this PC keeps its smart playlists up to date, as the device that made
    /// the backup did (which may be gone). Looked at once in the background.</summary>
    /// <param name="records">The records with rules in the backup.</param>
    public void TakeOver(IEnumerable<string> records)
    {
        var rules = records.Select(id => (Id: id, Rules: _rules.Get(id))).Where(r => r.Rules is not null).Select(r => (r.Id, r.Rules!)).ToList();
        if (rules.Count == 0) return;
        foreach (var (id, undated) in SmartLibrary.TakeOver(rules, _filled, NowMs)) _rules.Set(id, undated, byHand: true);
        SaveFilled();
        Changed?.Invoke();
        _ = FillAllAsync();
    }

    /// <summary>Keeps the rules as filled by this PC just now.</summary>
    private void Keep(Guid id, SmartRules rules, bool byHand = true)
    {
        var key = SharedRecords.MixId(id);
        var filled = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!_rules.Set(key, rules with { Filled = filled }, byHand).IsDone()) return;
        _filled[key] = filled;
        SaveFilled();
    }

    private void SaveFilled()
    {
        if (_file is not { } file) return;
        var json = JsonSerializer.Serialize(_filled);
        _writing = _writing.ContinueWith(_ => SmallFile.Write(file, json), TaskScheduler.Default);
    }

    /// <summary>A normal playlist from now on, with the songs it has. Returns what undoes it.</summary>
    public Action MakeNormal(Guid id)
    {
        var before = Get(id);
        _rules.Remove(SharedRecords.MixId(id));
        return () => { if (before is not null) Keep(id, before); };
    }

    /// <summary>Songs the listener took out: they don't come back by themselves. Returns what undoes it.</summary>
    public Action LeaveOut(Guid id, IReadOnlyList<string> songs)
    {
        if (Get(id) is not { } rules) return () => { };
        _rules.Set(SharedRecords.MixId(id), rules.LeaveOut(songs), byHand: true);
        return () => { if (Get(id) is { } now) _rules.Set(SharedRecords.MixId(id), now.TakeBack(songs), byHand: true); };
    }

    // MARK: This PC's file

    private Task _writing = Task.CompletedTask;
}

/// <summary>A small file of this PC's that can be made again: written whole, in the background.</summary>
internal static class SmallFile
{
    public static string? Read(string? path)
    {
        try
        {
            return path is not null && File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"couldn't read {Path.GetFileName(path)}: {e.GetType().Name}");
            return null;
        }
    }

    /// <summary>Times by playlist; a damaged file has none.</summary>
    public static Dictionary<string, long> Times(string? path)
    {
        try
        {
            return Read(path) is { } json ? JsonSerializer.Deserialize<Dictionary<string, long>>(json) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static void Write(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".new", text);
            File.Move(path + ".new", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"couldn't write {Path.GetFileName(path)}: {e.GetType().Name}");
        }
    }
}

/// <summary>
/// The liked songs of the signed-in services as last read here, so that smart playlists know them without asking (the
/// iPhone's LikedSongsIndex). Library › Liked Songs and the hearts keep it up to date; it is read from the services only
/// when a smart playlist is opened or edited, and then at most once a day. The file is read when it is first needed.
/// </summary>
internal sealed class LikedSnapshot
{
    /// <param name="At">When the whole list was read (Unix seconds). 0: only hearts given here are known.</param>
    private sealed record Entry(string Account, long At, List<Track> Songs);

    private readonly AppServices _services;
    private readonly string? _file;
    private Dictionary<string, Entry> _entries = [];
    /// <summary>When reading a service's list failed last: it isn't asked again at every look.</summary>
    private readonly Dictionary<ProviderId, DateTimeOffset> _failed = [];
    private Task? _loading, _reading;
    private Task _writing = Task.CompletedTask;

    public event Action? Changed;

    public LikedSnapshot(AppServices services, string? file)
    {
        (_services, _file) = (services, file);
        LikedSongs.Loaded += (service, songs) => _ = TakeAsync(service, songs);
        LikedSongs.Noted += (track, liked) => _ = NoteAsync(track, liked);
        services.SessionChanged += () => Changed?.Invoke();
    }

    /// <summary>The services that have liked songs.</summary>
    private IEnumerable<IMusicProvider> Services => ServiceSets.Library.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Like));

    private static string Account(IMusicProvider service) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(service.Session.Identity.AccountId ?? "")))[..12];

    private Entry? Of(IMusicProvider service) =>
        _entries.TryGetValue(service.Id.RawValue(), out var entry) && entry.Account == Account(service) ? entry : null;

    // The rest of the class needs the file: LoadedAsync first.

    /// <summary>The liked songs by account, as far as they are known. Without a name while only hearts given here are: the
    /// rest isn't new when it comes.</summary>
    public IEnumerable<(string? List, List<Track> Songs)> Songs =>
        Services.Select(s => (Service: s, Entry: Of(s))).Where(e => e.Entry is not null)
            .Select(e => (e.Entry!.At > 0 ? $"{e.Service.Id.RawValue()}:{e.Entry.Account}" : null, e.Entry.Songs));

    /// <summary>How well the liked songs are known.</summary>
    public SmartLibrary.Liked Known
    {
        get
        {
            var services = Services.ToList();
            var signedIn = services.Select(s => s.Id.RawValue()).ToHashSet(StringComparer.Ordinal);
            return SmartLibrary.LikedKnown([.. services.Select(s => Of(s) is { At: > 0 })], _entries.Where(e => !signedIn.Contains(e.Key) && e.Value.At > 0).Select(e => e.Value.At),
                DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
    }

    /// <summary>The services whose whole list was never read here (Android's twin).</summary>
    public IReadOnlyList<ProviderId> Unread => [.. Services.Where(s => Of(s) is not { At: > 0 }).Select(s => s.Id)];

    /// <summary>Some list was never read, or not for a day, and can be.</summary>
    public bool IsStale => Missing.Count > 0;

    private List<IMusicProvider> Missing
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return [.. Services.Where(s => (Of(s)?.At ?? 0) <= now.AddDays(-1).ToUnixTimeSeconds()
                && !(_failed.TryGetValue(s.Id, out var at) && now - at < TimeSpan.FromMinutes(10)) && !(s.Id == ProviderId.YouTubeMusic && YouTubeBotCheck.IsPaused))];
        }
    }

    /// <summary>Reads what was never read, or not for a day. What can't be read stays as it was.</summary>
    public async Task ReadAsync()
    {
        await LoadedAsync();
        if (_reading is null && Missing is { Count: > 0 } missing) _reading = Read(missing);
        if (_reading is { } reading) await reading;

        async Task Read(List<IMusicProvider> missing)
        {
            await Task.Yield();
            foreach (var service in missing)
            {
                try
                {
                    var identity = service.Session.Identity;
                    var songs = await LibraryViewModel.LikedSongsAsync(service); // from the kept list when there is one
                    if (service.Session.Identity == identity) await TakeAsync(service.Id, songs);
                }
                catch (Exception e)
                {
                    _failed[service.Id] = DateTimeOffset.UtcNow;
                    Log.Info($"smart playlists: liked songs on {service.Id.DisplayName()}: {Log.Redact(e.Message)}");
                }
            }
            _reading = null;
        }
    }

    private async Task TakeAsync(ProviderId service, IReadOnlyList<Track> songs)
    {
        await LoadedAsync();
        _failed.Remove(service);
        _entries[service.RawValue()] = new Entry(Account(_services.ProviderFor(service)), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), [.. songs]);
        Save();
        Changed?.Invoke();
    }

    private async Task NoteAsync(Track track, bool liked)
    {
        var key = track.Provider.RawValue();
        var account = Account(_services.ProviderFor(track.Provider));
        await LoadedAsync();
        // A heart counts before the list was ever read.
        if (!_entries.TryGetValue(key, out var entry) || entry.Account != account) entry = new Entry(account, 0, []);
        if (entry.Songs.Any(t => t.Id == track.Id) == liked) return;
        _entries[key] = entry with { Songs = liked ? [track, .. entry.Songs] : [.. entry.Songs.Where(t => t.Id != track.Id)] };
        Save();
        Changed?.Invoke();
    }

    /// <summary>The file was read: in the background, when something first needs it.</summary>
    public Task LoadedAsync()
    {
        return _loading ??= Load();
        async Task Load()
        {
            if (_file is { } file) _entries = await Task.Run(() => ReadFile(file));
        }
    }

    private static Dictionary<string, Entry> ReadFile(string file)
    {
        var entries = new Dictionary<string, Entry>();
        try
        {
            if (!File.Exists(file)) return entries;
            using var stream = File.OpenRead(file);
            using var all = JsonDocument.Parse(stream);
            foreach (var service in all.RootElement.EnumerateObject())
                if (service.Value.TryGetProperty("songs", out var songs) && songs.Deserialize(OpenMusicJsonContext.Default.ListTrack) is { } tracks)
                    entries[service.Name] = new Entry(service.Value.TryGetProperty("account", out var account) ? account.GetString() ?? "" : "",
                        service.Value.TryGetProperty("at", out var at) ? at.GetInt64() : 0, tracks);
            return entries;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)
        {
            Log.Info($"couldn't read {Path.GetFileName(file)}: {e.GetType().Name}");
            return [];
        }
    }

    private void Save()
    {
        if (_file is not { } file) return;
        var entries = _entries.ToDictionary();
        _writing = _writing.ContinueWith(_ =>
        {
            var all = new System.Text.Json.Nodes.JsonObject();
            foreach (var (key, entry) in entries)
                all[key] = new System.Text.Json.Nodes.JsonObject
                {
                    ["account"] = entry.Account, ["at"] = entry.At, ["songs"] = JsonSerializer.SerializeToNode(entry.Songs, OpenMusicJsonContext.Default.ListTrack),
                };
            SmallFile.Write(file, all.ToJsonString());
        }, TaskScheduler.Default);
    }
}
