using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Lists;

/// <summary>
/// Smart playlists: their rules, what they choose from, and filling them (SmartPlaylists.swift, SmartPlaylists.cs). A playlist is filled
/// when it is opened here, when its rules change, and, by the device that filled it last, now and then in the background.
/// The songs found are written into the Songless playlist itself, so everything that plays, downloads or shares a playlist
/// works with it, and an older version of Songless has a normal playlist with the songs last found. UI thread; choosing runs
/// on the thread pool.
/// </summary>
public sealed class SmartPlaylists
{
    private readonly AppModel _model;
    private readonly SharedCollection<SmartRules> _rules;
    private readonly string? _file;
    private readonly LikedSnapshot _liked;
    /// <summary>The liked songs as they were read last.</summary>
    public LikedSnapshot Liked => _liked;
    private readonly string? _datesFile;
    /// <summary>Only this phone's: what it wrote as <see cref="SmartRules.Filled"/> last, by playlist.</summary>
    private readonly Dictionary<string, long> _filled;
    private string? _dates;
    private DispatcherTimer? _timer;

    internal SmartPlaylists(AppModel model, string? directory)
    {
        _model = model;
        _rules = model.SharedRecords.Get(SmartRules.Shared);
        _file = directory is null ? null : Path.Combine(directory, "smart-playlists.json");
        _datesFile = directory is null ? null : Path.Combine(directory, "song-dates.json");
        _liked = new LikedSnapshot(model, directory is null ? null : Path.Combine(directory, "liked-songs.json"));
        _filled = SmallFile.Times(_file);
        // Another device's rules don't fill the playlist here: its songs come with it.
        _rules.Changed += _ => Changed?.Invoke();
        void Stale() => _pool = null;
        model.PlayLog.Changed += Stale;
        model.Mixes.Changed += Stale;
        _liked.Changed += () =>
        {
            Stale();
            LikedRead?.Invoke();
        };
        SongFacts.Changed += Stale;
    }

    /// <summary>A playlist became smart or normal, or its rules changed.</summary>
    public event Action? Changed;

    /// <summary>Liked songs came in: rules may find others.</summary>
    internal event Action? LikedRead;

    public SmartRules? Get(Guid id) => _rules.Get(SharedRecords.MixId(id));
    public bool IsSmart(Guid id) => _rules.Contains(SharedRecords.MixId(id));
    /// <summary>Makes room for another one when it has to.</summary>
    public bool CanCreate => _model.Mixes.MakeRoom(_rules);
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

    // MARK: Choosing

    private Task<SmartPool>? _pool;

    /// <summary>Every song the rules can choose from.</summary>
    private async Task<SmartPool> PoolAsync()
    {
        await _liked.LoadedAsync();
        var plays = await SongFacts.Plays();
        if (_pool is { } known) return await known;
        var liked = _liked.Songs.ToList();
        var likedSongs = liked.SelectMany(l => l.Songs).ToList();
        // A linked playlist counts (its songs came from somewhere else), a smart one doesn't: it would feed itself.
        var mixes = _model.Mixes.All.Where(m => !IsSmart(m.Id)).ToList();
        var downloads = SongFacts.Downloads();
        var beat = SongFacts.Beat;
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
            var copies = SongFacts.Copies(plays, downloads);
            double? Bpm(string id) => SmartLibrary.Tempo(SongFacts.BeatOf(id, beat, copies));
            (int?, double?) Traits(string id) => SongFacts.BeatOf(id, beat, copies) is { } info ? (SongTraits.Key(info), SongTraits.Energy(info)) : (null, null);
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
        if (look == SmartLibrary.Look.Background && _model.Private.IsOn) return;
        if (AsksForLiked(rules) && look != SmartLibrary.Look.Background) await _liked.ReadAsync();
        var found = await FindAsync(rules, await PoolAsync(), SharedRecords.MixId(id));
        if (_model.Mixes.Get(id) is not { } mix || Get(id) is not { } now) return;
        if (!now.AsksTheSame(rules)) return; // changed meanwhile, here (then it is filled again) or on another device
        if (!SmartLibrary.Writes(now, [.. found.Select(t => t.Id)], [.. mix.Tracks.Select(t => t.Id)], _liked.Known, Mine(id), look, NowMs)) return;
        Keep(id, now, byHand: look != SmartLibrary.Look.Background);
        _model.Mixes.SetTracks(id, found);
        Log.Info($"smart playlist filled ({look}): {found.Count} songs");
    }

    /// <summary>Called once, at the start: five minutes later and every six hours, the playlists this phone filled last are
    /// looked at again. Nothing is asked anywhere for it.</summary>
    public void Start()
    {
        if (_timer is not null || _model.IsDemo) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(6);
            _ = FillAllAsync();
        };
        _timer.Start();
    }

    internal async Task FillAllAsync()
    {
        foreach (var mix in _model.Mixes.All.Where(m => IsSmart(m.Id)).ToList()) await FillAsync(mix.Id, SmartLibrary.Look.Background);
    }

    // MARK: Changing

    /// <summary>A new playlist that fills itself; null when there is no room for another.</summary>
    public async Task<Mix?> CreateAsync(string title, SmartRules rules, Guid seed)
    {
        if (!CanCreate) return null;
        var found = await PreviewAsync(rules, seed);
        var mix = _model.Mixes.Create(title, found);
        Keep(mix.Id, rules);
        // Mixed up by its own id from now on.
        await FillAsync(mix.Id, SmartLibrary.Look.Edited);
        _ = WithLikedAsync(mix.Id);
        return _model.Mixes.Get(mix.Id);
    }

    /// <summary>Other rules for a playlist, or the first ones for a normal one.</summary>
    public async Task SetAsync(Guid id, SmartRules rules)
    {
        if (!IsSmart(id)) _model.Mixes.MakeRoom(_rules);
        Keep(id, rules);
        await FillAsync(id, SmartLibrary.Look.Edited);
        await WithLikedAsync(id);
    }

    /// <summary>"Fill on This Device": from now on this phone keeps the playlist up to date, with what it knows.</summary>
    public Task FillHereAsync(Guid id) => Get(id) is { } rules ? SetAsync(id, rules) : Task.CompletedTask;

    /// <summary>A backup was restored here: from now on this phone keeps its smart playlists up to date, as the device that made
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

    /// <summary>Keeps the rules as filled by this phone just now.</summary>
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
        var json = SmallFile.Text(_filled);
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

    // MARK: This phone's file

    private Task _writing = Task.CompletedTask;
}
