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
        _filled = ReadFilled();
        // Another device's rules don't fill the playlist here: its songs come with it.
        _rules.Changed += _ => Changed?.Invoke();
        void Stale() => _pool = null;
        services.PlayLog.Changed += Stale;
        services.PlayImports.Changed += Stale;
        services.Mixes.Changed += Stale;
        _liked.Changed += Stale;
        services.FlowAnalyzer.Measured += (_, _) => services.Dispatcher.TryEnqueue(Stale);
    }

    /// <summary>A playlist became smart or normal, or its rules changed.</summary>
    public event Action? Changed;

    public SmartRules? Get(Guid id) => _rules.Get(SharedRecords.MixId(id));
    public bool IsSmart(Guid id) => _rules.Contains(SharedRecords.MixId(id));
    public bool CanCreate => _rules.Count < _rules.Cap;

    // MARK: Choosing

    private Task<SmartPool>? _pool;

    /// <summary>Every song the rules can choose from.</summary>
    private async Task<SmartPool> PoolAsync()
    {
        var joined = await _services.PlayImports.JoinedAsync();
        if (_pool is { } known) return await known;
        DownloadCenter.Shared.Store.Changed -= DownloadsChanged;
        DownloadCenter.Shared.Store.Changed += DownloadsChanged;
        var plays = _services.PlayImports.IsEmpty ? [.. _services.PlayLog.Plays] : joined.Plays;
        var liked = _liked.Songs.ToDictionary(l => l.List, l => l.Songs);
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
            foreach (var (list, songs) in liked) changed |= dates.Look("liked:" + list, songs.Select(s => s.Id), now);
            foreach (var mix in mixes) changed |= dates.Look("mix:" + mix.Id, mix.Tracks.Select(t => t.Id), now, mix.Created.ToUnixTimeSeconds());
            if (changed) dates.Forget(liked.Values.SelectMany(s => s).Concat(mixes.SelectMany(m => m.Tracks)).Select(t => t.Id).ToHashSet(StringComparer.Ordinal));
            // A song is measured as what played: for one without sound of its own the copy from another service.
            var copies = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var play in plays)
                if (play.Track.Extra.GetValueOrDefault("substituteFor") is { } original) copies[original] = play.Track.Id;
            foreach (var song in downloads)
                if (song.Source is { } source) copies[song.Id] = source.Id;
            double? Bpm(string id) => SmartLibrary.Tempo(analyzer.Cached(id)) ?? (copies.TryGetValue(id, out var copy) ? SmartLibrary.Tempo(analyzer.Cached(copy)) : null);
            var all = SmartLibrary.Songs(plays, liked.Values.SelectMany(s => s), mixes.SelectMany(m => m.Tracks), downloads.Select(d => (d.Track, d.Date.ToUnixTimeSeconds())), dates, Bpm);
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

    /// <summary>What rules would find, for the editor. Asks the services for their liked songs when a rule is about them and
    /// they were never read here.</summary>
    public async Task<IReadOnlyList<Track>> PreviewAsync(SmartRules rules, Guid seed)
    {
        if (AsksForLiked(rules)) await _liked.ReadAsync();
        return await FindAsync(rules, await PoolAsync(), SharedRecords.MixId(seed));
    }

    /// <summary>The artists of the songs there are, the one with the most songs first: suggestions while typing.</summary>
    public async Task<IReadOnlyList<string>> ArtistsAsync()
    {
        var pool = await PoolAsync();
        return await Task.Run(() => pool.Artists);
    }

    // MARK: Filling

    private readonly HashSet<Guid> _filling = [], _again = [];

    /// <summary>The playlist was opened here: what its rules find now.</summary>
    public Task OpenedAsync(Guid id) => FillAsync(id, SmartLibrary.Look.Opened);

    private async Task FillAsync(Guid id, SmartLibrary.Look look)
    {
        if (Get(id) is not { IsUnderstood: true } rules) return;
        // Nothing happens by itself in a Private Session.
        if (look == SmartLibrary.Look.Background && _services.Private.IsOn) return;
        if (!_filling.Add(id))
        {
            if (look == SmartLibrary.Look.Edited) _again.Add(id);
            return;
        }
        try
        {
            if (AsksForLiked(rules) && look != SmartLibrary.Look.Background) await _liked.ReadAsync();
            var found = await FindAsync(rules, await PoolAsync(), SharedRecords.MixId(id));
            if (_services.Mixes.Get(id) is not { } mix || Get(id) is not { } now) return;
            if (!now.AsksTheSame(rules)) return; // changed meanwhile, here (it is filled again below) or on another device
            var key = SharedRecords.MixId(id);
            var isWhole = !AsksForLiked(rules) || _liked.IsWhole;
            if (!SmartLibrary.Writes(now, [.. found.Select(t => t.Id)], [.. mix.Tracks.Select(t => t.Id)], isWhole, _filled.TryGetValue(key, out var mine) ? mine : null, look)) return;
            Keep(id, now, byHand: look != SmartLibrary.Look.Background);
            _services.Mixes.SetTracks(id, found);
            Log.Info($"smart playlist filled ({look}): {found.Count} songs");
        }
        finally
        {
            _filling.Remove(id);
        }
        if (_again.Remove(id)) await FillAsync(id, SmartLibrary.Look.Edited);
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
        return _services.Mixes.Get(mix.Id);
    }

    /// <summary>Other rules for a playlist, or the first ones for a normal one.</summary>
    public async Task SetAsync(Guid id, SmartRules rules)
    {
        Keep(id, rules);
        await FillAsync(id, SmartLibrary.Look.Edited);
    }

    /// <summary>Keeps the rules as filled by this PC just now.</summary>
    private void Keep(Guid id, SmartRules rules, bool byHand = true)
    {
        var key = SharedRecords.MixId(id);
        var filled = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!_rules.Set(key, rules with { Filled = filled }, byHand).IsDone()) return;
        _filled[key] = filled;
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

    private Dictionary<string, long> ReadFilled()
    {
        try
        {
            return SmallFile.Read(_file) is { } json ? JsonSerializer.Deserialize<Dictionary<string, long>>(json) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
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
/// when a playlist with such a rule is opened or edited, and then at most once a day.
/// </summary>
internal sealed class LikedSnapshot
{
    private sealed record Entry(string Account, long At, List<Track> Songs);

    private readonly AppServices _services;
    private readonly string? _file;
    private Dictionary<string, Entry> _entries = [];
    private Task? _reading;
    private Task _writing = Task.CompletedTask;

    public event Action? Changed;

    public LikedSnapshot(AppServices services, string? file)
    {
        (_services, _file) = (services, file);
        Load();
        LikedSongs.Loaded += (service, songs) => Take(service, songs);
        LikedSongs.Noted += Note;
        services.SessionChanged += () => Changed?.Invoke();
    }

    /// <summary>The services that have liked songs.</summary>
    private IEnumerable<IMusicProvider> Services => ServiceSets.Library.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Like));

    private static string Account(IMusicProvider service) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(service.Session.Identity.AccountId ?? "")))[..12];

    /// <summary>The liked songs by account, as far as they are known.</summary>
    public IEnumerable<(string List, List<Track> Songs)> Songs =>
        Services.Select(s => (Service: s, Entry: _entries.GetValueOrDefault(s.Id.RawValue()))).Where(e => e.Entry is not null && e.Entry.Account == Account(e.Service))
            .Select(e => ($"{e.Service.Id.RawValue()}:{e.Entry!.Account}", e.Entry.Songs));

    /// <summary>Every signed-in service's liked songs were read once.</summary>
    public bool IsWhole => Services.All(s => _entries.TryGetValue(s.Id.RawValue(), out var entry) && entry.Account == Account(s));

    /// <summary>Reads what was never read, or not for a day. What can't be read stays as it was.</summary>
    public Task ReadAsync()
    {
        var day = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
        var missing = Services.Where(s => !_entries.TryGetValue(s.Id.RawValue(), out var entry) || entry.Account != Account(s) || entry.At <= day).ToList();
        return missing.Count == 0 ? Task.CompletedTask : _reading ??= Read();

        async Task Read()
        {
            await Task.Yield();
            foreach (var service in missing)
            {
                try
                {
                    var identity = service.Session.Identity;
                    var songs = await LibraryViewModel.LikedSongsAsync(service); // from the kept list when there is one
                    if (service.Session.Identity == identity) Take(service.Id, songs);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.Info($"smart playlists: liked songs on {service.Id.DisplayName()}: {Log.Redact(e.Message)}");
                }
            }
            _reading = null;
        }
    }

    private void Take(ProviderId service, IReadOnlyList<Track> songs)
    {
        _entries[service.RawValue()] = new Entry(Account(_services.ProviderFor(service)), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), [.. songs]);
        Save();
        Changed?.Invoke();
    }

    private void Note(Track track, bool liked)
    {
        var key = track.Provider.RawValue();
        if (!_entries.TryGetValue(key, out var entry) || entry.Account != Account(_services.ProviderFor(track.Provider))) return;
        if (entry.Songs.Any(t => t.Id == track.Id) == liked) return;
        _entries[key] = entry with { Songs = liked ? [track, .. entry.Songs] : [.. entry.Songs.Where(t => t.Id != track.Id)] };
        Save();
        Changed?.Invoke();
    }

    private void Load()
    {
        try
        {
            if (SmallFile.Read(_file) is not { } text || System.Text.Json.Nodes.JsonNode.Parse(text) is not System.Text.Json.Nodes.JsonObject all) return;
            foreach (var (key, node) in all)
                if (node is System.Text.Json.Nodes.JsonObject entry && entry["songs"]?.ToJsonString() is { } songs
                    && JsonSerializer.Deserialize(songs, OpenMusicJsonContext.Default.ListTrack) is { } tracks)
                    _entries[key] = new Entry((string?)entry["account"] ?? "", (long?)entry["at"] ?? 0, tracks);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            _entries = [];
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
